namespace Fenrarr.Web.Security;

/// <summary>Limits wrong passwords and setup codes, per address and overall. Correct ones are not counted.</summary>
public sealed class LoginThrottle(TimeProvider time)
{
    public const int PerAddress = 5;
    public const int Overall = 30;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly List<(string Address, long At)> _failures = [];

    public bool IsBlocked(string address)
    {
        lock (_failures)
        {
            _failures.RemoveAll(f => time.GetElapsedTime(f.At) >= Window);
            return _failures.Count >= Overall || _failures.Count(f => f.Address == address) >= PerAddress;
        }
    }

    public void Fail(string address)
    {
        lock (_failures)
        {
            _failures.Add((address, time.GetTimestamp()));
        }
    }
}
