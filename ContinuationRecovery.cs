namespace SwitcherTool;

internal static class ContinuationRecovery
{
    internal static async Task<bool> EnsureDesktop(ContinuationPlan plan, Action save, bool autoRestart,
        Func<CodexExitBlocker> probe, Func<Task<bool>> open, DateTimeOffset now)
    {
        var blocker = probe();
        if (blocker == CodexExitBlocker.Desktop) return true;
        if (blocker != CodexExitBlocker.None || !autoRestart || !plan.Unsent
            || now - plan.Created > TimeSpan.FromMinutes(10) || plan.LaunchAttempts >= 2 || plan.LaunchRetryAfter > now) return false;
        plan.LaunchAttempts++; plan.LaunchRetryAfter = now.AddSeconds(30); save();
        // Recovery can open the desktop; it has no operation capable of closing it.
        return await open();
    }

    internal static ContinuationPlan? Capture(ContinuationPlan? previous, Guid source, Guid target, string identity,
        IReadOnlyList<(Guid Thread, Guid Turn)> captured, DateTimeOffset now)
    {
        var seen = previous?.SeenStops.ToList() ?? [];
        if (previous is not null)
            foreach (var item in previous.Items.Where(item => item.State is "queueing" or "unknown" or "queued" or "confirmed" or "restored" or "submitted"))
                if (!seen.Contains(item.Thread + "/" + item.Turn)) seen.Add(item.Thread + "/" + item.Turn);
        bool carry = previous is not null && now - previous.Created <= TimeSpan.FromMinutes(10)
            && (previous.Source == source || previous.Target == source);
        var items = carry ? previous!.Items.Where(item => item.State is "pending" or "opening" or "waitingForChat" or "waitingToSend").ToList() : [];
        foreach (var stop in captured.Where(stop => !seen.Contains(stop.Thread + "/" + stop.Turn)))
        {
            var old = items.FirstOrDefault(item => item.Thread == stop.Thread);
            if (old is not null && old.Turn == stop.Turn) continue;
            if (old is not null) items.Remove(old);
            if (items.Count < 10) items.Add(new ContinuationItem { Thread = stop.Thread, Turn = stop.Turn });
        }
        if (items.Count == 0) return null;
        return new ContinuationPlan { Source = source, Target = target, TargetFingerprint = ContinuationStore.Fingerprint(identity),
            Created = carry && previous!.Source == source ? previous.Created : now, SeenStops = seen, Items = items,
            PreviousDeliveries = previous is null ? [] : previous.PreviousDeliveries.Concat(previous.Items)
                .Where(item => item.Observing && now - item.SubmittedAt <= TimeSpan.FromDays(1))
                .DistinctBy(item => item.ReceiptId).TakeLast(100).ToList(),
            LaunchAttempts = carry && previous!.Target == target ? previous.LaunchAttempts : 0,
            LaunchRetryAfter = carry && previous!.Target == target ? previous.LaunchRetryAfter : default };
    }

    internal static bool Expire(ContinuationPlan plan, DateTimeOffset now)
    {
        if (now - plan.Created <= TimeSpan.FromMinutes(10)) return false;
        bool changed = false;
        foreach (var item in plan.Items.Where(item => item.State is "pending" or "opening" or "waitingForChat" or "waitingToSend"))
        { item.State = "expired"; item.Reason = "recoveryDeadline"; changed = true; }
        return changed;
    }

    internal static async Task CheckFollowUps(ContinuationPlan plan, Action save,
        Func<ContinuationItem, Task<CodexContinuation.FollowUp?>> read,
        Action<ContinuationItem, Guid?> report, DateTimeOffset now)
    {
        foreach (var item in plan.PreviousDeliveries.Concat(plan.Items).Where(item => item.Observing))
        {
            var match = await read(item);
            if (match is not null)
            {
                item.Reason = match.Evidence;
                if (item.State == "submitted") Record("turnStarted", match.Turn);
                if (match.HasAnswer) Record("replyObserved", match.Turn);
                else if (match.Ended) Record("endedWithoutFinalAnswer", match.Turn);
            }
            if (item.Observing && now - item.SubmittedAt > TimeSpan.FromDays(1))
                Record("observationExpired", match?.Turn);

            void Record(string state, Guid? turn)
            {
                item.State = state;
                save();
                report(item, turn);
            }
        }
    }

    internal static async Task Reconcile(ContinuationPlan plan, Action save, Func<ContinuationItem, Task<string?>> observe)
    {
        foreach (var item in plan.Items.Where(item => item.State is "queueing" or "unknown" or "queued"))
        {
            var state = await observe(item);
            if (state is null && item.State == "queueing")
            { item.State = "unknown"; item.Reason = "interruptedDuringSend"; save(); continue; }
            if (state is not ("queued" or "confirmed") || state == item.State) continue;
            item.State = state; item.Reason = null; save();
        }
    }
}
