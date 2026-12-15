namespace SwitcherTool;

internal sealed class UsagePace
{
    private readonly WindowSamples shortWindow = new();
    private readonly WindowSamples week = new();
    private string? plan;
    private DateTimeOffset lastObserved;

    internal readonly record struct Rates(double? Short, double? Week);

    internal void Observe(UsageInfo usage)
    {
        if (usage.CheckedAt <= lastObserved) return;
        lastObserved = usage.CheckedAt;
        if (!string.Equals(plan, usage.Plan, StringComparison.OrdinalIgnoreCase))
        {
            shortWindow.Clear();
            week.Clear();
            plan = usage.Plan;
        }
        shortWindow.Observe(usage.Short, usage.CheckedAt);
        week.Observe(usage.Week, usage.CheckedAt);
    }

    internal Rates At(DateTimeOffset now) => new(shortWindow.Rate(now), week.Rate(now));

    private sealed class WindowSamples
    {
        private readonly record struct Sample(DateTimeOffset At, int Used);
        private static readonly TimeSpan History = TimeSpan.FromMinutes(15);
        private static readonly TimeSpan Freshness = TimeSpan.FromMinutes(5);
        private readonly List<Sample> samples = [];
        private DateTimeOffset? reset;

        internal void Clear() => samples.Clear();

        internal void Observe(Limit? limit, DateTimeOffset at)
        {
            if (samples.Count > 0 && at <= samples[^1].At) return;
            if (limit is null)
            {
                Clear();
                return;
            }
            if (samples.Count > 0 && (limit.Used < samples[^1].Used || reset != limit.ResetsAt
                || (reset is { } boundary && samples[^1].At < boundary && at >= boundary)))
                Clear();

            reset = limit.ResetsAt;
            samples.RemoveAll(sample => at - sample.At > History);
            samples.Add(new Sample(at, limit.Used));
        }

        internal double? Rate(DateTimeOffset now)
        {
            if (samples.Count < 3 || now - samples[^1].At > Freshness) return null;
            int increases = 0;
            DateTimeOffset lastIncrease = default;
            for (int i = 1; i < samples.Count; i++)
            {
                if (samples[i].Used <= samples[i - 1].Used) continue;
                increases++;
                lastIncrease = samples[i].At;
            }
            var elapsed = samples[^1].At - samples[0].At;
            return increases >= 2 && elapsed >= TimeSpan.FromMinutes(2) && now - lastIncrease <= Freshness
                ? (samples[^1].Used - samples[0].Used) / elapsed.TotalMinutes
                : null;
        }
    }
}
