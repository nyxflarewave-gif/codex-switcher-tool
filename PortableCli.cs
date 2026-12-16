using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace SwitcherTool;

// Per-user dependency for sign-in and queue. No PATH, system packages or Desktop changes.
internal static class PortableCli
{
    internal const string Version = "0.177.4";
    private const string Name = "codex-x86_64-pc-windows-msvc.exe";
    private const string Url = "https://github.com/openai/codex/releases/download/rust-v" + Version + "/" + Name + ".zip";
    private const string ArchiveDigest = "F981B85130BABC82AD8618D4C132639E082574CE2EFBE4CE4B941F44E4628F3B";
    private const string BinaryDigest = "A7E945068D6EEE4C2F6FFBAF0E7532FB1F2FBEE787F87C967C0303D81A19B03B";
    private const long ArchiveBytes = 200440535;
    private const long ExeBytes = 389464880;
    internal static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SwitcherTool", "Runtime", Version);
    internal static string PathToExe(string root) => Path.Combine(root, Name);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(8) };

    private static async Task<bool> Matches(Stream file, string sha, CancellationToken token)
    {
        file.Position = 0;
        var hash = await SHA256.HashDataAsync(file, token);
        file.Position = 0;
        return Convert.ToHexString(hash) == sha;
    }

    private static async Task<bool> Valid(string file, CancellationToken token)
    {
        if (!File.Exists(file) || new FileInfo(file).Length != ExeBytes ||
            File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) return false;
        await using var stream = File.OpenRead(file);
        return await Matches(stream, BinaryDigest, token);
    }

    internal static async Task<string?> Installed(string root, CancellationToken token)
    {
        var path = PathToExe(root);
        try { return await Valid(path, token) ? path : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static async Task<string> Ensure(string root, IProgress<string> progress, CancellationToken token,
        Func<Stream,CancellationToken,Task>? download = null)
    {
        await Gate.WaitAsync(token);
        try
        {
            if (await Installed(root, token) is { } existing) return existing;
            var folder = Directory.CreateDirectory(root);
            if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
            var exe = PathToExe(root);
            var temp = Path.Combine(root, Guid.NewGuid().ToString("N"));
            var staging = temp + ".partial";
            try
            {
                progress.Report(L.T("Загружаю Codex CLI…"));
                await using var zip = new FileStream(temp + ".zip", FileMode.CreateNew, FileAccess.ReadWrite,
                    FileShare.None, 131072, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                if (download != null) await download(zip, token);
                else await Download(zip, progress, token);
                progress.Report(L.T("Проверяю Codex CLI…"));
                if (zip.Length != ArchiveBytes || !await Matches(zip, ArchiveDigest, token))
                    throw new InvalidDataException(L.T("Архив CLI не прошёл проверку. Повторите загрузку."));
                using var archive = new ZipArchive(zip, ZipArchiveMode.Read, true);
                var entry = archive.GetEntry(Name);
                if (entry?.Length != ExeBytes) throw new InvalidDataException(L.T("Архив CLI не прошёл проверку. Повторите загрузку."));
                await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.ReadWrite,
                    FileShare.None, 131072, FileOptions.Asynchronous))
                {
                    await using var input = entry.Open();
                    await input.CopyToAsync(output, token);
                    if (!await Matches(output, BinaryDigest, token))
                        throw new InvalidDataException(L.T("Архив CLI не прошёл проверку. Повторите загрузку."));
                }
                token.ThrowIfCancellationRequested();
                if (File.Exists(exe) && File.GetAttributes(exe).HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException();
                File.Move(staging, exe, overwrite: true);
                return exe;
            }
            finally
            {
                try { File.Delete(staging); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new InvalidDataException(L.T("Не удалось загрузить CLI. Проверьте соединение и повторите вход.")); }
        catch (HttpRequestException)
        { throw new InvalidDataException(L.T("Не удалось загрузить CLI. Проверьте соединение и повторите вход.")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new InvalidDataException(L.T("Не удалось сохранить CLI. Проверьте место на диске и права доступа.")); }
        finally { Gate.Release(); }
    }

    private static async Task Download(Stream file, IProgress<string> progress, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(8));
        using var response = await Client.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
            throw new HttpRequestException();
        await using var content = await response.Content.ReadAsStreamAsync(timeout.Token);
        var buffer = new byte[131072];
        int previous = 0;
        while (await content.ReadAsync(buffer, timeout.Token) is int n && n > 0)
        {
            if (file.Position + n > ArchiveBytes)
                throw new InvalidDataException(L.T("Архив CLI не прошёл проверку. Повторите загрузку."));
            await file.WriteAsync(buffer.AsMemory(0, n), timeout.Token);
            int percent = (int)(file.Position * 100 / ArchiveBytes);
            if (percent > previous) progress.Report(L.F("Загружаю Codex CLI · {0}%", previous = percent));
        }
    }
}
