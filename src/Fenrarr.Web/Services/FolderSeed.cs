using Fenrarr.Core;
using Fenrarr.Infrastructure.Data;
using Fenrarr.Infrastructure.Jobs;
using Microsoft.EntityFrameworkCore;

namespace Fenrarr.Web.Services;

/// <summary>Reads folders from configuration when the database has none. Replaced by the UI in Phase 3.</summary>
internal static class FolderSeed
{
    public static async Task RunAsync(IServiceProvider services, IConfigurationSection section)
    {
        if (await services.GetRequiredService<JobStore>().ReadAsync(db => db.Folders.AnyAsync()))
        {
            return;
        }

        var folders = services.GetRequiredService<FolderService>();
        foreach (var item in section.GetChildren())
        {
            var folder = item.Get<WatchedFolder>() ?? new WatchedFolder();
            if (await folders.AddAsync(folder, item.GetSection("Passwords").Get<string[]>() ?? []) is { } problem)
            {
                throw new InvalidOperationException($"{item.Path}: {problem}");
            }
        }
    }
}
