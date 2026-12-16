using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SwitcherTool;

internal static class DesktopSessionStatus
{
    internal static bool IsRevoked(string? json)
    {
        if (string.IsNullOrEmpty(json)) return false;
        try
        {
            var error = JsonNode.Parse(json);
            return error.Str("codexErrorInfo") == "unauthorized"
                && (error.Str("message")?.Contains("refresh token was revoked", StringComparison.OrdinalIgnoreCase) == true
                    || error.Str("code") is "refresh_token_revoked" or "refresh_token_invalidated" or "token_revoked");
        }
        catch (JsonException) { return false; }
    }

    // Only the latest failed turn of a currently open Desktop chat, started after this
    // sign-in. Never infer revocation from network errors, quota limits or a plain 401.
    internal static bool HasRevocation(string home, DateTimeOffset since, DateTimeOffset now,
        Func<string, Guid, bool> owns)
    {
        var ids = CodexStateReader.Read(Path.Combine(home, "state_5.sqlite"),
            "SELECT id FROM threads WHERE archived=0 AND model_provider='openai' AND source='vscode' " +
            "AND originator='Codex Desktop' AND attached_thread_parent_id IS NULL ORDER BY updated_at DESC LIMIT 30")
            .Select(r => r["id"]!).ToArray();
        if (ids.Length == 0) return false;
        var rows = CodexStateReader.Read(Path.Combine(home, "thread_history_1.sqlite"),
            "SELECT t.thread_id,t.error_json FROM thread_turns t WHERE t.thread_id IN (" +
            string.Join(',', ids.Select(_ => "?")) + ") AND t.status='failed' AND t.started_at > CAST(? AS INTEGER) " +
            "AND t.completed_at >= t.started_at AND t.completed_at BETWEEN CAST(? AS INTEGER) AND CAST(? AS INTEGER) " +
            "AND NOT EXISTS (SELECT 1 FROM thread_turns n WHERE n.thread_id=t.thread_id AND n.rollout_ordinal>t.rollout_ordinal)",
            [.. ids, since.ToUnixTimeSeconds().ToString(), now.AddMinutes(-2).ToUnixTimeSeconds().ToString(), now.ToUnixTimeSeconds().ToString()]);
        foreach (var row in rows)
        {
            if (!IsRevoked(row["error_json"]) || !Guid.TryParse(row["thread_id"], out var thread)) continue;
            try { if (owns(home, thread)) return true; }
            catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException
                or ArgumentException or UnauthorizedAccessException) { }
        }
        return false;
    }
}

public partial class MainWindow
{
    private DateTimeOffset nextSessionCheck;

    private async Task CheckDesktopSession()
    {
        var now = DateTimeOffset.UtcNow;
        if (now < nextSessionCheck) return;
        nextSessionCheck = now.AddSeconds(5);
        var identity = store.AppliedIdentity();
        if (identity == null || store.Profiles.FirstOrDefault(p => ProfileStore.IdentityOf(p) == identity) is not { } profile
            || profile.SessionFailure == SessionFailure.Revoked) return;
        var revision = profile.ProtectedAuth;
        try
        {
            if (!File.Exists(store.ActivePath)) return;
            var since = File.GetLastWriteTimeUtc(store.ActivePath);
            if (!await Task.Run(() => DesktopSessionStatus.HasRevocation(CodexContinuation.Home, since, now,
                CodexThreadOwnership.DesktopOwns))) return;
            if (CanCheckProfiles()) MarkDesktopRevoked(profile, revision, since);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { /* Local history may be unavailable. The regular server check remains independent. */ }
    }

    private bool MarkDesktopRevoked(Profile profile, byte[]? revision, DateTime since)
    {
        if (revision == null || !ReferenceEquals(profile.ProtectedAuth, revision)
            || !store.Profiles.Contains(profile) || ProfileStore.IdentityOf(profile) is not { } identity
            || identity != store.AppliedIdentity() || File.GetLastWriteTimeUtc(store.ActivePath) != since) return false;
        SetSessionFailure(profile, SessionFailure.Revoked);
        profile.Problem = L.T("Сеанс завершён. Войдите заново через браузер.");
        journal?.QuotaFailed(profile, UsageJournal.Failure.NeedsSignIn);
        ResetAutoSwitch();
        UpdateCheckedCard(profile, identity);
        Status(L.F("Профиль №{0} · войдите заново", store.Position(profile)));
        return true;
    }
}
