using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace SwitcherTool;

internal sealed record ProfileNotes(string Login = "", string Password = "", string Mail = "",
    string MailPassword = "", string TwoFactor = "")
{
    private const string Unrecognized = "Поля не распознаны.";
    private static readonly Regex ChatPrefix = new(@"^\[[\d./-]+\s+\d{1,2}:\d{2}(?::\d{2})?\]\s*[^:]+:\s*");
    private static readonly Regex EmailAddress = new(@"^[^\s@:|]+@[^\s@:|]+\.[^\s@:|]+$");
    private static readonly Regex MailSection = new(@"^(?:доступ\s+к\s+почте(?:\s*\([^)]*\))?|данные\s+(?:для\s+)?почты|почтовый аккаунт)\s*:$", RegexOptions.IgnoreCase);

    internal bool IsEmpty => Login.Length == 0 && Password.Length == 0 && Mail.Length == 0
        && MailPassword.Length == 0 && TwoFactor.Length == 0;

    internal static ProfileNotes Parse(string input, string? expectedLogin = null)
    {
        var lines = SplitLines(input);
        if (lines.Length > 1)
        {
            var records = ReadRecords(lines);
            if (records.Count > 0)
            {
                var matches = records.Where(item => string.Equals(item.Login, expectedLogin, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length == 1) return matches[0];
                if (expectedLogin is null && records.Count == 1) return records[0];
                throw new InvalidDataException(matches.Length > 1 ? "Есть разные записи." : "Логин не найден.");
            }
        }
        return ParseFields(lines);
    }

    internal static IReadOnlyList<ProfileNotes> ReadRecords(string input) => ReadRecords(SplitLines(input));

    private static string[] SplitLines(string input)
    {
        if (input.Length > 16_384) throw new InvalidDataException("Блок слишком длинный.");
        return input.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static IReadOnlyList<ProfileNotes> ReadRecords(string[] lines)
    {
        var records = new List<ProfileNotes>();
        var remaining = new List<string>();
        foreach (var line in lines)
        {
            var prefix = ChatPrefix.Match(line);
            var entry = prefix.Success ? line[prefix.Length..] : line;
            if (ParseRow(entry) is { } record) records.Add(record);
            else if (!prefix.Success) remaining.Add(line);
        }
        try
        {
            if (ParseFields(remaining.ToArray()) is { } record && EmailAddress.IsMatch(record.Login)
                && record.Password.Length > 0) records.Add(record);
        }
        catch (InvalidDataException) { }
        return records.Distinct().ToArray();
    }

    private static ProfileNotes ParseFields(string[] lines)
    {
        if (lines.Length == 1)
        {
            var line = StripNumber(ChatPrefix.Replace(lines[0], "", 1));
            if (ParseRow(line) is { } record) return record;
            if (line.IndexOf(':') is > 0 and var colon && EmailAddress.IsMatch(line[..colon].Trim()))
                return FromPosition([line[..colon].Trim(), line[(colon + 1)..].Trim()]);
        }
        if (lines.Length >= 2 && EmailAddress.IsMatch(lines[0]))
        {
            if (lines.Length <= 2 || lines.Skip(2).All(line => ReadField(line).Field.Length == 0))
                return FromPosition(lines);

            var optional = ParseFields(lines[2..]);
            if (optional.Login.Length > 0 || optional.Password.Length > 0) throw new InvalidDataException(Unrecognized);
            return FromPosition(lines[..2]).Merge(optional);
        }
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var positional = new List<string>();
        bool mailbox = false;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (MailSection.IsMatch(line))
            {
                mailbox = true;
                continue;
            }
            if (Regex.IsMatch(line, @"^данные для входа в [\p{L}\p{N} ._-]+:$", RegexOptions.IgnoreCase)) continue;
            if (line.Equals("Старый пароль:", StringComparison.OrdinalIgnoreCase) && mailbox && i + 1 < lines.Length
                && ReadField(lines[i + 1]).Field.Length == 0)
            {
                i++;
                continue;
            }
            if (line.Equals("Логин и пароль:", StringComparison.OrdinalIgnoreCase) && i + 1 < lines.Length
                && lines[i + 1].IndexOf(':') is > 0 and var colon
                && values.TryGetValue(mailbox ? "mail" : "login", out var login)
                && values.TryGetValue(mailbox ? "mail-password" : "password", out var password)
                && string.Equals(lines[i + 1][..colon], login, StringComparison.OrdinalIgnoreCase)
                && lines[i + 1][(colon + 1)..] == password)
            {
                i++;
                continue;
            }
            if (line.StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase))
            {
                Add("totp", line, values);
                continue;
            }
            var (field, cut) = ReadField(line);
            if (mailbox) field = field switch { "login" => "mail", "password" => "mail-password", _ => field };
            if (field.Length == 0) positional.Add(line);
            else
            {
                var value = line[(cut + 1)..].Trim();
                if (value.Length == 0)
                {
                    if (i + 1 == lines.Length || lines[i + 1].EndsWith(':'))
                        throw new InvalidDataException("Нет значения.");
                    value = lines[++i];
                }
                Add(field, value, values);
            }
        }

        if (positional.Count > 0)
        {
            if (values.Keys.Any(key => key != "totp")) throw new InvalidDataException(Unrecognized);
            var fields = FromPosition(positional.ToArray());
            if (fields.TwoFactor.Length > 0 && values.ContainsKey("totp"))
                throw new InvalidDataException("Два ключа 2FA.");
            return fields.Merge(new ProfileNotes(TwoFactor: Get("totp")));
        }

        var result = new ProfileNotes(Get("login"), Get("password"), Get("mail"), Get("mail-password"), Get("totp"));
        if (result.IsEmpty) throw new InvalidDataException(lines.Length == 0 ? "Буфер пуст." : Unrecognized);
        result.Validate();
        return result;

        string Get(string field) => values.GetValueOrDefault(field, "");
    }

    private static (string Field, int Cut) ReadField(string line)
    {
        int cut = line.IndexOfAny([':', '=']);
        var name = cut < 1 ? "" : line[..cut].Trim().ToLowerInvariant();
        return (name switch
        {
            "login" or "email" or "username" or "account" or "логин" or "логин аккаунта" or "аккаунт" => "login",
            "pass" or "password" or "пароль" or "пароль аккаунта" => "password",
            "mail" or "mail login" or "mail email" or "почта" or "логин почты" => "mail",
            "mail password" or "mail pass" or "пароль почты" => "mail-password",
            "2fa" or "2 фа" or "totp" or "secret" or "2fa key" or "ключ 2fa" or "секрет" or "ключ аутентификатора" => "totp",
            _ => ""
        }, cut);
    }

    private static ProfileNotes FromPosition(string[] fields)
    {
        if (fields.Length is < 2 or > 5 || fields.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException(Unrecognized);
        var notes = new ProfileNotes(fields[0], fields[1]);
        if (fields.Length == 3) notes = notes with { TwoFactor = fields[2] };
        if (fields.Length >= 4)
        {
            int mail = fields.Length == 5 && !EmailAddress.IsMatch(fields[2]) ? 3 : 2;
            if (!EmailAddress.IsMatch(fields[mail])) throw new InvalidDataException(Unrecognized);
            notes = notes with { Mail = fields[mail], MailPassword = fields[mail + 1],
                TwoFactor = fields.Length == 5 ? fields[mail == 2 ? 4 : 2] : "" };
        }
        notes.Validate();
        return notes;
    }

    private static ProfileNotes? ParseRow(string line)
    {
        var entry = StripNumber(line);
        var separator = entry.Contains('\t') ? "\t" : entry.Contains('|') ? "|" : "----";
        var columns = entry.Split(separator, StringSplitOptions.TrimEntries);
        if (columns.Length >= 4 && separator == "----"
            && Uri.TryCreate(columns[^1], UriKind.Absolute, out var link) && link.Scheme is "http" or "https")
            columns = columns[..^1];
        if (columns.Length < 2 || !EmailAddress.IsMatch(columns[0])) return null;
        try { return FromPosition(columns); }
        catch (InvalidDataException) { return null; }
    }

    private static string StripNumber(string value) => Regex.Replace(value, @"^\s*\d{1,3}[.)]\s*", "");

    private static void Add(string field, string value, Dictionary<string, string> values)
    {
        if (!values.TryAdd(field, value))
            throw new InvalidDataException("Поле указано дважды.");
    }

    internal void Validate()
    {
        if (Login.Length > 512 || Mail.Length > 512 || Password.Length > 2048 || MailPassword.Length > 2048
            || TwoFactor.Length > 4096)
            throw new InvalidDataException("Одно из полей слишком длинное.");
        if (TwoFactor.Length != 0)
        {
            using var key = TotpKey.Parse(TwoFactor);
        }
    }

    // Applying a paste updates only explicitly supplied fields. Saving the editor commits the result.
    internal ProfileNotes Merge(ProfileNotes incoming) => new(
        Present(incoming.Login, Login), Present(incoming.Password, Password), Present(incoming.Mail, Mail),
        Present(incoming.MailPassword, MailPassword), Present(incoming.TwoFactor, TwoFactor));

    private static string Present(string incoming, string fallback) => incoming.Length == 0 ? fallback : incoming;

    public override string ToString() => nameof(ProfileNotes);
}

internal sealed class TotpKey(byte[] secret, string algorithm, int digits, int period) : IDisposable
{
    internal static TotpKey Parse(string input)
    {
        string key = input;
        string algorithm = "SHA1";
        int digits = 6, period = 30;
        if (input.StartsWith("otpauth:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(input, UriKind.Absolute, out var uri)
                || !string.Equals(uri.Host, "totp", StringComparison.OrdinalIgnoreCase))
                throw InvalidKey();
            var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = pair.Split('=', 2);
                if (parts.Length != 2 || !options.TryAdd(Uri.UnescapeDataString(parts[0]), Uri.UnescapeDataString(parts[1])))
                    throw InvalidKey();
            }
            key = options.GetValueOrDefault("secret", "");
            algorithm = options.GetValueOrDefault("algorithm", "SHA1").ToUpperInvariant();
            if (options.TryGetValue("digits", out var d) && (!int.TryParse(d, out digits) || digits is not (6 or 8)))
                throw InvalidKey();
            if (options.TryGetValue("period", out var p) && (!int.TryParse(p, out period) || period is < 15 or > 120))
                throw InvalidKey();
        }
        if (algorithm is not ("SHA1" or "SHA256" or "SHA512")) throw InvalidKey();
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var normalized = new string(key.Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray()).TrimEnd('=').ToUpperInvariant();
        if (normalized.Length is < 8 or > 256 || normalized.Length % 8 is 1 or 3 or 6) throw InvalidKey();
        if (normalized.Any(c => alphabet.IndexOf(c) < 0)) throw InvalidKey();

        var bytes = new byte[normalized.Length * 5 / 8];
        int bits = 0, buffer = 0, index = 0;
        foreach (var c in normalized)
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c);
            bits += 5;
            if (bits < 8) continue;
            bits -= 8;
            bytes[index++] = (byte)(buffer >> bits);
            buffer &= (1 << bits) - 1;
        }
        if (buffer == 0) return new TotpKey(bytes, algorithm, digits, period);
        CryptographicOperations.ZeroMemory(bytes);
        throw InvalidKey();
    }

    private static InvalidDataException InvalidKey() =>
        new("Для 2FA укажите ключ.");

    internal (string Code, int SecondsLeft) At(DateTimeOffset now)
    {
        var seconds = now.ToUnixTimeSeconds();
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, seconds / period);
        var digest = algorithm switch
        {
            "SHA256" => HMACSHA256.HashData(secret, counter),
            "SHA512" => HMACSHA512.HashData(secret, counter),
            _ => HMACSHA1.HashData(secret, counter)
        };
        try
        {
            int offset = digest[^1] & 15;
            int value = BinaryPrimitives.ReadInt32BigEndian(digest.AsSpan(offset)) & int.MaxValue;
            value %= digits == 8 ? 100_000_000 : 1_000_000;
            return (value.ToString(digits == 8 ? "D8" : "D6", CultureInfo.InvariantCulture), period - (int)(seconds % period));
        }
        finally { CryptographicOperations.ZeroMemory(digest); }
    }

    public void Dispose() => CryptographicOperations.ZeroMemory(secret);
}
