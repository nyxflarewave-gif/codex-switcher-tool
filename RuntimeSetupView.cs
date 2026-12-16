using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace SwitcherTool;

public partial class MainWindow
{
    private bool setupRunning;
    private CancellationTokenSource? setupCheck;
    private async void ShowRuntimeSetup(object sender, RoutedEventArgs e)
    {
        SettingsOpen = false;
        MainArea.IsEnabled = false;
        RuntimeOverlay.Visibility = Visibility.Visible;
        if (!preview) RuntimeCloseButton.Focus();
        await RefreshRuntime();
    }
    private async void RetrySetup(object sender, RoutedEventArgs e)
    {
        if (!setupRunning && setupCheck == null) await RefreshRuntime();
    }
    private void UpdateSetup(CodexRuntime.Status result)
    {
        RuntimeStatus.Text = result.Message ?? "";
        DesktopStatus.Text = result.Desktop ? L.T("Приложение Windows") : L.T("Не найден");
        CliStatus.Text = result.Version;
        System.Windows.Automation.AutomationProperties.SetHelpText(CliStatus, result.Message ?? result.Version);
        DesktopReady.Visibility = result.Desktop ? Visibility.Visible : Visibility.Collapsed;
        CliReady.Visibility = result.Cli ? Visibility.Visible : Visibility.Collapsed;
        InstallDesktopButton.Visibility = result.Desktop ? Visibility.Collapsed : Visibility.Visible;
        InstallCliButton.Visibility = result.Cli ? Visibility.Collapsed : Visibility.Visible;
        InstallDesktopButton.IsEnabled = !setupRunning && !result.Desktop;
        InstallCliButton.IsEnabled = !setupRunning && !result.Cli;
    }

    private async Task RefreshRuntime(string? installError = null, bool desktop = false)
    {
        setupCheck?.Cancel();
        using var check = setupCheck = new CancellationTokenSource();
        RuntimeRefreshButton.IsEnabled = InstallCliButton.IsEnabled = InstallDesktopButton.IsEnabled = false;
        DesktopStatus.Text = CliStatus.Text = L.T("Проверяю установку…");
        DesktopReady.Visibility = CliReady.Visibility = Visibility.Collapsed;
        RuntimeStatus.Text = "";
        try
        {
            var result = preview && cliTest == null ? new CodexRuntime.Status(true, false, L.T("Не найден"))
                : await CheckRuntime(check.Token);
            if (check.IsCancellationRequested) return;
            UpdateSetup(result);
            if (installError != null && !(desktop ? result.Desktop : result.Cli))
                RuntimeStatus.Text = installError;
            else if (!preview && !result.Desktop && !CodexRuntime.HasInstaller && result.Message == null)
                RuntimeStatus.Text = L.T("WinGet недоступен. Используйте инструкцию ниже.");
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            if (check.IsCancellationRequested) return;
            UpdateSetup(new(false, false, L.T("Недоступен"), Message: L.T("Не удалось проверить установку.")));
            DesktopStatus.Text = L.T("Недоступен");
        }
        finally
        {
            if (setupCheck == check)
            {
                setupCheck = null;
                RuntimeRefreshButton.IsEnabled = true;
            }
        }
    }
    private async void InstallRuntime(object sender, RoutedEventArgs e)
    {
        if (preview || setupRunning || busy) return;
        bool desktop = ReferenceEquals(sender, InstallDesktopButton);
        if (desktop && !CodexRuntime.HasInstaller)
        {
            RuntimeStatus.Text = L.T("WinGet недоступен. Используйте инструкцию ниже.");
            return;
        }
        if (desktop && MessageBox.Show(this, L.T("Установить Codex через WinGet и принять условия пакета и источника?"), "Switcher Tool", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        setupRunning = true; busy = true; UpdateControls();
        InstallCliButton.IsEnabled = InstallDesktopButton.IsEnabled = false;
        RuntimeRefreshButton.IsEnabled = RuntimeCloseButton.IsEnabled = false;
        RuntimeStatus.Text = L.T("Устанавливаю…");
        string? installError = null;
        try
        {
            if (!desktop)
            {
                var progress = new Progress<string>(text => { if (setupRunning) RuntimeStatus.Text = text; });
                var result = await CodexRuntime.EnsureCli(text => RuntimeStatus.Text = text, CancellationToken.None,
                    () => CheckRuntime(CancellationToken.None), async () =>
                    {
                        await Task.Run(() => PortableCli.Ensure(PortableCli.Root, progress, CancellationToken.None));
                        return true;
                    });
                if (!result.Cli) installError = result.Message;
            }
            else if (!await Task.Run(CodexRuntime.InstallDesktop))
                installError = L.T("Проверьте установку по инструкции.");
            else
                installError = L.T("Установка завершена. Повторите проверку через минуту.");
        }
        catch (InvalidDataException ex) { installError = ex.Message; }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or InvalidOperationException)
        { installError = L.T("Не удалось запустить WinGet. Используйте инструкцию ниже."); }
        finally
        {
            setupRunning = false; busy = false; RuntimeCloseButton.IsEnabled = true; UpdateControls();
            await RefreshRuntime(installError, desktop);
        }
    }
    private void OpenRuntimeGuide(object sender, RoutedEventArgs e)
    {
        if (preview) return;
        try { Process.Start(new ProcessStartInfo(CodexRuntime.Guide) { UseShellExecute = true })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { RuntimeStatus.Text = L.T("Не удалось открыть инструкцию."); }
    }
    private void CloseRuntimeSetup(object sender, RoutedEventArgs e)
    {
        if (setupRunning) return;
        HideRuntimeSetup();
    }
    private void HideRuntimeSetup()
    {
        setupCheck?.Cancel();
        RuntimeOverlay.Visibility = Visibility.Collapsed;
        MainArea.IsEnabled = true;
        if (!preview) SettingsButton.Focus();
    }
    private void RuntimeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        CloseRuntimeSetup(sender, e); e.Handled = true;
    }
}
