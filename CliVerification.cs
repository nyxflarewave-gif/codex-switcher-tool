using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace SwitcherTool;

public partial class MainWindow
{
    // Preview windows have no tray, polling or automatic actions. Only these checks supply a
    // private login directory and a clipboard sink. No sign-in link is written to a log.
    private sealed record CliTest(string Directory, Func<CancellationToken, Task<CodexRuntime.Status>> Probe, Action<string> OnCopy,
        string? PortableRoot = null);
    private CliTest? cliTest;
    private Task<CodexRuntime.Status> CheckRuntime(CancellationToken token) =>
        cliTest?.Probe(token) ?? CodexRuntime.Check(token);

    private static MainWindow SetupTestWindow(string folder)
    {
        Directory.CreateDirectory(folder);
        var store = new ProfileStore(Path.Combine(folder, "state"), Path.Combine(folder, "active", "auth.json"));
        store.SetLanguage("ru");
        return new MainWindow(store, preview: true) { ShowActivated = false };
    }

    internal static async Task VerifySetupErrors(string folder, Action<FrameworkElement,string> capture)
    {
        var path = Path.Combine(folder, "faults");
        var view = SetupTestWindow(path);
        var bad = Path.Combine(path, "broken.exe");
        File.WriteAllText(bad, "Not a Windows executable");
        var failure = await CodexRuntime.Probe(true, [bad], CancellationToken.None);
        Verify(failure.Desktop && !failure.Cli && !string.IsNullOrEmpty(failure.Message), "Win32 failure isolated to CLI");
        var calls = 0;
        var fallback = await CodexRuntime.Probe(false, ["bad", "BAD", "timeout", "wrong", "valid"], CancellationToken.None, name =>
        {
            calls++;
            return name switch
            {
                "bad" => throw new Win32Exception(5),
                "timeout" => Task.FromResult((-1, "")),
                "wrong" => Task.FromResult((0, "unrelated app")),
                _ => Task.FromResult((0, "codex-cli 0.178.0-alpha.5\r\n"))
            };
        });
        Verify(calls == 4 && fallback.Executable == "valid" && fallback.Cli && fallback.Message == null, "skip invalid and duplicate CLI paths");
        var usable = await CodexRuntime.Probe(true, ["incompatible", "working"], CancellationToken.None,
            name => name == "incompatible" ? throw new Win32Exception(216) : Task.FromResult((0, "codex-cli 0.177.4")));
        Verify(usable.Executable == "working" && usable.Desktop &&
            CodexContinuation.QueueCommand(usable.Executable, path, Guid.NewGuid(), "Continue").FileName == "working",
            "Win32 216 falls through to the validated CLI for chat continuation too");
        Verify(DescribeBrowserLoginError(new Win32Exception(216)).Contains("216")
            && !DescribeBrowserLoginError(new IOException("private file")).Contains("private file")
            && BrowserSignIn.ResponseError(2, false, "address already in use").Contains("Порт")
            && !BrowserSignIn.ResponseError(2, false, "unrelated").Contains("Порт"), "safe and specific login errors");
        var pending = new TaskCompletionSource<CodexRuntime.Status>();
        view.cliTest = new(path, _ => pending.Task, _ => throw new InvalidOperationException("unexpected copy"));
        try
        {
            view.Show();
            Click(view.RuntimeButton);
            Verify(!view.RuntimeRefreshButton.IsEnabled && !view.MainArea.IsEnabled, "busy setup");
            Click(view.RuntimeCloseButton);
            Verify(view.MainArea.IsEnabled, "close pending setup");
            view.cliTest = view.cliTest with { Probe = _ => Task.FromResult(failure) };
            Click(view.RuntimeButton);
            pending.SetResult(fallback);
            await view.Dispatcher.InvokeAsync(() => view.UpdateLayout());
            Verify(view.DesktopReady.IsVisible && !view.CliReady.IsVisible && view.InstallCliButton.IsEnabled
                && view.RuntimeStatus.Text == failure.Message && view.RuntimeRefreshButton.IsEnabled,
                "failed CLI leaves Desktop, retry and install visible after stale result");
            capture(view, Path.Combine(folder, "setup-unavailable-ru.png"));
            var missing = await CodexRuntime.Probe(false, [], CancellationToken.None);
            view.cliTest = view.cliTest with { Probe = _ => Task.FromResult(missing) };
            Click(view.RuntimeRefreshButton);
            Verify(view.InstallCliButton.IsVisible && view.InstallDesktopButton.IsVisible, "neither installed");
            view.cliTest = view.cliTest with { Probe = _ => Task.FromResult(fallback) };
            Click(view.RuntimeRefreshButton);
            Verify(view.CliReady.IsVisible && view.InstallDesktopButton.IsVisible, "recheck after CLI installed");
            Click(view.RuntimeCloseButton);
            Click(view.AddAccountButton);
            view.cliTest = view.cliTest with { Probe = _ => Task.FromResult(failure) };
            Click(view.CopyLoginLinkButton);
            Verify(view.ImportStatus.Text == failure.Message + Environment.NewLine + L.T("Настройки → Установка Codex & CLI")
                && view.CopyLoginLinkButton.IsEnabled, "link failure with retry");
            view.UpdateLayout();
            capture(view, Path.Combine(folder, "link-unavailable-ru.png"));
            view.cliTest = view.cliTest with { Probe = _ => Task.FromResult(missing) };
            Click(view.CopyLoginLinkButton);
            Verify(view.ImportStatus.Text == CodexRuntime.MissingInstaller, "no installer");
            Click(view.CloseImportButton);
            view.store.SetLanguage("en");
            view.ApplyLanguage();
            var englishFailure = await CodexRuntime.Probe(true, [bad], CancellationToken.None);
            view.cliTest = view.cliTest with { Probe = _ => Task.FromResult(englishFailure) };
            Click(view.AddAccountButton);
            Click(view.CopyLoginLinkButton);
            Verify(view.ImportStatus.Text.EndsWith(Environment.NewLine + "Settings → Codex & CLI setup")
                && !view.ImportStatus.Text.Any(ch => ch >= 'А' && ch <= 'я'), "translated setup path stays on its own line");
            view.UpdateLayout();
            capture(view, Path.Combine(folder, "link-unavailable-en.png"));
            Click(view.CloseImportButton);
            view.store.SetLanguage("ru");
            view.ApplyLanguage();
        }
        finally { view.Close(); }
    }

    internal static async Task VerifyPortable(string folder)
    {
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        var root = Path.Combine(path, "чистая установка", "runtime");
        var progress = new Progress<string>();
        Verify(!RetryStartup(new IOException(), true, default)
            && !RetryStartup(new InvalidDataException(), false, default)
            && !RetryStartup(new Win32Exception(5), false, default)
            && RetryStartup(new Win32Exception(216), false, default), "retry only before prompt and not on access denial");
        try
        {
            await PortableCli.Ensure(root, progress, default, (s,t) => { s.SetLength(200440535); return Task.CompletedTask; });
            throw new InvalidOperationException("Accepted invalid archive");
        }
        catch (InvalidDataException ex) { Verify(ex.Message.Contains(L.T("Архив CLI не прошёл проверку. Повторите загрузку.")), "invalid hash"); }
        using var cancel = new CancellationTokenSource();
        try
        {
            await PortableCli.Ensure(root, progress, cancel.Token, (s,t) => { cancel.Cancel(); return Task.FromCanceled(t); });
            throw new InvalidOperationException("Ignored cancellation");
        }
        catch (OperationCanceledException) { }
        Verify(!Directory.EnumerateFiles(root).Any(), "failed and cancelled installs leave no partial file");
        var view = SetupTestWindow(path);
        var copied = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int checks = 0, links = 0;
        var home = Path.Combine(path, "empty home");
        view.cliTest = new(home, _ => Task.FromResult(++checks == 1
            ? new CodexRuntime.Status(false, true, "broken", Path.Combine(path, "vanished.exe"))
            : new CodexRuntime.Status(false, false, "missing")),
            link => { links++; copied.TrySetResult(BrowserSignIn.IsOpenAiLoginUrl(link)); }, root);
        try
        {
            view.Show();
            Click(view.AddAccountButton);
            Click(view.CopyLoginLinkButton);
            var task = view.loginTask!;
            var done = await Task.WhenAny(copied.Task, task, Task.Delay(TimeSpan.FromMinutes(9)));
            if (done != copied.Task) throw new InvalidOperationException("Portable setup: " + view.ImportStatus.Text);
            Verify(await copied.Task && checks == 2 && links == 1, "failed launch recovered with one validated link");
            Click(view.CloseImportButton);
            await task.WaitAsync(TimeSpan.FromSeconds(9));
            var cached = await PortableCli.Ensure(root, progress, default, (_,_) => throw new InvalidOperationException("duplicate download"));
            var cli = await CodexRuntime.Probe(false, [cached], default);
            Verify(cli.Cli && !File.Exists(Path.Combine(home, "auth.json")) && !File.Exists(view.store.ActivePath)
                && view.store.Profiles.Count == 0, "CLI ready, sign-in left untouched");
            File.WriteAllText(Path.Combine(folder, "portable-result.json"), JsonSerializer.Serialize(new
                { Pass = true, cli.Version, Prompts = links, FreshInstall = true, Cached = true, Cancelled = true, BadHashRejected = true }));
        }
        finally { view.Close(); }
    }

    internal static async Task VerifyEmptyInstall(string folder)
    {
        var view = SetupTestWindow(Path.Combine(folder, Guid.NewGuid().ToString("N")));
        view.cliTest = new(folder, token => CodexRuntime.Check(token), _ => throw new InvalidOperationException("unexpected prompt"));
        try
        {
            view.Show();
            view.UpdateLayout();
            Verify(view.FirstSetupButton.IsVisible && view.store.Profiles.Count == 0, "empty home offers setup");
            Click(view.FirstSetupButton);
            for (var i = 0; i < 300 && view.setupCheck != null; i++) await Task.Delay(50);
            Verify(view.InstallCliButton.IsVisible && view.InstallDesktopButton.IsVisible && view.RuntimeRefreshButton.IsEnabled
                && view.CliStatus.Text == L.T("Не найден"), "clean machine detects both missing components");
            Click(view.RuntimeCloseButton);
            Verify(view.MainArea.IsEnabled && !File.Exists(view.store.ActivePath), "close setup on a clean machine");
            File.WriteAllText(Path.Combine(folder, "empty-result.json"),
                JsonSerializer.Serialize(new { Pass = true, Desktop = false, Cli = false, FirstRunSetup = true }));
        }
        finally { view.Close(); }
    }

    // Opt-in check with an installed official CLI. Cancel at the validated prompt, without opening
    // a browser, touching the Windows clipboard or importing an account.
    internal static async Task VerifyLiveCli(string folder, System.Text.Json.Nodes.JsonObject sample)
    {
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        var view = SetupTestWindow(path);
        var home = Path.Combine(path, "clean home");
        var bad = Path.Combine(path, "broken.exe");
        File.WriteAllText(bad, "Not a Windows executable");
        int copies = 0, checks = 0;
        var copied = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var normal = await CodexRuntime.Check();
        Verify(normal.Cli && normal.Executable != null, "installed CLI discovery");
        view.cliTest = new(home, token =>
        {
            checks++;
            return CodexRuntime.Probe(normal.Desktop, [bad, normal.Executable!], token);
        }, link =>
        {
            copies++;
            copied.TrySetResult(BrowserSignIn.IsOpenAiLoginUrl(link));
        });
        try
        {
            view.Show();
            Click(view.RuntimeButton);
            for (var i = 0; i < 300 && view.setupCheck != null; i++) await Task.Delay(50);
            Verify(view.CliReady.IsVisible && view.CliStatus.Text == normal.Version, "setup version");
            Click(view.RuntimeCloseButton);
            Click(view.AddAccountButton);
            Verify(!view.LoginDetailsButton.IsVisible, "new sign-in never offers another card's details");
            Click(view.CloseImportButton);
            var profile = view.store.Add(sample);
            var saved = new ProfileNotes("demo@example.test", "FixturePassword", "mail@example.test",
                "FixtureMailPassword", "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ");
            view.store.SaveNotes(profile, saved);
            view.selected = profile;
            view.Render();
            Click(view.ReplaceButton);
            Click(view.CopyLoginLinkButton);
            Click(view.CopyLoginLinkButton);
            var task = view.loginTask ?? throw new InvalidOperationException("No login started");
            var done = await Task.WhenAny(copied.Task, task, Task.Delay(65000));
            Verify(done == copied.Task && await copied.Task && copies == 1 && checks == 2, "one validated link from the working CLI");
            var link = view.browserLink;
            var login = view.browserLogin;
            Click(view.LoginDetailsButton);
            view.UpdateLayout();
            Verify(view.loginDetailsOpen && view.notesProfile == profile && view.ReadNotesFields() == saved &&
                !view.MainArea.IsEnabled && !view.SaveNotesButton.IsVisible, "correct saved fields during real CLI login");
            Click(view.NotesCodeButton);
            view.UpdateLayout();
            Verify(view.NotesCodeRow.IsVisible && view.notesKey != null, "local test code is visible");
            Verify(!task.IsCompleted, "waiting for the browser during code display");
            Click(view.ReturnToLoginButton);
            Verify(view.ImportOverlay.IsVisible && !view.MainArea.IsEnabled && view.browserLogin == login &&
                login != null && !login.IsCancellationRequested && view.browserLink == link && view.ReadNotesFields().IsEmpty &&
                view.notesKey == null && !task.IsCompleted && checks == 2 && copies == 1, "same prompt survives notes");
            Click(view.CopyLoginLinkButton);
            Verify(view.browserLink == link && copies == 2 && checks == 2 && view.loginTask == task, "recopy the same address");
            Click(view.CloseImportButton);
            await task.WaitAsync(TimeSpan.FromSeconds(8));
            Verify(view.browserLogin == null && view.browserLink == null && view.store.Profiles.Count == 1
                && ProfileStore.OpenNotes(profile) == saved && !File.Exists(Path.Combine(home, "auth.json"))
                && !File.Exists(view.store.ActivePath), "cancel before sign-in");
            File.WriteAllText(Path.Combine(folder, "cli-result.json"), JsonSerializer.Serialize(new
            { Pass = true, Version = normal.Version, normal.Desktop, Prompts = checks - 1, Copies = copies,
                NotesRoundTrip = true, Recovered = true, Cancelled = true,
                PackageDiscovery = Path.GetFileName(normal.Executable) == "codex-x86_64-pc-windows-msvc.exe" }));
        }
        finally
        {
            view.browserLogin?.Cancel();
            view.Close();
        }
    }
}
