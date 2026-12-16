using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace SwitcherTool;

internal enum CodexRestartResult { NeedsClose, Restarted, NeedsLaunch }
internal enum CodexExitBlocker { None, Desktop, Cli, BackgroundServer, Unknown }
internal enum DesktopQuitResult { Exited, WaitingForExit, NotSent }

internal static class CodexDesktopRestart
{
    internal const string AppId = "OpenAI.Codex_2p2nqsd0c76g0!App";
    private static readonly Guid ActivationClass = new("45BA127D-10A8-46EA-8AB7-56EA9078943C");
    private static readonly Dictionary<int, long> ownedWorkers = new();
    internal readonly record struct ProcessNode(int Id, int ParentId, long Started, bool Desktop, bool Worker,
        string? AppDirectory = null, bool Relay = false);
    internal readonly record struct ProcessWait(int Id, int ParentId, CodexExitBlocker Role);
    internal static ProcessWait[] LastProcessWait { get; private set; } = [];

    // Resolve the complete verified worker graph, independent of OS enumeration order.
    // Comparing creation times prevents a reused parent PID from claiming an unrelated CLI.
    internal static HashSet<int> ResolveDesktop(IReadOnlyCollection<ProcessNode> nodes, IReadOnlyDictionary<int, long> known)
    {
        var owned = nodes.Where(n => n.Desktop || n.Worker && known.TryGetValue(n.Id, out var start) && start == n.Started)
            .Select(n => n.Id).ToHashSet();
        var byId = nodes.ToDictionary(n => n.Id);
        bool changed;
        do
        {
            changed = false;
            foreach (var node in nodes)
                if ((node.Worker || node.Relay) && !owned.Contains(node.Id) && owned.Contains(node.ParentId)
                    && byId.TryGetValue(node.ParentId, out var parent) && parent.Started <= node.Started
                    && (!node.Relay || parent.Worker)
                    && string.Equals(parent.AppDirectory, node.AppDirectory, StringComparison.OrdinalIgnoreCase))
                    changed |= owned.Add(node.Id);
        } while (changed);
        // A relay establishes ancestry only. It must never be closed as a desktop process.
        foreach (var node in nodes) if (node.Relay) owned.Remove(node.Id);
        return owned;
    }

    public static Task<CodexRestartResult> Switch(Action selectProfile, Action opening)
        => Switch(selectProfile, opening,
            CloseForSwitch,
            OpenDesktop);

    internal static Task<bool> CloseForSwitch() => EnsureClosed(RequestClose, ForceClose);

    internal static async Task<DesktopQuitResult> RequestAutomaticQuit(DateTimeOffset observedAt)
    {
        var original = FindDesktop();
        try
        {
            if (original.Count == 0) return DesktopQuitResult.Exited;
            if (original.Any(process => IsDesktopExecutable(process.MainModule?.FileName)
                    && process.StartTime.ToUniversalTime() > observedAt.UtcDateTime))
                return DesktopQuitResult.NotSent;
            var window = original.FirstOrDefault(process => process.MainWindowHandle != IntPtr.Zero);
            if (window is not null)
            {
                var handle = window.MainWindowHandle;
                bool sent = await TrySendQuitWhenReady(() =>
                {
                    if (window.HasExited) return true;
                    if (window.MainWindowHandle != handle) return false;
                    if (IsIconic(handle)) ShowWindowAsync(handle, 9);
                    if (GetForegroundWindow() != handle) SetForegroundWindow(handle);
                    GetWindowThreadProcessId(handle, out var owner);
                    return owner == window.Id && SendQuitShortcut(handle);
                });
                if (sent && await WaitForDesktopExit(TimeSpan.FromSeconds(5))) return DesktopQuitResult.Exited;
            }
            // Only the processes present before the request can be closed by this attempt.
            foreach (var process in original)
            {
                try { if (!process.HasExited) process.CloseMainWindow(); }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
            }
            if (await WaitForDesktopExit(TimeSpan.FromSeconds(3))) return DesktopQuitResult.Exited;
            foreach (var process in original)
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
            }
            return await WaitForDesktopExit(TimeSpan.FromSeconds(3))
                ? DesktopQuitResult.Exited : DesktopQuitResult.WaitingForExit;
        }
        catch (Exception failure) when (failure is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return IsStoppedForAutoSwitch() ? DesktopQuitResult.Exited : DesktopQuitResult.NotSent;
        }
        finally { foreach (var process in original) process.Dispose(); }
    }

    internal static async Task<bool> TrySendQuitWhenReady(Func<bool> trySend, int attempts = 20)
    {
        for (int attempt = 0; attempt < attempts; attempt++)
        {
            if (trySend()) return true;
            if (attempt + 1 < attempts) await Task.Delay(50);
        }
        return false;
    }

    internal static async Task<CodexRestartResult> Switch(Action selectProfile, Action opening,
        Func<Task<bool>> close, Func<Task<bool>> open)
    {
        if (!await close()) return CodexRestartResult.NeedsClose;
        try { selectProfile(); }
        catch
        {
            await open();
            throw;
        }
        opening();
        return await open() ? CodexRestartResult.Restarted : CodexRestartResult.NeedsLaunch;
    }

    internal static async Task<bool> EnsureClosed(Func<Task<bool>> requestClose, Func<Task<bool>> forceClose)
        => await requestClose() || await forceClose();

    internal static async Task<bool> RequestClose()
    {
        var processes = FindDesktop();
        try
        {
            if (processes.Count == 0) return true;
            // Closing a window may only hide Electron in its tray. Prefer the actual Quit command.
            if (TryRequestQuit() && await WaitForDesktopExit(TimeSpan.FromSeconds(2))) return true;
            foreach (var process in processes)
            {
                try { process.CloseMainWindow(); }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
            }
            return await WaitForDesktopExit(TimeSpan.FromSeconds(1));
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private static async Task<bool> ForceClose()
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        do
        {
            var processes = FindDesktop();
            if (processes.Count == 0) return true;
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        // Operate only on verified desktop executables. A process tree can include independent tools.
                        if (!process.HasExited) process.Kill();
                    }
                    catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
                }
            }
            finally { foreach (var process in processes) process.Dispose(); }
            await Task.Delay(200);
        }
        while (DateTimeOffset.UtcNow < deadline);
        return await WaitForDesktopExit(TimeSpan.FromMilliseconds(350));
    }

    private static async Task<bool> WaitForDesktopExit(TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        do
        {
            var processes = FindDesktop();
            if (processes.Count == 0) return true;
            foreach (var process in processes) process.Dispose();
            await Task.Delay(150);
        }
        while (DateTimeOffset.UtcNow < deadline);
        return false;
    }

    private static List<Process> FindDesktop()
    {
        lock (ownedWorkers) return FindDesktopCore();
    }

    private static List<Process> FindDesktopCore()
    {
        using var own = Process.GetCurrentProcess();
        int session = own.SessionId;
        var results = new List<Process>();
        var nodes = new List<ProcessNode>();
        foreach (var name in new[] { "ChatGPT", "Codex" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                bool keep = false;
                try
                {
                    if (process.SessionId == session && process.MainModule?.FileName is { } path && IsDesktopExecutable(path))
                    {
                        nodes.Add(new ProcessNode(process.Id, 0, process.StartTime.ToUniversalTime().Ticks, true, false, Path.GetDirectoryName(path)));
                        results.Add(process);
                        keep = true;
                    }
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException) { }
                finally { if (!keep) process.Dispose(); }
            }
        }
        // A packaged app-server can outlive its Electron parent after forced exit.
        // Track only its verified children, leaving independent CLI sessions and project tools alone.
        var workers = new List<Process>();
        foreach (var worker in Process.GetProcessesByName("codex"))
        {
            bool keep = false;
            try
            {
                if (worker.SessionId != session || worker.MainModule?.FileName is not { } path || !IsPackagedWorkerExecutable(path)) continue;
                var started = worker.StartTime.ToUniversalTime().Ticks;
                nodes.Add(new ProcessNode(worker.Id, ParentId(worker), started, false, true,
                    Path.GetDirectoryName(Path.GetDirectoryName(path))));
                workers.Add(worker);
                keep = true;
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException) { }
            finally { if (!keep) worker.Dispose(); }
        }
        // The packaged computer-use host can start another local app-server.
        // Only inspect missing direct parents, never arbitrary Node processes.
        var ids = nodes.Select(n => n.Id).ToHashSet();
        var missing = nodes.Where(n => n.Worker && n.ParentId > 0 && !ids.Contains(n.ParentId))
            .Select(n => n.ParentId).Distinct().ToArray();
        foreach (int id in missing)
        {
            try
            {
                using var relay = Process.GetProcessById(id);
                if (relay.SessionId != session || relay.MainModule?.FileName is not { } relayPath
                    || RelayAppDirectory(relayPath) is not { } app) continue;
                nodes.Add(new ProcessNode(id, ParentId(relay), relay.StartTime.ToUniversalTime().Ticks,
                    false, false, app, Relay: true));
            }
            catch (Exception e) when (e is ArgumentException or Win32Exception or InvalidOperationException or NotSupportedException) { }
        }
        var owned = ResolveDesktop(nodes, ownedWorkers);
        foreach (var worker in workers)
        {
            if (owned.Contains(worker.Id))
            {
                ownedWorkers[worker.Id] = nodes.First(n => n.Id == worker.Id).Started;
                results.Add(worker);
            }
            else worker.Dispose();
        }
        var alive = results.Select(process => process.Id).ToHashSet();
        foreach (var id in ownedWorkers.Keys.Where(id => !alive.Contains(id)).ToArray()) ownedWorkers.Remove(id);
        return results;
    }

    private static int ParentId(Process process) => NtQueryInformationProcess(process.Handle, 0, out var basic,
        Marshal.SizeOf<ProcessBasicInformation>(), out _) == 0 ? (int)basic.ParentId : 0;

    internal static bool IsOwnedDesktopWorker(int id)
    {
        var desktop = FindDesktop();
        try { return desktop.Any(process => process.Id == id && !process.HasExited); }
        finally { foreach (var process in desktop) process.Dispose(); }
    }

    internal static string? RelayAppDirectory(string? path)
    {
        if (path is null || !Path.IsPathFullyQualified(path)) return null;
        const string suffix = @"\resources\cua_node\bin\node_repl.exe";
        if (!path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return null;
        var app = path[..^suffix.Length];
        return IsDesktopExecutable(Path.Combine(app, "ChatGPT.exe")) ? app : null;
    }

    internal static bool IsPackagedWorkerExecutable(string? path) => path is not null
        && string.Equals(Path.GetFileName(path), "codex.exe", StringComparison.OrdinalIgnoreCase)
        && string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "resources", StringComparison.OrdinalIgnoreCase)
        && IsDesktopExecutable(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path))!, "ChatGPT.exe"));

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessBasicInformation
    {
        public IntPtr Reserved1, Peb, Reserved2, Reserved3, ProcessId, ParentId;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int informationClass,
        out ProcessBasicInformation information, int size, out int returnedSize);

    internal static bool IsDesktopExecutable(string? path)
    {
        if (path is null) return false;
        var app = Path.GetDirectoryName(path);
        var package = Path.GetDirectoryName(app);
        if (!string.Equals(Path.GetFileName(app), "app", StringComparison.OrdinalIgnoreCase)) return false;
        var appsRoot = Path.GetFileName(Path.GetDirectoryName(package));
        var packageName = Path.GetFileName(package);
        return string.Equals(appsRoot, "WindowsApps", StringComparison.OrdinalIgnoreCase)
            && packageName is not null && packageName.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase)
            && packageName.EndsWith("_2p2nqsd0c76g0", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(Path.GetFileName(path), "ChatGPT.exe", StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileName(path), "Codex.exe", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool TryRequestQuit(DateTimeOffset? observedAt = null)
    {
        var desktop = FindDesktop();
        try
        {
            var window = desktop.Where(process => observedAt is null || process.StartTime.ToUniversalTime() <= observedAt.Value.UtcDateTime)
                .Select(process => (process.Id, Handle: process.MainWindowHandle))
                .FirstOrDefault(item => item.Handle != IntPtr.Zero);
            if (window.Handle == IntPtr.Zero) return false;

            if (IsIconic(window.Handle)) ShowWindowAsync(window.Handle, 9);
            if (GetForegroundWindow() != window.Handle) SetForegroundWindow(window.Handle);
            GetWindowThreadProcessId(window.Handle, out var owner);
            return owner == window.Id && SendQuitShortcut(window.Handle);
        }
        catch (Exception failure) when (failure is InvalidOperationException or Win32Exception)
        {
            return false;
        }
        finally { foreach (var process in desktop) process.Dispose(); }
    }

    internal static bool SendQuitShortcut(IntPtr window)
    {
        const ushort control = 0x11;
        const ushort q = 0x51;
        const uint keyUp = 2;
        if (window == IntPtr.Zero || GetForegroundWindow() != window
            || GetAsyncKeyState(0x10) < 0 || GetAsyncKeyState(control) < 0 || GetAsyncKeyState(0x12) < 0
            || GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0 || GetAsyncKeyState(q) < 0)
            return false;

        // Ctrl+Q invokes the packaged app's Quit menu command. The app can decline or show a confirmation.
        Input[] keys = [Key(control), Key(q), Key(q, keyUp), Key(control, keyUp)];
        var size = Marshal.SizeOf<Input>();
        var sent = SendInput((uint)keys.Length, keys, size);
        if (sent is > 0 and < 4) SendInput(2, [Key(q, keyUp), Key(control, keyUp)], size);
        return sent >= 2;

        static Input Key(ushort key, uint flags = 0) =>
            new() { Type = 1, Data = new InputData { Keyboard = new KeyboardInput { VirtualKey = key, Flags = flags } } };
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputData Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        [FieldOffset(0)] public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey, ScanCode;
        public uint Flags, Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint MouseData, Flags, Time;
        public UIntPtr ExtraInfo;
    }

    internal static bool IsDesktopStopped() => IsStoppedForAutoSwitch();

    internal static bool IsStoppedForAutoSwitch()
    {
        // CLI workers and other sessions must not hold an otherwise completed desktop restart open.
        var processes = FindDesktop();
        try
        {
            return processes.All(process => process.HasExited);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return false;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    internal static CodexExitBlocker ExitBlocker()
    {
        LastProcessWait = [];
        using var own = Process.GetCurrentProcess();
        var home = CodexLocation.Home;
        var desktop = FindDesktop();
        var processes = Process.GetProcessesByName("codex");
        try
        {
            var runningDesktop = desktop.Where(process => !process.HasExited).Select(process => process.Id).ToHashSet();
            foreach (var process in processes)
            {
                try
                {
                if (process.HasExited || process.SessionId != own.SessionId) continue;
                if (runningDesktop.Contains(process.Id)) continue;
                var path = process.MainModule?.FileName;
                if (IsPackagedWorkerExecutable(path))
                {
                    // A desktop child can start after FindDesktop captured its worker list.
                    var refreshed = FindDesktop();
                    try
                    {
                        if (refreshed.Any(item => !item.HasExited && item.Id == process.Id))
                        {
                            runningDesktop.Add(process.Id);
                            continue;
                        }
                    }
                    finally { foreach (var item in refreshed) item.Dispose(); }
                }
                var role = IsManagedServerExecutable(path, home) ? CodexExitBlocker.BackgroundServer
                    : path is null ? CodexExitBlocker.Unknown : CodexExitBlocker.Cli;
                LastProcessWait = [new(process.Id, ParentId(process), role)];
                return role;
                }
                catch (InvalidOperationException) when (process.HasExited) { }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                    LastProcessWait = [new(process.Id, 0, CodexExitBlocker.Unknown)];
                    return CodexExitBlocker.Unknown;
                }
            }
            return runningDesktop.Count > 0 ? CodexExitBlocker.Desktop : CodexExitBlocker.None;
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return CodexExitBlocker.Unknown;
        }
        finally
        {
            foreach (var process in desktop) process.Dispose();
            foreach (var process in processes) process.Dispose();
        }
    }

    internal static bool IsManagedServerExecutable(string? path, string codexHome)
    {
        if (path is null) return false;
        var executable = Path.GetRelativePath(Path.Combine(codexHome, "packages", "app-server-daemon", "releases"), path);
        var parts = executable.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Length == 3 && parts[0] is not ("." or "..")
            && string.Equals(parts[1], "bin", StringComparison.OrdinalIgnoreCase)
            && string.Equals(parts[2], "codex.exe", StringComparison.OrdinalIgnoreCase);
    }

    internal static Task<bool> OpenDesktop() =>
        EnsureDesktopOpen(OpenDesktopOnce, () => RequestAutomaticQuit(DateTimeOffset.UtcNow));

    // A cold start must never retry by terminating an unrelated or slow-starting app.
    internal static async Task<bool> StartClosedDesktop()
    {
        if (!InstalledCodex.HasDesktop()) return false;
        try { return await OpenDesktopOnce(); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException
            or IOException or UnauthorizedAccessException or COMException) { return false; }
    }

    internal static async Task<bool> EnsureDesktopOpen(Func<Task<bool>> open, Func<Task<DesktopQuitResult>> close)
    {
        if (await open()) return true;
        if (await close() != DesktopQuitResult.Exited) return false;
        return await open();
    }

    private static async Task<bool> OpenDesktopOnce()
    {
        if (IsStoppedForAutoSwitch() && !ActivatePackage())
        {
            try
            {
                using var launched = Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\" + AppId)
                { UseShellExecute = true });
            }
            catch (Win32Exception) { return false; }
        }

        var deadline = Environment.TickCount64 + 20_000;
        (int ProcessId, IntPtr Handle)? previous = null;
        long visibleSince = 0;
        do
        {
            var processes = FindDesktop();
            (int ProcessId, IntPtr Handle)? visible = null;
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        if (!process.HasExited && process.MainWindowHandle is var handle && handle != IntPtr.Zero)
                        {
                            visible = (process.Id, handle);
                            if (visible == previous) break;
                        }
                    }
                    catch (InvalidOperationException) { }
                }
            }
            finally { foreach (var process in processes) process.Dispose(); }
            if (HasStableWindow(visible, Environment.TickCount64, ref previous, ref visibleSince)) return true;
            await Task.Delay(250);
        }
        while (Environment.TickCount64 < deadline);
        return false;
    }

    internal static bool HasStableWindow((int ProcessId, IntPtr Handle)? visible, long tick,
        ref (int ProcessId, IntPtr Handle)? previous, ref long visibleSince)
    {
        if (visible != previous)
        {
            previous = visible;
            visibleSince = tick;
        }
        return visible is not null && tick - visibleSince >= 1_500;
    }

    private static bool ActivatePackage()
    {
        object? manager = null;
        try
        {
            var type = Type.GetTypeFromCLSID(ActivationClass, throwOnError: true)!;
            manager = Activator.CreateInstance(type);
            return manager is IActivation launch && launch.ActivateApplication(AppId, null, 0x2, out _) >= 0;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or System.Reflection.TargetInvocationException)
        { return false; }
        finally { if (manager != null && Marshal.IsComObject(manager)) Marshal.ReleaseComObject(manager); }
    }

    [ComImport]
    [Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IActivation
    {
        [PreserveSig]
        int ActivateApplication(
            [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments,
            uint options, out uint processId);
    }
}
