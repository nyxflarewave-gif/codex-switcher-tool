using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace SwitcherTool;

public partial class MainWindow
{
    internal static async Task VerifyJointCycle(string root, JsonObject[] accounts)
    {
        var oldLang = L.Language;
        try
        {
            VerifyTooltipsAndLabels(root, accounts[0]);
            VerifyReserveRankingRules();
            await VerifyBlockerAndFallbackRules(root, accounts);
            foreach (var (lang, expectedCommand) in new[] { ("ru", "Продолжай"), ("en", "Continue") })
                await VerifyFullJointAutoSwitchAndResume(root, accounts[0], accounts[1], lang, expectedCommand);
            await VerifyIndependentToggleCombinations(root, accounts[0], accounts[1]);
            File.WriteAllText(Path.Combine(root, "joint-cycle-result.json"), JsonSerializer.Serialize(new
            {
                Pass = true,
                Version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3),
                AutoSwitchTooltipVerified = true,
                AutoResumeTooltipVerified = true,
                AutoImportTooltipVerified = true,
                FullJointCycleRu = true,
                FullJointCycleEn = true,
                NoDuplicateSwitchOrMessage = true,
                FollowUpReceiptReconciled = true
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally
        {
            CodexContinuation.TestHome = null;
            L.Use(oldLang);
        }
    }

    private static void VerifyTooltipsAndLabels(string root, JsonObject auth)
    {
        var folder = Path.Combine(root, "joint-tooltips");
        var store = new ProfileStore(folder, Path.Combine(folder, "codex", "auth.json"));
        store.LoadForStartup();
        Verify(store.AutoImport && store.AutoRestart && store.AutoSwitch && store.AutoResume,
            "fresh startup enables import, auto-switch/restart and auto-resume together");
        store.Add(auth);
        store.SetLanguage("ru");
        var view = new MainWindow(store, preview: true) { ShowActivated = false };
        view.Show();
        view.UpdateLayout();

        Verify(view.AutoRestartBox.Content?.ToString() == "Автосмена аккаунтов"
            && ((ToolTip)view.AutoRestartBox.ToolTip).Content?.ToString()
                == "Система автоматически выберет аккаунт с доступным лимитом и переключится на него.",
            "RU auto-switch button label and exact requested tooltip");
        Verify(view.AutoResumeBox.Content?.ToString() == "Автопродолжение чатов"
            && ((ToolTip)view.AutoResumeBox.ToolTip).Content?.ToString()
                == "Автоматически отправит «Продолжай» в чаты проектов.",
            "RU auto-resume button label and exact requested tooltip");
        Verify(view.AutoImportBox.Content?.ToString() == "Добавлять из Codex"
            && ((ToolTip)view.AutoImportBox.ToolTip).Content?.ToString()
                == "После входа в Codex новый профиль появится в списке автоматически.",
            "RU auto-import button label and tooltip");

        view.EnglishButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        view.UpdateLayout();
        Verify(view.AutoRestartBox.Content?.ToString() == "Auto-switch accounts"
            && ((ToolTip)view.AutoRestartBox.ToolTip).Content?.ToString()
                == "Automatically selects an account with available quota and switches to it.",
            "EN auto-switch label and tooltip");
        Verify(view.AutoResumeBox.Content?.ToString() == "Auto-resume chats"
            && ((ToolTip)view.AutoResumeBox.ToolTip).Content?.ToString()
                == "Automatically sends “Continue” to project chats.",
            "EN auto-resume label and tooltip");
        view.Close();
    }

    private static void VerifyReserveRankingRules()
    {
        var now = new DateTimeOffset(2026, 12, 15, 1, 0, 0, TimeSpan.Zero);
        Profile Make(int shortUsed, int weekUsed, double shortHours = 2, double weekHours = 48) => new()
        {
            Usage = new("plus", new Limit(18000, shortUsed, now.AddHours(shortHours)),
                new Limit(604800, weekUsed, now.AddHours(weekHours)), 0, [], now)
        };
        var full = Make(0, 0);
        var nearEnd = Make(45, 20);
        var blockedShort = Make(100, 0);
        var blockedWeek = Make(0, 100);
        var free = Make(0, 0);
        free.Usage = free.Usage! with { Plan = "free_workspace" };
        var denied = Make(20, 20);
        denied.Usage = denied.Usage! with { Allowed = false };

        var ranked = RankReserves([
            (full, now.AddDays(18)),
            (nearEnd, now.AddDays(2)),
            (blockedShort, now.AddDays(1)),
            (blockedWeek, now.AddDays(1)),
            (free, now.AddDays(1)),
            (denied, now.AddDays(1))
        ], now);
        Verify(ranked.SequenceEqual([nearEnd, full]),
            "reserve ranking prefers expiring healthy subscription and excludes exhausted, Free and denied profiles");
        Verify(NeedsAutoSwitch(blockedShort, now) && NeedsAutoSwitch(blockedWeek, now)
            && NeedsAutoSwitch(free, now) && NeedsAutoSwitch(denied, now) && !NeedsAutoSwitch(full, now),
            "exhaustion detection covers 5h, weekly, Free and explicit server denial");
    }

    private static async Task VerifyBlockerAndFallbackRules(string root, JsonObject[] accounts)
    {
        var folder = Path.Combine(root, "joint-fallback");
        var store = new ProfileStore(folder, Path.Combine(folder, "codex", "auth.json"));
        var active = store.Add(accounts[0].DeepClone().AsObject());
        var firstReserve = store.Add(accounts[1].DeepClone().AsObject());
        var secondReserve = store.Add(accounts[2].DeepClone().AsObject());
        store.Activate(active);
        store.SetAutoRestart(true);
        var oldId = store.ActiveIdentity()!;
        var now = DateTimeOffset.UtcNow;
        UsageInfo Quota(int shortUsed, int weekUsed = 20) => new("plus",
            new Limit(18000, shortUsed, now.AddHours(2)), new Limit(604800, weekUsed, now.AddDays(3)), 0, [], DateTimeOffset.UtcNow);
        active.Usage = Quota(100);
        firstReserve.Usage = Quota(0);
        secondReserve.Usage = Quota(15);

        bool closed = false;
        int closes = 0, opens = 0;
        var view = new MainWindow(store, preview: true, readUsage: info =>
        {
            if (info.Identity == oldId) return Task.FromResult(Quota(100));
            if (closed && info.Identity == ProfileStore.IdentityOf(firstReserve))
                return Task.FromResult(Quota(100)); // exhausted while Codex was closing
            return Task.FromResult(Quota(info.Identity == ProfileStore.IdentityOf(firstReserve) ? 0 : 15));
        });

        // CLI blocker prevents auto-close and keeps auth untouched
        await view.TryAutoSwitch(active, oldId, () => CodexExitBlocker.Cli, 0);
        await view.TryAutoSwitch(active, oldId, () => CodexExitBlocker.Cli, 10_000);
        Verify(store.ActiveIdentity() == oldId && view.StatusLabel.Text.StartsWith("Выйдите из CLI", StringComparison.Ordinal),
            "running CLI session blocks automatic desktop close and protects auth.json");

        // Desktop open -> countdown -> skip via SwitchNowButton -> close -> fallback to secondReserve -> reopen
        view.ResetAutoSwitch();
        await view.TryAutoSwitch(active, oldId, () => closed ? CodexExitBlocker.None : CodexExitBlocker.Desktop, 20_000,
            _ => { closes++; closed = true; return Task.FromResult(DesktopQuitResult.Exited); },
            () => { opens++; return Task.FromResult(true); });
        Verify(view.SwitchNowButton.Visibility == Visibility.Visible, "countdown shows SwitchNowButton");
        Click(view.SwitchNowButton);
        Verify(view.skipAutoDelay, "clicking countdown requests immediate switch");
        await view.TryAutoSwitch(active, oldId, () => closed ? CodexExitBlocker.None : CodexExitBlocker.Desktop, 20_100,
            _ => { closes++; closed = true; return Task.FromResult(DesktopQuitResult.Exited); },
            () => { opens++; return Task.FromResult(true); });
        Verify(closes == 1 && opens == 1 && store.ActiveIdentity() == ProfileStore.IdentityOf(secondReserve),
            "post-exit reserve exhaustion falls back cleanly to the next verified reserve");
        view.Close();
    }

    private static async Task VerifyFullJointAutoSwitchAndResume(string root, JsonObject firstAuth, JsonObject secondAuth,
        string language, string expectedCommand)
    {
        var folder = Path.Combine(root, "joint-full-" + language);
        var codexHome = Path.Combine(folder, "codex-home");
        Directory.CreateDirectory(codexHome);
        CodexContinuation.TestHome = codexHome;

        var store = new ProfileStore(Path.Combine(folder, "vault"), Path.Combine(codexHome, "auth.json"));
        store.SetLanguage(language);
        L.Use(language);
        store.SetAutoImport(true);
        store.SetAutoRestart(true);
        store.SetAutoResume(true);

        var active = store.Add(firstAuth.DeepClone().AsObject());
        var reserve = store.Add(secondAuth.DeepClone().AsObject());
        store.Activate(active);

        var now = DateTimeOffset.UtcNow;
        var threadId = Guid.NewGuid();
        var stoppedTurnId = Guid.NewGuid();

        // Populate isolated Codex SQLite state with a project chat interrupted by usageLimitExceeded
        FixtureSql(Path.Combine(codexHome, "state_5.sqlite"),
            "CREATE TABLE threads(id TEXT,archived INTEGER,model_provider TEXT,source TEXT,originator TEXT,attached_thread_parent_id TEXT,updated_at INTEGER,rollout_path TEXT);" +
            $"INSERT INTO threads VALUES('{threadId}',0,'openai','vscode','Codex Desktop',NULL,{now.ToUnixTimeSeconds()},'');");
        FixtureSql(Path.Combine(codexHome, "thread_history_1.sqlite"),
            "CREATE TABLE thread_turns(thread_id TEXT,turn_id TEXT,status TEXT,error_json TEXT,completed_at INTEGER,rollout_ordinal INTEGER,started_at INTEGER,first_user_item_id TEXT,rollout_byte_offset INTEGER);" +
            "CREATE TABLE thread_items(thread_id TEXT,turn_id TEXT,item_type TEXT,item_json TEXT,item_id TEXT);" +
            $"INSERT INTO thread_turns VALUES('{threadId}','{stoppedTurnId}','failed','{{\"codexErrorInfo\":\"usageLimitExceeded\"}}',{now.ToUnixTimeSeconds()},1,{now.AddMinutes(-2).ToUnixTimeSeconds()},NULL,0);");
        FixtureSql(Path.Combine(codexHome, "queue_1.sqlite"), "CREATE TABLE queued_items(id TEXT,thread_id TEXT,payload_json TEXT);");
        FixtureSql(Path.Combine(codexHome, "goals_1.sqlite"), "CREATE TABLE thread_goals(thread_id TEXT,status TEXT);");

        UsageInfo Quota(int shortUsed, int weekUsed) => new("plus",
            new Limit(18000, shortUsed, now.AddHours(4)), new Limit(604800, weekUsed, now.AddDays(5)), 1, [], DateTimeOffset.UtcNow);

        var activeId = ProfileStore.IdentityOf(active)!;
        var reserveId = ProfileStore.IdentityOf(reserve)!;
        active.Usage = Quota(100, 35);
        reserve.Usage = Quota(15, 20);

        bool desktopOpen = true;
        bool chatLoadedInDesktop = true;
        int closeCalls = 0, openCalls = 0, chatOpenCalls = 0, queueSendCalls = 0;
        var deliveredMessages = new List<(Guid Thread, string Text, Guid Receipt)>();
        var journal = new UsageJournal(Path.Combine(folder, "vault"));

        var window = new MainWindow(store, preview: true, readUsage: info =>
            Task.FromResult(info.Identity == activeId ? Quota(100, 35) : Quota(15, 20)), journal: journal);
        window.ShowActivated = false;
        window.Show();

        CodexExitBlocker Probe() => desktopOpen ? CodexExitBlocker.Desktop : CodexExitBlocker.None;
        bool OwnsChat(Guid id) => desktopOpen && chatLoadedInDesktop && id == threadId;

        Task<DesktopQuitResult> CloseDesktop(DateTimeOffset _)
        {
            Verify(store.ActiveIdentity() == activeId, "old account stays active until Codex Desktop exits");
            Verify(File.Exists(Path.Combine(store.DirectoryPath, "continuation.dpapi")),
                "interrupted chat is checkpointed encrypted before closing Codex");
            closeCalls++;
            desktopOpen = false;
            chatLoadedInDesktop = false;
            return Task.FromResult(DesktopQuitResult.Exited);
        }

        Task<bool> OpenDesktop()
        {
            Verify(store.ActiveIdentity() == reserveId && !desktopOpen, "new account auth.json is written before Codex reopens");
            openCalls++;
            desktopOpen = true;
            return Task.FromResult(true);
        }

        Task ContinueOnReopenedAccount(Profile target) => window.ContinueAfterSwitch(
            target,
            probeDesktop: Probe,
            openDesktop: OpenDesktop,
            loadChat: id =>
            {
                Verify(id == threadId && desktopOpen, "reopened desktop loads the interrupted project chat");
                chatOpenCalls++;
                chatLoadedInDesktop = true;
                return Task.FromResult(true);
            },
            sendQueue: item =>
            {
                queueSendCalls++;
                var cmd = CodexContinuation.QueueCommand("C:\\fixture\\codex.exe", codexHome, item.Thread, item.Command);
                Verify(cmd.ArgumentList.SequenceEqual(new[] { "queue", "--thread", threadId.ToString(), "--message=" + expectedCommand }),
                    "exact CLI queue arguments for localized Continue command");
                var receipt = Guid.NewGuid();
                var parsed = CodexContinuation.ParseReceipt(0, $"Queued message {receipt} for thread {item.Thread}.", item.Thread, r => item.ReceiptId = r);
                Verify(parsed == CodexContinuation.Delivery.Queued && item.ReceiptId == receipt, "receipt recorded on delivery");
                deliveredMessages.Add((item.Thread, item.Command, receipt));
                FixtureSql(Path.Combine(codexHome, "queue_1.sqlite"),
                    $"INSERT INTO queued_items VALUES('{receipt}','{item.Thread}','{item.Command}');");
                return Task.FromResult(parsed);
            },
            ownsChat: OwnsChat,
            waitForResume: () => Task.CompletedTask);

        // Step 1: Detection + 5-second countdown + early chat capture
        await window.TryAutoSwitch(active, activeId, Probe, 1_000, CloseDesktop, OpenDesktop, OwnsChat, ContinueOnReopenedAccount);
        var checkpointBytes = File.ReadAllBytes(Path.Combine(store.DirectoryPath, "continuation.dpapi"));
        Verify(!System.Text.Encoding.UTF8.GetString(checkpointBytes).Contains(threadId.ToString()),
            "DPAPI continuation checkpoint never leaks plaintext thread IDs");
        Verify(closeCalls == 0 && openCalls == 0 && queueSendCalls == 0 && store.ActiveIdentity() == activeId,
            "countdown holds before closing Codex");

        // Step 2: Countdown elapsed -> close Codex -> verify reserve -> switch auth.json -> reopen Codex -> load chat -> queue Continue!
        await window.TryAutoSwitch(active, activeId, Probe, 6_500, CloseDesktop, OpenDesktop, OwnsChat, ContinueOnReopenedAccount);
        Verify(closeCalls == 1 && openCalls == 1 && chatOpenCalls == 1 && queueSendCalls == 1,
            $"joint cycle executes 1 close, 1 open, 1 chat load, 1 queue send ({closeCalls}/{openCalls}/{chatOpenCalls}/{queueSendCalls})");
        Verify(store.ActiveIdentity() == reserveId && deliveredMessages.Single().Text == expectedCommand,
            "switched to reserve account and sent localized Continue to interrupted project chat");

        // Step 3: Subsequent ticks must NOT switch again or send a second Continue
        window.nextContinuationCheck = DateTimeOffset.MinValue;
        await window.TryAutoSwitch(reserve, reserveId, Probe, 12_000, CloseDesktop, OpenDesktop, OwnsChat, ContinueOnReopenedAccount);
        await ContinueOnReopenedAccount(reserve);
        Verify(closeCalls == 1 && openCalls == 1 && queueSendCalls == 1,
            "subsequent automatic checks never duplicate restart or Continue message");

        // Step 4: Follow-up turn starts and finishes in Codex -> journal records turnStarted & replyObserved
        var followUpTurn = Guid.NewGuid();
        var receiptId = deliveredMessages[0].Receipt;
        var userJson = JsonSerializer.Serialize(new { clientId = receiptId, content = new[] { new { text = expectedCommand } } }).Replace("'", "''");
        var answerJson = JsonSerializer.Serialize(new { phase = "final_answer", text = "Task completed." }).Replace("'", "''");
        FixtureSql(Path.Combine(codexHome, "queue_1.sqlite"), "DELETE FROM queued_items;");
        FixtureSql(Path.Combine(codexHome, "thread_history_1.sqlite"),
            $"INSERT INTO thread_turns VALUES('{threadId}','{followUpTurn}','completed',NULL,{now.AddSeconds(20).ToUnixTimeSeconds()},2,{now.AddSeconds(5).ToUnixTimeSeconds()},'u1',0);" +
            $"INSERT INTO thread_items VALUES('{threadId}','{followUpTurn}','userMessage','{userJson}','u1');" +
            $"INSERT INTO thread_items VALUES('{threadId}','{followUpTurn}','agentMessage','{answerJson}','a1');");

        window.nextContinuationCheck = DateTimeOffset.MinValue;
        await ContinueOnReopenedAccount(reserve);
        var finalPlan = new ContinuationStore(store.DirectoryPath).Load()!;
        Verify(finalPlan.Items.Single().State == "replyObserved", "follow-up turn completion is observed and reconciled");

        var history = journal.ReadHistory();
        Verify(history.Count == 1 && history[0].Outcome == "confirmed" && history[0].From == active.Id && history[0].To == reserve.Id,
            "switch history records confirmed automatic switch from profile 1 to profile 2");
        window.Close();
    }

    private static async Task VerifyIndependentToggleCombinations(string root, JsonObject firstAuth, JsonObject secondAuth)
    {
        var folder = Path.Combine(root, "joint-toggles");
        var codexHome = Path.Combine(folder, "codex-home");
        Directory.CreateDirectory(codexHome);
        CodexContinuation.TestHome = codexHome;

        var store = new ProfileStore(Path.Combine(folder, "vault"), Path.Combine(codexHome, "auth.json"));
        L.Use("ru");
        var active = store.Add(firstAuth.DeepClone().AsObject());
        var reserve = store.Add(secondAuth.DeepClone().AsObject());
        store.Activate(active);

        var now = DateTimeOffset.UtcNow;
        var threadId = Guid.NewGuid();
        var turnId = Guid.NewGuid();
        FixtureSql(Path.Combine(codexHome, "state_5.sqlite"),
            "CREATE TABLE threads(id TEXT,archived INTEGER,model_provider TEXT,source TEXT,originator TEXT,attached_thread_parent_id TEXT,updated_at INTEGER);" +
            $"INSERT INTO threads VALUES('{threadId}',0,'openai','vscode','Codex Desktop',NULL,{now.ToUnixTimeSeconds()});");
        FixtureSql(Path.Combine(codexHome, "thread_history_1.sqlite"),
            "CREATE TABLE thread_turns(thread_id TEXT,turn_id TEXT,status TEXT,error_json TEXT,completed_at INTEGER,rollout_ordinal INTEGER,started_at INTEGER);" +
            $"INSERT INTO thread_turns VALUES('{threadId}','{turnId}','failed','{{\"codexErrorInfo\":\"usageLimitExceeded\"}}',{now.ToUnixTimeSeconds()},1,{now.AddMinutes(-1).ToUnixTimeSeconds()});");

        UsageInfo Quota(int used) => new("plus", new Limit(18000, used, now.AddHours(2)),
            new Limit(604800, 10, now.AddDays(3)), 0, [], DateTimeOffset.UtcNow);
        var activeId = ProfileStore.IdentityOf(active)!;
        var reserveId = ProfileStore.IdentityOf(reserve)!;
        active.Usage = Quota(100);
        reserve.Usage = Quota(10);

        // Case A: Auto-switch ON, Auto-resume OFF -> switches account & restarts Codex, does NOT create continuation checkpoint
        store.SetAutoRestart(true);
        store.SetAutoResume(false);
        bool desktopOpen = true;
        int sends = 0;
        var view = new MainWindow(store, preview: true, readUsage: info =>
            Task.FromResult(info.Identity == activeId ? Quota(100) : Quota(10)));
        await view.TryAutoSwitch(active, activeId, () => desktopOpen ? CodexExitBlocker.Desktop : CodexExitBlocker.None, 0,
            _ => { desktopOpen = false; return Task.FromResult(DesktopQuitResult.Exited); },
            () => { desktopOpen = true; return Task.FromResult(true); },
            _ => true,
            target => view.ContinueAfterSwitch(target, sendQueue: _ => { sends++; return Task.FromResult(CodexContinuation.Delivery.Queued); }));
        await view.TryAutoSwitch(active, activeId, () => desktopOpen ? CodexExitBlocker.Desktop : CodexExitBlocker.None, 6_000,
            _ => { desktopOpen = false; return Task.FromResult(DesktopQuitResult.Exited); },
            () => { desktopOpen = true; return Task.FromResult(true); },
            _ => true,
            target => view.ContinueAfterSwitch(target, sendQueue: _ => { sends++; return Task.FromResult(CodexContinuation.Delivery.Queued); }));
        Verify(store.ActiveIdentity() == reserveId && sends == 0
            && !File.Exists(Path.Combine(store.DirectoryPath, "continuation.dpapi")),
            "auto-switch with auto-resume disabled switches account and restarts Codex without sending Continue");

        // Case B: Auto-switch OFF -> exhaustion never switches account
        store.Activate(active);
        view.AutoRestartBox.IsChecked = false;
        Verify(!store.AutoSwitch && !store.AutoRestart, "unchecking AutoRestartBox disables auto-switch and auto-restart");
        await view.TryAutoSwitch(active, activeId, () => CodexExitBlocker.None, 20_000);
        Verify(store.ActiveIdentity() == activeId, "disabled auto-switch keeps active profile untouched on exhaustion");
        view.Close();
    }
}
