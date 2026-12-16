using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SwitcherTool;

internal static class InstalledCodex
{
    private const string PackageFamily = "OpenAI.Codex_2p2nqsd0c76g0";
    private const int InsufficientBuffer = 122;

    internal static string? FindCommand() => FindComponent(true);

    internal static bool HasDesktop()
    {
        try { return FindComponent(false) != null; }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException
            or IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private static string? FindComponent(bool cli)
    {
        int count = 0, chars = 0;
        if (GetPackagesByPackageFamily(PackageFamily, ref count, null, ref chars, IntPtr.Zero) != InsufficientBuffer)
            return null;
        if (count is <= 0 or > 128 || chars is <= 0 or > 32768) return null;
        var names = new IntPtr[count];
        var buffer = Marshal.AllocHGlobal(chars * sizeof(char));
        try
        {
            if (GetPackagesByPackageFamily(PackageFamily, ref count, names, ref chars, buffer) != 0) return null;
            foreach (var pointer in names.Take(count))
            {
                var name = Marshal.PtrToStringUni(pointer);
                if (name is null) continue;
                int length = 0;
                if (GetPackagePathByFullName(name, ref length, null) != InsufficientBuffer || length is <= 0 or > 32768)
                    continue;
                var root = new StringBuilder(length);
                if (GetPackagePathByFullName(name, ref length, root) != 0) continue;
                var app = Path.Combine(root.ToString(), "app");
                if (cli)
                {
                    var exe = Path.Combine(app, "resources", "codex.exe");
                    if (File.Exists(exe)) return exe;
                }
                else
                {
                    foreach (var desktopName in new[] { "ChatGPT.exe", "Codex.exe" })
                        if (File.Exists(Path.Combine(app, desktopName))) return Path.Combine(app, desktopName);
                }
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return null;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string packageFamilyName, ref int count,
        [Out] IntPtr[]? packageFullNames, ref int bufferLength, IntPtr buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagePathByFullName(string packageFullName, ref int pathLength,
        StringBuilder? path);
}