using System.ComponentModel;
using System.IO;
using System.Windows;

namespace SwitcherTool;

public partial class MainWindow
{
    private readonly Dictionary<Guid, ResumeRequest> waiting = new();
    private readonly HashSet<Guid> handledTurns = new();
    private bool resumeSending;
    private DateTimeOffset observingSince, nextResumeCheck;
    private string? observedOwner;

    private void AutoResumeChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || AutoResumeBox.IsChecked == store.AutoResume) return;
        try
        {
            store.SetAutoResume(AutoResumeBox.IsChecked == true);
            nextContinuationCheck = nextContinuationCapture = DateTimeOffset.MinValue;
            TrackResumeOwner();
            Status(store.AutoResume ? L.T("Автопродолжение включено") : L.T("Автопродолжение выключено"), store.AutoResume);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ready = false;
            AutoResumeBox.IsChecked = store.AutoResume;
            ready = true;
            Status(L.T("Ошибка сохранения настроек"));
        }
    }

    private void TrackResumeOwner()
    {
        string? identity = store.AutoResume ? store.AppliedIdentity() : null;
        if (observedOwner == identity) return;
        observedOwner = identity;
        waiting.Clear();
        handledTurns.Clear();
        // Completion timestamps are whole seconds. Ignore the ambiguous second of a profile change.
        observingSince = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 1);
        nextResumeCheck = DateTimeOffset.MinValue;
    }

    private bool SameProfile(ResumeRequest request) =>
        store.AutoResume && observedOwner == request.Identity && store.AppliedIdentity() == request.Identity &&
        store.Profiles.Any(p => p.Id == request.ProfileId && !p.SignInRequired && ProfileStore.IdentityOf(p) == request.Identity);

    private static bool ResumeError(Exception e) => e is IOException or UnauthorizedAccessException or InvalidOperationException
        or Win32Exception or NotSupportedException or ArgumentException or DllNotFoundException or EntryPointNotFoundException
        or System.Security.Cryptography.CryptographicException or OperationCanceledException;

    private void RememberStops(IEnumerable<ResumeRequest> requests)
    {
        foreach (var request in requests)
        {
            if (request.Since < observingSince || !SameProfile(request) || handledTurns.Contains(request.Turn)) continue;
            if (waiting.TryGetValue(request.Thread, out var previous) && previous.Turn == request.Turn) continue;
            waiting[request.Thread] = request;
        }
    }

    private async Task CheckResume()
    {
        if (preview || !store.AutoResume || resumeSending) return;
        TrackResumeOwner();
        var now = DateTimeOffset.UtcNow;
        if (now < nextResumeCheck || observedOwner is not { } identity) return;
        var profile = store.Profiles.FirstOrDefault(p => ProfileStore.IdentityOf(p) == identity);
        if (profile == null || profile.SignInRequired || profile.Problem != null ||
            ProfileStore.TryInfo(profile)?.AccountId is not { Length: > 0 } account) return;
        foreach (var entry in waiting.Values.Where(r => r.ProfileId != profile.Id || now > r.ResetAt.AddHours(1)).ToArray())
            waiting.Remove(entry.Thread);
        var home = CodexLocation.Home;
        var database = Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME");
        if (string.IsNullOrWhiteSpace(database)) database = home;
        if (!Path.IsPathFullyQualified(database)) return;
        try
        {
            if (ResumeRequest.ResetTime(profile.Usage, now) is { } reset)
            {
                nextResumeCheck = now.AddSeconds(25) < reset ? now.AddSeconds(25) : reset;
                var since = observingSince > now.AddMinutes(-10) ? observingSince : now.AddMinutes(-10);
                var enabledAt = observingSince;
                var candidates = await Task.Run(() => ResumeAfterReset.Detect(database, profile.Id, identity, account,
                    since, now, reset).Where(r => CodexThreadOwnership.DesktopOwns(home, r.Thread)).ToArray());
                if (enabledAt != observingSince || !CanCheckProfiles()) return;
                int count = waiting.Count;
                RememberStops(candidates);
                if (waiting.Count > count) Status(L.F("Чаты ожидают сброса: {0}", waiting.Count));
                return;
            }
            if (waiting.Count == 0) return;
            nextResumeCheck = now.AddSeconds(15);
            int queued = 0;
            bool uncertain = false, unloaded = false;
            string? cli = null;
            foreach (var request in waiting.Values.ToArray())
            {
                if (!request.Ready(profile.Usage, DateTimeOffset.UtcNow) || !CanCheckProfiles()) continue;
                cli ??= await CodexRuntime.VerifiedCli();
                if (cli is null) { Status(L.T("Настройки → Установка Codex & CLI")); return; }
                if (!CanCheckProfiles()) return;
                var result = await TryResume(request,
                    () => Task.Run(() => ResumeAfterReset.StillStopped(database, request)),
                    () => Task.Run(() => CodexThreadOwnership.DesktopOwns(home, request.Thread)),
                    (thread, text) => ResumeAfterReset.Send(cli, home, thread, text));
                if (result == ResumeOutcome.Queued) queued++;
                uncertain |= result == ResumeOutcome.Unconfirmed;
                unloaded |= result == ResumeOutcome.Waiting;
            }
            if (!uncertain && queued == 0 && !unloaded) return;
            var text = uncertain ? L.T("Проверьте чат. Отправка не подтверждена.")
                : unloaded ? L.T("Откройте остановленный чат в Codex") : L.F("В очереди Codex: {0}", queued);
            Status(text, queued > 0);
            if ((queued > 0 || uncertain) && tray != null)
                tray.ShowBalloonTip(5000, "Switcher Tool", text, System.Windows.Forms.ToolTipIcon.Info);
        }
        catch (Exception ex) when (ResumeError(ex))
        {
            nextResumeCheck = now.AddMinutes(1);
            Status(L.T("Не удалось проверить чаты в Codex"));
        }
    }

    private async Task<ResumeOutcome> TryResume(ResumeRequest request, Func<Task<bool>> unchanged,
        Func<Task<bool>> loaded, Func<Guid, string, Task<bool>> send)
    {
        bool Current() => waiting.GetValueOrDefault(request.Thread) == request && SameProfile(request);
        if (resumeSending || !Current()) return ResumeOutcome.Cancelled;
        resumeSending = true;
        UpdateControls();
        try
        {
            if (!await unchanged()) { waiting.Remove(request.Thread); return ResumeOutcome.Cancelled; }
            if (!await loaded()) return ResumeOutcome.Waiting;
            if (!await unchanged() || !Current()) { waiting.Remove(request.Thread); return ResumeOutcome.Cancelled; }
            if (busy || importing || !MainArea.IsEnabled) return ResumeOutcome.Waiting;
            // Consume before launching CLI. A lost receipt must never retry the message.
            waiting.Remove(request.Thread);
            if (!handledTurns.Add(request.Turn)) return ResumeOutcome.Cancelled;
            return await send(request.Thread, L.T("Продолжай")) ? ResumeOutcome.Queued : ResumeOutcome.Unconfirmed;
        }
        catch (Exception ex) when (ResumeError(ex))
        {
            waiting.Remove(request.Thread);
            handledTurns.Add(request.Turn);
            return ResumeOutcome.Unconfirmed;
        }
        finally { resumeSending = false; UpdateControls(); RenderDetail(store.AppliedIdentity()); }
    }
}
