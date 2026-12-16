using System.IO;
using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;

namespace SwitcherTool;

public partial class MainWindow
{
    private CancellationTokenSource? browserLogin;
    private Guid? completedLogin;
    private string? browserLink;

    private bool copyRequested;
    private bool deviceLoginActive;
    private Task? loginTask;

    private async void StartBrowserLogin(object sender, RoutedEventArgs e) =>
        await (loginTask = BeginBrowserLogin(copyFirst: false, useDeviceCode: false));

    private async void StartDeviceLogin(object sender, RoutedEventArgs e)
    {
        if (deviceLoginActive) return;
        if (browserLogin is not null)
        {
            browserLogin.Cancel();
            if (loginTask is not null) await loginTask;
        }
        if (ImportOverlay.Visibility == Visibility.Visible)
            await (loginTask = BeginBrowserLogin(copyFirst: false, useDeviceCode: true));
    }

    private async void CopyBrowserLoginLink(object sender, RoutedEventArgs e)
    {
        if (browserLogin != null)
        {
            copyRequested = true;
            if (browserLink is { } address) CopyLoginAddress(address);
            else ImportStatus.Text = L.T("Готовлю ссылку…");
            return;
        }
        await (loginTask = BeginBrowserLogin(copyFirst: true, useDeviceCode: false));
    }

    private async Task BeginBrowserLogin(bool copyFirst, bool useDeviceCode)
    {
        if ((preview && cliTest == null) || importing || busy || browserLogin is not null) return;

        Guid? started = null;
        using var session = new CancellationTokenSource();
        browserLogin = session;
        browserLink = null;
        copyRequested = copyFirst;
        deviceLoginActive = useDeviceCode;
        HideDevicePrompt();
        DeviceLoginButton.IsEnabled = !useDeviceCode && completedLogin is null;
        var target = replacement;
        BrowserLoginButton.IsEnabled = false;
        CopyLoginLinkButton.IsEnabled = completedLogin is null;
        try
        {
            if (completedLogin is null)
            {
                ImportStatus.Text = L.T("Подготавливаю вход…");
                var runtime = await CheckRuntime(session.Token);
                session.Token.ThrowIfCancellationRequested();
                if (!runtime.Cli)
                {
                    if (runtime.Message is { } problem)
                    {
                        ImportStatus.Text = problem + Environment.NewLine + L.T("Настройки → Установка Codex & CLI");
                        return;
                    }
                    if (preview || !CodexRuntime.HasInstaller)
                    {
                        ImportStatus.Text = CodexRuntime.MissingInstaller;
                        return;
                    }
                    if (MessageBox.Show(this, L.T("Установить Codex CLI через WinGet и принять условия пакета и источника?"),
                            "Switcher Tool", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    {
                        ImportStatus.Text = L.T("Установка отменена.");
                        return;
                    }
                    runtime = await CodexRuntime.EnsureCli(status => ImportStatus.Text = status, session.Token,
                        () => CheckRuntime(session.Token), () => Task.Run(() => CodexRuntime.Install(false)));
                    session.Token.ThrowIfCancellationRequested();
                }
                if (runtime.Executable is not { } executable)
                {
                    ImportStatus.Text = runtime.Message ?? L.T("Настройки → Установка Codex & CLI");
                    return;
                }
                ImportStatus.Text = useDeviceCode ? L.T("Запрашиваю код…") : L.T("Готовлю ссылку…");
                var attempt = Guid.NewGuid();
                if (cliTest == null) started = attempt;
                var prompts = new Progress<SignInPrompt>(prompt =>
                {
                    if (browserLogin != session || session.IsCancellationRequested) return;
                    browserLink = prompt.Address;
                    CopyLoginLinkButton.IsEnabled = true;
                    if (prompt.DeviceCode is not null)
                    {
                        ShowDevicePrompt(prompt);
                        ImportStatus.Text = L.T("Введите код на странице OpenAI.");
                        if (copyRequested) CopyLoginAddress(prompt.Address);
                    }
                    else if (copyRequested) CopyLoginAddress(prompt.Address);
                    else OpenLoginAddress(prompt.Address);
                });
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                deadline.CancelAfter(TimeSpan.FromMinutes(10));
                try
                {
                    var folder = cliTest?.Directory ?? Path.GetDirectoryName(BrowserSignIn.ResultFile(attempt))!;
                    await BrowserSignIn.RunInDirectory(folder, useDeviceCode, prompts, deadline.Token, executable: executable);
                    if (cliTest != null) return;
                }
                catch (OperationCanceledException) when (!session.IsCancellationRequested)
                { throw new InvalidDataException(L.T("Ссылка истекла. Запросите новую.")); }
                session.Token.ThrowIfCancellationRequested();
                completedLogin = attempt;
            }
            browserLink = null;
            HideDevicePrompt();
            CopyLoginLinkButton.IsEnabled = false;
            DeviceLoginButton.IsEnabled = false;
            ImportStatus.Text = L.T("Проверяю вход и лимиты…");
            await ApplyBrowserLogin(completedLogin.Value, target, session.Token);
            completedLogin = null;
            HideImport();
            Render();
            Status(L.F("Профиль №{0} сохранён", store.Position(selected!)), true);
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested) { }
        catch (Exception error) when (IsBrowserLoginError(error))
        {
            if (!session.IsCancellationRequested)
            {
                ImportStatus.Text = DescribeBrowserLoginError(error);
                if (error is InvalidDataException && completedLogin is { } invalid)
                {
                    BrowserSignIn.Discard(invalid);
                    completedLogin = null;
                }
            }
        }
        finally
        {
            if (started is { } id && completedLogin != id) BrowserSignIn.Discard(id);
            browserLogin = null;
            browserLink = null;
            deviceLoginActive = false;
            HideDevicePrompt();
            DeviceLoginButton.IsEnabled = completedLogin is null;
            BrowserLoginButton.Content = completedLogin is null ? L.T("Войти через Codex") : L.T("Повторить сохранение");
            BrowserLoginButton.IsEnabled = true;
            CopyLoginLinkButton.IsEnabled = completedLogin is null;
        }
    }

    internal void ShowDevicePreview()
    {
        ShowImport(null);
        ShowDevicePrompt(new SignInPrompt("https://auth.openai.com/codex/device", "TEST-1234"));
        ImportStatus.Text = L.T("Введите код на странице OpenAI.");
    }

    private void ShowDevicePrompt(SignInPrompt prompt)
    {
        DeviceCodeLabel.Text = prompt.DeviceCode ?? "";
        SignInMethods.Visibility = Visibility.Collapsed;
        DevicePrompt.Visibility = Visibility.Visible;
    }

    private void HideDevicePrompt()
    {
        DeviceCodeLabel.Text = "";
        DevicePrompt.Visibility = Visibility.Collapsed;
        SignInMethods.Visibility = Visibility.Visible;
    }

    private void CopyDeviceLink(object sender, RoutedEventArgs e)
    {
        if (deviceLoginActive && browserLink is { } page) CopyLoginAddress(page);
    }

    private void OpenLoginAddress(string link)
    {
        try
        {
            Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
            ImportStatus.Text = deviceLoginActive
                ? L.T("Введите код на странице OpenAI.")
                : L.T("Выберите аккаунт в браузере.");
        }
        catch (System.ComponentModel.Win32Exception)
        { ImportStatus.Text = L.T("Браузер не открылся. Нажмите «Копировать ссылку»."); }
    }

    private void CopyDeviceCode(object sender, RoutedEventArgs e)
    {
        if (!deviceLoginActive || DeviceCodeLabel.Text is not { Length: > 0 } code) return;
        try
        {
            Clipboard.SetText(code);
            ImportStatus.Text = L.T("Код скопирован. Вводите только на сайте OpenAI.");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        { ImportStatus.Text = L.T("Буфер обмена занят."); }
    }

    private void CopyLoginAddress(string link)
    {
        try
        {
            if (cliTest != null) cliTest.OnCopy(link);
            else Clipboard.SetText(link);
            ShowCopiedLinkStatus();
        }
        catch (System.Runtime.InteropServices.ExternalException)
        { ImportStatus.Text = L.T("Буфер обмена занят."); }
    }

    private void ShowCopiedLinkStatus() => ImportStatus.Text = deviceLoginActive
        ? L.T("Ссылка скопирована. Откройте её и введите код.")
        : L.T("Ссылка скопирована — откройте её в браузере и войдите в аккаунт.");

    internal async Task ResumeBrowserLogin(Guid attempt)
    {
        if (busy || importing || browserLogin != null) return;
        importing = true;
        Status(L.T("Проверяю вход Codex…"));
        try
        {
            await ApplyBrowserLogin(attempt, null, CancellationToken.None);
            Render();
            Status(L.F("Профиль №{0} сохранён", store.Position(selected!)), true);
        }
        catch (Exception error) when (IsBrowserLoginError(error))
        { Status(L.T("Вход не подтверждён"), details: DescribeBrowserLoginError(error)); }
        finally { importing = false; UpdateControls(); }
    }

    private Task ApplyBrowserLogin(Guid attempt, Profile? target, CancellationToken cancellation) =>
        ImportBrowserFile(BrowserSignIn.ResultFile(attempt), target, cancellation);

    private async Task ImportBrowserFile(string file, Profile? target, CancellationToken cancellation)
    {
        if (File.GetAttributes(Path.GetDirectoryName(file)!).HasFlag(FileAttributes.ReparsePoint)
            || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException(L.T("Файл входа должен находиться в отдельной папке Switcher Tool."));
        var raw = File.ReadAllText(file);
        var auth = AuthDocument.Read(raw);
        var info = AuthDocument.Inspect(auth);
        if (!info.Full) throw new InvalidDataException(L.T("Вход в Codex не завершён."));
        if (target != null && ProfileStore.TryInfo(target) is { } requested && requested.Identity != info.Identity)
            throw new InvalidDataException(L.T("Войдите в аккаунт этого профиля."));

        target ??= store.Profiles.FirstOrDefault(p => ProfileStore.TryInfo(p)?.Identity == info.Identity);
        if (target is not null && ProfileStore.TryInfo(target) is { } saved
            && saved.Full && !target.SignInRequired
            && saved.LastRefresh is { } previous && info.LastRefresh is { } incoming && previous > incoming)
            throw new InvalidDataException(L.T("Здесь уже сохранён более новый вход."));

        await CheckAndSaveImport(auth, target, cancellation);
        try
        {
            if (File.ReadAllText(file) == raw) File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsBrowserLoginError(Exception error) =>
        error is AuthCheckException or HttpRequestException or TaskCanceledException
            or IOException or UnauthorizedAccessException or InvalidDataException or CryptographicException
            or JsonException or FormatException or ArgumentException or System.ComponentModel.Win32Exception
            or InvalidOperationException or NotSupportedException or TimeoutException;

    private static string DescribeBrowserLoginError(Exception error) => error switch
    {
        AuthCheckException or InvalidDataException => error.Message,
        System.ComponentModel.Win32Exception native => CodexRuntime.StartError(native),
        UnauthorizedAccessException => L.T("Нет доступа к папке входа. Проверьте права на запись."),
        HttpRequestException or TaskCanceledException => L.T("Вход не подтверждён. Повторите сохранение."),
        TimeoutException => L.T("CLI не ответил. Повторите проверку."),
        JsonException or FormatException => L.T("Обновите Codex CLI и повторите проверку."),
        IOException => L.T("Не удалось завершить вход. Проверьте CLI и доступ к папке входа."),
        _ => L.T("Проверьте Codex CLI в настройках и повторите вход.")
    };
}
