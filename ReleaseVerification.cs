using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SwitcherTool;
public partial class App
{
    private async Task VerifyRelease(string folder)
    {
        var old = L.Language;
        try
        {
            var at = DateTimeOffset.FromUnixTimeSeconds(1750000000);
            var quota = CodexService.ParseQuota(System.Text.Json.Nodes.JsonNode.Parse("""
                {"rate_limit":{"allowed":true,"limit_reached":true,
                "primary_window":{"used_percent":10,"limit_window_seconds":604800,"reset_after_seconds":90},
                "secondary_window":{"used_percent":101,"limit_window_seconds":18000}}}
                """)!, at);
            Require(quota.Allowed == false && quota.Short is null && quota.Week?.ResetsAt == at.AddSeconds(90),
                "A denial wins over conflicting availability. Invalid and weekly windows remain distinct.");
            var home = Path.Combine(folder, "user test");
            var directory = Path.Combine(folder, "first-run");
            var authFile = Path.Combine(home, "auth.json");
            Directory.CreateDirectory(home);
            Require(CodexLocation.Resolve(null, home) == Path.Combine(home, ".codex")
                && CodexLocation.Resolve(home, folder) == home, "custom and default Codex home");
            var initial = new ProfileStore(directory, authFile);
            File.WriteAllText(authFile, SampleAuth(900, DateTimeOffset.UtcNow.AddDays(1)).ToJsonString());
            var original = File.ReadAllBytes(authFile);
            initial.LoadForStartup();
            Require(initial.AutoImport && initial.AutoRestart && initial.AutoResume
                && initial.Profiles.Single().Usage is null && initial.AppliedIdentity() is not null,
                "fresh install displays the current profile and enables all three settings");
            var oldPath = Path.Combine(folder, "upgrade");
            Directory.CreateDirectory(oldPath);
            var oldPrefs = Path.Combine(oldPath, "preferences.json");
            File.WriteAllText(oldPrefs, """{"AutoImport":false,"AutoRestart":true,"ResetAlerts":true,"Language":"en","AutoResume":false,"Ignored":[]}""");
            var upgraded = new ProfileStore(oldPath, authFile);
            upgraded.LoadForStartup();
            Require(!upgraded.AutoImport && upgraded.AutoRestart && !upgraded.AutoResume && upgraded.Language == "en"
                && upgraded.Profiles.Count == 0, "upgrade preserves explicit options and ignores retired notifications");
            upgraded.SetLanguage("ru");
            Require(!File.ReadAllText(oldPrefs).Contains("ResetAlerts"), "retired option is omitted on save");
            initial.LoadForStartup();
            Require(initial.Profiles.Count == 1 && original.SequenceEqual(File.ReadAllBytes(authFile)), "no duplicate or rewrite");
            initial.RemoveProfiles(initial.Profiles.ToArray());
            initial.LoadForStartup();
            Require(initial.Profiles.Count == 0, "deleted account stays removed on restart");
            initial.SetAutoImport(false);
            File.WriteAllText(authFile, SampleAuth(902, DateTimeOffset.UtcNow.AddDays(2)).ToJsonString());
            initial.LoadForStartup();
            Require(!initial.AutoImport && initial.Profiles.Count == 0, "opt-out survives restart");
            var clean = new MainWindow(initial, preview: true) { ShowActivated = false };
            try
            {
                clean.Show();
                clean.UpdateLayout();
                Require(clean.FirstSetupButton.IsVisible, "empty account list offers setup");
                SaveImage(clean, Path.Combine(folder, "empty-start.png"), 120);
            }
            finally { clean.Close(); }
            Require(BrowserSignIn.DisplayEmail(System.Text.Json.Nodes.JsonNode.Parse("""{"account":{"type":"chatgpt","email":"a@example.test"}}""")) == "a@example.test"
                && BrowserSignIn.DisplayEmail(System.Text.Json.Nodes.JsonNode.Parse("""{"account":{"type":"apiKey"}}""")) is null, "account metadata only");
            var local = Path.Combine(folder, "local");
            var programs = Path.Combine(folder, "Program Files");
            var settingsPath = Directory.CreateDirectory(Path.Combine(local, "Packages",
                "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe", "LocalState")).FullName;
            var settingsFile = Path.Combine(settingsPath, "settings.json");
            var alternate = Path.Combine(folder, "Другой диск", "WinGet");
            var command = Path.Combine(Directory.CreateDirectory(Path.Combine(alternate, "OpenAI.Codex_Microsoft.Winget.Source_8wekyb3d8bbwe")).FullName,
                "codex-x86_64-pc-windows-msvc.exe");
            File.WriteAllText(command, "fixture");
            File.WriteAllText(settingsFile, """{ /* WinGet */ "installBehavior":{"portablePackageUserRoot":""" +
                JsonSerializer.Serialize(alternate) + ",},}");
            Require(CodexRuntime.PortableCommands(CodexRuntime.PackageRoots(local, programs)).Where(File.Exists)
                    .Single() == command, "portable package in a custom path without PATH");
            File.WriteAllText(settingsFile, "{");
            Require(CodexRuntime.PackageRoots(local, programs).Count() == 2, "malformed settings preserve default locations");
            int installs = 0;
            bool exists = false;
            var ready = new TaskCompletionSource<bool>();
            Task<bool> Install() { installs++; return ready.Task; }
            Task<CodexRuntime.Status> Find() => Task.FromResult(new CodexRuntime.Status(false, exists, "", exists ? "fixture-codex.exe" : null));
            Task<CodexRuntime.Status> Missing() => Task.FromResult(new CodexRuntime.Status(false, false, ""));
            var one = CodexRuntime.EnsureCli(_ => { }, CancellationToken.None, Find, Install);
            var two = CodexRuntime.EnsureCli(_ => { }, CancellationToken.None, Find, Install);
            exists = true; ready.SetResult(true);
            Require((await one).Cli && (await two).Cli && installs == 1, "Concurrent login must install CLI only once");
            Require((await CodexRuntime.EnsureCli(_ => { }, CancellationToken.None, Find, Install)).Cli && installs == 1,
                "Installed CLI must skip installation");
            Require(!(await CodexRuntime.EnsureCli(_ => { }, CancellationToken.None, Missing, () => Task.FromResult(false))).Cli,
                "Failed setup must not enter the login flow");
            using var cancel = new CancellationTokenSource();
            var installerFinished = false;
            try
            {
                await CodexRuntime.EnsureCli(_ => { }, cancel.Token, Missing, () =>
                { installerFinished = true; cancel.Cancel(); return Task.FromResult(true); });
                throw new InvalidDataException("Cancelled login resumed unexpectedly");
            }
            catch (OperationCanceledException) { }
            Require(installerFinished, "Started installer must finish independently of cancelled login");
            await SwitcherTool.MainWindow.VerifySetupErrors(folder, (view, path) => SaveImage(view, path, 120));
            VerifyRestoredCards(folder);
            SwitcherTool.MainWindow.VerifyReleaseUi(folder, SampleAuth(901, DateTimeOffset.UtcNow.AddDays(3)), (view, path) => SaveImage(view, path, 120));
            File.WriteAllText(Path.Combine(folder, "release-result.json"), JsonSerializer.Serialize(new
            { Pass = true, Version = typeof(App).Assembly.GetName().Version?.ToString(3), FirstRunDetection = true, AllDefaultsEnabled = true, LanguageSwitch = true, LanguagePersistence = true, EnglishVisibleLabels = true,
                CliSingleInstall = true, BrokenCliFallback = true, SetupRetry = true, ExistingCliPreserved = true, CancelAndFailure = true, RestoredCardTest = true,
                RealCleanPcInstallTested = false }));
        }
        finally { L.Use(old); }
    }
    private static void VerifyRestoredCards(string folder)
    {
        var dir = Path.Combine(folder, "restored");
        var file = Path.Combine(dir, "current.json");
        Directory.CreateDirectory(dir);
        var store = new ProfileStore(dir, file);
        var first = SampleAuth(904, DateTimeOffset.UtcNow.AddDays(3));
        var second = SampleAuth(905, DateTimeOffset.UtcNow.AddDays(3));
        var info = AuthDocument.Inspect(first);
        var card = ProfileStore.RestoredCard(1, true, info.Email!, info.Identity);
        store.Profiles.Add(card);
        store.SetAutoImport(true);
        store.Save();
        store.LoadForStartup();
        var saved = store.Profiles.Single();
        Require(saved.Id == card.Id && saved.Pinned && ProfileStore.PendingAddress(saved) == info.Email
            && saved.ProtectedAuth == null && saved.ProtectedNotes == null && ProfileStore.IdentityOf(saved) == null
            && !File.ReadAllText(Path.Combine(dir, "profiles.json")).Contains(info.Email!), "private display label only");
        SwitcherTool.MainWindow.VerifyPendingUi(store, info.Email!, folder, (view, path) => SaveImage(view, path, 120));
        bool rejected = false;
        try { store.ValidateImport(second, saved); }
        catch (InvalidDataException) { rejected = true; }
        Require(rejected && saved.ProtectedAuth == null, "wrong account cannot replace a restored card");
        var other = store.Add(second);
        var original = first.ToJsonString();
        File.WriteAllText(file, original);
        store.LoadForStartup();
        store.LoadForStartup();
        Require(store.Profiles.Count == 2 && store.Profiles[0].Id == card.Id && store.Profiles[0].Pinned
            && store.Profiles[0].ProtectedCardLabel == null && ProfileStore.IdentityOf(store.Profiles[0]) == info.Identity
            && store.Profiles[1].Id == other.Id && File.ReadAllText(file) == original,
            "matching sign-in fills its original card once and preserves the other card");
    }

    internal static IEnumerable<string> VisibleTexts(DependencyObject root)
    {
        if (root is UIElement { IsVisible: false }) yield break;
        if (root is TextBlock block) yield return block.Text;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var value in VisibleTexts(VisualTreeHelper.GetChild(root, i))) yield return value;
    }
}

public partial class MainWindow
{
    internal static void VerifyPendingUi(ProfileStore store, string address, string folder, Action<FrameworkElement,string> capture)
    {
        foreach (var lang in new[] { "ru", "en" })
        {
            store.SetLanguage(lang);
            var view = new MainWindow(store, preview: true) { ShowActivated = false };
            view.Show();
            view.UpdateLayout();
            Verify(view.ProfileIdentity.Text == address && view.ActivateButton.IsEnabled
                && !view.CheckButton.IsEnabled && !view.NotesButton.IsEnabled && !view.CheckAllButton.IsEnabled
                && !view.CheckButton.IsVisible && !view.NotesButton.IsVisible && !view.ReplaceButton.IsVisible
                && !view.ReplaceButton.IsEnabled && view.DeleteButton.IsEnabled && view.resetDetails == null,
                "pending cards display the address without any verified quota");
            Verify(view.ActivateButton.Content?.ToString() == (lang == "ru" ? "Войти через Codex" : "Sign in with Codex"),
                "pending profile requests browser sign-in");
            capture(view, Path.Combine(folder, lang + "-pending.png"));
            view.ShowImport(store.Profiles.Single());
            Verify(view.ImportStatus.Text == address, "the selected profile is identifiable during sign-in");
            view.HideImport();
            view.ShowImportPreview();
            Verify(view.ImportStatus.Text == "", "new sign-in does not retain previous profile information");
            view.HideImport();
            view.Close();
        }
    }

    private static void VerifyControlNames(DependencyObject root)
    {
        if (root is System.Windows.Controls.Primitives.ButtonBase button)
        {
            var name = System.Windows.Automation.AutomationProperties.GetName(button);
            var label = !string.IsNullOrWhiteSpace(name) ? name : button.Content as string;
            bool setting = button is CheckBox && button.Name is "AutoImportBox" or "AutoResumeBox" or "AutoRestartBox";
            Verify(!string.IsNullOrWhiteSpace(label) && (setting ? button.ToolTip is ToolTip : button.ToolTip == null),
                "missing name or unexpected tooltip state: " + button.Name);
            if (setting)
            {
                var explanation = System.Windows.Automation.AutomationProperties.GetHelpText(button);
                Verify(!string.IsNullOrWhiteSpace(explanation) && explanation != label
                    && button.ToolTip is ToolTip { Content: string body } && explanation == body
                    && System.Text.RegularExpressions.Regex.IsMatch(explanation, "[А-Яа-яЁё]") == (L.Language == "ru"),
                    "localized setting help for mouse and screen readers " + button.Name);
            }
            if (L.Language == "en" && label != "Русский")
                Verify(!System.Text.RegularExpressions.Regex.IsMatch(label!, "[А-Яа-яЁё]"),
                    "untranslated button: " + button.Name);
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            VerifyControlNames(child);
    }

    internal static void VerifyReleaseUi(string folder, System.Text.Json.Nodes.JsonObject auth, Action<FrameworkElement,string> capture)
    {
            var file = Path.Combine(folder, "language", "codex", "auth.json");
            var store = new ProfileStore(Path.Combine(folder, "language"), file);
            store.Add(auth);
            store.SetLanguage("ru"); store.SetAutoResume(true);
            var view = new MainWindow(store, preview: true) { ShowActivated = false }; view.Show();
            Verify(view.Title == "Switcher Tool", "window title uses the current spaced product name");
            var saved = store.Profiles.Single();
            saved.Problem = L.F("Данные Codex недоступны (HTTP {0}).", 503);
            view.Render();
            view.SettingsOpen = true; view.UpdateLayout();
            VerifyControlNames(view);
            Verify(App.VisibleTexts(view.SortCardsButton).Contains("Сортировка по лимитам")
                && view.SortCardsButton.ToolTip is null && view.RussianButton.BorderThickness == new Thickness(0),
                "short Russian sort label and borderless language choice");
            capture(view, Path.Combine(folder, "settings-ru.png"));
            view.RuntimeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.UpdateLayout();
            Verify(view.RuntimeTitle.Text == "Установка Codex & CLI" && view.DesktopReady.IsVisible
                && view.InstallCliButton.IsVisible && !view.InstallDesktopButton.IsVisible, "RU installation menu");
            capture(view, Path.Combine(folder, "setup-ru.png"));
            Click(view.RuntimeCloseButton);
            Verify(!view.RuntimeOverlay.IsVisible, "setup close button");
            view.EnglishButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.SettingsOpen = true; view.UpdateLayout();
            Verify(L.Language == "en" && view.AutoResumeBox.Content?.ToString() == "Auto-resume chats"
                && view.AutoRestartBox.Content?.ToString() == "Auto-switch accounts", "XAML labels change without restart");
            VerifyControlNames(view);
            Verify(App.VisibleTexts(view.SortCardsButton).Contains("Sort by quota")
                && view.EnglishButton.BorderThickness == new Thickness(0), "English settings stay compact");
            Verify(view.ActivateButton.Content?.ToString() == "Select", "Dynamic labels change without restart");
            capture(view, Path.Combine(folder, "settings-en.png"));
            var text = App.VisibleTexts(view).Where(t => System.Text.RegularExpressions.Regex.IsMatch(t, "[А-Яа-яЁё]") && t != "Русский").ToArray();
            Verify(text.Length == 0, "English view has untranslated visible text: " + string.Join(" | ", text));
            Verify(L.Problem(saved.Problem) == "Codex data unavailable (HTTP 503).", "English for an existing HTTP error");
            Verify(L.Problem("Проверка недоступна. Повторите попытку.") == "Check failed. Try again.", "English for an existing network error");
            saved.Problem = null;
            view.RuntimeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            view.UpdateLayout();
            Verify(view.RuntimeTitle.Text == "Codex & CLI setup" && view.CliStatus.Text == "Not found" && view.RuntimeRefreshButton.Content?.ToString() == "Check again", "EN setup labels");
            capture(view, Path.Combine(folder, "setup-en.png"));
            view.UpdateSetup(new CodexRuntime.Status(true, true, "codex-cli 1.0"));
            view.UpdateLayout();
            Verify(!view.InstallCliButton.IsVisible && !view.InstallDesktopButton.IsVisible && view.CliReady.IsVisible, "installed tools are not offered again");
            Click(view.RuntimeCloseButton);
            Verify(!view.RuntimeOverlay.IsVisible, "setup close button");
            view.SettingsOpen = false;
            view.SetIdleStatus();
            Verify(view.StatusLabel.ToolTip is null, "no duplicate tooltip on short text");
            view.ShowImportPreview(); view.UpdateLayout();
            Verify(view.DeviceLoginButton.ToolTip is null && view.CopyLoginLinkButton.ToolTip is null
                && view.CloseImportButton.BorderThickness == new Thickness(0)
                && string.IsNullOrEmpty(view.ImportStatus.Text), "quiet sign-in controls and clean dialog close");
            capture(view, Path.Combine(folder, "login-en.png"));
            Verify(view.ImportTitle.Text == "Add account" && view.BrowserLoginButton.Content?.ToString() == "Sign in with Codex",
                "Account addition is translated");
            Click(view.CloseImportButton);
            Verify(view.MainArea.IsEnabled && !view.ImportOverlay.IsVisible, "sign-in closes cleanly");
            view.ShowNotesPreview(); view.UpdateLayout();
            capture(view, Path.Combine(folder, "notes-en.png")); view.DismissNotes();
            view.SystemButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var system = new ProfileStore(Path.Combine(folder, "language"), file); system.Load();
            Verify(system.Language == null && L.Language == L.FromSystem(System.Globalization.CultureInfo.CurrentUICulture)
                && L.FromSystem(new System.Globalization.CultureInfo("ru-RU")) == "ru"
                && L.FromSystem(new System.Globalization.CultureInfo("es-ES")) == "en"
                && L.FromSystem(new System.Globalization.CultureInfo("en-US")) == "en", "Windows language and fallback after restart");
            view.RussianButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Verify(L.Language == "ru" && view.AutoResumeBox.Content?.ToString() == "Автопродолжение чатов"
                && view.AutoRestartBox.Content?.ToString() == "Автосмена аккаунтов", "Switching back restores Russian");
            Verify(L.Problem("Codex data unavailable (HTTP 503).") == "Данные Codex недоступны (HTTP 503).", "Russian after a second switch");
            view.Close();
            var again = new ProfileStore(Path.Combine(folder, "language"), file); again.Load();
            Verify(again.Language == "ru" && again.AutoResume && again.Profiles.Count == 1, "Language setting preserves accounts and other settings");
    }
}
