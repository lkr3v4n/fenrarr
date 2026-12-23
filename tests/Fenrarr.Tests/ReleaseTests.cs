using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Fenrarr.Infrastructure;
using Fenrarr.Web.Hosting;
using Fenrarr.Web.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Fenrarr.Tests;

public class ReleaseTests : Workspace
{
    private static readonly string[] ConfigAttributes =
        ["Default", "Description", "Display", "Mask", "Mode", "Name", "Required", "Target", "Type"];

    private static string ReadRelease(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Release", name));

    [Theory]
    [InlineData(null, 2)]
    [InlineData("", 2)]
    [InlineData("  ", 2)]
    [InlineData("022", 18)]
    [InlineData("0077", 63)]
    [InlineData("000", 0)]
    public void Umask_is_octal_and_empty_means_the_default(string? value, int expected) =>
        Assert.Equal((UnixFileMode)expected, ContainerSetup.ParseUmask(value));

    [Theory]
    [InlineData("2")]
    [InlineData("088")]
    [InlineData("1022")]
    [InlineData("u=rwx")]
    [InlineData("-02")]
    public void Bad_umask_is_refused(string value) => Assert.Throws<StartupException>(() => ContainerSetup.ParseUmask(value));

    [Theory]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("false", false)]
    [InlineData("True", true)]
    [InlineData("1", true)]
    public void Empty_switches_are_off(string? value, bool expected) => Assert.Equal(expected, ContainerSetup.IsYes(value));

    [Theory]
    [InlineData(null, null, 8080)]
    [InlineData("", "", 8080)]
    [InlineData(null, "9000", 9000)]
    [InlineData("http://+:7000;http://+:7001", "9000", 7000)]
    public void Health_probe_uses_the_port_of_the_app(string? urls, string? ports, int expected) =>
        Assert.Equal(expected, HealthProbe.FindPort(urls, ports));

    [Fact]
    public async Task Health_probe_reports_healthy_unhealthy_and_stopped()
    {
        var status = HttpStatusCode.OK;
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app = builder.Build();
        app.MapGet("/health", () => Results.StatusCode((int)status));
        await app.StartAsync(TestContext.Current.CancellationToken);
        var port = new Uri(app.Urls.Single()).Port;

        Assert.Equal(0, await HealthProbe.RunAsync(port));
        status = HttpStatusCode.ServiceUnavailable;
        Assert.Equal(1, await HealthProbe.RunAsync(port));
        await app.StopAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, await HealthProbe.RunAsync(port));
    }

    [Fact]
    public void Missing_data_folder_is_explained()
    {
        var options = new FenrarrOptions { ConfigPath = Path.Combine(Root, "config"), DataPath = Path.Combine(Root, "missing") };
        Assert.Contains("missing", Assert.Throws<StartupException>(() => ContainerSetup.CheckFolders(options)).Message);
        options.DataPath = Root;
        Assert.Null(ContainerSetup.CheckFolders(options));
    }

    [Fact]
    public void Folders_without_permission_are_explained()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix permissions. Covered by the Linux run.");
            return; // Tells the compiler what Skip does.
        }

        const UnixFileMode readOnly = UnixFileMode.UserRead | UnixFileMode.UserExecute;
        var config = Directory.CreateDirectory(Path.Combine(Root, "config"), readOnly).FullName;
        var problem = Assert.Throws<StartupException>(() => ContainerSetup.CheckFolders(new() { ConfigPath = config, DataPath = Root }));
        Assert.Contains("chown", problem.Message);
        Assert.Contains(config, problem.Message);

        // A folder that Fenrarr would have to create in a place where it may not.
        Assert.Throws<StartupException>(() => ContainerSetup.CheckFolders(new() { ConfigPath = Path.Combine(config, "new"), DataPath = Root }));

        // Only a warning, because the folders below may be writable.
        Assert.NotNull(ContainerSetup.CheckFolders(new() { ConfigPath = Out, DataPath = config }));
    }

    [Fact]
    public void Unraid_template_follows_the_rules_of_community_apps()
    {
        var template = XDocument.Parse(ReadRelease("fenrarr.xml")).Root!;
        Assert.Equal("Container", template.Name);
        Assert.Equal("2", template.Attribute("version")?.Value);
        Assert.Matches("^[A-Za-z0-9][A-Za-z0-9._-]*$", template.Element("Name")!.Value);
        Assert.Matches(@"^ghcr\.io/lkr3v4n/fenrarr:\w+$", template.Element("Repository")!.Value);
        Assert.NotEmpty(template.Element("Support")!.Value);
        Assert.DoesNotMatch("[<>*`#]", template.Element("Overview")!.Value);
        Assert.Equal(["Downloaders:", "Tools:Utilities"], template.Element("Category")!.Value.Split(' ')); // Both are on the official list.
        Assert.All(new[] { "Icon", "TemplateURL" }, e => Assert.StartsWith("https://raw.githubusercontent.com/lkr3v4n/fenrarr/main/templates/fenrarr.", template.Element(e)!.Value));
        Assert.DoesNotContain("--restart", template.Element("ExtraParams")!.Value);

        foreach (var config in template.Elements("Config"))
        {
            Assert.Equal(ConfigAttributes, config.Attributes().Select(a => a.Name.LocalName).Order(StringComparer.Ordinal));
            Assert.Contains(config.Attribute("Type")!.Value, new[] { "Path", "Port", "Variable" });
            Assert.Contains(config.Attribute("Mode")!.Value, config.Attribute("Type")!.Value switch { "Path" => new[] { "rw" }, "Port" => ["tcp"], _ => [""] });
            Assert.Empty(config.Value);
        }

        var password = template.Elements("Config").Single(c => c.Attribute("Target")!.Value == AdminService.PasswordVariable);
        Assert.Equal(("", "true"), (password.Attribute("Default")!.Value, password.Attribute("Mask")!.Value));

        var profile = XDocument.Parse(ReadRelease("ca_profile.xml")).Root!;
        Assert.Equal("CommunityApplications", profile.Name);
        Assert.NotEmpty(profile.Element("Profile")!.Value);
    }

    [Fact]
    public void Dockerfile_compose_and_template_agree()
    {
        var template = XDocument.Parse(ReadRelease("fenrarr.xml")).Root!;
        var targets = template.Elements("Config").ToLookup(c => c.Attribute("Type")!.Value, c => (Target: c.Attribute("Target")!.Value, Default: c.Attribute("Default")!.Value));
        var docker = ReadRelease("Dockerfile");
        var compose = ReadRelease("compose.yaml");
        var extra = template.Element("ExtraParams")!.Value;

        Assert.Contains($"EXPOSE {Assert.Single(targets["Port"]).Target}\n", docker);
        Assert.Contains("\"8080:8080\"", compose);
        Assert.Contains("[PORT:8080]", template.Element("WebUI")!.Value);
        Assert.Contains($"VOLUME [{string.Join(", ", targets["Path"].Select(p => $"\"{p.Target}\""))}]", docker);
        Assert.All(targets["Path"], p => Assert.Contains($"- {p.Default}:{p.Target}\n", compose));
        Assert.All(targets["Variable"], v => Assert.Matches($"(?m)^ +(# )?{v.Target}: ", compose));
        Assert.Contains($"{ContainerSetup.UmaskVariable}={ContainerSetup.DefaultUmask} ", docker);
        Assert.Equal(ContainerSetup.DefaultUmask, targets["Variable"].Single(v => v.Target == ContainerSetup.UmaskVariable).Default);

        Assert.Contains("USER 99:100\n", docker);
        Assert.Contains("user: \"99:100\"", compose);
        Assert.Contains("--user 99:100", extra);
        Assert.Contains("mem_limit: 4g", compose);
        Assert.Contains("--memory=4g", extra);
        Assert.Contains(HealthProbe.Option, docker);

        var version = typeof(Program).Assembly.GetName().Version!.ToString(3);
        Assert.All(Regex.Matches(docker, "ARG VERSION=(.+)\n"), m => Assert.Equal(version, m.Groups[1].Value));
    }
}
