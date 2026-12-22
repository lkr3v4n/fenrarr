using Fenrarr.Infrastructure.Data;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Fenrarr.Web.Services;

/// <summary>Updated by the scan loop, so that a loop that has stopped shows as unhealthy.</summary>
internal sealed class ServiceHeartbeat(TimeProvider time)
{
    private long _last = time.GetTimestamp();

    public TimeSpan Age => time.GetElapsedTime(Interlocked.Read(ref _last));

    public void Beat() => Interlocked.Exchange(ref _last, time.GetTimestamp());
}

internal sealed class ServiceHealthCheck(JobStore store, ServiceHeartbeat heartbeat) : IHealthCheck
{
    // A scan of a very large or sleeping array may take a while.
    private static readonly TimeSpan Allowance = TimeSpan.FromMinutes(30);

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var settings = await store.SettingsAsync();
        return heartbeat.Age < settings.RescanInterval + Allowance ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
    }
}
