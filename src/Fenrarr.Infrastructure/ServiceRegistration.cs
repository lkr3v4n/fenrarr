using Fenrarr.Core;
using Fenrarr.Infrastructure.Data;
using Fenrarr.Infrastructure.Files;
using Fenrarr.Infrastructure.Jobs;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Fenrarr.Infrastructure;

public static class ServiceRegistration
{
    public static IServiceCollection AddFenrarr(this IServiceCollection services, FenrarrOptions options)
    {
        Directory.CreateDirectory(options.KeysPath);
        if (!OperatingSystem.IsWindows())
        {
            // The keys are not encrypted themselves, and they protect the archive passwords.
            File.SetUnixFileMode(options.KeysPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        services.AddDataProtection().SetApplicationName("Fenrarr").PersistKeysToFileSystem(new DirectoryInfo(options.KeysPath));
        services.AddDbContextFactory<FenrarrDbContext>(db => db.UseFenrarrDatabase(options));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IExtractor>(_ => new SharpCompressExtractor());
        return services
            .AddSingleton(options)
            .AddSingleton<JobStore>()
            .AddSingleton<DataRoot>()
            .AddSingleton<PasswordProtector>()
            .AddSingleton<PostActionRunner>()
            .AddSingleton<ExtractionRunner>()
            .AddSingleton<StabilityTracker>()
            .AddSingleton<ScheduleSignal>()
            .AddSingleton<WatchSignal>()
            .AddSingleton<ScanRequests>()
            .AddSingleton<JobScanner>()
            .AddSingleton<JobProcessor>()
            .AddSingleton<JobRecovery>()
            .AddSingleton<JobScheduler>()
            .AddSingleton<JobService>()
            .AddSingleton<FolderStatus>()
            .AddSingleton<FolderService>()
            .AddSingleton<SettingsService>()
            .AddSingleton<HistoryCleaner>()
            .AddSingleton<JobQueries>()
            .AddSingleton<DirectoryBrowser>();
    }

    public static DbContextOptionsBuilder UseFenrarrDatabase(this DbContextOptionsBuilder builder, FenrarrOptions options) =>
        builder.UseSqlite($"Data Source={options.DatabasePath}");
}
