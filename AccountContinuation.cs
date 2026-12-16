using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace SwitcherTool;

public partial class MainWindow
{
    private DateTimeOffset nextContinuationCheck;
    private DateTimeOffset nextContinuationCapture;

    internal async Task CaptureContinuation(Profile active, Profile target, bool afterExit = false, bool early = false,
        Func<Guid, bool>? ownsChat = null)
    {
        if ((preview && CodexContinuation.TestHome is null) || !store.AutoResume) return;
        if (early && DateTimeOffset.UtcNow < nextContinuationCapture) return;
        nextContinuationCapture = DateTimeOffset.UtcNow.AddSeconds(15);
        try
        {
            var home = CodexContinuation.Home;
            var file = new ContinuationStore(store.DirectoryPath);
            var previous = file.Load();
            int unavailable = 0;
            Func<string, Guid, bool>? ownerCheck = ownsChat is null ? null : (_, id) => ownsChat(id);
            var captured = await Task.Run(() => CodexContinuation.Capture(home, DateTimeOffset.UtcNow, afterExit,
                _ => unavailable++, ownerCheck));
            if (unavailable > 0) journal?.Continuation("captureDeferred", unavailable, "chatStateUnavailable");
            var plan = ContinuationRecovery.Capture(previous, active.Id, target.Id, ProfileStore.IdentityOf(target)!, captured, DateTimeOffset.UtcNow);
            if (plan is null) { if (afterExit) journal?.Continuation("noEligibleChatsAfterExit", 0); return; }
            file.Save(plan);
            if (previous is null || plan.Items.Any(item => previous.Items.All(old => old.Thread != item.Thread || old.Turn != item.Turn)))
                journal?.Continuation(early ? "capturedBeforeCountdown" : "captured", plan.Items.Count);
        }
        catch (Exception error) when (ContinuationFailure(error)) { journal?.Continuation("captureUnavailable", 0); }
    }

    internal void RetargetContinuation(Profile active, Profile target)
    {
        if ((preview && CodexContinuation.TestHome is null) || !store.AutoResume) return;
        try
        {
            var file = new ContinuationStore(store.DirectoryPath);
            if (file.Load() is not { } plan || plan.Source != active.Id || DateTimeOffset.UtcNow - plan.Created > TimeSpan.FromMinutes(10)) return;
            plan.Target = target.Id;
            plan.TargetFingerprint = ContinuationStore.Fingerprint(ProfileStore.IdentityOf(target)!);
            file.Save(plan);
        }
        catch (Exception error) when (ContinuationFailure(error)) { journal?.Continuation("checkpointUnavailable", 0); }
    }

    internal async Task ContinueAfterSwitch(Profile target, Func<CodexExitBlocker>? probeDesktop = null,
        Func<Task<bool>>? openDesktop = null, Func<Guid, Task<bool>>? loadChat = null,
        Func<ContinuationItem, Task<CodexContinuation.Delivery>>? sendQueue = null,
        Func<Guid, bool>? ownsChat = null, Func<Task>? waitForResume = null)
    {
        if ((preview && CodexContinuation.TestHome is null) || !store.AutoResume || DateTimeOffset.UtcNow < nextContinuationCheck) return;
        nextContinuationCheck = DateTimeOffset.UtcNow.AddSeconds(30);
        bool ownBusy = !busy;
        if (ownBusy) { busy = true; UpdateControls(); }
        try
        {
            var home = CodexContinuation.Home;
            var file = new ContinuationStore(store.DirectoryPath);
            var plan = file.Load();
            if (plan is null) return;
            await ContinuationRecovery.CheckFollowUps(plan, () => file.Save(plan),
                item => Task.Run(() => CodexContinuation.FindFollowUp(home, item)),
                (item, turn) => journal?.DeliveryEvent(item, turn), DateTimeOffset.UtcNow);
            var before = plan.Items.ToDictionary(item => item.Thread, item => (item.State, item.Reason));
            // Read-only delivery confirmation is independent of current account/quota and plan age.
            await ContinuationRecovery.Reconcile(plan, () => file.Save(plan),
                item => Task.Run(() => CodexContinuation.ObserveDelivery(home, item)));
            if (ContinuationRecovery.Expire(plan, DateTimeOffset.UtcNow)) file.Save(plan);
            ReportContinuation(plan, before);
            if (plan.Target != target.Id || !plan.Unsent) return;
            bool Allowed() => store.AutoResume && store.ActiveIdentity() is { } identity
                && ContinuationStore.Fingerprint(identity) == plan.TargetFingerprint
                && HasAvailableQuota(target, DateTimeOffset.UtcNow);
            if (!HasRecentVerifiedUsage(target) && !await CheckProfile(target, quotaOnly: true)) return;
            if (!Allowed()) return;
            int launches = plan.LaunchAttempts;
            bool desktopReady = await ContinuationRecovery.EnsureDesktop(plan, () => file.Save(plan), store.AutoRestart,
                probeDesktop ?? CodexDesktopRestart.ExitBlocker, openDesktop ?? CodexDesktopRestart.OpenDesktop, DateTimeOffset.UtcNow);
            if (launches != plan.LaunchAttempts)
                journal?.Continuation(desktopReady ? "recoveryOpened" : "recoveryLaunchDeferred", plan.Items.Count);
            if (!desktopReady) return;
            var cli = sendQueue is null ? await CodexRuntime.VerifiedCli() : null;
            if (sendQueue is null && cli is null)
            {
                journal?.Continuation("senderUnavailable", plan.Items.Count, "cliNotReady");
                Status(L.T("Настройки → Установка Codex & CLI"));
                return;
            }
            before = plan.Items.ToDictionary(item => item.Thread, item => (item.State, item.Reason));
            await ContinuationRunner.Run(plan, () => file.Save(plan), Allowed,
                id => Task.Run(() => CodexContinuation.Latest(home, id)),
                loadChat ?? (async id =>
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(18));
                    return await Task.Run(() => CodexContinuation.OpenLoaded(home, id, timeout.Token));
                }),
                id => CodexContinuation.HasQueued(home, id) || CodexContinuation.NativeGoal(home, id),
                recoverable: ContinuationFailure,
                send: sendQueue ?? (item => CodexContinuation.Queue(cli!, home, item.Thread, item.Command, receipt => item.ReceiptId = receipt)),
                waitForResume: waitForResume,
                ownsChat: ownsChat ?? (id => CodexThreadOwnership.DesktopOwns(home, id)));
            ReportContinuation(plan, before);
        }
        catch (Exception error) when (ContinuationFailure(error)) { journal?.Continuation("continuationUnavailable", 0); }
        finally { if (ownBusy) { busy = false; UpdateControls(); } }
    }

    private void ReportContinuation(ContinuationPlan plan, Dictionary<Guid, (string, string?)> before)
    {
        foreach (var item in plan.Items.Where(item => before[item.Thread] != (item.State, item.Reason)))
        {
            if (item.ReceiptId.HasValue) journal?.DeliveryEvent(item, null);
            else journal?.Continuation(item.State, 1, item.Reason);
        }
    }

    private static bool ContinuationFailure(Exception error) => error is IOException or UnauthorizedAccessException
        or CryptographicException or JsonException or InvalidOperationException or ArgumentException
        or System.ComponentModel.Win32Exception or OperationCanceledException or DllNotFoundException or EntryPointNotFoundException;
}
