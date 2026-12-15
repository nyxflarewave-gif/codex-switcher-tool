using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SwitcherTool;

internal static class WindowActivation
{
    internal static readonly string PipeName = $"SwitcherTool.ShowWindow.{Process.GetCurrentProcess().SessionId}";
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private const byte ShowWindow = 1;

    internal static async Task Signal(string pipeName)
    {
        using var request = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, Options);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await request.ConnectAsync(timeout.Token);
            // A launch from Explorer can pass its foreground permission to the existing instance.
            if (GetNamedPipeServerProcessId(request.SafePipeHandle, out uint pid))
                AllowSetForegroundWindow(pid);
            await request.WriteAsync(new byte[] { ShowWindow }, timeout.Token);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            // The first instance may be shutting down or running an older build.
        }
    }

    internal static async Task Listen(string pipeName, Action show, CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, Options);
                await server.WaitForConnectionAsync(stopping);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                var request = new byte[1];
                if (await server.ReadAsync(request, timeout.Token) == 1 && request[0] == ShowWindow)
                    show();
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                if (stopping.IsCancellationRequested) return;
                await Task.Delay(150);
            }
        }
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
