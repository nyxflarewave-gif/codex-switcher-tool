using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace SwitcherTool;

internal static class CodexRuntime
{
    internal const string Guide = "https://learn.chatgpt.com/docs/enterprise/windows-deployment";
    private static readonly SemaphoreSlim SetupGate = new(1, 1);
    internal sealed record Status(bool Desktop, bool Cli, string Version, string? Executable = null, string? Message = null);
    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Winget => Path.Combine(Local, "Microsoft", "WindowsApps", "winget.exe");
    internal static bool HasInstaller => File.Exists(Winget);
    internal static string MissingInstaller => L.T("WinGet недоступен. Установите Codex CLI по инструкции в настройках.");

    internal static async Task<Status> EnsureCli(Action<string> progress, CancellationToken cancellation,
        Func<Task<Status>> locate, Func<Task<bool>> install)
    {
        await SetupGate.WaitAsync(cancellation);
        try
        {
            var current = await locate();
            cancellation.ThrowIfCancellationRequested();
            if (current.Cli) return current;
            progress(L.T("Готовлю Codex CLI…"));
            // Recheck the actual installation even if another instance finished first.
            bool installed = await install();
            cancellation.ThrowIfCancellationRequested();
            var result = await locate();
            if (result.Cli || result.Message != null) return result;
            return result with { Message = installed ? L.T("Перезапустите Switcher Tool и проверьте установку CLI.")
                : L.T("Не удалось установить CLI. Откройте инструкцию в настройках.") };
        }
        finally { SetupGate.Release(); }
    }

    private static bool DiscoveryError(Exception error) => error is IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or Win32Exception or System.Security.SecurityException
        or DllNotFoundException or EntryPointNotFoundException;

    private static string[] Subfolders(string root, string pattern = "*")
    {
        try
        {
            return Directory.GetDirectories(root, pattern).OrderByDescending(Directory.GetLastWriteTimeUtc).ToArray();
        }
        catch (Exception error) when (DiscoveryError(error)) { return []; }
    }

    internal static IEnumerable<string> PackageRoots(string local, string programs)
    {
        yield return Path.Combine(local, "Microsoft", "WinGet", "Packages");
        if (Path.IsPathFullyQualified(programs)) yield return Path.Combine(programs, "WinGet", "Packages");
        var settings = Path.Combine(local, "Packages", "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe", "LocalState", "settings.json");
        string[] custom;
        try
        {
            if (!File.Exists(settings) || new FileInfo(settings).Length > 512 * 1024) yield break;
            using var doc = JsonDocument.Parse(File.ReadAllText(settings), new JsonDocumentOptions
                { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("installBehavior", out var behavior)
                || behavior.ValueKind != JsonValueKind.Object) yield break;
            custom = new[] { "portablePackageUserRoot", "portablePackageMachineRoot" }
                .Select(key => behavior.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
                    ? Environment.ExpandEnvironmentVariables(value.GetString()!) : "")
                .Where(path => Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\")).ToArray();
        }
        catch (Exception error) when (DiscoveryError(error) || error is JsonException) { yield break; }
        foreach (var root in custom) yield return root;
    }

    internal static IEnumerable<string> PortableCommands(IEnumerable<string> roots)
    {
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var package in Subfolders(root, "OpenAI.Codex_*"))
                foreach (var arch in new[] { "x86_64", "aarch64" })
                    yield return Path.Combine(package, $"codex-{arch}-pc-windows-msvc.exe");
    }

    private static IEnumerable<string> SearchPaths()
    {
        foreach (var scope in new[] { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
        {
            string? path;
            try { path = Environment.GetEnvironmentVariable("PATH", scope); }
            catch (Exception error) when (DiscoveryError(error)) { continue; }
            if (!string.IsNullOrEmpty(path))
                foreach (var item in path.Split(';', StringSplitOptions.RemoveEmptyEntries))
                    yield return Environment.ExpandEnvironmentVariables(item);
        }
    }

    private static IEnumerable<string> Locations(string? bundled)
    {
        if (bundled != null) yield return bundled;
        var local = Local;
        yield return Path.Combine(local, "Programs", "OpenAI", "Codex", "bin", "codex.exe");
        yield return Path.Combine(App.UserFolder, ".local", "bin", "codex.exe");
        var winget = Path.Combine(local, "Microsoft", "WinGet");
        yield return Path.Combine(winget, "Links", "codex.exe");
        // Portable WinGet packages can be available before the alias / PATH is refreshed.
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var exe in PortableCommands(PackageRoots(local, programs))) yield return exe;
        var runtimes = Path.Combine(local, "OpenAI", "Codex", "bin");
        yield return Path.Combine(runtimes, "codex.exe");
        foreach (var path in Subfolders(runtimes)) yield return Path.Combine(path, "codex.exe");

        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var npm = Path.Combine(roaming, "npm", "node_modules", "@openai");
        foreach (var (platform, architecture) in new[] { ("x64", "x86_64"), ("arm64", "aarch64") })
        {
            foreach (var root in new[] { Path.Combine(npm, "codex", "node_modules", "@openai", "codex-win32-" + platform),
                Path.Combine(npm, "codex-win32-" + platform), Path.Combine(npm, "codex") })
                foreach (var sub in new[] { "bin", "codex" })
                    yield return Path.Combine(root, "vendor", architecture + "-pc-windows-msvc", sub, "codex.exe");
        }
        foreach (var path in SearchPaths().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var directory = path.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory) || directory.StartsWith(@"\\")
                || Path.TrimEndingDirectorySeparator(directory).EndsWith(@"\WindowsApps", StringComparison.OrdinalIgnoreCase))
                continue;
            var exe = Path.Combine(directory, "codex.exe");
            if (File.Exists(exe)) yield return exe;
        }
    }

    // Some Desktop installers put their GUI executable on PATH under the same name.
    private static bool IsConsoleProgram(string exe)
    {
        try
        {
            using var file = File.OpenRead(exe);
            using var pe = new PEReader(file);
            var headers = pe.PEHeaders;
            return headers.PEHeader?.Subsystem == Subsystem.WindowsCui && !headers.IsDll
                && (headers.CoffHeader.Machine is Machine.Amd64 or Machine.I386
                    || headers.CoffHeader.Machine == Machine.Arm64
                        && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.Arm64);
        }
        catch (Exception error) when (DiscoveryError(error) || error is BadImageFormatException) { return false; }
    }

    private static string? Bundled()
    {
        try { return InstalledCodex.FindCommand(); }
        catch (Exception error) when (DiscoveryError(error)) { return null; }
    }

    internal static async Task<string?> VerifiedCli(CancellationToken cancellation = default) =>
        (await Check(cancellation)).Executable;

    internal static Task<Status> Check(CancellationToken cancellation = default, ISet<string>? skip = null) => Task.Run(async () =>
    {
        var bundled = Bundled();
        var result = await Probe(InstalledCodex.HasDesktop(),
            Locations(bundled).Where(p => skip?.Contains(p) != true && File.Exists(p)), cancellation);
        if (result.Cli || skip?.Contains(PortableCli.PathToExe(PortableCli.Root)) == true) return result;
        if (await PortableCli.Installed(PortableCli.Root, cancellation) is not { } path) return result;
        return await Probe(result.Desktop, [path], cancellation);
    }, cancellation);

    internal static string StartError(Win32Exception error) => error.NativeErrorCode switch
    {
        5 or 740 or 1260 => L.F("Windows запретила запуск CLI (код {0}).", error.NativeErrorCode),
        193 or 216 => L.F("Файл CLI повреждён или несовместим с Windows (код {0}).", error.NativeErrorCode),
        _ => L.F("Не удалось запустить CLI (код Windows {0}).", error.NativeErrorCode)
    };

    internal static async Task<Status> Probe(bool desktop, IEnumerable<string> paths, CancellationToken cancellation,
        Func<string, Task<(int Exit, string Output)>>? version = null)
    {
        string? failure = null;
        bool inspectFile = version == null;
        version ??= file => Run(file, ["--version"], TimeSpan.FromSeconds(5), cancellation);
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                if (inspectFile && !IsConsoleProgram(path))
                {
                    failure ??= L.T("CLI не запускается. Проверьте файл и права доступа.");
                    continue;
                }
                var response = await version(path);
                cancellation.ThrowIfCancellationRequested();
                var line = response.Output.Trim();
                if (response.Exit == 0 && line.Length <= 70 &&
                    Regex.IsMatch(line, @"^codex-cli \d+\.\d+\.\d+(?:[-+][0-9A-Za-z.+-]+)?$"))
                    return new(desktop, true, line, path);
                failure ??= response.Exit == -1 ? L.T("CLI не ответил. Повторите проверку.")
                    : L.T("Обновите Codex CLI и повторите проверку.");
            }
            catch (Win32Exception error) { failure ??= StartError(error); }
            catch (Exception error) when (DiscoveryError(error) || error is InvalidOperationException)
            { failure ??= L.T("Не удалось запустить CLI. Проверьте права доступа."); }
        }
        return new(desktop, false, failure == null ? L.T("Не найден") : L.T("Недоступен"), Message: failure);
    }

    internal static async Task<bool> InstallDesktop()
    {
        if (!HasInstaller) return false;
        return (await Run(Winget, ["install", "--id", "9PLM9XGG6VKS", "--source", "msstore", "--exact",
            "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"], TimeSpan.FromMinutes(8))).Exit == 0;
    }

    private static async Task<(int Exit, string Output)> Run(string executable, string[] arguments, TimeSpan duration, CancellationToken cancellation = default)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException(L.T("Не удалось запустить проверку."));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(duration);
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try { await process.WaitForExitAsync(timeout.Token); var text = await output; await errors; return (process.ExitCode, text); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(); } catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            try { await Task.WhenAll(output, errors); } catch { }
            cancellation.ThrowIfCancellationRequested();
            return (-1, "");
        }
    }
}
