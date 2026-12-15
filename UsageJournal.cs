using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SwitcherTool;

internal sealed class UsageJournal(string directory, long rotateAt = 4 * 1024 * 1024)
{
    internal enum Mode { Forecast, Preparation, Exhausted }
    internal enum Result { NoReserve, WaitingForExit, Verifying, QuotaChanged, CheckFailed, Closing, Applied, Reopened, Confirmed, LaunchFailed, Deferred }
    internal enum Failure { NeedsSignIn, Rejected, Unavailable }
    internal enum SwitchCause { FiveHour, Weekly, Both, Free, Forecast, Preparation, UsageDenied }
    internal enum SwitchChoice { OnlyAvailable, ExpiringSubscription, QuotaAndResets, LongerRunway }
    internal sealed record Explanation(int FromPosition, int ToPosition, SwitchCause Cause, SwitchChoice Choice,
        int FiveHour, int Weekly, DateTimeOffset? SubscriptionEnd);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    internal string FilePath { get; } = Path.Combine(directory, "usage-journal.jsonl");
    private readonly string previousPath = Path.Combine(directory, "usage-journal.previous.jsonl");
    private DateTimeOffset retryAfter;
    private string? lastProcessWait;
    private DateTimeOffset nextProcessWait;

    internal void ProcessWait(CodexExitBlocker blocker, CodexDesktopRestart.ProcessWait[] processes)
    {
        var key = blocker + ":" + string.Join(",", processes.Select(p => $"{p.Id}/{p.ParentId}/{p.Role}"));
        var now = DateTimeOffset.UtcNow;
        if (key == lastProcessWait && now < nextProcessWait) return;
        lastProcessWait = key;
        nextProcessWait = now.AddMinutes(1);
        // No command lines, paths, account credentials or authentication material.
        Write(new { at = now, kind = "processWait", blocker, processes });
    }
    private (Mode Mode, Result Result, Guid Profile, Guid? Reserve, CodexExitBlocker? Blocker, DateTimeOffset At)? lastDecision;

    internal void Started(bool autoSwitch) =>
        Write(new { at = DateTimeOffset.UtcNow, kind = "started", version = typeof(UsageJournal).Assembly.GetName().Version?.ToString(3), autoSwitch });

    internal void AutoSwitchChanged(bool enabled) =>
        Write(new { at = DateTimeOffset.UtcNow, kind = "setting", autoSwitch = enabled });

    internal void Continuation(string result, int count, string? reason = null) =>
        Write(new { at = DateTimeOffset.UtcNow, kind = "continuation", result, count, reason });

    internal void DeliveryEvent(ContinuationItem item, Guid? turn) =>
        Write(new { at = DateTimeOffset.UtcNow, kind = "continuation", result = item.State, count = 1,
            thread = item.Thread, stoppedTurn = item.Turn, receipt = item.ReceiptId, turn, evidence = item.Reason });

    internal void ActiveChanged(Profile? profile, bool manual) =>
        Write(new { at = DateTimeOffset.UtcNow, kind = "activeChanged", profile = profile?.Id, manual });

    internal void Quota(Profile profile, UsageInfo usage, UsagePace.Rates rates, DateTimeOffset? subscriptionEnd, bool active)
    {
        Write(new
        {
            at = usage.CheckedAt.ToUniversalTime(),
            kind = "quota",
            profile = profile.Id,
            active,
            plan = usage.Plan?.Trim().ToLowerInvariant() switch
            {
                "free" or "free_workspace" => "free",
                "go" or "plus" or "pro" or "team" or "business" or "enterprise" or "edu" => usage.Plan.Trim().ToLowerInvariant(),
                null or "" => null,
                _ => "other"
            },
            fiveHour = Snapshot(usage.Short, rates.Short),
            weekly = Snapshot(usage.Week, rates.Week),
            allowed = usage.Allowed,
            savedResets = usage.Resets,
            savedResetExpires = usage.ResetCredits
                .Where(credit => credit.Expires > usage.CheckedAt && string.Equals(credit.Status, "available", StringComparison.OrdinalIgnoreCase))
                .Select(credit => credit.Expires?.ToUniversalTime()).Min(),
            subscriptionEnd = subscriptionEnd?.ToUniversalTime()
        });
    }

    internal void DesktopQuotaStop(Profile profile, DateTimeOffset completed) =>
        Write(new { at = DateTimeOffset.UtcNow, kind = "desktopQuotaStop", profile = profile.Id, completed });

    internal void QuotaFailed(Profile profile, Failure failure) =>
        Write(new { at = DateTimeOffset.UtcNow, kind = "quotaFailed", profile = profile.Id, failure });

    internal void Decision(Mode mode, Result result, Profile active, Profile? reserve = null,
        TimeSpan? current = null, TimeSpan? projected = null, int? eligible = null, CodexExitBlocker? blocker = null,
        Explanation? explanation = null)
    {
        var now = DateTimeOffset.UtcNow;
        if (result != Result.Applied && lastDecision is { } last && last.Mode == mode && last.Result == result
            && last.Profile == active.Id && last.Reserve == reserve?.Id && last.Blocker == blocker
            && now - last.At < TimeSpan.FromMinutes(2)) return;
        lastDecision = (mode, result, active.Id, reserve?.Id, blocker, now);
        Write(new
        {
            at = now, kind = "decision", mode, result, profile = active.Id, reserve = reserve?.Id, eligible, blocker, explanation,
            minutesLeft = current is { } before ? Math.Round(before.TotalMinutes, 2) : (double?)null,
            reserveMinutes = projected is { } after ? Math.Round(after.TotalMinutes, 2) : (double?)null
        });
    }

    internal IReadOnlyList<SwitchHistoryEntry> ReadHistory() => SwitchHistory.Read(directory);

    private static object? Snapshot(Limit? limit, double? pace) => limit is null ? null : new
    {
        remaining = 100 - limit.Used,
        resetAt = limit.ResetsAt?.ToUniversalTime(),
        percentPointsPerMinute = pace is { } rate ? Math.Round(rate, 3) : (double?)null
    };

    private void Write<T>(T entry)
    {
        var now = DateTimeOffset.UtcNow;
        if (now < retryAfter) return;
        try
        {
            Directory.CreateDirectory(directory);
            var line = JsonSerializer.Serialize(entry, Json) + "\n";
            var file = new FileInfo(FilePath);
            if (file.Exists && file.Length + Encoding.UTF8.GetByteCount(line) > rotateAt)
                File.Move(FilePath, previousPath, overwrite: true);
            File.AppendAllText(FilePath, line);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            retryAfter = now.AddMinutes(1);
        }
    }
}
