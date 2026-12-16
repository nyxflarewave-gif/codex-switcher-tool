using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SwitcherTool;

internal sealed class AuthCheckException(string message, bool signInRequired = false, bool accessRejected = false,
    bool temporary = false) : Exception(message)
{
    public bool Temporary { get; } = temporary;
    public bool SignInRequired { get; } = signInRequired;
    public bool AccessRejected { get; } = accessRejected;
}

internal static class CodexService
{
    private const string Usage = "https://chatgpt.com/backend-api/wham/usage";
    private const string Resets = "https://chatgpt.com/backend-api/wham/rate-limit-reset-credits";
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    public static async Task<JsonObject> RefreshAsync(JsonObject auth)
    {
        var info = AuthDocument.Inspect(auth);
        if (string.IsNullOrWhiteSpace(info.Refresh))
            throw new AuthCheckException(L.T("Нужен повторный вход в аккаунт."), true);
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://auth.openai.com/oauth/token");
        request.Content = new StringContent(new JsonObject
        {
            ["client_id"] = "app_EMoamEEZ73f0CkXaXp7hrann",
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = info.Refresh
        }.ToJsonString(), Encoding.UTF8, "application/json");
        var (status, body) = await SendAsync(request);
        if ((int)status >= 500 || status == HttpStatusCode.TooManyRequests) throw StatusError(status);
        var code = ErrorCode(body);
        var reason = code switch
        {
            "refresh_token_reused" => L.T("Токен уже обновлялся в другой сессии."),
            "refresh_token_expired" => L.T("Истёк срок токена обновления."),
            "refresh_token_invalidated" or "refresh_token_revoked" or "token_revoked" => L.T("OpenAI отозвал сессию."),
            "invalid_refresh_token" or "invalid_grant" => L.T("OpenAI отклонил токен обновления."),
            _ when status == HttpStatusCode.Unauthorized => L.T("OpenAI отклонил сохранённую авторизацию."),
            _ => null
        };
        if (reason != null)
            throw new AuthCheckException(reason + L.T(" Войдите заново в Codex."), true);
        if (status != HttpStatusCode.OK || body.Str("access_token") is null) throw StatusError(status);
        var updated = (JsonObject)auth.DeepClone();
        var tokens = updated["tokens"]!.AsObject();
        foreach (string key in new[] { "id_token", "access_token", "refresh_token" })
            if (body.Str(key) is { } value) tokens[key] = value;
        updated["last_refresh"] = DateTimeOffset.UtcNow;
        var next = AuthDocument.Read(updated.ToJsonString());
        if (AuthDocument.Inspect(next).Identity != info.Identity)
            throw new AuthCheckException(L.T("Аккаунт не совпал. Профиль сохранён без изменений."));
        return next;
    }

    private static string? ErrorCode(JsonNode? body) =>
        (body.Field("error").Str("code") ?? body.Str("error") ?? body.Str("code"))?.Trim().ToLowerInvariant();

    internal static bool IsRevocation(HttpStatusCode status, JsonNode? body) =>
        status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest
        && ErrorCode(body) is "token_revoked" or "refresh_token_revoked" or "refresh_token_invalidated";

    public static async Task<UsageInfo> GetUsageAsync(AuthInfo auth, Action<UsageInfo>? onQuota = null,
        bool includeResetDetails = true)
    {
        using var resetTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        // Optional credit details must not delay the primary limits shown on cards.
        var resetRequest = includeResetDetails ? ReadResetCredits(auth, resetTimeout.Token) : null;
        var (status, body) = await GetAsync(Usage, auth);
        if (IsRevocation(status, body))
            throw new AuthCheckException(L.T("OpenAI отозвал сессию. Войдите заново."), signInRequired: true);
        if (status == HttpStatusCode.Unauthorized)
            throw new AuthCheckException(L.T("Сервер отклонил токен доступа."), accessRejected: true);
        if (status != HttpStatusCode.OK || body is not JsonObject) throw StatusError(status);

        var current = ParseQuota(body, DateTimeOffset.UtcNow);
        var resets = current.Resets;
        onQuota?.Invoke(current);
        if (resetRequest is null) return current;
        if (resets == 0)
        {
            resetTimeout.Cancel();
            await resetRequest;
            return current;
        }

        var extra = await resetRequest;
        return current with { Resets = extra.Count ?? resets, ResetCredits = extra.Credits };
    }

    private static async Task<(int? Count, IReadOnlyList<ResetCredit> Credits)> ReadResetCredits(
        AuthInfo auth, CancellationToken cancellation)
    {
        int? resets = null;
        var credits = new List<ResetCredit>();
        try
        {
            var (resetStatus, resetBody) = await GetAsync(Resets, auth, cancellation);
            if (resetStatus == HttpStatusCode.OK)
            {
                resets = resetBody.Int("available_count");
                if (resetBody.Field("credits") is JsonArray list)
                {
                    foreach (var entry in list.Take(40))
                        credits.Add(new ResetCredit(entry.Str("reset_type") ?? "—", entry.Str("status") ?? "—",
                            entry.Date("expires_at")));
                }
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }

        return (resets, credits);
    }

    internal static UsageInfo ParseQuota(JsonNode body, DateTimeOffset now)
    {
        var quota = body.Field("rate_limit");
        var windows = new[] { ReadLimit(quota.Field("primary_window"), now), ReadLimit(quota.Field("secondary_window"), now) };
        bool? Flag(string name) => quota.Field(name) is JsonValue flag && flag.TryGetValue<bool>(out var value) ? value : null;
        var allowed = Flag("limit_reached") == true ? false : Flag("allowed");
        Limit? Unique(int duration) => windows.Count(w => w?.Duration == duration) == 1
            ? windows.First(w => w?.Duration == duration) : null;
        return new(body.Str("plan_type"), Unique(18000),
            Unique(604800), body.Field("rate_limit_reset_credits").Int("available_count"),
            [], now, allowed);
    }

    private static Limit? ReadLimit(JsonNode? window, DateTimeOffset now)
    {
        if (window.Field("used_percent") is not JsonValue percent || !percent.TryGetValue<double>(out var used)
            || !double.IsFinite(used) || used is < 0 or > 100) return null;
        var duration = window.Int("limit_window_seconds") ?? 0;
        var reset = window.Unix("reset_at");
        if (reset is null && window.Int("reset_after_seconds") is >= 0 and <= 2678400)
            reset = now.AddSeconds(window.Int("reset_after_seconds")!.Value);
        return new Limit(duration, (int)Math.Min(used == 100 ? 100 : 99, Math.Round(used, MidpointRounding.AwayFromZero)), reset);
    }

    private static async Task<(HttpStatusCode, JsonNode?)> GetAsync(string url, AuthInfo auth, CancellationToken cancellation = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth.Access);
        if (auth.AccountId is { Length: > 0 } accountId) request.Headers.Add("ChatGPT-Account-Id", accountId);
        return await SendAsync(request, cancellation);
    }

    private static async Task<(HttpStatusCode, JsonNode?)> SendAsync(HttpRequestMessage request, CancellationToken cancellation = default)
    {
        request.Headers.UserAgent.ParseAdd("SwitcherTool/" + typeof(App).Assembly.GetName().Version?.ToString(3));
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await Client.SendAsync(request, cancellation);
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
            return (response.StatusCode, await JsonNode.ParseAsync(stream, cancellationToken: cancellation));
        }
        catch (JsonException)
        {
            return (response.StatusCode, null);
        }
    }

    private static AuthCheckException StatusError(HttpStatusCode status) =>
        new(status == HttpStatusCode.OK ? L.T("Сервер вернул неожиданный ответ.")
            : L.F("Данные Codex недоступны (HTTP {0}).", (int)status),
            temporary: status is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.GatewayTimeout or HttpStatusCode.RequestTimeout);
}
