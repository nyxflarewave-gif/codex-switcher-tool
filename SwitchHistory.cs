using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SwitcherTool;

internal sealed record SwitchHistoryEntry(DateTimeOffset At, Guid From, Guid To, string Mode,
    UsageJournal.Explanation? Explanation, string Cause, int? FiveHour, int? Weekly)
{
    internal string Outcome { get; set; } = "applied";
    internal string Reason => Explanation is { } saved ? CauseText(saved.Cause) + " — " + ChoiceText(saved.Choice)
        : Cause + L.T(" — причина выбора не записана");
    internal string Result => Outcome switch
    {
        "confirmed" => L.T("Codex открыт"),
        "reopened" => L.T("Вход ещё не подтверждён"),
        "launchFailed" => L.T("Не удалось открыть Codex"),
        "checkFailed" => L.T("Вход не подтверждён"),
        "quotaChanged" => L.T("Лимит изменился после запуска"),
        "deferred" => L.T("Вход изменился после запуска"),
        _ => Mode is "preparation" or "forecast" ? L.T("Подготовлен к запуску") : L.T("Профиль выбран")
    };
    internal string Route => Explanation is { FromPosition: > 0, ToPosition: > 0 } saved
        ? L.F("№{0:00} → №{1:00}", saved.FromPosition, saved.ToPosition) : L.T("Смена аккаунта");
    internal string Quota => FiveHour is { } five && Weekly is { } week ? L.F("5 ч — {0}% · неделя — {1}%", five, week) : "";
    internal static string CauseText(UsageJournal.SwitchCause cause) => cause switch
    {
        UsageJournal.SwitchCause.FiveHour => L.T("Лимит 5 часов"),
        UsageJournal.SwitchCause.Weekly => L.T("Недельный лимит"),
        UsageJournal.SwitchCause.Both => L.T("Оба лимита"),
        UsageJournal.SwitchCause.UsageDenied => L.T("Codex сообщил о лимите"),
        UsageJournal.SwitchCause.Free => L.T("Тариф Free"),
        UsageJournal.SwitchCause.Forecast => L.T("Прогноз расхода"),
        _ => L.T("Подготовка профиля")
    };
    private static string ChoiceText(UsageJournal.SwitchChoice choice) => choice switch
    {
        UsageJournal.SwitchChoice.OnlyAvailable => L.T("единственный проверенный резерв"),
        UsageJournal.SwitchChoice.ExpiringSubscription => L.T("близкий срок подписки"),
        UsageJournal.SwitchChoice.LongerRunway => L.T("больше времени до исчерпания"),
        _ => L.T("запас лимитов и сроки сбросов")
    };
}

internal static class SwitchHistory
{
    private const int MaxEntries = 20;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    internal static IReadOnlyList<SwitchHistoryEntry> Read(string directory)
    {
        var rows = new List<SwitchHistoryEntry>();
        var pending = new Dictionary<(Guid, Guid), SwitchHistoryEntry>();
        var quota = new Dictionary<Guid, (string Plan, int? Five, int? Week)>();
        var seen = new HashSet<(DateTimeOffset, Guid, Guid)>();
        foreach (var name in new[] { "usage-journal.previous.jsonl", "usage-journal.jsonl" })
        {
            foreach (var line in ReadLines(Path.Combine(directory, name)))
            {
                try
                {
                    using var document = JsonDocument.Parse(line);
                    var root = document.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) continue;
                    var kind = Text(root, "kind");
                    if (kind is "started" or "activeChanged") { pending.Clear(); continue; }
                    if (!Guid.TryParse(Text(root, "profile"), out var from)) continue;
                    if (kind == "quota")
                    {
                        quota[from] = (Text(root, "plan"), Remaining(root, "fiveHour"), Remaining(root, "weekly"));
                        continue;
                    }
                    if (kind != "decision" || !Guid.TryParse(Text(root, "reserve"), out var to) || from == to) continue;
                    var outcome = Text(root, "result");
                    if (outcome == "applied")
                    {
                        if (!DateTimeOffset.TryParse(Text(root, "at"), out var at) || !seen.Add((at, from, to))) continue;
                        var mode = Text(root, "mode");
                        UsageJournal.Explanation? explanation = null;
                        if (root.TryGetProperty("explanation", out var saved))
                        {
                            try { explanation = saved.Deserialize<UsageJournal.Explanation>(Json); }
                            catch (JsonException) { }
                            if (explanation is not null && (explanation.FiveHour is < 0 or > 100 || explanation.Weekly is < 0 or > 100
                                || !Enum.IsDefined(explanation.Cause) || !Enum.IsDefined(explanation.Choice))) explanation = null;
                        }
                        quota.TryGetValue(from, out var previous);
                        quota.TryGetValue(to, out var target);
                        string cause = mode == "forecast" ? L.T("Прогноз расхода") : mode == "preparation" ? L.T("Подготовка профиля")
                            : previous.Plan == "free" ? L.T("Тариф Free") : previous.Five == 0 && previous.Week == 0 ? L.T("Оба лимита")
                            : previous.Week == 0 ? L.T("Недельный лимит") : previous.Five == 0 ? L.T("Лимит 5 часов") : L.T("Автосмена");
                        var row = new SwitchHistoryEntry(at, from, to, mode, explanation, cause,
                            explanation?.FiveHour ?? target.Five, explanation?.Weekly ?? target.Week);
                        rows.Add(row);
                        pending[(from, to)] = row;
                        if (rows.Count > MaxEntries)
                        {
                            var removed = rows[0]; rows.RemoveAt(0);
                            if (pending.GetValueOrDefault((removed.From, removed.To)) == removed) pending.Remove((removed.From, removed.To));
                        }
                    }
                    else if (pending.TryGetValue((from, to), out var row)
                        && outcome is "confirmed" or "reopened" or "launchFailed" or "checkFailed" or "quotaChanged" or "deferred")
                    {
                        row.Outcome = outcome;
                        if (outcome != "reopened") pending.Remove((from, to));
                    }
                }
                catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException or ArgumentException) { }
            }
        }
        return rows.OrderByDescending(row => row.At).ToArray();
    }

    private static string Text(JsonElement node, string key) => node.TryGetProperty(key, out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private static int? Remaining(JsonElement node, string key) => node.TryGetProperty(key, out var window)
        && window.ValueKind == JsonValueKind.Object && window.TryGetProperty("remaining", out var remaining)
        && remaining.TryGetInt32(out var value) && value is >= 0 and <= 100 ? value : null;

    private static IEnumerable<string> ReadLines(string path)
    {
        FileStream stream;
        try { stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (FileNotFoundException) { yield break; }
        catch (DirectoryNotFoundException) { yield break; }
        using (stream)
        {
            long start = Math.Max(0, stream.Length - 8 * 1024 * 1024);
            long remaining = stream.Length - start;
            stream.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(stream);
            if (start > 0) reader.ReadLine();
            while (remaining > 0 && reader.ReadLine() is { } line)
            {
                remaining -= System.Text.Encoding.UTF8.GetByteCount(line) + 1;
                if (line.Length <= 32_768) yield return line;
            }
        }
    }
}
