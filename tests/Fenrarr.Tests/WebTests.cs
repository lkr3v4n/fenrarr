using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Fenrarr.Infrastructure.Data;
using Fenrarr.Web.Logging;
using Fenrarr.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Fenrarr.Tests;

/// <summary>The whole web app, addressed over HTTP.</summary>
public sealed class WebTests : Workspace
{
    private const string Password = "Correct-Horse-1";

    private readonly List<IDisposable> _open = [];
    private WebApplicationFactory<Program>? _app;

    private string Config => Path.Combine(Root, "config");

    private T Get<T>() where T : notnull => _app!.Services.GetRequiredService<T>();

    public override void Dispose()
    {
        Stop();
        base.Dispose();
    }

    private void Start(string? password = Password, bool reset = false)
    {
        _app = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseSetting("Fenrarr:ConfigPath", Config);
            host.UseSetting("Fenrarr:DataPath", Root);
            host.UseSetting("Fenrarr:UseWatcher", "false");
            host.UseSetting(AdminService.PasswordVariable, password ?? "");
            host.UseSetting(AdminService.ResetVariable, reset.ToString());
        });
        _ = _app.Services;
    }

    private void Stop()
    {
        _open.ForEach(o => o.Dispose());
        _open.Clear();
        _app?.Dispose();
        _app = null;

        // The app's own main method ends a moment after the test host is gone.
        for (var i = 0; i < 250 && Directory.Exists(Config); i++)
        {
            try
            {
                InstanceLock.Acquire(Config).Dispose();
                break;
            }
            catch (InvalidOperationException)
            {
                Thread.Sleep(20);
            }
        }

        SqliteConnection.ClearAllPools();
    }

    private HttpClient Browser()
    {
        var client = _app!.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        _open.Add(client);
        return client;
    }

    private static Task<string> ReadAsync(HttpClient browser, string path) => browser.GetStringAsync(path, TestContext.Current.CancellationToken);

    private static Task<HttpResponseMessage> SendAsync(HttpClient browser, HttpMethod method, string path, HttpContent? content = null, string? origin = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = content };
        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        return browser.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Opens a page with a form, fills it in and submits it.</summary>
    private static async Task<HttpResponseMessage> SubmitAsync(HttpClient browser, string path, params (string Name, string Value)[] fields)
    {
        var page = await ReadAsync(browser, path);
        var hidden = Regex.Matches(page, """<input type="hidden" name="([^"]+)" value="([^"]*)" />""")
            .Select(m => (m.Groups[1].Value, WebUtility.HtmlDecode(m.Groups[2].Value)));
        var form = new FormUrlEncodedContent(hidden.Concat(fields).Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)));
        return await SendAsync(browser, HttpMethod.Post, path, form);
    }

    private async Task<HttpClient> LogInAsync(string password = Password)
    {
        var browser = Browser();
        AssertRedirect("/", await SubmitAsync(browser, "/login", ("Password", password)));
        return browser;
    }

    private static void AssertRedirect(string path, HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var target = response.Headers.Location!;
        Assert.Equal(path, target.IsAbsoluteUri ? target.AbsolutePath : target.OriginalString.Split('?')[0]);
    }

    [Fact]
    public async Task Everything_needs_a_login_except_what_is_meant_to_be_open()
    {
        Start();
        var pages = typeof(Program).Assembly.GetTypes()
            .Where(t => t.GetCustomAttribute<AllowAnonymousAttribute>() is null)
            .SelectMany(t => t.GetCustomAttributes<RouteAttribute>())
            .Select(r => Regex.Replace(r.Template, @"\{[^}]+\}", "1"))
            .ToList();
        Assert.Contains("/settings", pages);
        Assert.True(pages.Count >= 9);

        var browser = Browser();
        foreach (var path in pages.Append("/logs/download/fenrarr-20260101.log").Append("/_blazor").Append("/no-such-page"))
        {
            AssertRedirect("/login", await SendAsync(browser, HttpMethod.Get, path));
        }

        AssertRedirect("/login", await SendAsync(browser, HttpMethod.Post, "/_blazor/negotiate?negotiateVersion=1"));
        Assert.Equal("Healthy", await ReadAsync(browser, "/health"));
        Assert.Contains("--accent", await ReadAsync(browser, "/app.css"));

        var admin = await LogInAsync();
        foreach (var path in pages.Except(["/not-found"]))
        {
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(admin, HttpMethod.Get, path)).StatusCode);
        }
    }

    [Fact]
    public async Task Initial_password_is_only_used_once_and_reset_replaces_it()
    {
        Start();
        await LogInAsync();
        Stop();

        Start("Another-Password-2");
        Assert.Null(await Get<AdminService>().SignInAsync("Another-Password-2"));
        await LogInAsync();
        Stop();

        Start("Another-Password-2", reset: true);
        Assert.Null(await Get<AdminService>().SignInAsync(Password));
        await LogInAsync("Another-Password-2");
    }

    [Fact]
    public async Task Setup_needs_the_code_and_closes_afterwards()
    {
        Start(password: null);
        var console = new StringWriter();
        await Get<AdminService>().InitialiseAsync(null, false, console);
        var code = Regex.Match(console.ToString(), "setup code: ([A-Z0-9]{12})").Groups[1].Value;
        Assert.NotEmpty(code);

        var browser = Browser();
        AssertRedirect("/setup", await SendAsync(browser, HttpMethod.Get, "/login"));
        var page = await ReadAsync(browser, "/setup");
        Assert.DoesNotContain(code, page);

        foreach (var (tried, password, repeat) in new[] { ("WRONGWRONGWR", Password, Password), (code, "short", "short"), (code, Password, Password + "x") })
        {
            var refused = await SubmitAsync(browser, "/setup", ("Code", tried), ("Password", password), ("Repeat", repeat));
            Assert.Equal(HttpStatusCode.OK, refused.StatusCode);
            Assert.True(Get<AdminService>().NeedsSetup);
        }

        AssertRedirect("/", await SubmitAsync(browser, "/setup", ("Code", code.ToLowerInvariant()), ("Password", Password), ("Repeat", Password)));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(browser, HttpMethod.Get, "/settings")).StatusCode);
        AssertRedirect("/login", await SendAsync(Browser(), HttpMethod.Get, "/setup"));
        Assert.Null(await Get<AdminService>().SetUpAsync(code, "Taken-Over-By-Me"));
        await LogInAsync();

        await AssertNotStoredAsync(code, Password);
    }

    [Fact]
    public async Task Wrong_passwords_are_throttled()
    {
        Start();
        var browser = Browser();
        for (var i = 0; i < LoginThrottle.PerAddress; i++)
        {
            Assert.Contains("not right", await (await SubmitAsync(browser, "/login", ("Password", $"wrong{i}"))).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        var blocked = await SubmitAsync(browser, "/login", ("Password", Password));
        Assert.Equal(HttpStatusCode.OK, blocked.StatusCode);
        Assert.Contains("Too many attempts", await blocked.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("//evil.example", "/")]
    [InlineData("https://evil.example", "/")]
    [InlineData("/\\evil.example", "/")]
    [InlineData("/history", "/history")]
    public async Task Login_only_returns_to_this_server(string returnUrl, string expected)
    {
        Start();
        AssertRedirect(expected, await SubmitAsync(Browser(), $"/login?returnUrl={Uri.EscapeDataString(returnUrl)}", ("Password", Password)));
    }

    [Theory]
    [InlineData("http://localhost", HttpStatusCode.OK)]
    [InlineData("http://localhost:8181", HttpStatusCode.Forbidden)] // Another app on the same server.
    [InlineData("http://evil.example", HttpStatusCode.Forbidden)]
    [InlineData("null", HttpStatusCode.Forbidden)]
    public async Task Live_connection_checks_the_origin(string origin, HttpStatusCode expected)
    {
        Start();
        var admin = await LogInAsync();
        Assert.Equal(expected, (await SendAsync(admin, HttpMethod.Post, "/_blazor/negotiate?negotiateVersion=1", origin: origin)).StatusCode);
    }

    [Fact]
    public async Task Forms_need_an_antiforgery_token()
    {
        Start();
        var admin = await LogInAsync();
        foreach (var (path, handler) in new[] { ("/login", "login"), ("/password", "password"), ("/logout", "") })
        {
            var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["_handler"] = handler, ["Password"] = Password });
            Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(admin, HttpMethod.Post, path, form)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(admin, HttpMethod.Get, "/settings")).StatusCode);
    }

    [Fact]
    public async Task Changing_the_password_ends_other_sessions()
    {
        Start();
        var changing = await LogInAsync();
        var other = await LogInAsync();
        var openPage = (await Get<AdminService>().SignInAsync(Password))!;
        Assert.True(Get<AdminService>().IsValidSession(openPage));

        const string next = "New-Password-33";
        var wrong = await SubmitAsync(changing, "/password", ("Current", "not it"), ("Password", next), ("Repeat", next));
        Assert.Equal(HttpStatusCode.OK, wrong.StatusCode);
        AssertRedirect("/settings", await SubmitAsync(changing, "/password", ("Current", Password), ("Password", next), ("Repeat", next)));

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(changing, HttpMethod.Get, "/settings")).StatusCode);
        AssertRedirect("/login", await SendAsync(other, HttpMethod.Get, "/settings"));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(other, HttpMethod.Get, "/login")).StatusCode);
        AssertRedirect("/logs", await SendAsync(changing, HttpMethod.Get, "/login?returnUrl=%2Flogs"));
        Assert.False(Get<AdminService>().IsValidSession(openPage));
        await AssertNotStoredAsync(Password, next);
    }

    [Fact]
    public async Task Only_log_files_can_be_downloaded()
    {
        Start();
        var admin = await LogInAsync();
        var name = Assert.Single(Get<LogFiles>().List()).Name;
        Assert.NotEmpty(await ReadAsync(admin, $"/logs/download/{name}"));
        foreach (var bad in new[] { "fenrarr.db", "..%2Ffenrarr.db", "..%5Cfenrarr.db", "fenrarr-1.log", "%2Fetc%2Fpasswd" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(admin, HttpMethod.Get, $"/logs/download/{bad}")).StatusCode);
        }
    }

    [Fact]
    public async Task Pages_cannot_be_framed()
    {
        Start();
        var response = await SendAsync(Browser(), HttpMethod.Get, "/login");
        Assert.Contains("frame-ancestors 'none'", string.Join(';', response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.All(response.Headers.GetValues("Set-Cookie"), c => Assert.Contains("samesite=strict", c));
    }

    private async Task AssertNotStoredAsync(params string[] secrets)
    {
        Assert.NotEmpty(await Get<JobStore>().ReadAsync(db => db.Admin.Select(a => a.PasswordHash).SingleAsync()));
        Assert.All(Get<LogBuffer>().After(0), l => Assert.All(secrets, s => Assert.DoesNotContain(s, l.Text)));
        Stop();
        foreach (var file in Directory.GetFiles(Config, "*", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            Assert.All(secrets, s => Assert.Equal(-1, bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(s))));
        }
    }
}
