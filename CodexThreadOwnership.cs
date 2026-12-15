using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SwitcherTool;

// Derived from Codex Switch's MIT-licensed Restart Manager structures and
// Codex Auto Resume's loaded-thread ownership rule. See THIRD-PARTY-NOTICES.md.
// This class only queries holders. It never requests shutdown or releases locks.
internal static class CodexThreadOwnership
{
    internal readonly record struct Holder(int Id, long Started);

    internal static IReadOnlyList<Holder> Holders(string path)
    {
        if (!File.Exists(path)) return [];
        Check(RmStartSession(out var session, 0, new StringBuilder(33)));
        try
        {
            Check(RmRegisterResources(session, 1, [Path.GetFullPath(path)], 0, IntPtr.Zero, 0, IntPtr.Zero));
            for (int attempt = 0; attempt < 3; attempt++)
            {
                uint count = 0;
                var result = RmGetList(session, out var needed, ref count, null, out _);
                if (result == 0 && needed == 0) return [];
                if (result != 234 || needed > 64) throw new IOException("Ownership unavailable.");
                var items = new ProcessInfo[needed]; count = needed;
                result = RmGetList(session, out _, ref count, items, out _);
                if (result == 234) continue;
                Check(result);
                return items.Take((int)count).Select(item => new Holder((int)item.Process.Id,
                    ((long)item.Process.Started.dwHighDateTime << 32) | (uint)item.Process.Started.dwLowDateTime)).ToArray();
            }
            throw new IOException("Ownership changed.");
        }
        finally { RmEndSession(session); }
    }

    internal static bool DesktopOwns(string home, Guid thread)
    {
        var holders = Holders(Path.Combine(home, "thread-writer-locks", thread.ToString() + ".lock"));
        if (holders.Count != 1) return false;
        var holder = holders[0];
        using var process = Process.GetProcessById(holder.Id);
        using var own = Process.GetCurrentProcess();
        if (process.HasExited || process.SessionId != own.SessionId
            || process.StartTime.ToUniversalTime().ToFileTimeUtc() != holder.Started
            || !CodexDesktopRestart.IsPackagedWorkerExecutable(process.MainModule?.FileName)) return false;
        return CodexDesktopRestart.IsOwnedDesktopWorker(process.Id);
    }

    private static void Check(uint status) { if (status != 0) throw new Win32Exception((int)status); }
    [StructLayout(LayoutKind.Sequential)] private struct UniqueProcess
        { public uint Id; public System.Runtime.InteropServices.ComTypes.FILETIME Started; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct ProcessInfo
    {
        public UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service;
        public int Type; public uint Status, Session; public int Restartable;
    }
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] private static extern uint RmStartSession(out uint session, uint flags, StringBuilder key);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] private static extern uint RmRegisterResources(uint session, uint count, string[] paths, uint applications, IntPtr processes, uint services, IntPtr names);
    [DllImport("rstrtmgr.dll")] private static extern uint RmGetList(uint session, out uint needed, ref uint count, [In, Out] ProcessInfo[]? processes, out uint reasons);
    [DllImport("rstrtmgr.dll")] private static extern uint RmEndSession(uint session);
}
