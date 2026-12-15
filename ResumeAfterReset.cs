using System.Diagnostics;
using System.IO;

namespace SwitcherTool;

// A single interrupted turn, held in memory only for the current profile.
internal sealed record ResumeRequest(Guid ProfileId, string Identity, string Account, Guid Thread, Guid Turn,
    DateTimeOffset Since, DateTimeOffset ArmedAt, DateTimeOffset ResetAt)
{
    internal static DateTimeOffset? ResetTime(UsageInfo? usage, DateTimeOffset now)
    {
        if (usage?.Short is not { } a || usage.Week is not { } b) return null;
        var blocked = new[] { a, b }.Where(window => window.Used == 100).ToArray();
        if (blocked.Length == 0 || blocked.Any(window => window.ResetsAt is null)) return null;
        var reset = blocked.Max(window => window.ResetsAt!.Value);
        return reset > now && reset <= now.AddDays(8) ? reset : null;
    }

    internal bool Ready(UsageInfo? sample, DateTimeOffset now) =>
        sample is { Short.Used: >= 0 and < 100, Week.Used: >= 0 and < 100, Allowed: not false }
        && now >= ResetAt && now <= ResetAt.AddHours(1) && sample.CheckedAt >= ResetAt
        && sample.CheckedAt >= ArmedAt && sample.CheckedAt <= now && now - sample.CheckedAt < TimeSpan.FromMinutes(1);
}

internal enum ResumeOutcome { Waiting, Cancelled, Queued, Unconfirmed }

internal static class ResumeAfterReset
{
    // Codex owns the data. A missing or unfamiliar schema must not create a request.
    private static IReadOnlyList<Dictionary<string, string?>> Read(string home, string db, string sql, params string[] args)
    {
        var path = Path.Combine(home, db + ".sqlite");
        return CodexStateReader.Read(path, sql, args);
    }

    private const string Roots = """
        SELECT id FROM threads
        WHERE archived=0 AND source='vscode' AND originator='Codex Desktop' AND model_provider='openai'
        AND attached_thread_parent_id IS NULL AND creator_account_id=?
        """;

    internal static List<ResumeRequest> Detect(string home, Guid profileId, string identity, string account,
        DateTimeOffset since, DateTimeOffset now, DateTimeOffset reset)
    {
        var choices = new List<ResumeRequest>();
        foreach (var row in Read(home, "state_5", Roots + " ORDER BY updated_at DESC LIMIT 20", account))
        {
            if (!Guid.TryParse(row["id"], out var thread) || thread == Guid.Empty ||
                Stopped(home, thread, since, now) is not { } turn) continue;
            choices.Add(new(profileId, identity, account, thread, turn, since, now, reset));
        }
        return choices;
    }

    private static Guid? Stopped(string home, Guid thread, DateTimeOffset since, DateTimeOffset now)
    {
        var id = thread.ToString();
        var last = Read(home, "thread_history_1", """
            SELECT turn_id FROM (
                SELECT turn_id,status,error_json,completed_at FROM thread_turns WHERE thread_id=?
                ORDER BY rollout_ordinal DESC LIMIT 1
            ) WHERE status='failed' AND json_valid(error_json)
            AND json_extract(error_json,'$.codexErrorInfo')='usageLimitExceeded'
            AND completed_at BETWEEN CAST(? AS INTEGER) AND CAST(? AS INTEGER)
            """, id, since.ToUnixTimeSeconds().ToString(), now.ToUnixTimeSeconds().ToString());
        if (!Guid.TryParse(last.FirstOrDefault()?["turn_id"], out var turn) || turn == Guid.Empty) return null;
        if (Read(home, "queue_1", "SELECT id FROM queued_items WHERE thread_id=? LIMIT 1", id).Count != 0 ||
            Read(home, "goals_1", "SELECT status FROM thread_goals WHERE thread_id=? AND status IN ('active','usageLimited') LIMIT 1", id).Count != 0)
            return null;
        return turn;
    }

    internal static bool StillStopped(string home, ResumeRequest request) =>
        Read(home, "state_5", Roots + " AND id=? LIMIT 1", request.Account, request.Thread.ToString()).Count == 1
        && Stopped(home, request.Thread, request.Since, request.ArmedAt) == request.Turn;

    internal static ProcessStartInfo Command(string cli, string home, Guid thread, string message)
    {
        var cmd = new ProcessStartInfo(cli) { WorkingDirectory = home, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        cmd.Environment["CODEX_HOME"] = home;
        foreach (var arg in new[] { "queue", "--thread", thread.ToString(), "--message=" + message })
            cmd.ArgumentList.Add(arg);
        return cmd;
    }

    internal static bool Accepted(Guid target, int exit, string output)
    {
        var parts = output.Trim().Split(' ');
        return exit == 0 && parts is ["Queued", "message", var id, "for", "thread", var thread]
            && Guid.TryParse(id, out var receipt) && receipt != Guid.Empty && thread == target + ".";
    }

    internal static async Task<bool> Send(string cli, string home, Guid thread, string message)
    {
        using var process = Process.Start(Command(cli, home, thread, message));
        if (process is null) return false;
        process.StandardInput.Close();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(timeout.Token), output, errors);
            return Accepted(thread, process.ExitCode, await output);
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            return false;
        }
    }
}
