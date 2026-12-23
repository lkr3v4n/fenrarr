using Fenrarr.Core;
using Fenrarr.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Fenrarr.Infrastructure.Jobs;

public sealed class SettingsService(JobStore store, ScanRequests scans, ScheduleSignal schedule)
{
    public Task<ServiceSettings> GetAsync() => store.SettingsAsync();

    /// <returns>Null on success, otherwise the problem.</returns>
    public async Task<string?> SaveAsync(ServiceSettings edited)
    {
        if (edited.Validate() is { } problem)
        {
            return problem;
        }

        await store.ChangeAsync(async db =>
        {
            edited.Id = 1;
            db.Entry(await db.Settings.SingleAsync()).CurrentValues.SetValues(edited);
        });

        // Both loops read the settings again when they wake.
        scans.Signal.Set();
        schedule.Signal.Set();
        return null;
    }
}
