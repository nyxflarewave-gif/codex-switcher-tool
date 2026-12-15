using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SwitcherTool;

// Detection/receipt rules adapted from the MIT projects in THIRD-PARTY-NOTICES.md.
// Queue insertion is an ordinary Codex user message, not a second CLI executor.
internal static class CodexContinuation
{
    internal sealed record Turn(Guid Id, string Status, string? Error, long? Completed);
    internal enum Delivery { NotStarted, Queued, Unknown }
    internal static string? TestHome { get; set; }
    internal static string Home
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(TestHome)) return TestHome;
            var sqliteHome = Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME");
            return !string.IsNullOrWhiteSpace(sqliteHome) && Path.IsPathFullyQualified(sqliteHome)
                ? sqliteHome : CodexLocation.Home;
        }
    }

    internal static Turn? Latest(string home, Guid thread)
    {
        var row = CodexStateReader.Read(Path.Combine(home, "thread_history_1.sqlite"),
            "SELECT turn_id,status,error_json,completed_at FROM thread_turns WHERE thread_id=? ORDER BY rollout_ordinal DESC LIMIT 1",
            thread.ToString()).FirstOrDefault();
        if (row is null || !Guid.TryParse(row["turn_id"], out var turn)) return null;
        return new(turn, row["status"] ?? "", row["error_json"], long.TryParse(row["completed_at"], out var end) ? end : null);
    }

    internal static bool IsQuotaStop(Turn? turn, DateTimeOffset now)
    {
        if (turn is not { Status: "failed", Completed: { } completed } || completed > now.ToUnixTimeSeconds() + 10
            || completed < now.AddMinutes(-30).ToUnixTimeSeconds()) return false;
        try { return JsonNode.Parse(turn.Error ?? "null").Str("codexErrorInfo") == "usageLimitExceeded"; }
        catch (JsonException) { return false; }
    }

    internal static DateTimeOffset? LatestDesktopQuotaStop(string home, DateTimeOffset since, DateTimeOffset now,
        Func<string, Guid, bool> owns)
    {
        var roots = CodexStateReader.Read(Path.Combine(home, "state_5.sqlite"),
            "SELECT id FROM threads WHERE archived=0 AND model_provider='openai' AND source='vscode' AND originator='Codex Desktop' AND attached_thread_parent_id IS NULL ORDER BY updated_at DESC LIMIT 30");
        if (roots.Count == 0) return null;
        var ids = roots.Select(row => row["id"]!).ToArray();
        var sql = "SELECT t.thread_id,t.completed_at,t.error_json FROM thread_turns t WHERE t.thread_id IN (" +
            string.Join(',', ids.Select(_ => "?")) + ") AND t.status='failed' AND t.started_at > CAST(? AS INTEGER) " +
            "AND t.completed_at BETWEEN CAST(? AS INTEGER) AND CAST(? AS INTEGER) AND NOT EXISTS " +
            "(SELECT 1 FROM thread_turns n WHERE n.thread_id=t.thread_id AND n.rollout_ordinal>t.rollout_ordinal) ORDER BY t.completed_at DESC";
        var rows = CodexStateReader.Read(Path.Combine(home, "thread_history_1.sqlite"), sql,
            [.. ids, since.ToUnixTimeSeconds().ToString(), now.AddMinutes(-2).ToUnixTimeSeconds().ToString(), now.ToUnixTimeSeconds().ToString()]);
        foreach (var row in rows)
        {
            if (!Guid.TryParse(row["thread_id"], out var id) || !long.TryParse(row["completed_at"], out var end)
                || !IsQuotaStop(new Turn(Guid.Empty, "failed", row["error_json"], end), now)) continue;
            try { if (owns(home, id)) return DateTimeOffset.FromUnixTimeSeconds(end); }
            catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException
                or ArgumentException or UnauthorizedAccessException) { }
        }
        return null;
    }

    internal static bool HasQueued(string home, Guid thread) => CodexStateReader.Read(Path.Combine(home, "queue_1.sqlite"),
        "SELECT id FROM queued_items WHERE thread_id=? LIMIT 1", thread.ToString()).Count > 0;

    internal static bool NativeGoal(string home, Guid thread) => CodexStateReader.Read(Path.Combine(home, "goals_1.sqlite"),
        "SELECT status FROM thread_goals WHERE thread_id=? AND status IN ('active','usageLimited') LIMIT 1", thread.ToString()).Count > 0;

    internal static string? ObserveDelivery(string home, ContinuationItem item)
    {
        foreach (var tag in new[] { "SwitcherTool", "GPTtool" })
        {
            string marker = $"[{tag} {item.Message:D}]";
            if (CodexStateReader.Read(Path.Combine(home, "thread_history_1.sqlite"),
                "SELECT i.turn_id FROM thread_items i JOIN thread_turns t ON i.thread_id=t.thread_id AND i.turn_id=t.turn_id WHERE i.thread_id=? AND i.item_type='userMessage' AND instr(i.item_json,?)>0 AND t.status IN ('inProgress','completed') LIMIT 1",
                item.Thread.ToString(), marker).Count > 0) return "confirmed";
            if (CodexStateReader.Read(Path.Combine(home, "queue_1.sqlite"),
                "SELECT id FROM queued_items WHERE thread_id=? AND instr(payload_json,?)>0 LIMIT 1", item.Thread.ToString(), marker).Count > 0) return "queued";
        }
        return null;
    }

    internal sealed record FollowUp(Guid Turn, bool HasAnswer, bool Ended, string Evidence);

    internal static FollowUp? FindFollowUp(string home, ContinuationItem item, string? command = null)
    {
        if (item.ReceiptId is not { } receipt) return null;
        const string sql = """
            SELECT t.turn_id, t.status, t.rollout_byte_offset, json_extract(u.item_json,'$.clientId') AS client, EXISTS (
                SELECT 1 FROM thread_items a WHERE a.thread_id=t.thread_id AND a.turn_id=t.turn_id
                AND a.item_type='agentMessage' AND json_valid(a.item_json)
                AND json_extract(a.item_json,'$.phase')='final_answer'
                AND length(trim(json_extract(a.item_json,'$.text')))>0
            ) AS answered
            FROM thread_items u JOIN thread_turns t ON u.thread_id=t.thread_id AND u.turn_id=t.turn_id
            WHERE u.thread_id=? AND u.item_type='userMessage' AND json_valid(u.item_json)
            AND t.first_user_item_id=u.item_id
            AND json_extract(u.item_json,'$.content[0].text')=? AND json_array_length(u.item_json,'$.content')=1
            AND t.started_at>=CAST(? AS INTEGER)
            AND t.rollout_ordinal=(
                SELECT MIN(n.rollout_ordinal) FROM thread_turns n WHERE n.thread_id=u.thread_id
                AND n.rollout_ordinal>COALESCE((SELECT old.rollout_ordinal FROM thread_turns old
                    WHERE old.thread_id=n.thread_id AND old.turn_id=?),CASE WHEN ?='' THEN -1 ELSE NULL END)
            ) LIMIT 2
            """;
        var rows = CodexStateReader.Read(Path.Combine(home, "thread_history_1.sqlite"), sql,
            item.Thread.ToString(), command ?? item.Command, item.SubmittedAt.ToUnixTimeSeconds().ToString(), item.Turn.ToString(),
            item.Turn == Guid.Empty ? "" : item.Turn.ToString());
        if (rows.Count != 1 || !Guid.TryParse(rows[0]["turn_id"], out var turn)) return null;
        var row = rows[0];
        var evidence = "receiptId";
        if (!Guid.TryParse(row["client"], out var client) || client != receipt)
        {
            if (!long.TryParse(row["rollout_byte_offset"], out var offset) || !QueuedTurn(home, item.Thread, turn, offset))
                return null;
            evidence = "queuedTurnInSameChat";
        }
        return new(turn, row["answered"] == "1", row["status"] is "failed" or "interrupted", evidence);
    }

    private static bool QueuedTurn(string home, Guid thread, Guid turn, long offset)
    {
        if (offset < 0) return false;
        var rows = CodexStateReader.Read(Path.Combine(home, "state_5.sqlite"),
            "SELECT rollout_path FROM threads WHERE id=?", thread.ToString());
        if (rows.FirstOrDefault()?["rollout_path"] is not { } path || !File.Exists(path)) return false;
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (offset >= file.Length) return false;
        file.Position = offset;
        var buffer = new byte[8192];
        int length = file.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        int newline = Array.IndexOf(buffer, (byte)'\n', 0, length);
        if (newline < 0) return false;
        try
        {
            var entry = JsonNode.Parse(buffer.AsSpan(0, newline));
            var payload = entry.Field("payload");
            return entry.Str("type") == "event_msg" && payload.Str("type") == "task_started"
                && payload.Str("turn_id") == turn.ToString() && payload.Field("turn_attribution").Str("turn_trigger") == "queue";
        }
        catch (JsonException) { return false; }
    }

    internal static bool CanCapture(Turn? turn, DateTimeOffset now, bool loaded, bool afterExit, bool hasHolder) =>
        IsQuotaStop(turn, now) && (loaded || afterExit && !hasHolder
            && turn!.Completed >= now.AddMinutes(-5).ToUnixTimeSeconds());

    internal static IReadOnlyList<(Guid Thread, Guid Turn)> Capture(string home, DateTimeOffset now, bool afterExit = false,
        Action<string>? unavailable = null, Func<string, Guid, bool>? owns = null)
    {
        owns ??= CodexThreadOwnership.DesktopOwns;
        var rows = CodexStateReader.Read(Path.Combine(home, "state_5.sqlite"),
            "SELECT id FROM threads WHERE archived=0 AND model_provider='openai' AND source='vscode' AND originator='Codex Desktop' AND attached_thread_parent_id IS NULL ORDER BY updated_at DESC LIMIT 30");
        var selected = new List<(Guid, Guid)>();
        foreach (var row in rows)
        {
            try
            {
                if (!Guid.TryParse(row["id"], out var id)) continue;
                var turn = Latest(home, id);
                if (!IsQuotaStop(turn, now) || HasQueued(home, id) || NativeGoal(home, id)) continue;
                bool loaded = owns(home, id);
                bool hasHolder = !loaded && afterExit && CodexThreadOwnership.Holders(Path.Combine(home, "thread-writer-locks", id + ".lock")).Count > 0;
                if (CanCapture(turn, now, loaded, afterExit, hasHolder))
                    selected.Add((id, turn!.Id));
                if (selected.Count == 10) break;
            }
            catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception
                or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
            { unavailable?.Invoke("chatStateUnavailable"); }
        }
        return selected;
    }

    internal static async Task<bool> OpenLoaded(string home, Guid thread, CancellationToken cancellation)
    {
        if (CodexThreadOwnership.DesktopOwns(home, thread)) return true;
        var cli = InstalledCodex.FindCommand();
        var app = cli is null ? null : Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(cli))!, "ChatGPT.exe");
        if (app is null || !CodexDesktopRestart.IsDesktopExecutable(app) || !File.Exists(app)) return false;
        var start = new ProcessStartInfo(app) { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add("codex://threads/" + thread);
        using var opened = Process.Start(start);
        for (int attempt = 0; attempt < 30; attempt++)
        {
            await Task.Delay(500, cancellation);
            if (CodexThreadOwnership.DesktopOwns(home, thread)) return true;
        }
        return false;
    }

    internal static ProcessStartInfo QueueCommand(string cli, string home, Guid thread, string text)
    {
        var start = new ProcessStartInfo(cli) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, WorkingDirectory = home };
        start.Environment["CODEX_HOME"] = home;
        start.Environment.Remove("OPENAI_API_KEY"); start.Environment.Remove("CODEX_API_KEY");
        foreach (var arg in new[] { "queue", "--thread", thread.ToString(), "--message=" + text }) start.ArgumentList.Add(arg);
        return start;
    }

    internal static Delivery ParseReceipt(int exit, string output, Guid thread, Action<Guid>? accepted = null)
    {
        var match = Regex.Match(output.Trim(), @"^Queued message ([0-9a-fA-F-]{36}) for thread " + Regex.Escape(thread.ToString()) + @"\.$");
        if (exit != 0 || !match.Success || !Guid.TryParse(match.Groups[1].Value, out var item) || item == Guid.Empty)
            return Delivery.Unknown;
        accepted?.Invoke(item);
        return Delivery.Queued;
    }

    internal static async Task<Delivery> Queue(string home, Guid thread, string text, Action<Guid>? accepted = null)
    {
        Process? process;
        try { process = Process.Start(QueueCommand(BrowserSignIn.LocateCli(), home, thread, text)); }
        catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception) { return Delivery.NotStarted; }
        if (process is null) return Delivery.NotStarted;
        using (process)
        {
            process.StandardInput.Close();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
                var receipt = await output; await errors;
                return ParseReceipt(process.ExitCode, receipt, thread, accepted);
            }
            catch (Exception error) when (error is OperationCanceledException or IOException)
            {
                try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
                try { await Task.WhenAll(output, errors); } catch { }
                return Delivery.Unknown;
            }
        }
    }
}

internal sealed class ContinuationPlan
{
    public Guid Source { get; set; }
    public Guid Target { get; set; }
    public string TargetFingerprint { get; set; } = "";
    public DateTimeOffset Created { get; set; }
    public List<ContinuationItem> Items { get; set; } = [];
    public List<string> SeenStops { get; set; } = [];
    public List<ContinuationItem> PreviousDeliveries { get; set; } = [];
    public int LaunchAttempts { get; set; }
    public DateTimeOffset LaunchRetryAfter { get; set; }
    internal bool Unsent => Items.Any(item => item.State is "pending" or "opening" or "waitingForChat" or "waitingToSend");
}

internal sealed class ContinuationItem
{
    public Guid Thread { get; set; }
    public Guid Turn { get; set; }
    public string State { get; set; } = "pending";
    public Guid Message { get; set; } = Guid.NewGuid();
    public Guid? ReceiptId { get; set; }
    public string Command { get; set; } = "Продолжай";
    public DateTimeOffset SubmittedAt { get; set; }
    public bool Observing => ReceiptId.HasValue && State is ("submitted" or "turnStarted");
    public int OpenAttempts { get; set; }
    public int SendAttempts { get; set; }
    public DateTimeOffset RetryAfter { get; set; }
    public string? Reason { get; set; }
}

internal sealed class ContinuationStore(string directory)
{
    private string FilePath => Path.Combine(directory, "continuation.dpapi");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SwitcherTool.Continuation.v1");
    internal static string Fingerprint(string identity) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    internal ContinuationPlan? Load()
    {
        if (!File.Exists(FilePath)) return null;
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
        try
        {
            var plan = JsonSerializer.Deserialize<ContinuationPlan>(bytes);
            if (plan is null || plan.Items is null || plan.SeenStops is null || plan.Items.Count > 10 || plan.SeenStops.Count > 1000
                || plan.Items.Any(item => item is null || item.Thread == Guid.Empty || item.Turn == Guid.Empty || item.Message == Guid.Empty)
                || plan.Items.Select(item => item.Thread).Distinct().Count() != plan.Items.Count)
                throw new InvalidDataException("Invalid continuation checkpoint.");
            return plan;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    internal void Save(ContinuationPlan plan)
    {
        Directory.CreateDirectory(directory);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(plan);
        try
        {
            var encrypted = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
            var temp = FilePath + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                { stream.Write(encrypted); stream.Flush(true); }
                File.Move(temp, FilePath, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}

internal static class ContinuationRunner
{
    internal static async Task Run(ContinuationPlan plan, Action save, Func<bool> allowed,
        Func<Guid, Task<CodexContinuation.Turn?>> latest, Func<Guid, Task<bool>> load,
        Func<Guid, bool> queued, Func<DateTimeOffset>? clock = null, Func<Exception, bool>? recoverable = null,
        Func<ContinuationItem, Task<CodexContinuation.Delivery>>? send = null, Func<Task>? waitForResume = null,
        Func<Guid, bool>? ownsChat = null)
    {
        clock ??= () => DateTimeOffset.UtcNow;
        foreach (var item in plan.Items)
        {
            if (!allowed()) return;
            if (item.State is not ("pending" or "waitingForChat" or "opening" or "waitingToSend")
                || item.RetryAfter > clock()) continue;
            try
            {
                string key = item.Thread + "/" + item.Turn;
                var turn = await latest(item.Thread);
                if (turn?.Id != item.Turn || !CodexContinuation.IsQuotaStop(turn, clock())
                    || plan.SeenStops.Contains(key) || queued(item.Thread))
                {
                    item.State = "skipped"; item.Reason = "alreadyHandledOrChanged"; save(); continue;
                }
                if (!allowed()) return;
                if (item.OpenAttempts >= 3)
                {
                    item.State = "failed"; item.Reason = "chatNotLoaded"; save(); continue;
                }
                item.State = "opening";
                item.OpenAttempts++;
                save();
                if (await load(item.Thread))
                {
                    if (send is not null)
                    {
                        await (waitForResume?.Invoke() ?? Task.Delay(1500));
                        var current = await latest(item.Thread);
                        if (!allowed()) { item.State = "pending"; save(); return; }
                        if (current?.Id != item.Turn || !CodexContinuation.IsQuotaStop(current, clock()) || queued(item.Thread))
                        { item.State = "skipped"; item.Reason = "alreadyHandledOrChanged"; save(); continue; }
                        if (ownsChat?.Invoke(item.Thread) != true) { Retry(); save(); continue; }
                        // Persist a claim before launching the sender. A crash or uncertain receipt cannot resend.
                        item.Command = L.T("Продолжай");
                        item.SubmittedAt = clock();
                        item.State = "queueing";
                        item.SendAttempts++;
                        plan.SeenStops.Add(key);
                        save();
                        var result = await send(item);
                        if (result == CodexContinuation.Delivery.NotStarted)
                        {
                            plan.SeenStops.Remove(key);
                            Retry();
                            item.Reason = "senderNotStarted";
                        }
                        else
                        {
                            item.State = result == CodexContinuation.Delivery.Queued ? "submitted" : "unknown";
                            item.Reason = result == CodexContinuation.Delivery.Queued ? null : "deliveryUncertain";
                        }
                        save();
                        continue;
                    }
                    item.State = "restored"; item.Reason = null;
                    plan.SeenStops.Add(key);
                }
                else Retry();
                save();
            }
            catch (Exception error) when (recoverable?.Invoke(error) == true)
            {
                if (item.State == "queueing") { item.State = "unknown"; item.Reason = "deliveryUncertain"; }
                else Retry();
                save();
            }

            void Retry()
            {
                item.State = item.OpenAttempts >= 3 ? "failed" : "waitingForChat";
                item.Reason = "chatNotLoaded";
                item.RetryAfter = clock().AddSeconds(30 * Math.Max(1, item.OpenAttempts));
            }
        }
    }
}
