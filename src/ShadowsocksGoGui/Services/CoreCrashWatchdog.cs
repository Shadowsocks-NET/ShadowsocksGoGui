using System;
using System.Threading;

namespace ShadowsocksGoGui.Services;

public readonly record struct WatchdogDecision(bool ShouldRestart, TimeSpan Delay, int Attempt, int MaxAttempts);

/// <summary>
/// Tracks unexpected core exits and computes exponential backoff delays.
/// Resets automatically once the core stays healthy longer than <see cref="ResetWindow"/>,
/// and stops retrying after repeated rapid crashes so a broken setup cannot loop forever.
/// </summary>
public sealed class CoreCrashWatchdog
{
    private static readonly TimeSpan[] BackoffSchedule =
    [
        TimeSpan.FromSeconds(1),
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(30),
    ];

    public static readonly TimeSpan ResetWindow = TimeSpan.FromMinutes(2);

    private readonly Lock _gate = new();
    private int _attempts;
    private DateTime _lastCrashUtc = DateTime.MinValue;

    public int MaxAttempts => BackoffSchedule.Length;

    public WatchdogDecision RecordCrash(DateTime utcNow)
    {
        lock (_gate)
        {
            if (_lastCrashUtc != DateTime.MinValue && utcNow - _lastCrashUtc > ResetWindow)
                _attempts = 0;

            _lastCrashUtc = utcNow;
            if (_attempts >= BackoffSchedule.Length)
                return new WatchdogDecision(false, TimeSpan.Zero, _attempts, BackoffSchedule.Length);

            var delay = BackoffSchedule[_attempts];
            _attempts++;
            return new WatchdogDecision(true, delay, _attempts, BackoffSchedule.Length);
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _attempts = 0;
            _lastCrashUtc = DateTime.MinValue;
        }
    }
}
