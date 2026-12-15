using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SwitcherTool;
public partial class MainWindow
{
    private void AttachDisplayScaling()
    {
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource source)
                source.AddHook((IntPtr window, int message, IntPtr wparam, IntPtr lparam, ref bool handled) =>
                {
                    if (message is 0x02E0 or 0x007E)
                        Dispatcher.BeginInvoke(FitCurrentDisplay, DispatcherPriority.Background);
                    return IntPtr.Zero;
                });
        };
        Loaded += (_, _) => FitCurrentDisplay();
    }
    internal static double DisplayFit(double workWidth, double workHeight) =>
        Math.Min(1, Math.Min(Math.Max(1, workWidth - 16) / 790, Math.Max(1, workHeight - 16) / 504));

    private void FitCurrentDisplay()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var monitor = MonitorFromWindow(handle, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return;
        double dpi = GetDpiForWindow(handle); if (dpi < 48) dpi = 96;
        double factor = dpi / 96;
        var work = new Rect(info.Work.Left / factor, info.Work.Top / factor,
            (info.Work.Right - info.Work.Left) / factor, (info.Work.Bottom - info.Work.Top) / factor);
        double scale = DisplayFit(work.Width, work.Height);
        if (scale < .999)
        {
            Frame.Width = 790; Frame.Height = 504;
            Frame.LayoutTransform = new ScaleTransform(scale, scale);
        }
        else
        {
            Frame.Width = Frame.Height = double.NaN;
            Frame.LayoutTransform = Transform.Identity;
        }
        Width = 790 * scale; Height = 504 * scale;
        Left = Math.Clamp(Left, work.Left + 8, Math.Max(work.Left + 8, work.Right - Width - 8));
        Top = Math.Clamp(Top, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - Height - 8));
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public int Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
}
