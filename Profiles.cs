using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SwitcherTool;

internal sealed record AuthInfo(string Identity, string? AccountId, string? Email, string? Plan,
    DateTimeOffset? Expires, DateTimeOffset? SubscriptionUntil, string Access, string? Refresh, bool Full,
    DateTimeOffset? LastRefresh, DateTimeOffset? Issued);

internal enum SessionFailure { None, AccessRejected, Revoked }

internal sealed class Profile
{
    public int Number { get; set; }
    public bool Pinned { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? ProtectedCardLabel { get; set; }
    public byte[]? ProtectedAuth { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? ProtectedNotes { get; set; }
    public SessionFailure SessionFailure { get; set; }

    internal (byte[]? Encrypted, string? Identity) IdentityCache { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public string? Problem { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool SignInRequired
    {
        get => SessionFailure != SessionFailure.None;
        set => SessionFailure = value ? SessionFailure.AccessRejected : SessionFailure.None;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public UsageInfo? Usage { get; set; }

    internal DateTimeOffset LastQuotaStop { get; set; }
    internal bool TemporaryReadFailure { get; set; }
    internal bool DesktopUnavailable { get; set; }
    internal UsageInfo? UsageAtStop { get; set; }
    internal UsagePace Pace { get; } = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public byte[]? CheckedAuth { get; set; }
}

internal sealed record Limit(int Duration, int Used, DateTimeOffset? ResetsAt);
internal sealed record ResetCredit(string Type, string Status, DateTimeOffset? Expires);
internal sealed record UsageInfo(string? Plan, Limit? Short, Limit? Week, int? Resets,
    IReadOnlyList<ResetCredit> ResetCredits, DateTimeOffset CheckedAt, bool? Allowed = null);

internal static class JsonValues
{
    public static JsonNode? Field(this JsonNode? n, string key) => (n as JsonObject)?[key];
    public static string? Str(this JsonNode? n, string key) =>
        n.Field(key) is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
    public static int? Int(this JsonNode? n, string key) =>
        n.Field(key) is JsonValue v && v.TryGetValue<int>(out var number) ? number : null;

    public static DateTimeOffset? Unix(this JsonNode? n, string key)
    {
        if (n.Field(key) is not JsonValue v || !v.TryGetValue<long>(out var seconds)
            || seconds < 0 || seconds > 253402300799) return null;
        return DateTimeOffset.FromUnixTimeSeconds(seconds);
    }

    public static DateTimeOffset? Date(this JsonNode? n, string key) =>
        DateTimeOffset.TryParse(n.Str(key), out var date) ? date : null;
}

internal static class AuthDocument
{
    public static JsonObject Read(string source)
    {
        source = source.Trim().TrimStart('\uFEFF').Trim();
        if (source.Length is 0 or > 128_000) throw new InvalidDataException(L.T("Вставьте auth.json или токен Codex."));
        JsonObject root;
        if (source.StartsWith('[')) throw new InvalidDataException(L.T("Файлы cookies не поддерживаются."));
        if (source.StartsWith('{'))
        {
            root = JsonNode.Parse(source) as JsonObject ?? throw new InvalidDataException(L.T("Нужен объект JSON."));
            if (root.Field("tokens") is null)
            {
                var tokens = new JsonObject();
                foreach (var key in new[] { "id_token", "access_token", "refresh_token", "account_id" })
                    if (root.Str(key) is { } value) tokens[key] = value;
                root = new JsonObject { ["auth_mode"] = "chatgpt", ["tokens"] = tokens };
            }
        }
        else
        {
            root = new JsonObject
            {
                ["auth_mode"] = "chatgpt",
                ["tokens"] = new JsonObject { ["access_token"] = source }
            };
        }
        var info = Inspect(root);
        var tokenObject = (JsonObject)root["tokens"]!;
        if (tokenObject.Str("account_id") is null && info.AccountId is not null)
            tokenObject["account_id"] = info.AccountId;
        root["auth_mode"] = "chatgpt";
        return root;
    }

    public static AuthInfo Inspect(JsonObject auth)
    {
        if (auth.Str("auth_mode") is { } mode && mode != "chatgpt")
            throw new InvalidDataException(L.T("Нужна авторизация через аккаунт ChatGPT."));
        var tokens = auth.Field("tokens");
        var access = tokens.Str("access_token") ?? "";
        var accessClaims = Claims(access) ?? throw new InvalidDataException(L.T("Токен доступа Codex не распознан."));
        var idClaims = Claims(tokens.Str("id_token"));
        var accessInfo = accessClaims.Field("https://api.openai.com/auth");
        var idInfo = idClaims.Field("https://api.openai.com/auth");
        if (accessInfo is not JsonObject || accessClaims.Unix("exp") is null)
            throw new InvalidDataException(L.T("Нужен токен доступа от Codex."));
        var claimId = accessInfo.Str("chatgpt_account_id");
        if (tokens.Str("account_id") is { } savedId && claimId is not null && savedId != claimId)
            throw new InvalidDataException(L.T("Идентификатор аккаунта не совпадает с токеном."));
        var id = tokens.Str("account_id") ?? accessInfo.Str("chatgpt_account_id") ?? idInfo.Str("chatgpt_account_id");
        var user = accessInfo.Str("chatgpt_user_id") ?? idInfo.Str("chatgpt_user_id")
            ?? accessInfo.Str("user_id") ?? idInfo.Str("user_id") ?? accessClaims.Str("sub") ?? idClaims.Str("sub");
        var identity = user is null
            ? id ?? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(access)))
            : $"{user}|{id}";
        var refresh = tokens.Str("refresh_token");
        var full = idClaims is not null && !string.IsNullOrWhiteSpace(refresh);
        return new AuthInfo(identity, id, idClaims.Str("email")
            ?? accessClaims.Field("https://api.openai.com/profile").Str("email"),
            accessInfo.Str("chatgpt_plan_type") ?? idInfo.Str("chatgpt_plan_type"),
            accessClaims.Unix("exp"), idInfo.Date("chatgpt_subscription_active_until"), access, refresh, full,
            auth.Date("last_refresh"), accessClaims.Unix("iat"));
    }

    private static JsonNode? Claims(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var parts = token.Split('.');
        if (parts.Length != 3 || parts.Any(string.IsNullOrWhiteSpace)) return null;
        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            return JsonNode.Parse(Convert.FromBase64String(payload.PadRight((payload.Length + 3) / 4 * 4, '=')));
        }
        catch (Exception error) when (error is FormatException or JsonException)
        {
            return null;
        }
    }
}

internal sealed class ProfileStore(string directory, string activePath)
{
    internal string DirectoryPath => directory;
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private string VaultPath => Path.Combine(directory, "profiles.json");
    public string ActivePath { get; } = activePath;
    public List<Profile> Profiles { get; private set; } = [];

    public void LoadForStartup()
    {
        bool fresh = !File.Exists(PreferencesPath);
        Load();
        if (fresh)
        {
            AutoImport = AutoRestart = AutoSwitch = AutoResume = true;
            SavePreferences(AutoImport, ignored, AutoRestart);
        }
        // Only the active user's full, unexpired sign-in. Usage remains unverified until the server responds.
        if (!AutoImport || Active() is not { } current) return;
        try
        {
            var info = AuthDocument.Inspect(current);
            if (Active() is { } again && SameCredentials(info, AuthDocument.Inspect(again)))
            {
                if (ShouldAutoImport(info)) Add(current);
                else if (info.Full && info.Expires > DateTimeOffset.UtcNow) SyncActive(current);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException
            or InvalidDataException or FormatException or ArgumentException or JsonException)
        { /* Keep saved profiles accessible. The live watcher retries after startup. */ }
    }

    public void Load()
    {
        if (File.Exists(VaultPath))
            Profiles = JsonSerializer.Deserialize<List<Profile>>(File.ReadAllBytes(VaultPath)) ?? [];
        if (File.Exists(PreferencesPath)
            && JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(PreferencesPath)) is { } settings)
        {
            AutoImport = settings.AutoImport;
            AutoRestart = AutoSwitch = settings.AutoRestart;
            AutoResume = settings.AutoResume;
            Language = settings.Language is "ru" or "en" ? settings.Language : null;
            ignored = settings.Ignored ?? [];
        }
    }

    public void Save() => WriteAtomic(VaultPath, JsonSerializer.SerializeToUtf8Bytes(Profiles, Indented));

    internal static ProfileNotes OpenNotes(Profile profile)
    {
        if (profile.ProtectedNotes is not { } encrypted) return new ProfileNotes();
        var bytes = ProtectedData.Unprotect(encrypted, profile.Id.ToByteArray(), DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<ProfileNotes>(bytes) ?? throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal void SaveNotes(Profile profile, ProfileNotes notes)
    {
        if (!Profiles.Contains(profile)) throw new InvalidDataException(L.T("Профиль больше не существует."));
        var previous = profile.ProtectedNotes;
        profile.ProtectedNotes = ProtectNotes(profile, notes);
        try { Save(); }
        catch
        {
            profile.ProtectedNotes = previous;
            throw;
        }
    }

    internal static byte[]? ProtectNotes(Profile profile, ProfileNotes notes)
    {
        notes.Validate();
        if (notes.IsEmpty) return null;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(notes);
        try { return ProtectedData.Protect(bytes, profile.Id.ToByteArray(), DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public static JsonObject? Open(Profile profile)
    {
        if (profile.ProtectedAuth is not { } encrypted) return null;
        var bytes = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
        try { return JsonNode.Parse(bytes)?.AsObject(); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public static void SetAuth(Profile profile, JsonObject auth)
    {
        var bytes = Encoding.UTF8.GetBytes(auth.ToJsonString());
        try
        {
            profile.ProtectedAuth = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
            profile.DesktopUnavailable = false;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public static AuthInfo? TryInfo(Profile profile)
    {
        AuthInfo? info = null;
        try { info = Open(profile) is { } auth ? AuthDocument.Inspect(auth) : null; }
        catch (Exception e) when (e is CryptographicException or InvalidDataException or JsonException
            or InvalidOperationException or FormatException or ArgumentException) { }
        profile.IdentityCache = (profile.ProtectedAuth, info?.Identity);
        return info;
    }

    public static string? IdentityOf(Profile profile)
    {
        if (profile.ProtectedAuth != profile.IdentityCache.Encrypted)
            return TryInfo(profile)?.Identity;
        return profile.IdentityCache.Identity;
    }

    // Only explicit user actions reorder the row. Polling never moves cards.
    public IReadOnlyList<Profile> DisplayProfiles() => Profiles;
    public int Position(Profile profile) => Profiles.IndexOf(profile) + 1;

    internal void SortCardsOnce()
    {
        var regular = Profiles.Where(p => !p.Pinned).OrderBy(LimitGroup)
            .ThenBy(p => p.Usage?.Short?.Used ?? 101)
            .ThenBy(p => p.Usage?.Week?.Used ?? 101);
        var next = Profiles.Where(p => p.Pinned).Concat(regular).ToList();
        if (!Profiles.SequenceEqual(next)) SaveOrder(next);
    }

    private void SaveOrder(List<Profile> next)
    {
        var previous = Profiles;
        Profiles = next;
        try { Save(); }
        catch { Profiles = previous; throw; }
    }

    private static int LimitGroup(Profile profile)
    {
        if (profile.Usage?.Week?.Used >= 100) return 3;
        if (profile.SignInRequired || profile.Problem is not null
            || profile.Usage is not { Short: not null, Week: not null }) return 2;
        return profile.Usage.Short.Used >= 100 ? 1 : 0;
    }

    internal bool PinnedAt(Profile profile, int destination)
    {
        // Only the moved card changes membership when it crosses the prefix.
        var remainingPins = Profiles.Count(p => p.Pinned && p != profile);
        return destination < remainingPins || (destination == remainingPins && profile.Pinned);
    }

    internal void TogglePin(Profile profile)
    {
        if (!Profiles.Contains(profile)) return;
        var previous = Profiles;
        Profiles = Profiles.Where(p => p != profile).ToList();
        profile.Pinned = !profile.Pinned;
        Profiles.Insert(Profiles.Count(p => p.Pinned), profile);
        try { Save(); }
        catch
        {
            Profiles = previous;
            profile.Pinned = !profile.Pinned;
            throw;
        }
    }

    public bool Move(Profile profile, int insertion)
    {
        var next = Profiles.ToList();
        int from = next.IndexOf(profile);
        if (from < 0) return false;
        int to = Math.Clamp(insertion, 0, next.Count);
        if (to > from) to--;
        if (from == to) return false;
        next.RemoveAt(from);
        next.Insert(to, profile);
        var previousPin = profile.Pinned;
        profile.Pinned = PinnedAt(profile, to);
        try { SaveOrder(next); }
        catch { profile.Pinned = previousPin; throw; }
        return true;
    }

    // A restored label is display metadata. It grants no access and never participates in quota checks.
    private sealed record CardLabel(string Email, string AccountKey);
    private static byte[] CardEntropy(Profile p) => Encoding.UTF8.GetBytes("card-label:" + p.Id.ToString("N"));

    internal static Profile RestoredCard(int number, bool pinned, string email, string identity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        var card = new Profile { Number = number, Pinned = pinned };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new CardLabel(email, Fingerprint(identity)));
        try { card.ProtectedCardLabel = ProtectedData.Protect(bytes, CardEntropy(card), DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        return card;
    }

    private static CardLabel? PendingLabel(Profile p)
    {
        if (p.ProtectedAuth != null || p.ProtectedCardLabel is not { } encrypted) return null;
        try
        {
            var bytes = ProtectedData.Unprotect(encrypted, CardEntropy(p), DataProtectionScope.CurrentUser);
            try { return JsonSerializer.Deserialize<CardLabel>(bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception e) when (e is CryptographicException or JsonException or ArgumentException) { return null; }
    }

    internal static string? PendingAddress(Profile p) => PendingLabel(p)?.Email;

    public void ValidateImport(JsonObject auth, Profile? preferred = null) =>
        ResolveCard(AuthDocument.Inspect(auth), preferred);

    private Profile? ResolveCard(AuthInfo incoming, Profile? preferred)
    {
        var key = Fingerprint(incoming.Identity);
        var pending = Profiles.FirstOrDefault(p => PendingLabel(p)?.AccountKey == key);
        if (preferred is { ProtectedCardLabel: not null } && preferred != pending)
            throw new InvalidDataException(L.T("Войдите в аккаунт этой карточки."));
        if (pending != null && preferred != null && pending != preferred)
            throw new InvalidDataException(L.F("Аккаунт на карточке №{0}.", Position(pending)));
        preferred ??= pending;
        var existing = Profiles.FirstOrDefault(p => TryInfo(p)?.Identity == incoming.Identity);
        if (existing != null && existing != preferred)
            throw new InvalidDataException(L.F("Аккаунт уже сохранён в профиле №{0}.", Position(existing)));
        var previous = preferred is null ? null : TryInfo(preferred);
        if (preferred is { SessionFailure: SessionFailure.Revoked } && previous != null
            && SameCredentials(previous, incoming))
            throw new InvalidDataException(L.T("Сеанс завершён. Войдите заново через браузер."));
        if (preferred?.ProtectedNotes is not null && previous is not null && previous.Identity != incoming.Identity)
            throw new InvalidDataException(L.T("В профиле есть заметки. Добавьте аккаунт отдельно."));
        if (previous?.Identity == incoming.Identity && previous.Full && !incoming.Full)
            throw new InvalidDataException(L.T("Для обновления этого профиля вставьте полный auth.json."));
        return preferred;
    }

    public Profile Add(JsonObject auth, Profile? preferred = null)
    {
        preferred = ResolveCard(AuthDocument.Inspect(auth), preferred);
        var profile = preferred ?? new Profile { Number = Profiles.Select(p => p.Number).DefaultIfEmpty().Max() + 1 };
        var previous = profile.ProtectedAuth;
        var label = profile.ProtectedCardLabel;
        var previousFailure = profile.SessionFailure;
        SetAuth(profile, auth);
        profile.ProtectedCardLabel = null;
        profile.SignInRequired = false;
        bool added = !Profiles.Contains(profile);
        if (added) Profiles.Add(profile);
        try { Save(); }
        catch
        {
            profile.ProtectedAuth = previous;
            profile.ProtectedCardLabel = label;
            profile.SessionFailure = previousFailure;
            if (added) Profiles.Remove(profile);
            throw;
        }
        profile.Problem = null;
        profile.Usage = null;
        return profile;
    }

    public bool AutoImport { get; private set; }
    public bool AutoRestart { get; private set; }
    public bool AutoSwitch { get; private set; }
    public bool AutoResume { get; private set; }
    internal bool AutoContinue => AutoResume;
    public string? Language { get; private set; }
    public void SetLanguage(string? language)
    {
        if (language is not (null or "ru" or "en")) throw new ArgumentException("Unsupported language");
        WriteAtomic(PreferencesPath, JsonSerializer.SerializeToUtf8Bytes(
            new Preferences(AutoImport, ignored, AutoRestart, language, AutoResume), Indented));
        Language = language;
    }
    private string PreferencesPath => Path.Combine(directory, "preferences.json");
    private HashSet<string> ignored = new(StringComparer.Ordinal);

    public void SetAutoImport(bool enabled)
    {
        SavePreferences(enabled, ignored, AutoRestart);
        AutoImport = enabled;
    }

    public void SetAutoRestart(bool enabled)
    {
        SavePreferences(AutoImport, ignored, enabled);
        AutoRestart = AutoSwitch = enabled;
    }

    internal void SetAutoSwitchOnly(bool enabled) => AutoSwitch = enabled;
    internal void SetAutoRestartOnly(bool enabled) => AutoRestart = enabled;

    public void SetAutoResume(bool enabled)
    {
        WriteAtomic(PreferencesPath, JsonSerializer.SerializeToUtf8Bytes(
            new Preferences(AutoImport, ignored, AutoRestart, Language, enabled), Indented));
        AutoResume = enabled;
    }

    public bool ShouldAutoImport(AuthInfo info) => AutoImport && info.Full
        && info.Expires > DateTimeOffset.UtcNow
        && !ignored.Contains(Fingerprint(info.Identity))
        && Profiles.All(p => IdentityOf(p) != info.Identity);

    public void RemoveProfiles(IReadOnlyCollection<Profile> profiles)
    {
        var previous = Profiles.ToList();
        var excluded = new HashSet<string>(ignored, StringComparer.Ordinal);
        foreach (var profile in profiles)
        {
            if (TryInfo(profile) is { } info) excluded.Add(Fingerprint(info.Identity));
            else if (PendingLabel(profile) is { } label) excluded.Add(label.AccountKey);
            Profiles.Remove(profile);
        }
        try
        {
            if (!excluded.SetEquals(ignored)) SavePreferences(AutoImport, excluded, AutoRestart);
            Save();
            ignored = excluded;
        }
        catch
        {
            Profiles = previous;
            throw;
        }
    }

    private static string Fingerprint(string identity) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));

    private void SavePreferences(bool enabled, HashSet<string> excluded, bool restart) =>
        WriteAtomic(PreferencesPath, JsonSerializer.SerializeToUtf8Bytes(new Preferences(enabled, excluded, restart, Language, AutoResume), Indented));

    private sealed record Preferences(bool AutoImport, HashSet<string> Ignored, bool AutoRestart = false,
        string? Language = null, bool AutoResume = false);

    public JsonObject? Active()
    {
        try { return AuthDocument.Read(File.ReadAllText(ActivePath)); }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or FormatException or ArgumentException)
        { return null; }
    }

    public string? ActiveIdentity() => Active() is { } auth ? AuthDocument.Inspect(auth).Identity : null;

    public string? AppliedIdentity()
    {
        if (Active() is not { } auth) return null;
        var current = AuthDocument.Inspect(auth);
        var profile = Profiles.FirstOrDefault(p => IdentityOf(p) == current.Identity);
        return profile is not null && TryInfo(profile) is { } saved && SameCredentials(current, saved)
            ? current.Identity : null;
    }

    public void RecordSessionFailure(Profile profile, SessionFailure failure)
    {
        if (profile.SessionFailure == failure) return;
        profile.SessionFailure = failure;
        Save();
        try
        {
            var log = Path.Combine(directory, "auth-health.log");
            var line = $"{DateTimeOffset.UtcNow:O}\t{profile.Number}\t{failure}{Environment.NewLine}";
            if (File.Exists(log) && new FileInfo(log).Length > 128 * 1024) File.WriteAllText(log, line);
            else File.AppendAllText(log, line);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public void SaveUpdatedAuth(Profile profile, JsonObject next)
    {
        var previous = profile.ProtectedAuth;
        var previousFailure = profile.SessionFailure;
        SetAuth(profile, next);
        profile.SignInRequired = false;
        try { Save(); }
        catch
        {
            profile.ProtectedAuth = previous;
            profile.SessionFailure = previousFailure;
            throw;
        }
        profile.Problem = null;
        profile.Usage = null;
    }

    public Profile? SyncActive(JsonObject active)
    {
        var incoming = AuthDocument.Inspect(active);
        if (!incoming.Full) return null;
        foreach (var profile in Profiles)
        {
            if (IdentityOf(profile) != incoming.Identity) continue;
            var saved = TryInfo(profile);
            if (saved?.Identity != incoming.Identity) continue;
            if (saved.Full && (SameCredentials(saved, incoming) || !IsAtLeastAsNew(incoming, saved))) return null;
            SaveUpdatedAuth(profile, active);
            return profile;
        }
        return null;
    }

    public static bool SameCredentials(AuthInfo a, AuthInfo b) =>
        a.Identity == b.Identity && a.Access == b.Access && a.Refresh == b.Refresh;

    private static bool IsAtLeastAsNew(AuthInfo candidate, AuthInfo saved)
    {
        if (candidate.LastRefresh is { } candidateRefresh && saved.LastRefresh is { } savedRefresh
            && candidateRefresh != savedRefresh)
            return candidateRefresh > savedRefresh;
        if (candidate.Issued is { } candidateIssued && saved.Issued is { } savedIssued && candidateIssued != savedIssued)
            return candidateIssued > savedIssued;
        return candidate.Expires >= saved.Expires;
    }

    public void Activate(Profile profile, string? expectedActive = null, bool enforceExpectedActive = false,
        Func<bool>? canCommit = null)
    {
        if (profile.SignInRequired) throw new InvalidDataException(L.T("Нужен повторный вход в аккаунт."));
        if (Open(profile) is not { } next) throw new InvalidDataException(L.T("Сначала войдите в аккаунт."));
        var info = AuthDocument.Inspect(next);
        if (!info.Full) throw new InvalidDataException(L.T("Для переключения нужен полный auth.json."));
        if (info.Expires is not { } expires || expires <= DateTimeOffset.UtcNow)
            throw new InvalidDataException(L.T("Срок входа истёк. Проверьте профиль."));

        var previous = File.Exists(ActivePath) ? File.ReadAllBytes(ActivePath) : null;
        var previousHash = previous is null ? null : SHA256.HashData(previous);
        JsonObject? active = null;
        if (previous != null)
        {
            try { active = AuthDocument.Read(Encoding.UTF8.GetString(previous)); }
            catch (Exception e) when (e is InvalidDataException or JsonException) { }
        }
        var currentInfo = active is null ? null : AuthDocument.Inspect(active);
        if (enforceExpectedActive && currentInfo?.Identity != expectedActive)
            throw new InvalidDataException(L.T("За время проверки Codex сменил аккаунт. Повторите выбор."));
        if (currentInfo?.Identity == info.Identity)
        {
            if (SameCredentials(currentInfo, info)) return;
            if (!IsAtLeastAsNew(info, currentInfo))
                throw new InvalidDataException(L.T("Вход изменился. Обновите профиль."));
        }
        if (active != null) SyncActive(active);

        if (previous != null)
        {
            try
            {
                WriteAtomic(Path.Combine(directory, "previous-auth.dpapi"),
                    ProtectedData.Protect(previous, null, DataProtectionScope.CurrentUser));
            }
            finally { CryptographicOperations.ZeroMemory(previous); }
        }
        var bytes = Encoding.UTF8.GetBytes(next.ToJsonString(Indented));
        try { WriteAtomic(ActivePath, bytes, expectedContents: FileSnapshot); }
        finally { CryptographicOperations.ZeroMemory(bytes); }

        bool FileSnapshot()
        {
            if (canCommit is not null && !canCommit())
                throw new InvalidDataException(L.T("Дождитесь выхода из Codex."));
            if (previous == null) return !File.Exists(ActivePath);
            var current = File.ReadAllBytes(ActivePath);
            try
            {
                return CryptographicOperations.FixedTimeEquals(SHA256.HashData(current), previousHash!);
            }
            finally { CryptographicOperations.ZeroMemory(current); }
        }
    }

    private static void WriteAtomic(string path, byte[] data, Func<bool>? expectedContents = null)
    {
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, $".switchertool-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(true);
            }
            if (expectedContents is not null && !expectedContents())
                throw new InvalidDataException(L.T("Вход обновлён. Повторите выбор."));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
