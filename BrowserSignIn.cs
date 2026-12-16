using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;

namespace SwitcherTool;

internal sealed record SignInPrompt(string Address, string? DeviceCode);
internal sealed class CliStartupException(string message) : IOException(message);

internal static class BrowserSignIn
{
    private static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SwitcherTool", "SignIn");

    public static string ResultFile(Guid attempt) =>
        Path.Combine(Root, attempt.ToString("N"), "auth.json");

    // Only the isolated, per-login file belongs to this dialog. Never touch the active Codex file.
    internal static void Discard(Guid attempt)
    {
        var file = ResultFile(attempt);
        try
        {
            if (!File.Exists(file) || (File.GetAttributes(Root) & FileAttributes.ReparsePoint) != 0
                || (File.GetAttributes(Path.GetDirectoryName(file)!) & FileAttributes.ReparsePoint) != 0
                || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) return;
            File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static string? DisplayEmail(JsonNode? response)
    {
        var account = response.Field("account");
        var mail = account.Str("email");
        return account.Str("type") == "chatgpt" && mail is { Length: > 2 and <= 254 }
            && mail.Contains('@') && !mail.Any(char.IsControl) ? mail : null;
    }

    internal static async Task<string?> ReadCurrentEmail()
    {
        string? email = null;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var cli = await CodexRuntime.Check(deadline.Token);
        if (cli.Executable == null) return null;
        await RunInDirectory(CodexLocation.Home, false, null, deadline.Token, value => email = value, cli.Executable);
        return email;
    }

    internal static async Task RunInDirectory(string directory, bool useDeviceCode,
        IProgress<SignInPrompt>? prompt, CancellationToken cancellation, Action<string?>? read = null, string? executable = null)
    {
        executable ??= await CodexRuntime.VerifiedCli(cancellation)
            ?? throw new FileNotFoundException(L.T("Установите CLI или нажмите «Из Codex»."));
        if (read is null) Directory.CreateDirectory(directory);
        var start = new ProcessStartInfo(executable)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.StandardInputEncoding = new System.Text.UTF8Encoding(false);
        start.StandardOutputEncoding = new System.Text.UTF8Encoding(false);
        start.Environment["CODEX_HOME"] = directory;
        foreach (var argument in new[] { "app-server", "--listen", "stdio://" }) start.ArgumentList.Add(argument);
        if (read is null)
        {
            start.WorkingDirectory = directory;
            start.Environment.Remove("OPENAI_API_KEY");
            start.Environment.Remove("CODEX_API_KEY");
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("cli_auth_credentials_store=file");
        }
        using var process = Process.Start(start) ?? throw new IOException(L.T("Не удалось запустить Codex."));
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        process.StandardInput.AutoFlush = true;
        try
        {
            await Send(System.Text.Json.JsonSerializer.Serialize(new { id = 1, method = "initialize",
                @params = new { clientInfo = new { name = "switchertool", title = "Switcher Tool", version = typeof(App).Assembly.GetName().Version?.ToString(3) } } }));
            await ReadResponse(1);
            await Send("""{"method":"initialized"}""");
            if (read is not null)
            {
                await Send("""{"id":2,"method":"account/read","params":{"refreshToken":false}}""");
                read(DisplayEmail(await ReadResponse(2)));
                return;
            }
            ArgumentNullException.ThrowIfNull(prompt);
            await Send(useDeviceCode
                ? """{"id":2,"method":"account/login/start","params":{"type":"chatgptDeviceCode"}}"""
                : """{"id":2,"method":"account/login/start","params":{"type":"chatgpt"}}""");
            var result = await ReadResponse(2);
            var loginId = result.Str("loginId");
            if (string.IsNullOrWhiteSpace(loginId))
                throw new InvalidDataException(L.T("Codex не вернул идентификатор входа."));
            prompt.Report(ParsePrompt(result, useDeviceCode));

            while (true)
            {
                var notice = await ReadMessage(cancellation);
                var payload = notice.Field("params");
                if (notice.Str("method") != "account/login/completed" || payload.Str("loginId") != loginId) continue;
                if (payload.Field("success") is JsonValue value && value.TryGetValue<bool>(out var success)
                    && success && File.Exists(Path.Combine(directory, "auth.json"))) return;
                throw new InvalidDataException(useDeviceCode
                    ? L.T("Проверьте вход по коду в настройках ChatGPT.")
                    : L.T("Вход не завершён. Попробуйте «Код устройства»."));
            }
        }
        finally
        {
            try { process.StandardInput.Close(); }
            catch (IOException) { }
            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await process.WaitForExitAsync(shutdown.Token); }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }

        async Task Send(string line) => await process.StandardInput.WriteLineAsync(line.AsMemory(), cancellation);

        async Task<JsonNode?> ReadResponse(int id)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            try
            {
                while (true)
                {
                    var message = await ReadMessage(timeout.Token);
                    if (message.Int("id") != id) continue;
                    if (id == 1 && message.Field("error") is not null)
                        throw new CliStartupException(L.T("Обновите Codex CLI и повторите проверку."));
                    if (message.Field("error") is { } error)
                        throw new InvalidDataException(ResponseError(id, useDeviceCode, error.Str("message")));
                    return message.Field("result");
                }
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            { throw new TimeoutException(); }
        }

        async Task<JsonNode?> ReadMessage(CancellationToken token)
        {
            while (await process.StandardOutput.ReadLineAsync(token) is { } line)
            {
                if (line.Length == 0) continue;
                return JsonNode.Parse(line);
            }
            throw new CliStartupException(L.T("Codex закрылся до завершения входа."));
        }
    }

    internal static string ResponseError(int id, bool device, string? message)
    {
        if (id == 1) return L.T("Обновите Codex CLI и повторите проверку.");
        if (device) return L.T("Код недоступен. Проверьте настройки входа.");
        if (message?.Contains("10048", StringComparison.Ordinal) == true
            || message?.Contains("address already in use", StringComparison.OrdinalIgnoreCase) == true)
            return L.T("Порт входа занят. Завершите другой вход или выберите «Код устройства».");
        return L.T("Не удалось получить ссылку. Попробуйте «Код устройства».");
    }

    internal static SignInPrompt ParsePrompt(JsonNode? result, bool useDeviceCode)
    {
        if (!useDeviceCode)
        {
            var address = result.Str("authUrl");
            if (address is null || !IsOpenAiLoginUrl(address))
                throw new InvalidDataException(L.T("Некорректная ссылка OpenAI."));
            return new SignInPrompt(address, null);
        }

        var page = result.Str("verificationUrl");
        var code = result.Str("userCode");
        if (page is null || !Uri.TryCreate(page, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || uri.IdnHost != "auth.openai.com"
            || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.AbsolutePath != "/codex/device"
            || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || code is not { Length: >= 4 and <= 24 }
            || code.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '-'))
            throw new InvalidDataException(L.T("Некорректный код устройства."));
        return new SignInPrompt(page, code);
    }

    internal static bool IsOpenAiLoginUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps && uri.IdnHost == "auth.openai.com"
        && uri.IsDefaultPort && string.IsNullOrEmpty(uri.UserInfo)
        && uri.AbsolutePath == "/oauth/authorize"
        && uri.Fragment.Length == 0 && HasParameter(uri, "code_challenge") && HasParameter(uri, "state");

    private static bool HasParameter(Uri uri, string name)
    {
        var prefix = name + "=";
        var values = uri.Query.TrimStart('?').Split('&').Where(item => item.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        return values.Length == 1 && values[0].Length > prefix.Length;
    }

}
