using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace SwitcherTool;

public partial class MainWindow
{
    private bool setupRunning;
    private async void ShowRuntimeSetup(object sender, RoutedEventArgs e)
    {
        SettingsOpen = false;
        RuntimeOverlay.Visibility = Visibility.Visible;
        if (!preview) RuntimeCloseButton.Focus();
        if (preview) { UpdateSetup(new CodexRuntime.Status(true, false, L.T("Не найден"))); return; }
        await RefreshRuntime();
    }
    private void UpdateSetup(CodexRuntime.Status result)
    {
        RuntimeStatus.Text = "";
        DesktopStatus.Text = L.T("Приложение Windows");
        CliStatus.Text = result.Cli ? result.Version : L.T("Вход через браузер");
        System.Windows.Automation.AutomationProperties.SetHelpText(CliStatus, result.Cli ? result.Version ?? "" : "");
        DesktopReady.Visibility = result.Desktop ? Visibility.Visible : Visibility.Collapsed;
        CliReady.Visibility = result.Cli ? Visibility.Visible : Visibility.Collapsed;
        InstallDesktopButton.Visibility = result.Desktop ? Visibility.Collapsed : Visibility.Visible;
        InstallCliButton.Visibility = result.Cli ? Visibility.Collapsed : Visibility.Visible;
        InstallDesktopButton.IsEnabled = !setupRunning && !result.Desktop;
        InstallCliButton.IsEnabled = !setupRunning && !result.Cli;
    }

    private async Task RefreshRuntime()
    {
        InstallCliButton.IsEnabled = InstallDesktopButton.IsEnabled = false;
        DesktopStatus.Text = CliStatus.Text = "";
        DesktopReady.Visibility = CliReady.Visibility = Visibility.Collapsed;
        RuntimeStatus.Text = L.T("Проверяю установку…");
        try
        {
            UpdateSetup(await Task.Run(CodexRuntime.Check));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { RuntimeStatus.Text = L.T("Не удалось проверить установку."); }
    }
    private async void InstallRuntime(object sender, RoutedEventArgs e)
    {
        if (preview || setupRunning || busy) return;
        bool desktop = ReferenceEquals(sender, InstallDesktopButton);
        var prompt = desktop ? L.T("Установить Codex через WinGet и принять условия пакета и источника?")
            : L.T("Установить Codex CLI через WinGet и принять условия пакета и источника?");
        if (MessageBox.Show(this, prompt, "Switcher Tool", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        setupRunning = true; busy = true; UpdateControls();
        InstallCliButton.IsEnabled = InstallDesktopButton.IsEnabled = false;
        RuntimeCloseButton.IsEnabled = false;
        RuntimeStatus.Text = L.T("Устанавливаю…");
        bool confirmed = false;
        try
        {
            confirmed = await Task.Run(() => CodexRuntime.Install(desktop));
        }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        { RuntimeStatus.Text = L.T("Откройте инструкцию по установке."); }
        finally
        {
            setupRunning = false; busy = false; RuntimeCloseButton.IsEnabled = true; UpdateControls();
            await RefreshRuntime();
            if (!confirmed) RuntimeStatus.Text = L.T("Проверьте установку по инструкции.");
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
        RuntimeOverlay.Visibility = Visibility.Collapsed;
        if (!preview) SettingsButton.Focus();
    }
    private void RuntimeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        CloseRuntimeSetup(sender, e); e.Handled = true;
    }
}
