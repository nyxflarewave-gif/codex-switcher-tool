namespace SwitcherTool;

internal sealed class LimitRefreshSchedule(TimeProvider clock)
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private DateTimeOffset next = DateTimeOffset.MinValue;

    public bool IsDue => clock.GetUtcNow() >= next;

    public void BatchStarted() => next = clock.GetUtcNow() + Interval;
}

public partial class MainWindow
{
    private static bool IsFree(UsageInfo usage) =>
        usage.Plan?.Trim().ToLowerInvariant() is "free" or "free_workspace";
}
