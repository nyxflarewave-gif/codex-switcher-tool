using System.Diagnostics;
using System.IO;

namespace SwitcherTool;

internal static class CodexRuntime
{
    private static readonly SemaphoreSlim SetupGate = new(1, 1);
    internal static async Task<bool> EnsureCli(Action<string> progress, CancellationToken cancellation,
        Func<string?>? locate = null, Func<Task<bool>>? install = null)
    {
        locate ??= FindCli;
        install ??= () => Task.Run(() => Install(false));
        if (locate() is not null) return true;
        await SetupGate.WaitAsync(cancellation);
        try
        {
            if (locate() is not null) return true;
            progress(L.T("Готовлю Codex CLI…"));
            // Once launched, let the official installer finish even if the login dialog is cancelled.
            // A second login waits for this same installation instead of starting another installer.
            bool installed = await install();
            cancellation.ThrowIfCancellationRequested();
            return installed && locate() is not null;
        }
        finally { SetupGate.Release(); }
    }
    internal const string Guide = "https://learn.chatgpt.com/docs/enterprise/windows-deployment";
    internal static string? FindCli()
    {
        if (InstalledCodex.FindCommand() is { } desktop) return desktop;
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var roots = new[] { Path.Combine(local, "Programs", "OpenAI", "Codex", "bin"),
            Path.Combine(local, "Microsoft", "WinGet", "Links"), Path.Combine(App.UserFolder, ".local", "bin") };
        foreach (var root in roots)
            if (File.Exists(Path.Combine(root, "codex.exe"))) return Path.Combine(root, "codex.exe");
        var runtimes = Path.Combine(local, "OpenAI", "Codex", "bin");
        if (Directory.Exists(runtimes))
            foreach (var path in Directory.EnumerateDirectories(runtimes).OrderByDescending(Directory.GetLastWriteTimeUtc))
                if (File.Exists(Path.Combine(path, "codex.exe"))) return Path.Combine(path, "codex.exe");
        foreach (var (platform, architecture) in new[] { ("x64", "x86_64"), ("arm64", "aarch64") })
        {
            var npm = Path.Combine(roaming, "npm", "node_modules", "@openai", "codex", "node_modules", "@openai",
                "codex-win32-" + platform, "vendor", architecture + "-pc-windows-msvc", "bin", "codex.exe");
            if (File.Exists(npm)) return npm;
        }
        foreach (var path in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            var directory = path.Trim().Trim('"');
            if (Path.IsPathFullyQualified(directory) && File.Exists(Path.Combine(directory, "codex.exe"))) return Path.Combine(directory, "codex.exe");
        }
        return null;
    }

    internal sealed record Status(bool Desktop, bool Cli, string Version);
    internal static async Task<Status> Check()
    {
        var cli = FindCli();
        bool desktop = InstalledCodex.FindCommand() is not null;
        if (cli is null) return new(desktop, false, L.T("Не найден"));
        var version = await Run(cli, ["--version"], TimeSpan.FromSeconds(5));
        return new(desktop, version.Exit == 0,
            version.Exit == 0 ? version.Output.Trim().Split('\n')[0][..Math.Min(70, version.Output.Trim().Split('\n')[0].Length)] : L.T("Проверка не удалась"));
    }

    internal static string[] InstallArguments(bool desktop) => desktop
        ? ["install", "--id", "9PLM9XGG6VKS", "--source", "msstore", "--exact", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"]
        : ["install", "--id", "OpenAI.Codex", "--source", "winget", "--exact", "--silent", "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"];

    internal static async Task<bool> Install(bool desktop)
    {
        var winget = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        if (!File.Exists(winget)) return false;
        return (await Run(winget, InstallArguments(desktop), TimeSpan.FromMinutes(8))).Exit == 0;
    }

    private static async Task<(int Exit, string Output)> Run(string executable, string[] arguments, TimeSpan duration)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException(L.T("Не удалось запустить проверку."));
        using var timeout = new CancellationTokenSource(duration);
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try { await process.WaitForExitAsync(timeout.Token); var text = await output; await errors; return (process.ExitCode, text); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
            try { await Task.WhenAll(output, errors); } catch { }
            return (-1, "");
        }
    }
}
