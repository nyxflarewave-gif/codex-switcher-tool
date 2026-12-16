using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Globalization;
using System.Diagnostics;

namespace SwitcherTool;

internal static class DesktopSessionStatus
{
    // The local Desktop banner can appear even though the quota endpoint still answers.
    // Use only event names from the running packaged app. Never store log lines or
    // treat a renderer warning as proof that a saved credential was revoked.
    internal static bool? BannerEvent(string line, DateTimeOffset since, DateTimeOffset now)
    {
        if (line.Length < 64 || line.Length > 4096 ||
            !DateTimeOffset.TryParseExact(line.AsSpan(0, 24), "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ||
            time <= since || time > now) return null;
        var evt = line.AsSpan(24);
        if (evt.StartsWith(" warning [electron-message-handler] desktop_account_auth.unavailable ") &&
            line.Contains(" connectionRole=desktop_account ") && line.Contains(" authMethod=chatgpt ")) return true;
        if (evt.StartsWith(" info [electron-message-handler] [chatgpt-account-lookup] completed ") &&
            line.Contains(" authenticatedAccountPresent=true ") && line.Contains(" result=succeeded ")) return false;
        return null;
    }

    internal static bool? DesktopWarning(DateTimeOffset since, DateTimeOffset now)
    {
        if (!string.Equals(CodexLocation.Home, Path.Combine(App.UserFolder, ".codex"), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(CodexContinuation.Home, CodexLocation.Home, StringComparison.OrdinalIgnoreCase)) return null;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Packages", "OpenAI.Codex_2p2nqsd0c76g0", "LocalCache", "Local", "Codex", "Logs");
        using var current = Process.GetCurrentProcess();
        foreach (var name in new[] { "ChatGPT", "Codex" })
        {
            var apps = Process.GetProcessesByName(name);
            try
            {
                foreach (var app in apps)
                {
                    if (app.SessionId != current.SessionId || app.MainWindowHandle == IntPtr.Zero ||
                        !CodexDesktopRestart.IsDesktopExecutable(app.MainModule?.FileName)) continue;
                    var started = new DateTimeOffset(app.StartTime.ToUniversalTime());
                    var after = started > since ? started : since;
                    foreach (var day in new[] { now.UtcDateTime.Date, now.UtcDateTime.Date.AddDays(-1) })
                    {
                        var dir = Path.Combine(folder, day.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture));
                        if (!Directory.Exists(dir)) continue;
                        var files = new DirectoryInfo(dir).GetFiles($"codex-desktop-*-{app.Id}-t0-*.log")
                            .Where(f => f.LastWriteTimeUtc >= after.UtcDateTime && !f.Attributes.HasFlag(FileAttributes.ReparsePoint))
                            .OrderByDescending(f => f.LastWriteTimeUtc).Take(2);
                        foreach (var file in files)
                        {
                            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                            stream.Position = Math.Max(0, stream.Length - 128 * 1024);
                            using var reader = new StreamReader(stream);
                            bool? result = null;
                            while (reader.ReadLine() is { } line)
                                result = BannerEvent(line, after, now) ?? result;
                            if (result != null) return result;
                        }
                    }
                    return null;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                or System.ComponentModel.Win32Exception or NotSupportedException or ArgumentException) { return null; }
            finally { foreach (var app in apps) app.Dispose(); }
        }
        return false;
    }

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
            var (revoked, warning) = await Task.Run(() =>
            {
                try
                {
                    if (DesktopSessionStatus.HasRevocation(CodexContinuation.Home, since, now, CodexThreadOwnership.DesktopOwns))
                        return (true, (bool?)null);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
                return (false, DesktopSessionStatus.DesktopWarning(since, now));
            });
            if (!CanCheckProfiles()) return;
            if (revoked) MarkDesktopRevoked(profile, revision, since);
            else if (warning.HasValue && SameSession(profile, revision, since))
                SetDesktopWarning(profile, warning.Value);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { /* Local history may be unavailable. The regular server check remains independent. */ }
    }

    private bool SameSession(Profile profile, byte[]? revision, DateTime since) =>
        revision != null && ReferenceEquals(profile.ProtectedAuth, revision)
        && store.Profiles.Contains(profile) && ProfileStore.IdentityOf(profile) is { } identity
        && identity == store.AppliedIdentity() && File.GetLastWriteTimeUtc(store.ActivePath) == since;

    private void SetDesktopWarning(Profile profile, bool unavailable)
    {
        if (profile.DesktopUnavailable == unavailable || profile.SignInRequired) return;
        profile.DesktopUnavailable = unavailable;
        UpdateCheckedCard(profile, store.AppliedIdentity());
        if (unavailable) Status(L.T("Вход в Codex недоступен"));
        else SetIdleStatus();
    }

    private bool MarkDesktopRevoked(Profile profile, byte[]? revision, DateTime since)
    {
        if (!SameSession(profile, revision, since)) return false;
        profile.DesktopUnavailable = false;
        SetSessionFailure(profile, SessionFailure.Revoked);
        profile.Problem = L.T("Сеанс завершён. Войдите заново через браузер.");
        journal?.QuotaFailed(profile, UsageJournal.Failure.NeedsSignIn);
        ResetAutoSwitch();
        UpdateCheckedCard(profile, store.AppliedIdentity());
        Status(L.F("Профиль №{0} · войдите заново", store.Position(profile)));
        return true;
    }
}
