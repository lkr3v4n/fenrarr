namespace Fenrarr.Core;

/// <summary>
/// Remembers how long each archive set has looked the same. File times are not trusted for this, because copy tools
/// can set old ones, so a set must actually be observed for the whole period.
/// </summary>
public sealed class StabilityTracker(TimeProvider time)
{
    private readonly Dictionary<string, (string Fingerprint, long Since)> _seen = [];

    public bool IsStable(string key, string fingerprint, TimeSpan period)
    {
        lock (_seen)
        {
            if (!_seen.TryGetValue(key, out var entry) || entry.Fingerprint != fingerprint)
            {
                _seen[key] = (fingerprint, time.GetTimestamp());
                return false;
            }

            return time.GetElapsedTime(entry.Since) >= period;
        }
    }

    public void Forget(string key)
    {
        lock (_seen)
        {
            _seen.Remove(key);
        }
    }
}
