using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace SwitcherTool;

public partial class MainWindow
{
    private bool exitFromTray;
    private Forms.NotifyIcon? tray;

    private void AttachTray()
    {
        var resource = Application.GetResourceStream(new Uri("SwitcherTool.ico", UriKind.Relative));
        using var stream = resource.Stream;
        using var source = new Icon(stream);
        var icon = (Icon)source.Clone();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(L.T("Открыть Switcher Tool"), null, (_, _) => Dispatcher.InvokeAsync(RestoreFromTray));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(L.T("Выйти из Switcher Tool"), null, (_, _) => Dispatcher.InvokeAsync(QuitFromTray));
        menu.Opening += (_, _) =>
        {
            menu.Items[0].Text = L.T("Открыть Switcher Tool");
            menu.Items[2].Text = L.T("Выйти из Switcher Tool");
        };

        tray = new Forms.NotifyIcon
        {
            Icon = icon,
            Text = "Switcher Tool",
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.MouseDoubleClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left) Dispatcher.InvokeAsync(RestoreFromTray);
        };
        Closed += (_, _) =>
        {
            tray.Dispose();
            tray = null;
            menu.Dispose();
            icon.Dispose();
        };
    }

    private void HideToTray()
    {
        SettingsOpen = false;
        if (!setupRunning && RuntimeOverlay.Visibility == Visibility.Visible) HideRuntimeSetup();
        DismissNotes();
        StopWheelScroll();
        Hide();
    }

    internal void RestoreFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void QuitFromTray()
    {
        if (busy || importing || resumeSending)
        {
            RestoreFromTray();
            Status(L.T("Идёт проверка профилей…"));
            return;
        }
        exitFromTray = true;
        Close();
    }
}
