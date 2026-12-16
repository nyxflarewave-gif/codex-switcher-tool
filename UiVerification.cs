using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace SwitcherTool;

public partial class App
{
    private async Task UiSmokeCheck(string folder, string suppliedExport)
    {
        var activePath = Path.Combine(folder, "codex", "auth.json");
        Directory.CreateDirectory(Path.GetDirectoryName(activePath)!);
        var store = new ProfileStore(folder, activePath);
        store.SetAutoImport(true);
        var first = SampleAuth(1, DateTimeOffset.Now.AddDays(2));
        var second = SampleAuth(2, DateTimeOffset.Now.AddDays(2));
        var freshSecond = SampleAuth(2, DateTimeOffset.Now.AddDays(4));
        freshSecond["tokens"]!.AsObject()["refresh_token"] = "fixture-new-refresh-2";
        var expiredThird = SampleAuth(3, DateTimeOffset.Now.AddDays(-1));
        var freshThird = SampleAuth(3, DateTimeOffset.Now.AddDays(2));
        var rejectedFourth = SampleAuth(4, DateTimeOffset.Now.AddDays(2));
        var temporaryFifth = SampleAuth(5, DateTimeOffset.Now.AddDays(2));
        var refreshCalls = 0;
        var window = new MainWindow(store, preview: true, readUsage: info =>
        {
            if (info.AccountId == "fixture-account-4" && info.Refresh != "fixture-native-new")
                throw new AuthCheckException("Fixture access rejected", accessRejected: true);
            if (info.AccountId == "fixture-account-5")
                throw new AuthCheckException("Fixture HTTP 503");
            return Task.FromResult(new UsageInfo("plus", new Limit(18000, 20, DateTimeOffset.Now.AddHours(3)),
                new Limit(604800, 40, DateTimeOffset.Now.AddDays(5)), 2, [], DateTimeOffset.Now));
        }, refreshAuth: auth =>
        {
            refreshCalls++;
            if (AuthDocument.Inspect(auth).AccountId == "fixture-account-3")
                return Task.FromResult(freshThird);
            throw new AuthCheckException("Fixture refresh rejected", signInRequired: true);
        });
        MainWindow = window;
        window.ShowActivated = false;
        window.Show();
        await window.VerifyUi(suppliedExport, first, second, activePath);
        await window.VerifyProfileNotes(folder, activePath);
        SaveImage(window, Path.Combine(folder, "verified-ui.png"));
        await window.VerifyAuthLifecycle(second, freshSecond, expiredThird, rejectedFourth, temporaryFifth,
            () => refreshCalls, activePath);
        await window.VerifyBrowserLogin(folder, first, freshSecond, activePath);
        await window.VerifyCardOrder(Enumerable.Range(20, 40).Select(n => SampleAuth(n, DateTimeOffset.Now.AddDays(3))));
        await window.VerifyCardUpdates();
        await window.VerifyAutoRestart(folder, first, second);
        await SwitcherTool.MainWindow.VerifyUserActions(folder, first, second, SaveImage);
        window.VerifyLimitSorting(folder, activePath);
        SwitcherTool.MainWindow.VerifyFourProfileOrder(folder, Enumerable.Range(300, 4)
            .Select(n => SampleAuth(n, DateTimeOffset.UtcNow.AddDays(1))));
        SwitcherTool.MainWindow.VerifyRefreshSchedule();
        await SwitcherTool.MainWindow.VerifyParallelRefresh(folder, Enumerable.Range(100, 11)
            .Select(n => SampleAuth(n, DateTimeOffset.UtcNow.AddDays(1))));
        await SwitcherTool.MainWindow.VerifyCompactSettings(folder, first,
            (element, name) => SaveImage(element, Path.Combine(folder, name), 120));
        await SwitcherTool.MainWindow.VerifyJointCycle(folder, Enumerable.Range(500, 4)
            .Select(n => SampleAuth(n, DateTimeOffset.UtcNow.AddDays(n == 501 ? 2 : 15),
                DateTimeOffset.UtcNow.AddDays(n == 501 ? 2 : 18))).ToArray());
        File.WriteAllText(Path.Combine(folder, "result.txt"),
            "PASS: login, vault, manual switching, auto-switching, joint restart+continuation, polling, settings, resume, notes and reordering.");
    }
}

public partial class MainWindow
{
    internal static async Task VerifyCompactSettings(string root, JsonObject auth, Action<FrameworkElement, string> capture)
    {
        var folder = Path.Combine(root, "compact-settings");
        var store = new ProfileStore(folder, Path.Combine(folder, "codex", "auth.json"));
        var profile = store.Add(auth);
        store.Activate(profile);
        store.SetAutoImport(true);
        store.SetAutoRestart(true);
        store.SetAutoResume(true);
        var preferences = File.ReadAllBytes(Path.Combine(folder, "preferences.json"));
        var vault = File.ReadAllBytes(Path.Combine(folder, "profiles.json"));
        var window = new MainWindow(store, preview: true) { ShowActivated = false };
        window.Show();
        window.ToggleSettings(window.SettingsButton, new RoutedEventArgs());
        await Task.Delay(180);
        Verify(window.SettingsOpen && window.AutoImportBox.IsVisible && window.AutoRestartBox.IsVisible,
            "settings menu opens existing toggles with current values");
        Verify(window.AutoImportBox.IsChecked == store.AutoImport && window.AutoRestartBox.IsChecked == store.AutoRestart
            && Math.Abs(window.Width - 790) < 1 && Math.Abs(window.Height - 504) < 1,
            $"compact settings preserve values and dimensions: {window.Width}x{window.Height}, import={window.AutoImportBox.IsChecked}/{store.AutoImport}, restart={window.AutoRestartBox.IsChecked}/{store.AutoRestart}");
        capture(window, "compact-footer-125.png");
        capture(window.SettingsPanel, "compact-settings-125.png");
        Verify(window.SettingsButton.TranslatePoint(new Point(0, window.SettingsButton.ActualHeight), window.FooterArea).Y
            <= window.FooterArea.ActualHeight + .5, "settings button fits the footer without clipping");
        window.ToggleSettings(window.SettingsButton, new RoutedEventArgs());
        Verify(!window.SettingsOpen, "settings button also closes the popup");
        window.ToggleSettings(window.SettingsButton, new RoutedEventArgs());
        window.AutoImportBox.IsChecked = false;
        window.AutoRestartBox.IsChecked = false;
        window.AutoResumeBox.IsChecked = false;
        var reopened = new ProfileStore(folder, store.ActivePath);
        reopened.Load();
        Verify(!reopened.AutoImport && !reopened.AutoRestart && !reopened.AutoResume,
            "all three settings persist independently from the integrated menu");
        window.AutoImportBox.IsChecked = true;
        window.AutoRestartBox.IsChecked = true;
        window.AutoResumeBox.IsChecked = true;
        Verify(File.ReadAllBytes(Path.Combine(folder, "preferences.json")).SequenceEqual(preferences)
            && File.ReadAllBytes(Path.Combine(folder, "profiles.json")).SequenceEqual(vault),
            "restored settings and all account data are unchanged");
        window.busy = true;
        window.UpdateControls();
        Verify(!window.SettingsOpen && !window.SettingsButton.IsEnabled,
            "checking or switching closes settings and prevents conflicting changes");
        window.busy = false;
        window.UpdateControls();
        window.SettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.SettingsOverlay.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice,
            Environment.TickCount, System.Windows.Input.MouseButton.Left) { RoutedEvent = System.Windows.Input.Mouse.PreviewMouseDownEvent });
        Verify(!window.SettingsOpen, "a click outside the integrated panel dismisses settings");
        window.SettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var escape = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(window), Environment.TickCount, System.Windows.Input.Key.Escape)
            { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
        window.SettingsKeyDown(window.SettingsOverlay, escape);
        Verify(!window.SettingsOpen && escape.Handled, "Escape closes settings without an extra window");
        window.Close();
    }

    internal async Task VerifyProfileNotes(string folder, string activePath)
    {
        const string key = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
        const string mail = "mail@example.test";
        const string secret = "FixturePassword+hidden";
        var profile = selected = store.Profiles.Single();
        Render();
        var login = ProfileStore.TryInfo(profile)!.Email!;
        var many = $"Аккаунты:\n1) other@example.test | OtherPassword | {key}\n2) {login} | {secret} | {key}";
        Verify(ProfileNotes.Parse(many, login).Password == secret, "multi-account paste matches the current login");
        Verify(ProfileNotes.Parse($"Логин:\n{login}\nПароль:\n{secret}").Password == secret
            && ProfileNotes.Parse($"{login}:{secret}").Password == secret,
            "labeled multiline and email:password parse in login/password order");
        Verify(ProfileNotes.Parse($"{login}|{secret}|{mail}|MailFixture").Mail == mail
            && ProfileNotes.Parse($"{login}|{secret}|{key}|{mail}|MailFixture").TwoFactor == key,
            "optional mailbox data follows login, password and optional 2FA");
        var export = $"""
            [09.12.2026 19:10] Example: other@example.test----OtherPassword----{key}----https://example.test/mail
            [09.12.2026 19:11] Example: /status
            [09.12.2026 19:12] Example: third@example.test|AnotherPassword|{key}

            Данные для входа в ChatGPT:
            Логин:
            {login}
            Пароль:
            {secret}
            Логин и пароль:
            {login}:{secret}
            Доступ к почте (родная):
            Логин:
            {mail}
            Пароль:
            MailFixture
            Старый пароль:
            IgnoreFixture
            Логин и пароль:
            {mail}:MailFixture
            """;
        Verify(ProfileNotes.ReadRecords(export).Count == 3 && ProfileNotes.Parse(export, login)
            == new ProfileNotes(login, secret, mail, "MailFixture"), "mixed export preserves the mailbox and ignores its old password");
        Verify(ProfileNotes.Parse(export, "other@example.test").TwoFactor == key
            && ProfileNotes.Parse($"{login}\npass:literal\n{mail}\nMailFixture\n{key}", login)
                == new ProfileNotes(login, "pass:literal", mail, "MailFixture", key),
            "logged row and positional password with a colon preserve exact data");
        using var totp = TotpKey.Parse($"otpauth://totp/Fixture?secret={key}&digits=8");
        Verify(totp.At(DateTimeOffset.FromUnixTimeSeconds(59)) == ("94287082", 1)
            && totp.At(DateTimeOffset.FromUnixTimeSeconds(60)).SecondsLeft == 30, "TOTP matches RFC 6238 and rolls over");
        Click(NotesButton);
        Verify(NotesOverlay.Visibility == Visibility.Visible, "notes icon opens the selected profile");
        ParseNotesIntoFields(many);
        Verify(NotesLogin.Text == login && NotesPassword.Password == secret && profile.ProtectedNotes is null,
            "paste fills the editor without saving");
        ParseNotesIntoFields("неразборчивый блок");
        Verify(NotesPassword.Password == secret && NotesStatus.Text == "Поля не распознаны.",
            "failed paste keeps the draft and reports a short status");
        var dialog = (Border)NotesOverlay.Child;
        UpdateLayout();
        var size = dialog.RenderSize;
        var savePosition = SaveNotesButton.TranslatePoint(new Point(), dialog);
        Click(NotesCodeButton);
        UpdateNotesCode(DateTimeOffset.FromUnixTimeSeconds(59));
        Verify(NotesCodeLabel.Text.Contains("—") && NotesCodeRow.Visibility == Visibility.Visible,
            "visible code uses a dash");
        ShowCopyFeedback(NotesCodeButton, "Код скопирован");
        Verify(GetNotesCopyConfirmed(NotesCodeButton) && NotesStatus.Text == "Код скопирован", "copy highlights the button once");
        NotesStatus.Text = new string('Я', 200);
        UpdateLayout();
        Verify(dialog.RenderSize == size && SaveNotesButton.TranslatePoint(new Point(), dialog) == savePosition,
            "the code and long status never change the menu geometry");
        ShowCopyFeedback(NotesCodeButton, "Скопировано");
        await Task.Delay(2650);
        Verify(NotesStatus.Text.Length == 0 && !GetNotesCopyConfirmed(NotesCodeButton), "copy feedback expires");
        var writes = 0;
        Verify(await WriteAndVerifyNotesClipboard("fixture-only", value =>
        {
            if (++writes == 1) throw new ExternalException();
            return value == "fixture-only" ? 7u : null;
        }) == 7u && writes == 2, "clipboard retries transient failures and confirms the result");
        writes = 0;
        Verify(await WriteAndVerifyNotesClipboard("fixture-only", _ => { writes++; return null; }) is null
            && writes == 1, "clipboard mismatch does not overwrite new user content");
        NotesMail.Text = mail;
        NotesMailPassword.Password = "MailFixture";
        Click(SaveNotesButton);
        Verify(NotesOverlay.Visibility == Visibility.Collapsed && NotesPassword.Password.Length == 0
            && NotesTwoFactor.Password.Length == 0, "save clears the editor fields");
        var reloaded = new ProfileStore(folder, activePath);
        reloaded.Load();
        var saved = ProfileStore.OpenNotes(reloaded.Profiles.Single(p => p.Id == profile.Id));
        Verify(saved.Password == secret && saved.Mail == mail && saved.TwoFactor == key
            && !File.ReadAllText(Path.Combine(folder, "profiles.json")).Contains(secret), "notes survive reload encrypted");
        ShowNotes(profile);
        NotesPassword.Password = "DiscardFixture";
        DismissNotes();
        Verify(ProfileStore.OpenNotes(profile).Password == secret, "closing without saving preserves notes");
        store.SaveNotes(profile, new ProfileNotes());
        Verify(ResetTimeLeft(TimeSpan.FromHours(51)) == "2 дн. 3 ч"
            && ResetTimeLeft(TimeSpan.FromMinutes(82)) == "1 ч 22 мин"
            && ResetTimeLeft(TimeSpan.FromSeconds(10)) == "1 мин", "quota reset uses concise relative time");
    }

    internal async Task VerifyUi(string suppliedExport, JsonObject first, JsonObject second, string activePath)
    {
        ShowImport(null);
        TokenBox.Password = "sample";
        await SaveImport(() => File.ReadAllText(suppliedExport));
        Verify(ImportStatus.Text.Contains("cookies") && TokenBox.Password.Length == 0
            && store.Profiles.Count == 0 && ImportOverlay.Visibility == Visibility.Visible, "cookie import rejection");
        await SaveImport(() => first.ToJsonString());
        Verify(CountLabel.Text == "1" && ImportOverlay.Visibility == Visibility.Collapsed
            && store.Profiles[0].Usage?.Resets == 2, "first account import and usage");
        ShowImport(null);
        await SaveImport(() => first.ToJsonString());
        Verify(ImportStatus.Text.Contains("уже сохранён") && CountLabel.Text == "1"
            && TokenBox.Password.Length == 0, "duplicate import");
        HideImport();

        store.Activate(store.Profiles[0]);
        Click(DeleteButton);
        Verify(DeleteOverlay.Visibility == Visibility.Visible, "delete confirmation");
        Click(CancelDeleteButton);
        Verify(CountLabel.Text == "1" && DeleteOverlay.Visibility == Visibility.Collapsed, "cancel deletion");
        var authBefore = File.ReadAllBytes(activePath);
        Click(DeleteButton);
        Click(ConfirmDeleteButton);
        Verify(CountLabel.Text == "0" && authBefore.SequenceEqual(File.ReadAllBytes(activePath)), "confirm deletion");
        await WatchActive();
        Verify(CountLabel.Text == "0", "deleted profile not auto imported");
        AutoImportBox.IsChecked = false;
        File.WriteAllText(activePath, second.ToJsonString());
        await WatchActive();
        Verify(CountLabel.Text == "0", "disabled auto import");
        AutoImportBox.IsChecked = true;
        await WatchActive();
        await WatchActive();
        Verify(CountLabel.Text == "1" && store.Profiles[0].Usage?.Short?.Used == 20, "auto import and limits");
        AutoImportBox.IsChecked = false;
        store.Load();
        Verify(!store.AutoImport && store.Profiles.Count == 1, "saved preference and profile");
    }

    internal async Task VerifyAuthLifecycle(JsonObject oldAuth, JsonObject freshAuth, JsonObject expired,
        JsonObject rejected, JsonObject temporary, Func<int> refreshCount, string activePath)
    {
        var active = store.Profiles.Single();
        oldAuth["last_refresh"] = DateTimeOffset.UtcNow.AddMinutes(-10);
        freshAuth["last_refresh"] = DateTimeOffset.UtcNow;
        var activeInfo = AuthDocument.Inspect(freshAuth);
        File.WriteAllText(activePath, freshAuth.ToJsonString());
        await WatchActive();
        Verify(ProfileStore.SameCredentials(activeInfo, ProfileStore.TryInfo(active)!), "capture token rotation with auto-add disabled");
        Verify(store.SyncActive(AuthDocument.Read(oldAuth.ToJsonString())) is null, "ignore older credentials");

        var target = store.Add(expired);
        Verify(await CheckProfile(target) && refreshCount() == 1, "refresh expired inactive account before switching");
        Verify(ProfileStore.TryInfo(target)?.Expires > DateTimeOffset.UtcNow, "persist rotated token");
        RejectSwitch(() => store.Activate(target, "unexpected account", enforceExpectedActive: true));
        Verify(store.ActiveIdentity() == activeInfo.Identity, "concurrent external switch leaves auth unchanged");
        store.Activate(target, activeInfo.Identity, enforceExpectedActive: true);
        store.Activate(active);
        var readBack = AuthDocument.Inspect(store.Active()!);
        Verify(ProfileStore.SameCredentials(activeInfo, readBack), "round trip keeps Codex token rotation");
        Verify(await CheckProfile(active) && refreshCount() == 1, "active token is not rotated by SwitcherTool");

        var denied = store.Add(rejected);
        Verify(!await CheckProfile(denied) && denied.SignInRequired && refreshCount() == 2, "server rejection calls for sign-in");
        Verify(!await CheckProfile(denied) && refreshCount() == 2, "rejected refresh token is not retried");
        var offline = store.Add(temporary);
        Verify(!await CheckProfile(offline) && !offline.SignInRequired && refreshCount() == 2, "transient failure is not a logout");

        var restored = new ProfileStore(Path.GetDirectoryName(Path.GetDirectoryName(activePath)!)!, activePath);
        restored.Load();
        // The rejected fixture remains classified after restarting the app.
        Verify(restored.Profiles.Any(p => p.Id == denied.Id && p.SessionFailure == SessionFailure.Revoked),
            "confirmed revocation persists on disk");
        var deniedAuth = ProfileStore.Open(denied)!;
        denied.SignInRequired = false;
        store.Activate(denied);
        selected = denied;
        Render();
        Verify(!await CheckProfile(denied) && denied.SessionFailure == SessionFailure.AccessRejected && refreshCount() == 2,
            "active 401 requires sign-in without rotating the desktop session");
        UpdateCheckedCard(denied, store.AppliedIdentity());
        var card = (CardFields)((Grid)cards[denied].Button.Content).Tag;
        Verify(card.Indicator.Visibility == Visibility.Visible && card.Short.Text == "—"
            && Equals(ActivateButton.Content, "Войти заново") && ActivateButton.IsEnabled,
            "active 401 immediately clears old quotas and offers recovery");
        ShowImport(denied);
        Verify(!CurrentProfileButton.IsEnabled, "revoked desktop session cannot be reused");
        deniedAuth["last_refresh"] = DateTimeOffset.UtcNow.AddMinutes(2);
        deniedAuth["tokens"]!.AsObject()["refresh_token"] = "fixture-native-new";
        File.WriteAllText(activePath, deniedAuth.ToJsonString());
        UpdateCurrentProfileButton();
        Verify(CurrentProfileButton.IsEnabled, "native sign-in becomes available while the dialog is open");
        Click(CurrentProfileButton);
        Verify(!denied.SignInRequired && denied.Usage is not null && store.AppliedIdentity() == ProfileStore.IdentityOf(denied)
            && ImportOverlay.Visibility == Visibility.Collapsed, "native sign-in restores the same card and active session");
        File.WriteAllText(activePath, freshAuth.ToJsonString());
    }

    internal async Task VerifyBrowserLogin(string folder, JsonObject newcomer, JsonObject matching, string activePath)
    {
        const string query = "?code_challenge=test&state=test";
        const string endpoint = "https://auth.openai.com/oauth/authorize";
        Verify(!BrowserSignIn.IsOpenAiLoginUrl(endpoint + "?nostate=test&code_challenge=test")
            && !BrowserSignIn.IsOpenAiLoginUrl(endpoint + query + "&state=other")
            && !BrowserSignIn.IsOpenAiLoginUrl(endpoint + "?state=&code_challenge=test"),
            "missing, empty and duplicate login fields are rejected");
        Verify(BrowserSignIn.IsOpenAiLoginUrl("https://auth.openai.com/oauth/authorize" + query),
            "official sign-in link accepted");
        Verify(!BrowserSignIn.IsOpenAiLoginUrl("https://auth.openai.com.invalid/oauth/authorize" + query),
            "untrusted sign-in link rejected");

        var path = Path.Combine(folder, "completed-login.json");
        var saved = store.Profiles.Single(p => ProfileStore.TryInfo(p)?.Identity == AuthDocument.Inspect(matching).Identity);
        var newCopy = (JsonObject)matching.DeepClone();
        newCopy["last_refresh"] = DateTimeOffset.UtcNow.AddMinutes(1);
        newCopy["tokens"]!.AsObject()["refresh_token"] = "fixture-sign-in-new";
        var before = File.ReadAllBytes(activePath);
        var count = store.Profiles.Count;

        File.WriteAllText(path, newCopy.ToJsonString());
        try
        {
            await ImportBrowserFile(path, store.Profiles.First(p => p != saved), CancellationToken.None);
            throw new InvalidOperationException("Wrong account was accepted");
        }
        catch (InvalidDataException) { }
        Verify(File.Exists(path), "mismatched sign-in result retained");

        await ImportBrowserFile(path, null, CancellationToken.None);
        Verify(store.Profiles.Count == count && selected == saved && !File.Exists(path), "match refreshes one profile");
        Verify(ProfileStore.TryInfo(saved)?.Refresh == "fixture-sign-in-new", "fresh sign-in encrypted in store");

        File.WriteAllText(path, newcomer.ToJsonString());
        await ImportBrowserFile(path, null, CancellationToken.None);
        Verify(store.Profiles.Count == count + 1 && !File.Exists(path), "new sign-in adds a profile");
        Verify(File.ReadAllBytes(activePath).SequenceEqual(before), "sign-in leaves active Codex file unchanged");
        Verify(store.AppliedIdentity() is null, "same account with old desktop credentials is shown as unapplied");
        store.Activate(saved, AuthDocument.Inspect(matching).Identity, enforceExpectedActive: true);
        Verify(store.AppliedIdentity() == AuthDocument.Inspect(matching).Identity
            && ProfileStore.TryInfo(saved)!.Refresh == "fixture-sign-in-new",
            "fresh browser login can replace the desktop session of the same account");
        File.WriteAllBytes(activePath, before);
    }

    internal async Task VerifyCardOrder(IEnumerable<JsonObject> accounts)
    {
        ShowImport(null);
        Verify(CopyLoginLinkButton.IsEnabled, "copy link enabled at first paint");
        Verify(DeviceLoginButton.IsEnabled && DevicePrompt.Visibility == Visibility.Collapsed,
            "device sign-in is visible and ready");
        var deviceResponse = new JsonObject
        {
            ["verificationUrl"] = "https://auth.openai.com/codex/device",
            ["userCode"] = "TEST-1234"
        };
        var prompt = BrowserSignIn.ParsePrompt(deviceResponse, true);
        ShowDevicePrompt(prompt);
        Verify(DevicePrompt.Visibility == Visibility.Visible && DeviceCodeLabel.Text == "TEST-1234"
            && DeviceLinkButton.Content as string == "Копировать ссылку"
            && SignInMethods.Visibility == Visibility.Collapsed,
            "device prompt offers copying the page and code");
        deviceResponse["verificationUrl"] = "http://127.0.0.1:1455/auth/callback";
        try
        {
            BrowserSignIn.ParsePrompt(deviceResponse, true);
            throw new InvalidOperationException("Non-OpenAI device page was accepted");
        }
        catch (InvalidDataException) { }
        HideImport();
        Verify(DevicePrompt.Visibility == Visibility.Collapsed && DeviceCodeLabel.Text.Length == 0
            && SignInMethods.Visibility == Visibility.Visible,
            "device code clears and normal methods return when the dialog closes");

        foreach (var account in accounts) store.Add(account);
        MoveCard(store.Profiles.Last(), 0);
        var ordered = store.Profiles.Select(p => p.Id).ToArray();
        Verify(store.Position(store.Profiles[0]) == 1 &&
            ProfileTitle.Text == "Профиль №1", "reorder updates displayed position");
        Verify(!store.Move(store.Profiles[0], 1), "drop beside own card is unchanged");
        store.Load();
        Verify(store.Profiles.Select(p => p.Id).SequenceEqual(ordered), "order survives reopening");
        selected = store.Profiles[0];
        Render();
        UpdateLayout();
        ShowDragPreview();
        var slot = previewCards[slotIndex];
        var offset = CardRow.TranslatePoint(new Point(), CardBoard);
        Verify(DropSlot.Visibility == Visibility.Visible && DragGhostContent.Content is System.Windows.Controls.Button copy && copy.Content is not null,
            "drag draws the lifted card and target slot");
        Verify(Math.Abs(System.Windows.Controls.Canvas.GetTop(DropSlot) - offset.Y - slot.Start.Y) < 1
            && DropSlot.Height == slot.Size.Height && DropSlot.Width == slot.Size.Width,
            "target slot matches card geometry");
        Verify(slotIndex < sourceIndex, "motion moves the target before the original index");
        await Task.Delay(190);
        Verify(previewCards[slotIndex].Shift.X > 0, "neighbor moves to open the target slot");
        ClearDragPreview();
        Verify(CardRow.Children.OfType<System.Windows.Controls.Button>().All(card => card.Opacity == 1)
            && DropSlot.Visibility == Visibility.Collapsed && DragGhost.Visibility == Visibility.Collapsed,
            "cancel clears the temporary preview");
        Verify(CardScroll.ScrollableWidth > 3000, "long row has horizontal overflow");
        var sixth = (Button)CardRow.Children[5];
        var seventh = (Button)CardRow.Children[6];
        Verify(sixth.Width == 115 && sixth.Margin.Right == 8
            && sixth.TranslatePoint(new Point(sixth.ActualWidth, 0), CardScroll).X <= CardScroll.ViewportWidth
            && seventh.TranslatePoint(new Point(seventh.ActualWidth, 0), CardScroll).X > CardScroll.ViewportWidth,
            "six full-size cards fit at the original window scale");
        // Drive the real scroll animation on a fixed clock during the simulated hold.
        // Yielding the dispatcher here lets physical mouse moves cancel a synthetic press.
        void AdvanceHeldWheel()
        {
            for (int frame = 0; wheelScrolling && frame <= 180; ++frame)
            {
                AdvanceWheel(TimeSpan.FromSeconds(frame / 60.0));
                UpdateLayout();
            }
            Verify(!wheelScrolling, "drag scroll settles within three seconds");
        }
        var heldCard = (Button)CardRow.Children[1];
        var heldPoint = heldCard.TranslatePoint(new Point(42, 44), CardBoard);
        draggingProfile = (Profile)heldCard.Tag;
        StartDragPreview(heldCard, heldPoint);
        UpdateDragPreview(heldPoint);
        Verify(Wheel(-120), "wheel is handled during a drag");
        AdvanceHeldWheel();
        Verify(slotIndex == 2 && Math.Abs(CardScroll.HorizontalOffset - CardWidth - CardGap) < 1,
            $"a single notch moves the drop slot by one card while the pointer stays still (slot {slotIndex}, offset {CardScroll.HorizontalOffset}, point {heldPoint}, active {draggingProfile != null}, count {previewCards.Length})");
        Verify(Wheel(120), "wheel is reversible during a drag");
        AdvanceHeldWheel();
        Verify(slotIndex == 1 && CardScroll.HorizontalOffset < 1, "wheel restores original drop slot");
        UpdateDragPreview(new Point(heldPoint.X + CardWidth + CardGap, heldPoint.Y));
        EndCardDrag(null);
        Verify(draggingProfile == null && !wheelScrolling && previewCards.Length == 0
            && store.Profiles.Select(p => p.Id).SequenceEqual(ordered), "cancel leaves order intact after scrolling");
        Verify(Wheel(-120) && Wheel(-120), "wheel notches accumulate horizontally");
        await WaitForWheel();
        var offsetBeforeSelection = CardScroll.HorizontalOffset;
        Verify(offsetBeforeSelection > 400, "wheel advances two cards per notch");
        var visibleCard = (Button)CardRow.Children[6];
        Click(visibleCard);
        Verify(ReferenceEquals(CardRow.Children[6], visibleCard)
            && CardScroll.HorizontalOffset == offsetBeforeSelection, "selection preserves the card row and scroll position");
        Verify(Wheel(240), "wheel supports returning to the start");
        await WaitForWheel();
        Verify(CardScroll.HorizontalOffset < 1, "horizontal wheel scroll returns to the start");
        int notches = (CardRow.Children.Count + 1) / 2;
        for (int i = 0; i < notches; i++) Wheel(-120);
        await WaitForWheel();
        CardScroll.UpdateLayout();
        var last = (Button)CardRow.Children[CardRow.Children.Count - 1];
        Verify(Math.Abs(CardScroll.HorizontalOffset - CardScroll.ScrollableWidth) < 1
            && last.TranslatePoint(new Point(last.ActualWidth, 0), CardScroll).X <= CardScroll.ViewportWidth + 1,
            "wheel reaches the last profile");
        for (int i = 0; i < notches; i++) Wheel(120);
        await WaitForWheel();
        Verify(CardScroll.HorizontalOffset < 1, "wheel returns from the last profile to the first");

        var finalProfile = store.Profiles.Last();
        var previousAuth = store.ActiveIdentity();
        ShowImport(finalProfile);
        Click(LoginDetailsButton);
        var resultPath = Path.Combine(store.DirectoryPath, "offscreen-login.json");
        File.WriteAllText(resultPath, ProfileStore.Open(finalProfile)!.ToJsonString());
        await ImportBrowserFile(resultPath, finalProfile, CancellationToken.None);
        FinishBrowserLogin();
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        UpdateLayout();
        var savedCard = cards[finalProfile].Button;
        Verify(selected == finalProfile && !NotesOverlay.IsVisible && !ImportOverlay.IsVisible &&
            MainArea.IsEnabled && ReadNotesFields().IsEmpty && previousAuth == store.ActiveIdentity() &&
            savedCard.TranslatePoint(new Point(), CardScroll).X >= -1 &&
            savedCard.TranslatePoint(new Point(savedCard.ActualWidth, 0), CardScroll).X <= CardScroll.ViewportWidth + 1,
            "browser callback selects and reveals the saved card without switching the desktop session");

        async Task WaitForWheel()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            while (wheelScrolling) await Task.Delay(20, timeout.Token);
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        bool Wheel(int delta)
        {
            var wheel = new System.Windows.Input.MouseWheelEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, delta)
            {
                RoutedEvent = System.Windows.Input.Mouse.PreviewMouseWheelEvent
            };
            CardScroll.RaiseEvent(wheel);
            return wheel.Handled;
        }
    }

    internal async Task VerifyAutoRestart(string folder, JsonObject first, JsonObject second)
    {
        Verify(!store.AutoRestart && AutoRestartBox.IsChecked == false, "restart starts off");
        AutoRestartBox.IsChecked = true;
        store.Load();
        Verify(store.AutoRestart && !store.AutoImport, "restart setting persists independently");
        AutoRestartBox.IsChecked = false;
        store.Load();
        Verify(!store.AutoRestart, "restart can be disabled");

        var temp = Path.Combine(folder, "restart");
        Directory.CreateDirectory(temp);
        File.WriteAllText(Path.Combine(temp, "preferences.json"), """
            {"AutoImport":true,"Ignored":[]}
            """);
        var sandbox = new ProfileStore(temp, Path.Combine(temp, "desktop", "auth.json"));
        sandbox.Load();
        Verify(sandbox.AutoImport && !sandbox.AutoRestart, "existing preferences keep restart off");

        var old = sandbox.Add(first);
        var next = sandbox.Add(second);
        sandbox.Activate(old);
        var before = sandbox.ActiveIdentity();
        var expected = AuthDocument.Inspect(second).Identity;
        var steps = new List<string>();
        var result = await CodexDesktopRestart.Switch(() =>
        {
            steps.Add("save");
            sandbox.Activate(next, before, true);
        }, () => steps.Add("opening"), () =>
        {
            steps.Add("close");
            Verify(sandbox.ActiveIdentity() == before, "old auth remains until Codex closes");
            return Task.FromResult(true);
        }, () =>
        {
            steps.Add("open");
            Verify(sandbox.ActiveIdentity() == expected, "new auth is installed before Codex opens");
            return Task.FromResult(true);
        });
        Verify(result == CodexRestartResult.Restarted && steps.SequenceEqual(new[] { "close", "save", "opening", "open" }),
            "restart order is close, save and open");

        result = await CodexDesktopRestart.Switch(() => throw new InvalidOperationException("Unexpected auth change"),
            () => throw new InvalidOperationException("Unexpected launch"),
            () => Task.FromResult(false), () => throw new InvalidOperationException("Unexpected launch"));
        Verify(result == CodexRestartResult.NeedsClose && sandbox.ActiveIdentity() == expected,
            "failed close leaves the profile in place");

        int recovery = 0;
        try
        {
            await CodexDesktopRestart.Switch(() => throw new InvalidDataException("Concurrent change"),
                () => { }, () => Task.FromResult(true), () => { recovery++; return Task.FromResult(true); });
            throw new InvalidOperationException("Switch failure must be visible");
        }
        catch (InvalidDataException) { }
        Verify(recovery == 1, "Codex reopens if saving fails after close");
        result = await CodexDesktopRestart.Switch(() => sandbox.Activate(old), () => { },
            () => Task.FromResult(true), () => Task.FromResult(false));
        Verify(result == CodexRestartResult.NeedsLaunch && sandbox.ActiveIdentity() == before,
            "failed launch preserves the selected profile and is reported");
        Verify(CodexDesktopRestart.IsDesktopExecutable(
            @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1117.3838.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe")
            && !CodexDesktopRestart.IsDesktopExecutable(
            @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1117.3838.0_x64__2p2nqsd0c76g0\app\resources\codex.exe"),
            "only the installed desktop executable can be closed");
        Verify(CodexDesktopRestart.IsPackagedWorkerExecutable(
            @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1201.5006.0_x64__2p2nqsd0c76g0\app\resources\codex.exe")
            && !CodexDesktopRestart.IsPackagedWorkerExecutable(@"C:\Tools\codex.exe"),
            "packaged workers are distinguished from independent CLI tools");
        const string app = @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1201.5006.0_x64__2p2nqsd0c76g0\app";
        Verify(CodexDesktopRestart.RelayAppDirectory(app + @"\resources\cua_node\bin\node_repl.exe") == app
            && CodexDesktopRestart.RelayAppDirectory(@"C:\Tools\resources\cua_node\bin\node_repl.exe") == null
            && CodexDesktopRestart.RelayAppDirectory(app + @"\resources\node_repl.exe") == null,
            "only the packaged computer-use host is a possible relay");
        CodexDesktopRestart.ProcessNode[] viaHost = [
            new(4, 3, 40, false, true, app), new(3, 2, 30, false, false, app, Relay: true),
            new(2, 1, 20, false, true, app), new(1, 0, 10, true, false, app),
            new(5, 3, 25, false, true, app), new(6, 3, 42, false, true, app + "-other"),
            new(7, 99, 50, false, true, app)];
        Verify(CodexDesktopRestart.ResolveDesktop(viaHost, new Dictionary<int, long>()).SetEquals([1, 2, 4]),
            "packaged server through relay belongs to Desktop, relay and foreign workers do not");
        foreach (var bad in new[] { viaHost[1] with { ParentId = 99 }, viaHost[1] with { Started = 15 },
            viaHost[1] with { AppDirectory = app + "-other" }, viaHost[1] with { ParentId = 1 } })
        {
            viaHost[1] = bad;
            Verify(CodexDesktopRestart.ResolveDesktop(viaHost, new Dictionary<int, long>()).SetEquals([1, 2]),
                "an independent, cross-package or reused relay cannot claim a CLI process");
        }
    }

    internal async Task VerifyCardUpdates()
    {
        var profile = selected!;
        profile.Usage = new UsageInfo("plus", new Limit(18000, 10, null), new Limit(604800, 20, null),
            1, [], DateTimeOffset.UtcNow);
        Render();
        var button = cards[profile].Button;
        var fields = (CardFields)((Grid)button.Content).Tag;
        var scroll = CardScroll.HorizontalOffset;
        profile.Usage = profile.Usage with { Short = new Limit(18000, 45, null), Week = new Limit(604800, 35, null), Resets = 2 };
        UpdateCheckedCard(profile, store.ActiveIdentity());
        Verify(ReferenceEquals(button, cards[profile].Button), "quota refresh keeps the same card and focus target");
        await Task.Delay(70);
        if (SystemParameters.ClientAreaAnimation)
            Verify(int.Parse(fields.Short.Text.TrimEnd('%')) is > 55 and < 90, "percentage animates between actual values");
        await Task.Delay(400);
        Verify(fields.Short.Text == "55%" && fields.Week.Text == "65%" && fields.Resets.Text == "2",
            "animated quota figures settle on exact server values");
        Render();
        Verify(ReferenceEquals(button, cards[profile].Button) && CardScroll.HorizontalOffset == scroll,
            "render preserves card instances and horizontal position");
        Verify(HasRecentVerifiedUsage(profile) == false, "cached quota is not verified for different credentials");
        profile.CheckedAuth = profile.ProtectedAuth;
        Verify(HasRecentVerifiedUsage(profile), "recent successful checks can accelerate switching");
        var savedAuth = profile.ProtectedAuth;
        profile.ProtectedAuth = savedAuth!.ToArray();
        Verify(!HasRecentVerifiedUsage(profile), "replaced credentials invalidate the fast-switch cache");
        profile.ProtectedAuth = savedAuth;
        profile.Usage = profile.Usage with { CheckedAt = DateTimeOffset.UtcNow.AddSeconds(-16) };
        Verify(!HasRecentVerifiedUsage(profile), "stale quota cannot skip a server check before switching");

        var now = DateTimeOffset.UtcNow;
        var info = ProfileStore.TryInfo(profile)!;
        Verify(SubscriptionNotice(now.AddDays(10).AddSeconds(1), now) is null
            && SubscriptionNotice(now.AddDays(10), now) == "10 дней"
            && SubscriptionNotice(now.AddDays(7), now) == "7 дней"
            && SubscriptionNotice(now.AddDays(3), now) == "3 дня"
            && SubscriptionNotice(now.AddHours(18), now) == "1 день"
            && SubscriptionNotice(now.AddHours(11), now) == "11 ч"
            && SubscriptionNotice(now.AddMinutes(25), now) == "25 мин"
            && SubscriptionNotice(now.AddMinutes(-1), now) == "Уточнить", "subscription countdown has correct thresholds and word forms");
        var ending = info with { SubscriptionUntil = now.AddDays(9.9) };
        RefreshCard(button, profile, ending, info.Identity, 1);
        Verify(fields.SubscriptionBadge.Visibility == Visibility.Visible && fields.SubscriptionLabel.Text == "10 дней",
            "existing card shows the subscription badge");
        var badgeGap = fields.SubscriptionBadge.Margin;
        var badgeInset = fields.SubscriptionBadge.Width - fields.SubscriptionLabel.DesiredSize.Width;
        Verify(fields.SubscriptionLabel.Foreground == SubscriptionGold
            && fields.SubscriptionBadge.Background == SubscriptionGoldBackground, "gold countdown badge");
        UpdateSubscriptionCountdowns(now.AddHours(22));
        Verify(fields.SubscriptionLabel.Text == "9 дней", "countdown progresses without polling the account");
        UpdateSubscriptionCountdowns(now.AddDays(7));
        Verify(fields.SubscriptionLabel.Text == "3 дня" && fields.SubscriptionBadge.Margin == badgeGap
            && Math.Abs(fields.SubscriptionBadge.Width - fields.SubscriptionLabel.DesiredSize.Width - badgeInset) < 1
            && fields.SubscriptionLabel.Foreground == SubscriptionGold,
            "the countdown keeps equal padding and gold color as the label shrinks");
        UpdateSubscriptionCountdowns(now.AddDays(9));
        Verify(fields.SubscriptionLabel.Text == "1 день" && fields.SubscriptionBadge.Background == SubscriptionSoonBackground
            && fields.SubscriptionLabel.Foreground == SubscriptionSoon, "amber accent for the last day");
        Verify(Plan("plus") == "Plus" && Plan("plus_5x") == "Plus 5×" && Plan("PRO 20×") == "Pro 20×"
            && Plan("pro") == "Pro" && Plan("promax") == "Pro Max" && Plan("team") == "Business"
            && Plan("FREE") == "Free" && Plan("prolite") == "Pro Lite", "plan names and explicit multipliers");
        var paidBackground = button.Background.ToString();
        profile.Usage = profile.Usage with { Plan = "Free" };
        RefreshCard(button, profile, ending, info.Identity, 1);
        Verify(fields.SubscriptionBadge.Visibility == Visibility.Collapsed && fields.Plan.Text == "Free"
            && fields.Indicator.Visibility == Visibility.Collapsed
            && fields.Number.Foreground.ToString() == Color(CardAccent).ToString()
            && button.Background.ToString() != paidBackground
            && button.IsEnabled, "Free is muted and clickable with a green number when active");
        profile.SignInRequired = true;
        RefreshCard(button, profile, ending, info.Identity, 1);
        Verify(fields.Plan.Text == "Нужен вход" && fields.Indicator.Visibility == Visibility.Visible
            && fields.Indicator.Fill.ToString() == Color(CardWarning).ToString(),
            "invalid authorization retains the red sign-in state");
        profile.SignInRequired = false;
    }

    internal static void VerifyFourProfileOrder(string root, IEnumerable<JsonObject> accounts)
    {
        var folder = Path.Combine(root, "four-profile-order");
        var activePath = Path.Combine(folder, "auth.json");
        var store = new ProfileStore(folder, activePath);
        store.LoadForStartup();
        var profiles = accounts.Select(account => store.Add(account)).ToArray();
        var window = new MainWindow(store, preview: true);
        window.ShowActivated = false;
        window.Show();
        Verify(window.CardRow.Children.Count == 4, "four profiles");
        var selectedBefore = window.selected;
        window.UpdateLayout();
        var quietPins = window.cards.Values.Select(c => ((CardFields)((Grid)c.Button.Content).Tag).Pin).ToArray();
        Verify(quietPins.All(b => b.IsVisible && b.Opacity == 1 && b.ToolTip is null), "all pins are visible without hovering");
        var prefs = Path.Combine(folder, "preferences.json");
        var settings = File.Exists(prefs) ? File.ReadAllBytes(prefs) : null;
        void Pin(Profile p)
        {
            var fields = (CardFields)((Grid)window.cards[p].Button.Content).Tag;
            fields.Pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.UpdateLayout();
            Verify((string)fields.Pin.Content == (p.Pinned ? "on" : "off"), "pin icon follows state");
            fields.Pin.ApplyTemplate();
            Verify(fields.Pin.Opacity == 1, "both pin states stay visible without hovering");
            Verify(fields.Pin.Template.FindName("PinSurface", fields.Pin) is Grid surface
                && surface.Background is System.Windows.Media.SolidColorBrush brush && brush.Color.A == 0
                && fields.Pin.BorderThickness == new Thickness(0) && fields.Pin.FocusVisualStyle == null
                && fields.Pin.Width >= 24 && fields.Pin.Height >= 24,
                "pin has a transparent hit area and no surrounding frame");
            Verify(window.Frame.BorderThickness == new Thickness(0), "borderless main window");
            var host = window.cards[p].Button;
            var center = fields.Pin.TranslatePoint(new Point(fields.Pin.ActualWidth/2, fields.Pin.ActualHeight/2), host);
            Verify(host.ActualWidth - center.X is >= 9 and <= 14 && center.Y is >= 9 and <= 15,
                $"pin near upper right edge ({host.ActualWidth-center.X:F1}, {center.Y:F1})");
            Verify(fields.Pin.ActualHeight >= 23 && fields.Pin.ActualWidth >= 23, "full target for the small pin");
        }
        Pin(profiles[2]);
        Pin(profiles[1]);
        Verify(store.DisplayProfiles().Take(2).SequenceEqual(new[] {profiles[2], profiles[1]})
            && window.selected == selectedBefore && !File.Exists(activePath),
            "pinning a card does not apply or select a profile");
        window.MoveCard(profiles[1], 0);
        Verify(store.Position(profiles[1]) == 1, "pins can be reordered");
        window.SortCardsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Verify(store.Profiles[0] == profiles[1] && store.Profiles[1] == profiles[2], "sort once preserves pins");
        var check = new ProfileStore(folder, activePath);
        check.Load();
        Verify(check.Profiles.Take(2).All(p => p.Pinned) && check.Profiles[0].Id == profiles[1].Id,
            "pins survive restart");
        var firstRegular = store.Profiles[2];
        var current = store.Profiles.ToArray();
        window.UpdateLayout();
        var second = window.cards[profiles[2]].Button;
        foreach (double x in new[] { 6.0, second.ActualWidth / 2, second.ActualWidth - 8 })
        {
            var grab = second.TranslatePoint(new Point(x, 38), window.CardBoard);
            window.StartDragPreview(second, grab);
            window.UpdateDragPreview(new Point(grab.X + CardWidth + CardGap, grab.Y));
            Verify(window.slotIndex == 2, "pinned second slot previews third from any grab point");
            window.ClearDragPreview();
        }
        window.MoveCard(profiles[2], 3);
        Verify(store.Profiles[2] == profiles[2] && !profiles[2].Pinned && store.Profiles[1] == firstRegular
            && profiles[1].Pinned && !File.Exists(activePath), "moving second to third unpins only that card");
        check.Load();
        Verify(check.Profiles[2].Id == profiles[2].Id && !check.Profiles[2].Pinned, "crossing the boundary survives a restart");
        window.MoveCard(profiles[2], 0);
        Verify(profiles[2].Pinned && store.Profiles[0] == profiles[2], "moving into pinned group pins the card");
        window.MoveCard(profiles[2], 2);
        Verify(store.Profiles.SequenceEqual(current), "order restored inside pinned group");
        Pin(profiles[1]);
        Pin(profiles[2]);
        Verify(store.Profiles.All(p => !p.Pinned), "unpin restores a regular card");
        window.UpdateLayout();
        var lastCard = window.cards[profiles[3]].Button;
        var origin = lastCard.TranslatePoint(new Point(18, 12), window.CardBoard);
        window.StartDragPreview(lastCard, origin);
        var insertion = window.InsertionAt(0);
        window.ClearDragPreview();
        window.MoveCard(profiles[3], insertion);
        Verify(window.CardRow.Children[0] is Button first && first.Tag == profiles[3]
            && window.ProfileTitle.Text == "Профиль №1", "manual drag position and numbering work with four cards");
        var reopened = new ProfileStore(folder, activePath);
        reopened.Load();
        Verify(reopened.Profiles[0].Id == profiles[3].Id, "four-card manual order persists");
        Verify(settings == null ? !File.Exists(prefs) : settings.SequenceEqual(File.ReadAllBytes(prefs)),
            "pin, move and one-time sort preserve all automation settings");
        window.Close();
    }

    internal void VerifyLimitSorting(string folder, string activePath)
    {
        var manual = store.Profiles.ToArray();
        var (emptyWeek, full, moreFive, betterWeek, shortEmpty, same) =
            (manual[0], manual[1], manual[2], manual[3], manual[4], manual[5]);
        foreach (var profile in manual)
        {
            profile.Usage = null;
            profile.Problem = null;
            profile.SignInRequired = false;
        }
        emptyWeek.Usage = Usage(0, 100);
        full.Usage = Usage(0, 0);
        moreFive.Usage = Usage(10, 85);
        betterWeek.Usage = Usage(25, 0);
        shortEmpty.Usage = Usage(100, 5);
        same.Usage = Usage(10, 85);
        selected = full;
        SortCardsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var sorted = store.DisplayProfiles().ToArray();
        Verify(sorted.Take(5).SequenceEqual(new[] { full, moreFive, same, betterWeek, shortEmpty })
            && sorted[^1] == emptyWeek, "rank by five hours then week, with exhausted week last");
        Verify(selected == full && ProfileTitle.Text.StartsWith("Профиль №1") && store.Position(emptyWeek) == sorted.Length,
            "displayed numbers update after explicit sort");
        Verify(!store.Move(full, 1), "no-op drag preserves order");
        MoveCard(full, sorted.Length);
        var expected = sorted.Skip(1).Append(full).ToArray();
        full.Usage = Usage(1, 1);
        moreFive.Usage = Usage(97, 99);
        Render();
        Verify(store.DisplayProfiles().SequenceEqual(expected) && CardRow.Children.OfType<Button>()
            .Select(card => card.Tag).SequenceEqual(expected), "quota refresh cannot move any profile");
        var reopened = new ProfileStore(folder, activePath);
        reopened.Load();
        Verify(reopened.Profiles.Select(p => p.Id).SequenceEqual(expected.Select(p => p.Id)),
            "one-time sort followed by manual drag persists after restart");
        for (int i = 0; i < manual.Length; i++) store.Move(manual[i], i);
        Render();

        static UsageInfo Usage(int shortUsed, int weekUsed) => new("plus",
            new Limit(18000, shortUsed, null), new Limit(604800, weekUsed, null), 0, [], DateTimeOffset.UtcNow);
    }

    internal static async Task VerifyParallelRefresh(string root, IEnumerable<JsonObject> accounts)
    {
        var folder = Path.Combine(root, "parallel-refresh");
        var store = new ProfileStore(folder, Path.Combine(folder, "codex", "auth.json"));
        foreach (var account in accounts) store.Add(account);
        store.Activate(store.Profiles[0]);

        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource firstResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int inFlight = 0, calls = 0, peak = 0;
        var window = new MainWindow(store, readUsage: async _ =>
        {
            calls++;
            peak = Math.Max(peak, ++inFlight);
            if (calls == 1) await firstResult.Task;
            else await release.Task;
            inFlight--;
            return new UsageInfo("plus", new Limit(18000, 5, null), null, 0, [], DateTimeOffset.UtcNow);
        });
        window.ShowActivated = false;
        window.Show();

        await WaitFor(() => calls == 4);
        Verify(window.busy && peak == 4, "startup starts four concurrent account checks");
        firstResult.SetResult();
        await WaitFor(() => store.Profiles[0].Usage is not null && calls == 5);
        Verify(window.StatusLabel.Text.Contains("1/11"), "a completed profile is displayed while other checks wait");
        release.SetResult();
        await WaitFor(() => !window.busy);
        Verify(calls == 11 && peak == 4, "startup checks every account within the concurrency cap");

        release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        calls = peak = 0;
        Click(window.CheckAllButton);
        await WaitFor(() => calls == 5);
        Verify(window.busy && peak == 4, "manual refresh uses the same concurrency cap");
        release.SetResult();
        await WaitFor(() => !window.busy);
        Verify(calls == 11 && window.StatusLabel.Text.Contains("11/11"), "manual refresh completes all accounts");
        Click(window.CheckButton);
        await WaitFor(() => !window.busy);
        Verify(calls == 12 && window.StatusLabel.Text.Contains("1/1"), "check current refreshes one profile");
        Click(window.CloseButton);
        Verify(!window.IsVisible && window.autoTimer.IsEnabled, "close hides to tray and keeps automatic checks running");
        var active = store.Profiles[0];
        var usage = active.Usage!;
        active.Usage = usage with { CheckedAt = DateTimeOffset.UtcNow.AddSeconds(-55) };
        await window.RunAutomaticChecks();
        Verify(calls == 12, "the active account is not polled before a minute");
        active.Usage = usage with { CheckedAt = DateTimeOffset.UtcNow.AddSeconds(-61) };
        await window.RunAutomaticChecks();
        Verify(calls == 13 && active.Usage!.CheckedAt > usage.CheckedAt && !window.IsVisible,
            "one-minute check refreshes only the active account while hidden");
        window.RestoreFromTray();
        Verify(window.IsVisible, "tray restore reopens the same window");
        window.QuitFromTray();
        Verify(!window.autoTimer.IsEnabled, "exit from tray stops background checks");

        static async Task WaitFor(Func<bool> isReady)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (!isReady()) await Task.Delay(15, timeout.Token);
        }
    }

    internal static void VerifyRefreshSchedule()
    {
        var clock = new VerificationClock();
        var schedule = new LimitRefreshSchedule(clock);
        Verify(schedule.IsDue, "refresh is due at startup");
        schedule.BatchStarted();
        clock.Now += LimitRefreshSchedule.Interval - TimeSpan.FromSeconds(1);
        Verify(!schedule.IsDue, "refresh does not start early");
        clock.Now += TimeSpan.FromSeconds(1);
        Verify(schedule.IsDue, "refresh is due at the scheduled interval");
        clock.Now += TimeSpan.FromMinutes(4);
        Verify(schedule.IsDue, "blocked refresh stays due until the batch can start");
        schedule.BatchStarted();
        Verify(!schedule.IsDue, "a manual or automatic batch starts a new interval");
    }

    private sealed class VerificationClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 22, 0, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static void RejectSwitch(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Verification failed: concurrent switch was accepted");
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Verify(bool pass, string feature)
    {
        if (!pass) throw new InvalidOperationException("UI verification failed: " + feature);
    }
}
