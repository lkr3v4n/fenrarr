using Fenrarr.Core;
using Fenrarr.Infrastructure;
using Fenrarr.Infrastructure.Data;
using Fenrarr.Infrastructure.Jobs;
using Fenrarr.Web.Components;
using Fenrarr.Web.Logging;
using Fenrarr.Web.Security;
using Fenrarr.Web.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Serilog.Events;

var builder = WebApplication.CreateBuilder(args);
var section = builder.Configuration.GetSection("Fenrarr");
var options = section.Get<FenrarrOptions>() ?? new FenrarrOptions();

using var instance = InstanceLock.Acquire(options.ConfigPath);
ServiceSettings settings;
await using (var db = new FenrarrDbContext(
    (DbContextOptions<FenrarrDbContext>)new DbContextOptionsBuilder<FenrarrDbContext>().UseFenrarrDatabase(options).Options))
{
    settings = await DatabaseSetup.InitialiseAsync(db, instance, section.GetSection("Settings").Get<ServiceSettings>() ?? new ServiceSettings());
}

var logBuffer = new LogBuffer();
await using var log = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.Sink(logBuffer)
    .WriteTo.File(
        Path.Combine(options.LogsPath, "fenrarr-.log"),
        rollingInterval: RollingInterval.Day,
        rollOnFileSizeLimit: true,
        fileSizeLimitBytes: 50 * 1024 * 1024,
        retainedFileCountLimit: null,
        retainedFileTimeLimit: TimeSpan.FromDays(settings.LogRetentionDays))
    .CreateLogger();

builder.Services.AddSerilog(log);
builder.Services.AddFenrarr(options);
builder.Services.AddFenrarrSecurity();
builder.Services.AddSingleton(logBuffer);
builder.Services.AddSingleton<LogFiles>();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddHealthChecks().AddCheck<ServiceHealthCheck>("service");
builder.Services.AddSingleton<ServiceHeartbeat>();
builder.Services.AddHostedService<SchedulerService>();
builder.Services.AddHostedService<ScanService>();
builder.Services.AddSingleton<WatcherFactory>();
builder.Services.AddHostedService<WatcherService>();
builder.Services.AddHostedService<HistoryService>();

// Docker allows 10 seconds before it kills the process.
builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromSeconds(8));

var app = builder.Build();
app.UseExceptionHandler("/error", createScopeForErrors: true);
app.UseFenrarrRequestRules();
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapHealthChecks("/health").AllowAnonymous();
app.MapStaticAssets().AllowAnonymous();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode(o => o.ContentSecurityFrameAncestorsPolicy = "'none'");
app.MapGet("/logs/download/{name}", (string name, LogFiles files) =>
    files.Open(name) is { } file ? Results.File(file, "text/plain; charset=utf-8", name) : Results.NotFound());

app.MapPost("/logout", async (HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context))
    {
        return Results.BadRequest();
    }

    await context.SignOutAsync();
    return Results.LocalRedirect("/login");
});

try
{
    await app.Services.GetRequiredService<AdminService>().InitialiseAsync(
        builder.Configuration[AdminService.PasswordVariable], builder.Configuration.GetValue<bool>(AdminService.ResetVariable), Console.Out);
    await FolderSeed.RunAsync(app.Services, section.GetSection("Folders"));
    await app.Services.GetRequiredService<JobRecovery>().RunAsync();
    await app.RunAsync();
    return 0;
}
catch (Exception ex)
{
    log.Fatal(ex, "Fenrarr stopped because of an error");
    return 1;
}
