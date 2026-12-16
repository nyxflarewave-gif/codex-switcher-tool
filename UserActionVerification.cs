using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace SwitcherTool;

public partial class MainWindow
{
    internal static async Task VerifyUserActions(string root, JsonObject first, JsonObject second,
        Action<FrameworkElement,string,double> capture)
    {
        var path = Path.Combine(root, "action-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(path, Path.Combine(path, "codex", "auth.json"));
        store.SetAutoRestart(true);
        var original = store.Add(first);
        var other = store.Add(second);
        store.Activate(original);
        var now = DateTimeOffset.UtcNow;
        var sample = new UsageInfo("plus", new Limit(18000, 100, now.AddMinutes(25)),
            new Limit(604800, 70, now.AddDays(1)), 0, [], now, false);
        original.Usage = sample;
        var view = new MainWindow(store, preview: true,
            readUsage: _ => Task.FromResult(sample with { Short = new(18000, 5, null), Allowed = true }))
            { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000 };
        view.Show();
        Click(view.AddAccountButton);
        Verify(view.ImportOverlay.IsVisible && view.replacement == null, "add opens blank form");
        Click(view.CloseImportButton);
        Click(view.ReplaceButton);
        Verify(view.ImportOverlay.IsVisible && view.replacement == original, "replace opens selected profile");
        var savedNotes = new ProfileNotes("demo@example.test", "FixturePass", "mail@example.test", "FixtureMail",
            "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ");
        store.SaveNotes(original, savedNotes);
        foreach (var language in new[] { "en", "ru" })
        {
            store.SetLanguage(language);
            view.ApplyLanguage();
            view.ShowImport(original);
            Verify(Equals(view.BrowserLoginButton.Content, L.T("Войти через Codex")), "sign-in label follows current language");
            view.UpdateLayout();
            capture(view, Path.Combine(root, "update-" + language + ".png"), 120);
            using var pending = new CancellationTokenSource();
            view.browserLogin = pending;
            Click(view.LoginDetailsButton);
            Verify(Equals(view.NotesCodeButton.Content, L.T("Получить код")), "code label follows current language");
            Verify(view.NotesOverlay.IsVisible && !view.ImportOverlay.IsVisible && !view.MainArea.IsEnabled
                && view.ReadNotesFields() == savedNotes && view.NotesLogin.IsReadOnly && !view.NotesPassword.Focusable,
                "read-only sign-in details");
            view.UpdateLayout();
            Verify(view.LoginOutcome.IsVisible && view.LoginOutcome.Text.Length > 10
                && view.LoginOutcome.ActualHeight <= 34, "sign-in guidance fits the footer");
            capture(view, Path.Combine(root, "details-" + language + ".png"), 120);
            Click(view.ReturnToLoginButton);
            Verify(!pending.IsCancellationRequested, "return leaves login active");
            view.browserLogin = null;
            Verify(view.ReadNotesFields().IsEmpty && view.ImportOverlay.IsVisible && !view.MainArea.IsEnabled,
                "clear fields and keep sign-in open");
        }
        Click(view.LoginDetailsButton);
        var resultFile = Path.Combine(path, "finished.json");
        File.WriteAllText(resultFile, first.ToJsonString());
        await view.ImportBrowserFile(resultFile, original, CancellationToken.None);
        view.FinishBrowserLogin();
        Verify(view.MainArea.IsEnabled && !view.ImportOverlay.IsVisible && !view.NotesOverlay.IsVisible
            && view.selected == original && view.ReadNotesFields().IsEmpty &&
            ProfileStore.OpenNotes(original) == savedNotes, "completion while looking at details clears the overlay and keeps notes");
        original.Usage = sample;
        Click(view.ReplaceButton);
        Click(view.CloseImportButton);
        view.ShowDevicePreview();
        Verify(view.DevicePrompt.IsVisible && !view.SignInMethods.IsVisible, "device code prompt");
        Click(view.CloseImportButton);
        Verify(view.DeviceCodeLabel.Text == "" && view.replacement == null && view.MainArea.IsEnabled, "closing clears device state");

        view.AutoResumeBox.IsChecked = true;
        store.SetLanguage("ru");
        var restored = new ProfileStore(path, store.ActivePath);
        restored.Load();
        Verify(restored.AutoResume, "resume setting survives language selection");
        view.observingSince = now.AddSeconds(-10);
        var owner = ProfileStore.TryInfo(original)!;
        var stop = new ResumeRequest(original.Id, owner.Identity, owner.AccountId!, Guid.NewGuid(), Guid.NewGuid(),
            view.observingSince, now, now.AddMinutes(25));
        Verify(ResumeRequest.ResetTime(sample, now) == stop.ResetAt &&
            ResumeRequest.ResetTime(sample with { Week = new(604800, 100, now.AddDays(2)) }, now) == now.AddDays(2) &&
            ResumeRequest.ResetTime(sample with { Short = null }, now) == null, "later of two resets and missing data");
        var fresh = sample with { Allowed = true, Short = new(18000, 0, now.AddHours(5)), CheckedAt = stop.ResetAt };
        Verify(!stop.Ready(sample, now) && !stop.Ready(fresh, now) && !stop.Ready(fresh with { Allowed = false }, stop.ResetAt)
            && !stop.Ready(fresh with { Week = null }, stop.ResetAt)
            && !stop.Ready(fresh with { CheckedAt = now }, stop.ResetAt) && stop.Ready(fresh, stop.ResetAt)
            && !stop.Ready(fresh, stop.ResetAt.AddHours(2)), "wait for fresh available quota on both windows");

        var db = CreateChatFixture(path, stop);
        var choices = ResumeAfterReset.Detect(db, stop.ProfileId, owner.Identity, stop.Account, stop.Since, now, stop.ResetAt);
        Verify(ResumeAfterReset.Detect(db, stop.ProfileId, owner.Identity, stop.Account, now.AddSeconds(1),
            now.AddMinutes(5), stop.ResetAt).Count == 0, "no retroactive resume before observation began");
        Verify(choices.Count == 1 && choices[0].Thread == stop.Thread && ResumeAfterReset.StillStopped(db, stop)
            && !ResumeAfterReset.StillStopped(db, stop with { Account = "other" })
            && !ResumeAfterReset.StillStopped(db, stop with { Turn = Guid.NewGuid() }), "only same account and stopped turn");
        int deliveries = 0;
        Task<bool> Yes() => Task.FromResult(true);
        foreach (var language in new[] { "en", "ru" })
        {
            store.SetLanguage(language);
            view.ApplyLanguage();
            view.Render();
            view.SetIdleStatus();
            view.SettingsOpen = true;
            view.UpdateLayout();
            capture(view, Path.Combine(root, "resume-" + language + ".png"), 120);
            view.SettingsOpen = false;
            view.RememberStops(choices);
            view.RememberStops(choices);
            Verify(view.waiting.Count == 1 && view.waiting[stop.Thread] == stop, "repeat observation produces a single request");
            async Task<bool> Queue(Guid chat, string text)
            {
                var command = ResumeAfterReset.Command("codex.exe", db, chat, text);
                Verify(chat == stop.Thread && text == (language == "ru" ? "Продолжай" : "Continue")
                    && command.ArgumentList.SequenceEqual(new[]{"queue", "--thread", chat.ToString(), "--message=" + text}),
                    "one localized message in the exact requested chat");
                deliveries++;
                await Task.Yield();
                return true;
            }
            var before = deliveries;
            Verify(await view.TryResume(stop, Yes, () => Task.FromResult(false), Queue) == ResumeOutcome.Waiting
                && deliveries == before, "unloaded chat cannot receive a message");
            var attempt = view.TryResume(stop, Yes, Yes, Queue);
            await view.TryResume(stop, Yes, Yes, Queue);
            Verify(await attempt == ResumeOutcome.Queued && view.waiting.Count == 0 && deliveries == before + 1,
                "double trigger submits once");
            view.handledTurns.Clear();
            view.RememberStops(choices);
            int reads = 0;
            Verify(await view.TryResume(stop, () => Task.FromResult(++reads == 1), Yes, Queue) == ResumeOutcome.Cancelled
                && deliveries == before + 1, "manual continuation before dispatch cancels the request");
            view.handledTurns.Clear();
            view.RememberStops(choices);
            Verify(await view.TryResume(stop, Yes, Yes, (_, _) => throw new IOException("lost confirmation")) == ResumeOutcome.Unconfirmed
                && view.waiting.Count == 0, "no retry after ambiguous delivery");
            view.RememberStops(choices);
            Verify(view.waiting.Count == 0, "rediscovery after a lost receipt cannot retry");
            view.handledTurns.Clear();
        }
        var receipt = $"Queued message {Guid.NewGuid()} for thread {stop.Thread}.";
        Verify(ResumeAfterReset.Accepted(stop.Thread, 0, receipt) && !ResumeAfterReset.Accepted(Guid.NewGuid(), 0, receipt)
            && !ResumeAfterReset.Accepted(stop.Thread, 1, receipt), "receipt matches thread and exit status");
        FixtureSql(Path.Combine(db, "queue_1.sqlite"), $"INSERT INTO queued_items VALUES('queued','{stop.Thread}')");
        Verify(!ResumeAfterReset.StillStopped(db, stop), "existing queued input blocks continuation");
        FixtureSql(Path.Combine(db, "queue_1.sqlite"), "DELETE FROM queued_items");
        FixtureSql(Path.Combine(db, "thread_history_1.sqlite"), $"INSERT INTO thread_turns VALUES('{stop.Thread}','{Guid.NewGuid()}',2,'inProgress',NULL,NULL)");
        Verify(!ResumeAfterReset.StillStopped(db, stop), "newer active turn supersedes the old stop");

        view.RememberStops(choices);
        Verify(view.waiting.Count == 1, "pending before selection");
        Click(view.cards[other].Button);
        Verify(view.selected == other && view.ActivateButton.IsEnabled && store.AppliedIdentity() == owner.Identity, "card selection only previews");
        view.busy = true;
        view.UpdateControls();
        Verify(!view.ActivateButton.IsEnabled, "busy check prevents a second selection");
        view.busy = false;
        view.UpdateControls();
        Verify(view.ActivateButton.IsEnabled, "selection restored without another click when background work ends");
        int closes = 0, opens = 0;
        bool stopped = false;
        var exit = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<CodexRestartResult> Restart(Action save, Action opening) => CodexDesktopRestart.Switch(save, opening,
            async () => { closes++; return stopped = await exit.Task; }, () => { opens++; stopped = false; return Task.FromResult(true); });
        var select = view.SelectCurrent(Restart, () => stopped);
        await view.SelectCurrent(Restart, () => stopped);
        Verify(closes == 1 && opens == 0 && !view.ActivateButton.IsEnabled, "ignore a double click during shutdown");
        exit.SetResult(true);
        await select;
        Verify(opens == 1 && closes == 1 && store.AppliedIdentity() == ProfileStore.IdentityOf(other)
            && view.waiting.Count == 0 && !view.ActivateButton.IsEnabled && !view.busy,
            "single restart, requested account, cancelled pending reminder");
        Click(view.cards[original].Button);
        exit = new TaskCompletionSource<bool>(); exit.SetResult(false);
        await view.SelectCurrent(Restart, () => stopped);
        Verify(closes == 2 && opens == 1 && store.AppliedIdentity() == ProfileStore.IdentityOf(other) &&
            view.ActivateButton.IsEnabled && !view.busy, "failed close keeps prior account and enables retry");
        view.AutoRestartBox.IsChecked = false;
        await view.SelectCurrent(Restart, () => true);
        Verify(closes == 2 && opens == 1 && store.AppliedIdentity() == owner.Identity, "manual selection without restart");
        view.AutoResumeBox.IsChecked = false;
        Verify(view.waiting.Count == 0 && !store.AutoResume, "disable resume clears pending work");
        view.AutoRestartBox.IsChecked = true;
        Click(view.cards[other].Button);
        stopped = true;
        if (!InstalledCodex.HasDesktop())
        {
            Verify(CodexDesktopRestart.IsDesktopStopped(), "no desktop running without Desktop installed");
            await view.SelectCurrent(Restart, CodexDesktopRestart.IsDesktopStopped);
            Verify(closes == 2 && store.AppliedIdentity() == ProfileStore.IdentityOf(other) && !view.busy
                && view.StatusLabel.Text == L.T("Профиль выбран. Откройте Codex"), "manual selection without Desktop installed");
            Click(view.cards[original].Button);
            await view.SelectCurrent(Restart, CodexDesktopRestart.IsDesktopStopped);
            Verify(closes == 2 && store.AppliedIdentity() == owner.Identity, "restore first profile without Desktop installed");
            Click(view.cards[other].Button);
        }
        int starts = 0;
        var startup = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> StartOnce() { starts++; return startup.Task; }
        var cold = view.SelectCurrent(Restart, () => stopped, StartOnce);
        await view.SelectCurrent(Restart, () => stopped, StartOnce);
        Verify(closes == 2 && starts == 1 && store.AppliedIdentity() == ProfileStore.IdentityOf(other)
            && view.busy && !view.ActivateButton.IsEnabled, "closed desktop saves selection before a single launch, with no close");
        startup.SetResult(true);
        await cold;
        view.UpdateDesktopAction(true);
        Verify(view.StatusLabel.Text == L.F("Активный профиль №{0}", store.Position(other)), "closing Desktop clears its running status");
        Verify(view.ActivateButton.IsEnabled && view.ActivateButton.Tag == other
            && Equals(view.ActivateButton.Content, L.T("Открыть Codex")), "closed app can be opened from the selected profile");
        view.UpdateLayout();
        capture(view, Path.Combine(root, "open-selected-ru.png"), 120);
        var savedStamp = File.GetLastWriteTimeUtc(store.ActivePath);
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int launched = 0;
        Task<bool> Launch() { launched++; return ready.Task; }
        var pendingOpen = view.OpenSelectedDesktop(() => true, Launch);
        await view.OpenSelectedDesktop(() => true, Launch);
        ready.SetResult(true);
        await pendingOpen;
        Verify(!view.ActivateButton.IsEnabled && launched == 1 && closes == 2 && savedStamp == File.GetLastWriteTimeUtc(store.ActivePath),
            "opening current profile does not rewrite it or start twice");
        view.UpdateDesktopAction(true);
        await view.OpenSelectedDesktop(() => false, Launch);
        Verify(!view.canOpenDesktop && launched == 1, "external start prevents a duplicate launch");
        Click(view.cards[original].Button);
        await view.OpenSelectedDesktop(() => true, Launch);
        Verify(launched == 1, "a different selection cannot launch the former profile");
        int probes = 0;
        await view.SelectCurrent(Restart, () => ++probes == 1, StartOnce);
        Verify(starts == 1 && store.AppliedIdentity() == ProfileStore.IdentityOf(other) && !view.busy
            && view.ActivateButton.IsEnabled, "external start during selection prevents overwrite");
        await view.SelectCurrent(Restart, () => true, () => Task.FromResult(false));
        Verify(store.AppliedIdentity() == owner.Identity && !view.busy && view.StatusLabel.Text == L.T("Профиль выбран. Откройте Codex"),
            "selection persists when Desktop is unavailable");
        var revokedDb = CreateChatFixture(Path.Combine(path, "revocation"), stop);
        await view.VerifyRevocation(revokedDb, original, other, stop, root, capture);
        view.Close();
        int retryReads = 0;
        var retry = new MainWindow(store, preview: true, readUsage: _ =>
        {
            retryReads++;
            if (retryReads == 1) throw new System.Net.Http.HttpRequestException();
            if (retryReads == 2) return Task.FromResult(sample);
            throw new AuthCheckException("rate limited");
        });
        Verify(await retry.VerifyManualChoice(other) && retryReads == 2 && !other.SignInRequired,
            "retry a disconnected manual quota read once");
        Verify(!await retry.VerifyManualChoice(other) && retryReads == 3 && !other.SignInRequired,
            "no retry for rate-limited retryReads");
        Verify(!await retry.VerifyManualChoice(original) && retryReads == 3, "never retry revoked session");
        retry.Close();
    }

    private async Task VerifyRevocation(string db, Profile original, Profile other, ResumeRequest stop, string root,
        Action<FrameworkElement,string,double> capture)
    {
        var error = """{"codexErrorInfo":"unauthorized","message":"Your access token could not be refreshed because your refresh token was revoked. Please log out and sign in again."}""";
        var since = stop.ArmedAt.AddMinutes(-1);
        var now = stop.ArmedAt.AddSeconds(1);
        var history = Path.Combine(db, "thread_history_1.sqlite");
        FixtureSql(history, $"ALTER TABLE thread_turns ADD COLUMN started_at INTEGER; UPDATE thread_turns SET started_at={stop.ArmedAt.AddSeconds(-10).ToUnixTimeSeconds()};");
        bool Seen(DateTimeOffset from, bool owned = true) => DesktopSessionStatus.HasRevocation(db, from, now,
            (_, id) => owned && id == stop.Thread);
        Verify(!Seen(since) && !DesktopSessionStatus.IsRevoked("bad input")
            && !DesktopSessionStatus.IsRevoked("""{"codexErrorInfo":"unauthorized","message":"temporary"}"""),
            "quota, malformed data and generic errors are not revocation");
        FixtureSql(history, $"UPDATE thread_turns SET error_json='{error}'");
        Verify(Seen(since) && !Seen(since, false) && !Seen(stop.ArmedAt), "only new Desktop errors for the current sign-in count");
        FixtureSql(history, $"INSERT INTO thread_turns(thread_id,rollout_ordinal,status) VALUES('{stop.Thread}',2,'completed')");
        Verify(!Seen(since), "newer turn supersedes a stale revocation");
        var body = JsonNode.Parse("""{"error":{"code":"refresh_token_revoked"}}""");
        Verify(CodexService.IsRevocation(System.Net.HttpStatusCode.Unauthorized, body)
            && !CodexService.IsRevocation(System.Net.HttpStatusCode.ServiceUnavailable, body)
            && !CodexService.IsRevocation(System.Net.HttpStatusCode.Forbidden, null), "distinguish server errors from revocation");
        var stamp = File.GetLastWriteTimeUtc(store.ActivePath);
        var banner = now.AddSeconds(-1).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture)
            + " warning [electron-message-handler] desktop_account_auth.unavailable authMethod=chatgpt connectionRole=desktop_account reason=account_info_request_failed";
        var restoredLookup = banner[..24] + " info [electron-message-handler] [chatgpt-account-lookup] completed authenticatedAccountPresent=true result=succeeded windowType=electron";
        Verify(DesktopSessionStatus.BannerEvent(banner, since, now) == true
            && DesktopSessionStatus.BannerEvent(restoredLookup, since, now) == false
            && DesktopSessionStatus.BannerEvent(banner, now, now) == null
            && DesktopSessionStatus.BannerEvent(banner.Replace("desktop_account_auth", "other"), since, now) == null,
            "only a current local sign-in event updates the desktop warning");
        SetDesktopWarning(original, true);
        Verify(await CheckProfile(original) && !original.SignInRequired && original.DesktopUnavailable
            && !HasAvailableQuota(original, now) && !other.DesktopUnavailable, "quota success cannot clear a desktop outage");
        UpdateCheckedCard(original, store.AppliedIdentity());
        Verify(Equals(ActivateButton.Content, L.T("Войти заново")) && ActivateButton.IsEnabled,
            "sign-in recovery remains available");
        UpdateLayout();
        capture(this, Path.Combine(root, "unavailable.png"), 120);
        SetDesktopWarning(original, false);
        Verify(!original.DesktopUnavailable && !original.SignInRequired && original.Usage != null, "desktop sign-in recovered");
        Verify(!MarkDesktopRevoked(other, other.ProtectedAuth, stamp)
            && !MarkDesktopRevoked(original, original.ProtectedAuth, stamp.AddSeconds(-5))
            && !MarkDesktopRevoked(original, [], stamp), "a late failure cannot invalidate a different sign-in");
        Verify(MarkDesktopRevoked(original, original.ProtectedAuth, stamp)
            && original.Usage == null && original.CheckedAuth == null && original.SignInRequired && !other.SignInRequired,
            "revocation clears only the affected card");
        Verify(!await CheckProfile(original) && Equals(ActivateButton.Content, L.T("Войти заново"))
            && ActivateButton.IsEnabled, "recheck cannot revive revoked auth");
        UpdateLayout();
        capture(this, Path.Combine(root, "revoked.png"), 120);
        RejectSwitch(() => store.Activate(original));
        RejectSwitch(() => store.ValidateImport(ProfileStore.Open(original)!, original));
        var saved = new ProfileStore(store.DirectoryPath, store.ActivePath);
        saved.LoadForStartup();
        Verify(saved.Profiles.Single(p => p.Id == original.Id).SessionFailure == SessionFailure.Revoked,
            "same local sign-in stays revoked after restart");
    }

    private static string CreateChatFixture(string root, ResumeRequest stop)
    {
        var db = Directory.CreateDirectory(Path.Combine(root, "synthetic-chats")).FullName;
        FixtureSql(Path.Combine(db, "state_5.sqlite"), $"""
            CREATE TABLE threads(id,name,title,archived,source,originator,model_provider,attached_thread_parent_id,creator_account_id,updated_at);
            INSERT INTO threads VALUES('{stop.Thread}',NULL,'Example project',0,'vscode','Codex Desktop','openai',NULL,'fixture-account-1',1);
            """);
        FixtureSql(Path.Combine(db, "thread_history_1.sqlite"), $$"""
            CREATE TABLE thread_turns(thread_id,turn_id,rollout_ordinal,status,error_json,completed_at);
            INSERT INTO thread_turns VALUES('{{stop.Thread}}','{{stop.Turn}}',1,'failed','{"codexErrorInfo":"usageLimitExceeded"}',{{stop.ArmedAt.ToUnixTimeSeconds()}});
            """);
        FixtureSql(Path.Combine(db, "queue_1.sqlite"), "CREATE TABLE queued_items(id,thread_id)");
        FixtureSql(Path.Combine(db, "goals_1.sqlite"), "CREATE TABLE thread_goals(thread_id,status)");
        return db;
    }

    private static void FixtureSql(string file, string sql)
    {
        static byte[] Utf8(string s) => System.Text.Encoding.UTF8.GetBytes(s + "\0");
        var result = sqlite3_open_v2(Utf8(file), out var db, 6, IntPtr.Zero);
        try { Verify(result == 0 && sqlite3_exec(db, Utf8(sql), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) == 0, "create isolated SQLite fixture"); }
        finally { if (db != IntPtr.Zero) sqlite3_close(db); }
    }

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open_v2(byte[] path, out IntPtr database, int flags, IntPtr vfs);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_exec(IntPtr database, byte[] sql, IntPtr callback, IntPtr user, IntPtr error);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(IntPtr database);
}
