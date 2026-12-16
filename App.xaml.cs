using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SwitcherTool;

public partial class App : Application
{
    internal static string UserFolder => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private Mutex? instance;
    private readonly CancellationTokenSource activationStopping = new();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            if (e.Args is ["--demo-frames", var frames, var locale])
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                await MakeFrames(frames, locale);
                Shutdown(0);
                return;
            }
            if (e.Args is ["--verify-notes-layout", var notesLayout])
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Directory.CreateDirectory(notesLayout);
                await SwitcherTool.MainWindow.VerifyNotesLayout(notesLayout, SampleAuth(990, DateTimeOffset.UtcNow.AddDays(6)), SaveImage);
                Shutdown(0);
                return;
            }
            if (e.Args.Length > 0 && e.Args[0] is "--verify-display" or "--verify-release")
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (e.Args is ["--verify-display", var displayFolder])
            {
                Directory.CreateDirectory(displayFolder);
                SwitcherTool.MainWindow.VerifyDisplay(displayFolder, Enumerable.Range(950, 8).Select(n => SampleAuth(n, DateTimeOffset.UtcNow.AddDays(6))).ToArray(), SaveImage);
                Shutdown(0);
                return;
            }
            if (e.Args is ["--verify-empty", var emptyFolder])
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Directory.CreateDirectory(emptyFolder);
                await SwitcherTool.MainWindow.VerifyEmptyInstall(emptyFolder);
                Shutdown(0);
                return;
            }
            if (e.Args is ["--verify-portable", var portableFolder])
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Directory.CreateDirectory(portableFolder);
                await SwitcherTool.MainWindow.VerifyPortable(portableFolder);
                Shutdown(0);
                return;
            }
            if (e.Args is ["--verify-cli", var cliFolder])
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                Directory.CreateDirectory(cliFolder);
                await SwitcherTool.MainWindow.VerifyLiveCli(cliFolder, SampleAuth(1, DateTimeOffset.UtcNow.AddDays(1)));
                Shutdown(0);
                return;
            }
            if (e.Args is ["--verify-release", var releaseFolder])
            {
                Directory.CreateDirectory(releaseFolder);
                await VerifyRelease(releaseFolder);
                Shutdown(0);
                return;
            }
            if (e.Args is ["--ui-smoke", var uiFolder, var suppliedExport])
            {
                Directory.CreateDirectory(uiFolder);
                L.TestLanguage = "ru"; // Assertions use a known locale even on an English test machine.
                L.Use("ru");
                await UiSmokeCheck(uiFolder, suppliedExport);
                Shutdown(0);
                return;
            }
            if (e.Args is [ "--smoke", var testDirectory ])
            {
                Directory.CreateDirectory(testDirectory);
                SmokeCheck(Path.GetFullPath(testDirectory));
                Shutdown(0);
                return;
            }

            if (e.Args.Length == 2 && (e.Args[0] is "--preview" or "--preview-125" or "--preview-import" or "--preview-import-125" or "--preview-drag" or "--preview-drag-125" or "--preview-device" or "--preview-auth-125" or "--preview-notes-125"))
            {
                var path = Path.GetFullPath(e.Args[1]);
                bool drag = e.Args[0].StartsWith("--preview-drag", StringComparison.Ordinal);
                var previewStore = ExampleStore(path, drag ? 3 : 9);
                if (e.Args[0] == "--preview-auth-125")
                {
                    previewStore.Profiles[0].SessionFailure = SessionFailure.Revoked;
                    previewStore.Profiles[0].Problem = L.T("OpenAI отозвал сессию. Войдите заново.");
                }
                var preview = new MainWindow(previewStore, preview: true);
                preview.ShowActivated = false;
                MainWindow = preview;
                preview.Show();
                if (drag)
                {
                    preview.ShowDragPreview();
                    await Task.Delay(190);
                }
                else if (e.Args[0] == "--preview-device") preview.ShowDevicePreview();
                else if (e.Args[0] == "--preview-notes-125") preview.ShowNotesPreview();
                else if (e.Args[0].StartsWith("--preview-import", StringComparison.Ordinal)) preview.ShowImportPreview();
                _ = preview.Dispatcher.BeginInvoke(new Action(() =>
                {
                    SaveImage(preview, path, e.Args[0].EndsWith("-125", StringComparison.Ordinal) ? 120 : 96);
                    Shutdown(0);
                }), DispatcherPriority.ApplicationIdle);
                return;
            }

            instance = new Mutex(false, @"Local\SwitcherTool.ProfileVault.1", out var first);
            if (!first)
            {
                if (e.Args is ["--verify-current-profile"]) { Shutdown(16); return; }
                await WindowActivation.Signal(WindowActivation.PipeName);
                Shutdown(0);
                return;
            }
            var state = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SwitcherTool");
            SeedBundledVaultIfEmpty(state);
            var store = new ProfileStore(state, Path.Combine(CodexLocation.Home, "auth.json"));
            store.LoadForStartup();
            if (e.Args is ["--verify-current-profile"])
            {
                // Normal first-run state, but no window, background jobs, token refresh or profile switch.
                // Return only an exit code. This command never exports profile data.
                try
                {
                    var current = store.AppliedIdentity();
                    if (current is null) { Shutdown(10); return; }
                    int count = store.Profiles.Count;
                    store.LoadForStartup();
                    var matches = store.Profiles.Where(p => ProfileStore.IdentityOf(p) == current).ToArray();
                    if (matches.Length != 1 || store.Profiles.Count != count) { Shutdown(11); return; }
                    if (ProfileStore.TryInfo(matches[0]) is not { Full: true } info) { Shutdown(12); return; }
                    var usage = await CodexService.GetUsageAsync(info, includeResetDetails: false);
                    if (usage.Short is null && usage.Week is null) { Shutdown(13); return; }
                    Shutdown(store.AppliedIdentity() == current ? 0 : 14);
                }
                catch { Shutdown(15); }
                return;
            }
            var resume = e.Args is ["--resume-sign-in", var id] && Guid.TryParseExact(id, "N", out var parsed)
                ? parsed : (Guid?)null;
            var window = new MainWindow(store, resumeSignIn: resume, journal: new UsageJournal(state));
            MainWindow = window;
            window.Show();
            _ = WindowActivation.Listen(WindowActivation.PipeName, window.RestoreFromTray, activationStopping.Token);
        }
        catch (Exception failure)
        {
            if (e.Args.Length >= 2 && (e.Args[0] is "--demo-frames" or "--smoke" or "--ui-smoke" or "--verify-release" or "--verify-cli" or "--verify-portable" or "--verify-empty" or "--verify-display" or "--verify-notes-layout"))
                File.WriteAllText(Path.Combine(e.Args[1], "failure.txt"), failure.GetType().Name + ": " + failure.Message);
            else if (e.Args.Length == 2 && e.Args[0].StartsWith("--preview", StringComparison.Ordinal))
                File.WriteAllText(e.Args[1] + ".error.txt", failure.GetType().Name);
            else
                MessageBox.Show(L.T("Проверьте доступ к хранилищу Switcher Tool."), "Switcher Tool",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void SeedBundledVaultIfEmpty(string stateDirectory)
    {
        try
        {
            if (File.Exists(Path.Combine(stateDirectory, "profiles.json"))) return;
            var exeDir = Path.GetDirectoryName(Environment.ProcessPath);
            if (string.IsNullOrWhiteSpace(exeDir)) return;
            var bundledVault = Path.Combine(exeDir, "Vault", "profiles.json");
            if (!File.Exists(bundledVault)) return;
            Directory.CreateDirectory(stateDirectory);
            File.Copy(bundledVault, Path.Combine(stateDirectory, "profiles.json"), overwrite: false);
            var bundledPrefs = Path.Combine(exeDir, "Vault", "preferences.json");
            var targetPrefs = Path.Combine(stateDirectory, "preferences.json");
            if (File.Exists(bundledPrefs) && !File.Exists(targetPrefs))
                File.Copy(bundledPrefs, targetPrefs, overwrite: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        activationStopping.Cancel();
        activationStopping.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }

    private static void SaveImage(FrameworkElement window, string path, double dpi = 96)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Round(window.ActualWidth * dpi / 96), (int)Math.Round(window.ActualHeight * dpi / 96), dpi, dpi, PixelFormats.Pbgra32);
        if (window is Window) bitmap.Render(window);
        else
        {
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
                context.DrawRectangle(new VisualBrush(window) { Stretch = Stretch.Fill }, null,
                    new Rect(0, 0, window.ActualWidth, window.ActualHeight));
            bitmap.Render(drawing);
        }
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        png.Save(file);
    }

    private static ProfileStore ExampleStore(string imagePath, int count)
    {
        var testPath = Path.Combine(Path.GetDirectoryName(imagePath)!, "obj", "visual-preview",
            Path.GetFileNameWithoutExtension(imagePath));
        var store = new ProfileStore(testPath, Path.Combine(testPath, "auth.json"));
        var now = DateTimeOffset.Now;
        for (var i = 1; i <= count; i++)
        {
            var p = new Profile { Number = i };
            var subscriptionUntil = i switch { 1 => now.AddDays(9.9), 2 => now.AddDays(2.9), _ => (DateTimeOffset?)null };
            if (i != 5) ProfileStore.SetAuth(p, SampleAuth(i, now.AddDays(i == 4 ? -1 : 6), subscriptionUntil));
            if (i is 1 or 2 or 3)
                p.Usage = new UsageInfo(i == 3 ? "free" : "plus",
                    i == 3 ? null : new Limit(18000, 13 * i, now.AddHours(i)),
                    new Limit(604800, 8 * i, now.AddDays(i)), i == 1 ? 2 : 0, [], now);
            store.Profiles.Add(p);
        }
        store.Activate(store.Profiles[0]);
        return store;
    }

    private static JsonObject SampleAuth(int n, DateTimeOffset expiry, DateTimeOffset? subscriptionUntil = null)
    {
        var claims = new JsonObject
        {
            ["iss"] = "https://auth.openai.com",
            ["sub"] = $"fixture-user-{n}",
            ["exp"] = expiry.ToUnixTimeSeconds(),
            ["email"] = "profile-" + n + "@example.test",
            ["https://api.openai.com/auth"] = new JsonObject
            {
                ["chatgpt_account_id"] = $"fixture-account-{n}",
                ["chatgpt_user_id"] = $"fixture-user-{n}",
                ["chatgpt_plan_type"] = n == 3 ? "free" : "plus",
                ["chatgpt_subscription_active_until"] = (subscriptionUntil ?? expiry.AddDays(13)).ToString("O")
            }
        };
        var payload = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(claims.ToJsonString()))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return AuthDocument.Read(new JsonObject
        {
            ["id_token"] = "e30." + payload + ".fixture",
            ["access_token"] = "e30." + payload + ".fixture",
            ["refresh_token"] = $"fixture-refresh-{n}",
            ["account_id"] = $"fixture-account-{n}"
        }.ToJsonString());
    }

    private static void SmokeCheck(string folder)
    {
        Directory.CreateDirectory(folder);
        var storePath = Path.Combine(folder, "vault");
        var activePath = Path.Combine(folder, "codex", "auth.json");
        var store = new ProfileStore(storePath, activePath);
        var first = SampleAuth(1, DateTimeOffset.Now.AddDays(1));
        var second = SampleAuth(2, DateTimeOffset.Now.AddDays(1));
        var expired = SampleAuth(3, DateTimeOffset.Now.AddDays(-1));
        var profile = store.Add(first);
        Require(profile.Number == 1 && store.Profiles.Count == 1, "First valid paste must create profile 1");
        Reject(() => store.Add(first), "Duplicate must not be added");
        Reject(() => AuthDocument.Read("[{\"name\":\"cookie\",\"value\":\"fixture\"}]"), "Browser cookies must be rejected");
        Reject(() => AuthDocument.Read("incorrect paste"), "Incorrect input must be rejected");
        Require(store.Profiles.Count == 1, "Rejected input must leave the profile list unchanged");
        var next = store.Add(second);
        Require(next.Number == 2, "A second account must get number 2");
        var stale = store.Add(expired);
        Reject(() => store.Activate(stale), "An expired token must not replace the auth file");
        Require(!File.Exists(activePath), "Rejected activation must not create auth.json");
        store.Activate(profile);
        Require(store.ActiveIdentity() == AuthDocument.Inspect(first).Identity, "First activation must write auth.json");
        store.Activate(next);
        Require(store.ActiveIdentity() == AuthDocument.Inspect(second).Identity, "Switch must replace auth.json");
        var backup = ProtectedData.Unprotect(File.ReadAllBytes(Path.Combine(storePath, "previous-auth.dpapi")),
            null, DataProtectionScope.CurrentUser);
        try
        {
            var backupDoc = AuthDocument.Read(System.Text.Encoding.UTF8.GetString(backup));
            Require(AuthDocument.Inspect(backupDoc).Identity == AuthDocument.Inspect(first).Identity,
                "Encrypted backup must preserve the outgoing profile");
        }
        finally { CryptographicOperations.ZeroMemory(backup); }
        store = new ProfileStore(storePath, activePath);
        store.Load();
        Require(store.Profiles.Count == 3 && ProfileStore.TryInfo(store.Profiles[0]) != null, "Vault must reopen");
        Require(!File.ReadAllText(Path.Combine(storePath, "profiles.json")).Contains("fixture-refresh-"),
            "Vault must not store plaintext tokens");
        File.WriteAllText(Path.Combine(folder, "result.txt"),
            "PASS: add, duplicates, invalid paste, cookies, usable auth, expired auth, switch, encrypted backup, vault reopen.");
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException(message);
    }
}
