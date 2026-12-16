using System.IO;
using System.Security.Cryptography;
using System.Windows;

namespace SwitcherTool;

public partial class MainWindow
{
    private static readonly TimeSpan ActiveQuotaInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan QuotaMaxAge = TimeSpan.FromMinutes(31);
    private static readonly TimeSpan PreparationInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PredictionLead = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan MinimumGain = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PrioritySubscriptionWindow = TimeSpan.FromDays(10);
    private const long SwitchDelayMs = 5_000;
    private const long SwitchRetryMs = 30_000;
    private const int ReserveFloor = 20;
    private const int PreferredShortRemaining = 50;
    private const int SavedResetMinimumUsage = 20;
    private static string PreparingAutoSwitch => L.T("Готовлю автосмену…");
    private bool showingExitWait;
    private DateTimeOffset nextActiveQuotaCheck;
    private DateTimeOffset nextProfilePreparation;
    private DateTimeOffset nextReserveBoundaryCheck;
    private DateTimeOffset manualChoiceUntil;
    private string? preparedForLaunch;
    private string? pendingAutoIdentity;
    private Profile? pendingReserve;
    private long pendingSince;
    private bool skipAutoDelay;
    private long nextSwitchAttempt;
    private string? automaticQuitRequestedFor;
    private string? observedQuotaIdentity;
    private DateTimeOffset quotaIdentitySince;
    private DateTimeOffset nextDesktopQuotaCheck;

    private CodexExitBlocker ProbeAutoSwitchExit()
    {
        var blocker = CodexDesktopRestart.ExitBlocker();
        if (blocker is CodexExitBlocker.Cli or CodexExitBlocker.BackgroundServer or CodexExitBlocker.Unknown)
            journal?.ProcessWait(blocker, CodexDesktopRestart.LastProcessWait);
        return blocker;
    }

    private void AutoRestartChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || AutoRestartBox.IsChecked == store.AutoRestart) return;
        try
        {
            store.SetAutoRestart(AutoRestartBox.IsChecked == true);
            journal?.AutoSwitchChanged(store.AutoSwitch);
            ResetAutoSwitch();
            preparedForLaunch = null;
            nextActiveQuotaCheck = DateTimeOffset.MinValue;
            nextProfilePreparation = nextReserveBoundaryCheck = manualChoiceUntil = DateTimeOffset.MinValue;
            Status(store.AutoSwitch ? L.T("Автосмена включена") : L.T("Автосмена выключена"), store.AutoSwitch);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ready = false;
            AutoRestartBox.IsChecked = store.AutoRestart;
            ready = true;
            Status(L.T("Ошибка сохранения настроек"));
        }
    }

    internal void ResetAutoSwitch()
    {
        bool wasPending = pendingAutoIdentity is not null;
        pendingAutoIdentity = null;
        pendingReserve = null;
        skipAutoDelay = false;
        nextSwitchAttempt = 0;
        if (SwitchNowButton.Visibility == Visibility.Visible || StatusLabel.Text == PreparingAutoSwitch
            || (wasPending && showingExitWait))
            SetIdleStatus();
    }

    private async void SwitchNow(object sender, RoutedEventArgs e)
    {
        if (!RequestAutoSwitchNow() || automaticRunning || !CanCheckProfiles()) return;
        automaticRunning = true;
        try { await RunAutoSwitch(); }
        finally { automaticRunning = false; }
    }

    private bool RequestAutoSwitchNow()
    {
        if (SwitchNowButton.Visibility != Visibility.Visible || !store.AutoSwitch
            || pendingAutoIdentity is null || store.ActiveIdentity() != pendingAutoIdentity) return false;

        skipAutoDelay = true;
        Status(PreparingAutoSwitch);
        return true;
    }

    internal async Task RunAutoSwitch()
    {
        var identity = store.ActiveIdentity();
        if (identity is null || (pendingAutoIdentity is not null && identity != pendingAutoIdentity))
            ResetAutoSwitch();

        if (identity is null || store.Profiles.FirstOrDefault(p => ProfileStore.IdentityOf(p) == identity) is not { } active)
            return;

        var now = DateTimeOffset.UtcNow;
        bool resetDue = waiting.Values.Any(r => r.ProfileId == active.Id && r.ResetAt <= now
            && active.Usage is { } sample && sample.CheckedAt < r.ResetAt && nextActiveQuotaCheck < r.ResetAt.AddMinutes(1));
        if ((now >= nextActiveQuotaCheck || resetDue)
            && (resetDue || active.Usage is not { } usage || now - usage.CheckedAt >= ActiveQuotaInterval
                || ResetSinceCheck(usage, usage.Short, now) || ResetSinceCheck(usage, usage.Week, now)))
        {
            nextActiveQuotaCheck = now + ActiveQuotaInterval;
            await CheckProfiles([active], background: true);
        }

        if (!CanCheckProfiles() || store.ActiveIdentity() != identity) return;
        if (store.AutoSwitch && !preview && now >= nextDesktopQuotaCheck)
        {
            nextDesktopQuotaCheck = now.AddSeconds(10);
            try
            {
                if (observedQuotaIdentity != identity)
                {
                    quotaIdentitySince = File.Exists(store.ActivePath)
                        ? File.GetLastWriteTimeUtc(store.ActivePath) : now.AddMinutes(-10);
                    observedQuotaIdentity = identity;
                }
                var stop = await Task.Run(() => CodexContinuation.LatestDesktopQuotaStop(CodexContinuation.Home,
                    quotaIdentitySince, DateTimeOffset.UtcNow, CodexThreadOwnership.DesktopOwns));
                if (!CanCheckProfiles() || store.ActiveIdentity() != identity) return;
                if (stop is { } at && at > active.LastQuotaStop)
                {
                    active.LastQuotaStop = at;
                    active.UsageAtStop = active.Usage;
                    journal?.DesktopQuotaStop(active, at);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // The independent server quota check still runs when local history is busy.
            }
        }
        now = DateTimeOffset.UtcNow;
        var exhausted = NeedsAutoSwitch(active, now);
        if (store.AutoSwitch && now >= nextReserveBoundaryCheck)
        {
            nextReserveBoundaryCheck = now + PreparationInterval;
            var due = ReserveProfiles(active, identity)
                .Where(reserve => ReserveNeedsRefresh(reserve.Profile, reserve.End, now, exhausted))
                .Select(reserve => reserve.Profile).ToArray();
            if (due.Length > 0) await CheckProfiles(due, background: true);
        }
        if (!CanCheckProfiles() || store.ActiveIdentity() != identity) return;
        await TryAutoSwitch(active, identity, ProbeAutoSwitchExit, Environment.TickCount64,
            CodexDesktopRestart.RequestAutomaticQuit, CodexDesktopRestart.OpenDesktop);
        if (CanCheckProfiles() && store.ActiveIdentity() == identity)
            await PrepareExpiringProfile(active, identity, CodexDesktopRestart.ExitBlocker);
        if (CanCheckProfiles() && store.ActiveIdentity() == identity)
            await ContinueAfterSwitch(active);
    }

    internal async Task PrepareExpiringProfile(Profile active, string identity, Func<CodexExitBlocker> exitBlocker)
    {
        var now = DateTimeOffset.UtcNow;
        if (!store.AutoSwitch || now < nextProfilePreparation || now < manualChoiceUntil
            || !HasAvailableQuota(active, now) || store.Profiles.Count < 2)
            return;

        nextProfilePreparation = now + PreparationInterval;
        if (preparedForLaunch == identity && IsStopped()) return;
        preparedForLaunch = null;
        var activeEnd = SubscriptionDate(active, ProfileStore.TryInfo(active));
        var rates = active.Pace.At(now);
        var runway = WorkRunway(active, activeEnd, rates, now);
        bool relyingOnPace = runway <= PredictionLead;
        var mode = relyingOnPace ? UsageJournal.Mode.Forecast : UsageJournal.Mode.Preparation;
        var reserves = ReserveProfiles(active, identity).ToArray();
        var excluded = new HashSet<Profile>();
        Profile[] Candidates() => relyingOnPace ? RankPredictedReserves(active, reserves.Where(r => !excluded.Contains(r.Profile)), rates, runway, now)
            : RankReserves(reserves.Where(r => !excluded.Contains(r.Profile) && ShouldPrepare(active, activeEnd, r.Profile, r.End, now)
                && HasPreparationRunway(r.Profile, r.End, rates, now)), now);
        var candidates = Candidates();
        if (candidates.Length == 0)
        {
            if (relyingOnPace)
                journal?.Decision(mode, UsageJournal.Result.NoReserve, active, current: runway, eligible: 0);
            if (showingExitWait) SetIdleStatus();
            return;
        }
        var blocker = exitBlocker();
        if (blocker != CodexExitBlocker.None)
        {
            journal?.Decision(mode, UsageJournal.Result.WaitingForExit, active, candidates[0], runway,
                WorkRunway(candidates[0], EndOf(candidates[0]), rates, now), candidates.Length, blocker);
            if (relyingOnPace)
                ShowForecast(candidates[0], runway!.Value);
            else if (showingExitWait)
                SetIdleStatus();
            return;
        }

        busy = true;
        UpdateControls();
        Profile? checking = null;
        try
        {
            if (relyingOnPace && !HasRecentVerifiedUsage(active))
            {
                if (!await CheckProfile(active, quotaOnly: true))
                {
                    journal?.Decision(mode, UsageJournal.Result.CheckFailed, active, current: runway);
                    return;
                }
                now = DateTimeOffset.UtcNow;
                if (!HasAvailableQuota(active, now)) return;
                activeEnd = SubscriptionDate(active, ProfileStore.TryInfo(active));
                rates = active.Pace.At(now);
                runway = WorkRunway(active, activeEnd, rates, now);
                candidates = Candidates();
            }
            while (candidates.Length > 0)
            {
                var target = candidates[0];
                if (!IsStopped() || store.ActiveIdentity() != identity || !store.AutoSwitch) return;
                checking = target;
                journal?.Decision(mode, UsageJournal.Result.Verifying, active, target, runway,
                    WorkRunway(target, EndOf(target), rates, now), candidates.Length);
                if (!HasRecentVerifiedUsage(target) && !await CheckProfile(target, quotaOnly: true))
                {
                    journal?.Decision(mode, UsageJournal.Result.CheckFailed, active, target, runway);
                    excluded.Add(target);
                    candidates = Candidates();
                    continue;
                }
                now = DateTimeOffset.UtcNow;
                candidates = Candidates();
                if (candidates.FirstOrDefault() != target) continue;
                var until = SubscriptionDate(target, ProfileStore.TryInfo(target));
                bool byPace = IsBetterRunway(active, target, until, rates, runway, now);
                if (!byPace && (relyingOnPace || !ShouldPrepare(active, activeEnd, target, until, now)
                    || !HasPreparationRunway(target, until, rates, now)))
                {
                    journal?.Decision(mode, UsageJournal.Result.QuotaChanged, active, target, runway,
                        WorkRunway(target, until, rates, now));
                    excluded.Add(target);
                    candidates = Candidates();
                    continue;
                }

                store.Activate(target, identity, enforceExpectedActive: true, canCommit: IsStopped);
                journal?.Decision(mode, UsageJournal.Result.Applied, active, target, runway,
                    WorkRunway(target, until, rates, now), explanation: ExplainSwitch(active, target, mode, byPace));
                lastActive = store.ActiveIdentity();
                if (byPace) preparedForLaunch = lastActive;
                if (selected == active) selected = target;
                nextActiveQuotaCheck = now;
                var details = byPace
                    ? L.F("Прогноз до паузы: {0} → {1}.", ResetTimeLeft(runway!.Value), ResetTimeLeft(WorkRunway(target, until, rates, now)!.Value))
                    : ExpiryPriority(target, until, now) == DateTimeOffset.MaxValue
                    ? L.T("Больше доступных лимитов.")
                    : L.F("Ближайший срок: {0}. Подписка до {1}.", At(RankQuota(target, until, now).UseBefore), At(until));
                Status(L.F("К запуску выбран №{0}", store.Position(target)), true, details);
                return;
            }
        }
        catch (InvalidDataException failure)
        {
            journal?.Decision(mode, UsageJournal.Result.Deferred, active, checking, runway);
            Status(L.T("Выбор профиля отложен"), details: failure.Message);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or CryptographicException)
        {
            journal?.Decision(mode, UsageJournal.Result.Deferred, active, checking, runway);
            Status(L.T("Не удалось подготовить профиль"));
        }
        finally
        {
            busy = false;
            Render();
        }

        DateTimeOffset? EndOf(Profile profile) => reserves.First(r => r.Profile == profile).End;
        bool IsStopped() => exitBlocker() == CodexExitBlocker.None;
    }

    internal async Task TryAutoSwitch(Profile active, string identity, Func<CodexExitBlocker> exitBlocker, long tick,
        Func<DateTimeOffset, Task<DesktopQuitResult>>? closeDesktop = null, Func<Task<bool>>? openDesktop = null,
        Func<Guid, bool>? ownsChat = null, Func<Profile, Task>? afterReopen = null)
    {
        var now = DateTimeOffset.UtcNow;
        if (automaticQuitRequestedFor != identity) automaticQuitRequestedFor = null;
        if (!store.AutoSwitch || !NeedsAutoSwitch(active, now))
        {
            ResetAutoSwitch();
            await RestoreAfterCancelledQuit();
            return;
        }

        var reserves = ReserveProfiles(active, identity).ToArray();
        var candidates = RankReserves(reserves, now, active);
        if (candidates.Length == 0)
        {
            journal?.Decision(UsageJournal.Mode.Exhausted, UsageJournal.Result.NoReserve, active, eligible: 0);
            ResetAutoSwitch();
            if (await RestoreAfterCancelledQuit()) return;
            var reserveReset = reserves.Select(r => ReserveReadyAt(r.Profile, r.End, now)).Min();
            var activeReset = ReserveReadyAt(active, SubscriptionDate(active, ProfileStore.TryInfo(active)), now);
            var next = new[] { activeReset, reserveReset }.Min();
            if (next is { } reset && reset > now)
                Status(L.F("{0} через {1}", (next == activeReset ? L.T("Лимит") : L.T("Резерв")), ResetTimeLeft(reset - now)),
                    details: L.F("Ожидаемый сброс: {0}", At(reset)));
            else
                Status(L.T("Нет профиля с запасом лимита"));
            return;
        }

        if (pendingAutoIdentity != identity)
        {
            ResetAutoSwitch();
            pendingAutoIdentity = identity;
            pendingSince = tick;
        }
        pendingReserve = candidates[0];
        if (store.AutoResume) await CaptureContinuation(active, pendingReserve, early: true, ownsChat: ownsChat);

        // Back off issuing another quit. Once the client actually exits, the next
        // ordinary tick can commit without waiting out the command retry timer.
        if (tick < nextSwitchAttempt && (automaticQuitRequestedFor != identity
            || exitBlocker() != CodexExitBlocker.None)) return;
        var observedAt = DateTimeOffset.UtcNow;
        var blocker = exitBlocker();
        var delayLeft = SwitchDelayMs - (tick - pendingSince);
        if (blocker != CodexExitBlocker.None && automaticQuitRequestedFor is null && !skipAutoDelay && delayLeft > 0)
        {
            ShowAutoCountdown(active, pendingReserve, delayLeft);
            return;
        }

        bool restart = store.AutoRestart && closeDesktop is not null && openDesktop is not null;
        // A delivered quit may leave a hung desktop/worker alive. Retry the bounded
        // close after backoff, rechecking identity, exhaustion and reserve first.
        bool canRequestQuit = restart && blocker == CodexExitBlocker.Desktop;
        if (blocker != CodexExitBlocker.None && !canRequestQuit)
        {
            journal?.Decision(UsageJournal.Mode.Exhausted, UsageJournal.Result.WaitingForExit, active, candidates[0],
                eligible: candidates.Length, blocker: blocker);
            if (blocker == CodexExitBlocker.Desktop && automaticQuitRequestedFor is not null)
                Status(L.F("Жду выхода Codex · резерв №{0}", store.Position(candidates[0])));
            else
                ShowExitWait(candidates[0], blocker, L.F("Активный профиль №{0}: {1}.", store.Position(active), AutoSwitchReason(active)));
            return;
        }

        busy = true;
        UpdateControls();
        Status(L.T("Проверяю резервный профиль…"));
        Profile? checking = null;
        try
        {
            if (!HasRecentVerifiedUsage(active))
            {
                await CheckProfile(active, quotaOnly: true);
                if (!NeedsAutoSwitch(active, DateTimeOffset.UtcNow))
                {
                    journal?.Decision(UsageJournal.Mode.Exhausted, UsageJournal.Result.QuotaChanged, active);
                    ResetAutoSwitch();
                    SetIdleStatus();
                    await RestoreAfterCancelledQuit();
                    return;
                }
            }
            var target = await VerifyBestReserve(forceRead: false);
            if (target is null)
            {
                nextSwitchAttempt = tick + SwitchRetryMs;
                Status(L.T("Резервный профиль недоступен"));
                await RestoreAfterCancelledQuit();
                return;
            }
            if (!CanApply(target))
            {
                journal?.Decision(UsageJournal.Mode.Exhausted, UsageJournal.Result.Deferred, active, target);
                ResetAutoSwitch();
                SetIdleStatus();
                await RestoreAfterCancelledQuit();
                return;
            }

            // Recheck after network requests: the window may have closed or a CLI may have started.
            blocker = exitBlocker();
            if (blocker == CodexExitBlocker.Desktop && canRequestQuit)
            {
                await CaptureContinuation(active, target, ownsChat: ownsChat);
                Status(L.T("Закрываю Codex…"));
                journal?.Decision(UsageJournal.Mode.Exhausted, UsageJournal.Result.Closing, active, target);
                var result = await closeDesktop!(observedAt);
                if (result == DesktopQuitResult.NotSent)
                {
                    nextSwitchAttempt = tick + SwitchRetryMs;
                    journal?.Decision(UsageJournal.Mode.Exhausted, UsageJournal.Result.Deferred, active, target,
                        blocker: CodexExitBlocker.Desktop);
                    Status(L.T("Codex ещё открыт"), details: L.T("Повторю штатный выход через 30 секунд."));
                    return;
                }
                automaticQuitRequestedFor = identity;
                if (result == DesktopQuitResult.WaitingForExit)
                {
                    nextSwitchAttempt = tick + SwitchRetryMs;
                    journal?.Decision(UsageJournal.Mode.Exhausted, UsageJournal.Result.WaitingForExit, active, target,
                        blocker: CodexExitBlocker.Desktop);
                    Status(L.F("Жду выхода Codex · резерв №{0}", store.Position(target)));
                    return;
                }
                blocker = exitBlocker();
            }
            if (blocker != CodexExitBlocker.None)
            {
                journal?.Decision(UsageJournal.Mode.Exhausted, UsageJournal.Result.WaitingForExit, active, target, blocker: blocker);
                ShowExitWait(target, blocker, null);
                return;
            }
            // A long exit can consume the reserve in another running client.
            // Re-read each candidate after exit and apply only its fresh server response.
            if (automaticQuitRequestedFor == identity || !HasRecentVerifiedUsage(target))
            {
                target = await VerifyBestReserve(forceRead: true);
                if (target is null)
                {
                    nextSwitchAttempt = tick + SwitchRetryMs;
                    await RestoreAfterCancelledQuit();
                    Status(L.T("Резерв исчерпан · повторю проверку"));
                    return;
                }
            }
            if (!CanApply(target))
            {
                journal?.Decision(UsageJournal.Mode.Exhausted, UsageJournal.Result.Deferred, active, target);
                ResetAutoSwitch();
                SetIdleStatus();
                await RestoreAfterCancelledQuit();
                return;
            }

            // Codex can already be closed when exhaustion is detected, including after a Switcher Tool update.
            // Capture a recent quota stop with no writer before applying the new account as well.
            if (store.AutoResume) await CaptureContinuation(active, target, afterExit: true, ownsChat: ownsChat);
            RetargetContinuation(active, target);
            store.Activate(target, identity, enforceExpectedActive: true,
                canCommit: () => CanApply(target) && exitBlocker() == CodexExitBlocker.None);
            var decisionAt = DateTimeOffset.UtcNow;
            var rates = active.Pace.At(decisionAt);
            bool byPace = RankReserves(reserves, decisionAt).FirstOrDefault() != target
                && RankReserves(reserves, decisionAt, active).FirstOrDefault() == target;
            journal?.Decision(UsageJournal.Mode.Exhausted, UsageJournal.Result.Applied, active, target,
                projected: byPace ? WorkRunway(target, SubscriptionDate(target, ProfileStore.TryInfo(target)), rates, decisionAt) : null,
                explanation: ExplainSwitch(active, target, UsageJournal.Mode.Exhausted, byPace));
            lastActive = store.ActiveIdentity();
            automaticQuitRequestedFor = null;
            ResetAutoSwitch();
            preparedForLaunch = lastActive;
            if (selected == active) selected = target;
            nextActiveQuotaCheck = DateTimeOffset.UtcNow;
            int position = store.Position(target);
            if (restart)
            {
                Status(L.F("Открываю Codex · №{0}", position), true);
                bool opened = await openDesktop!();
                journal?.Decision(UsageJournal.Mode.Exhausted, opened ? UsageJournal.Result.Reopened : UsageJournal.Result.LaunchFailed,
                    active, target);
                if (opened)
                {
                    if (store.ActiveIdentity() != ProfileStore.IdentityOf(target))
                    {
                        journal?.Decision(UsageJournal.Mode.Exhausted, UsageJournal.Result.Deferred, active, target);
                        Status(L.T("Codex сменил профиль"), details: L.T("Обновляю данные текущего входа."));
                        return;
                    }
                    bool verified = await CheckProfile(target, quotaOnly: true);
                    now = DateTimeOffset.UtcNow;
                    if (store.ActiveIdentity() != ProfileStore.IdentityOf(target))
                    {
                        Status(L.T("Codex сменил профиль"), details: L.T("Обновляю данные текущего входа."));
                        return;
                    }
                    if (!verified || !HasAvailableQuota(target, now))
                    {
                        journal?.Decision(UsageJournal.Mode.Exhausted, verified ? UsageJournal.Result.QuotaChanged : UsageJournal.Result.CheckFailed,
                            active, target);
                        Status(verified ? L.T("Лимит изменился · подбираю резерв") : L.T("Проверяю вход после запуска"));
                        nextActiveQuotaCheck = now;
                        return;
                    }
                    journal?.Decision(UsageJournal.Mode.Exhausted, UsageJournal.Result.Confirmed, active, target);
                    nextContinuationCheck = DateTimeOffset.MinValue;
                    await (afterReopen is not null ? afterReopen(target) : ContinueAfterSwitch(target));
                }
                var usage = target.Usage!;
                Status(opened ? L.F("Codex открыт · №{0}", position) : L.F("Профиль №{0} выбран", position), true,
                    opened ? L.F("Остаток на 5 часов — {0}%. На неделю — {1}%.", 100 - usage.Short!.Used, 100 - usage.Week!.Used)
                        : L.T("Codex остался закрыт. Профиль готов к запуску с ярлыка."), desktopOpen: opened);
            }
            else Status(L.F("К запуску выбран №{0}", position), true);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException
            or CryptographicException or InvalidDataException)
        {
            journal?.Decision(UsageJournal.Mode.Exhausted, UsageJournal.Result.Deferred, active, checking);
            nextSwitchAttempt = tick + SwitchRetryMs;
            Status(L.T("Автосмена отложена"), details: failure is InvalidDataException ? failure.Message : null);
            await RestoreAfterCancelledQuit();
        }
        finally
        {
            busy = false;
            Render();
        }

        async Task<Profile?> VerifyBestReserve(bool forceRead)
        {
            var verified = new HashSet<Profile>();
            var rejected = new HashSet<Profile>();
            while (store.AutoSwitch && store.ActiveIdentity() == identity)
            {
                var ranked = RankReserves(reserves.Where(r => !rejected.Contains(r.Profile)), DateTimeOffset.UtcNow, active);
                if (ranked.Length == 0) return null;
                var candidate = ranked[0];
                if (verified.Contains(candidate)) return candidate;
                checking = candidate;
                journal?.Decision(UsageJournal.Mode.Exhausted, UsageJournal.Result.Verifying, active, candidate,
                    eligible: ranked.Length);
                if (!forceRead && HasRecentVerifiedUsage(candidate)) return candidate;
                if (await CheckProfile(candidate, quotaOnly: true))
                    verified.Add(candidate);
                else
                {
                    rejected.Add(candidate);
                    journal?.Decision(UsageJournal.Mode.Exhausted, UsageJournal.Result.CheckFailed, active, candidate);
                }
            }
            return null;
        }

        bool CanApply(Profile target)
        {
            var checkedAt = DateTimeOffset.UtcNow;
            return store.AutoSwitch && store.ActiveIdentity() == identity && NeedsAutoSwitch(active, checkedAt)
                && HasAvailableQuota(target, checkedAt)
                && !SubscriptionCrossedSinceCheck(target, SubscriptionDate(target, ProfileStore.TryInfo(target)), checkedAt);
        }

        async Task<bool> RestoreAfterCancelledQuit()
        {
            if (automaticQuitRequestedFor != identity || openDesktop is null
                || store.ActiveIdentity() != identity || exitBlocker() != CodexExitBlocker.None)
                return false;
            automaticQuitRequestedFor = null;
            Status(await openDesktop() ? L.T("Codex открыт с прежним профилем") : L.T("Откройте Codex"));
            return true;
        }
    }

    private void ShowExitWait(Profile reserve, CodexExitBlocker blocker, string? extra)
    {
        var (label, details) = blocker switch
        {
            CodexExitBlocker.Desktop => (L.T("Выйдите из Codex"), L.T("Закройте Codex через Ctrl+Q.")),
            CodexExitBlocker.Cli => (L.T("Выйдите из CLI"), L.T("Закройте сеанс Codex в терминале.")),
            CodexExitBlocker.BackgroundServer => (L.T("Жду сервер Codex"), L.T("Авторизация обновится после выхода фонового сервера Codex.")),
            _ => (L.T("Проверяю выход Codex"), L.T("Windows пока не подтвердила состояние процессов Codex."))
        };
        Status(L.F("{0} · резерв №{1}", label, store.Position(reserve)), details: extra is null ? details : $"{details}\n{extra}");
        showingExitWait = true;
    }

    internal static bool NeedsAutoSwitch(Profile profile, DateTimeOffset now) =>
        RecentUsage(profile, now) is { } usage
        && (IsFree(usage) || usage.Allowed == false || DesktopQuotaBlocked(profile, now)
            || Exhausted(usage, usage.Short, now) || Exhausted(usage, usage.Week, now));

    private static bool DesktopQuotaBlocked(Profile profile, DateTimeOffset now)
    {
        if (profile.UsageAtStop is not { } before || now >= profile.LastQuotaStop.AddMinutes(10)) return false;
        if (profile.Usage is { } current && current.CheckedAt > profile.LastQuotaStop
            && (current.Short?.Used < before.Short?.Used || current.Week?.Used < before.Week?.Used))
        {
            profile.UsageAtStop = null;
            return false;
        }
        return true;
    }

    private static string AutoSwitchReason(Profile profile) =>
        profile.Usage is { } usage && IsFree(usage) ? L.T("тариф Free")
            : profile.Usage?.Allowed == false || DesktopQuotaBlocked(profile, DateTimeOffset.UtcNow)
            ? L.T("Codex сообщил о лимите") : L.T("лимит исчерпан");

    private UsageJournal.Explanation ExplainSwitch(Profile active, Profile target, UsageJournal.Mode mode, bool byPace = false)
    {
        var now = DateTimeOffset.UtcNow;
        var until = SubscriptionDate(target, ProfileStore.TryInfo(target));
        var usage = active.Usage;
        var cause = mode == UsageJournal.Mode.Forecast ? UsageJournal.SwitchCause.Forecast
            : mode == UsageJournal.Mode.Preparation ? UsageJournal.SwitchCause.Preparation
            : usage is not null && IsFree(usage) ? UsageJournal.SwitchCause.Free
            : usage?.Short?.Used >= 100 && usage?.Week?.Used >= 100 ? UsageJournal.SwitchCause.Both
            : usage?.Week?.Used >= 100 ? UsageJournal.SwitchCause.Weekly
            : usage?.Short?.Used >= 100 ? UsageJournal.SwitchCause.FiveHour : UsageJournal.SwitchCause.UsageDenied;
        var choice = byPace ? UsageJournal.SwitchChoice.LongerRunway
            : RankReserves(ReserveProfiles(active, ProfileStore.IdentityOf(active)!), now).Length <= 1
                ? UsageJournal.SwitchChoice.OnlyAvailable
            : RankQuota(target, until, now).Band is 0 or 1 ? UsageJournal.SwitchChoice.ExpiringSubscription
                : UsageJournal.SwitchChoice.QuotaAndResets;
        return new(store.Position(active), store.Position(target), cause, choice,
            100 - target.Usage!.Short!.Used, 100 - target.Usage.Week!.Used, until);
    }

    private void ShowAutoCountdown(Profile profile, Profile reserve, long remaining)
    {
        var seconds = (remaining + 999) / 1000;
        var action = store.AutoRestart ? L.T("Codex перезапустится после проверки резерва.") : L.T("Смена после выхода из Codex.");
        Status(L.F("Резерв №{0} · {1} с", store.Position(reserve), seconds),
            details: L.F("Активный профиль №{0}: {1}. {2}", store.Position(profile), AutoSwitchReason(profile), action), canSkipCountdown: true);
    }

    internal static bool SavedResetAvailable(Profile profile, DateTimeOffset now) =>
        RecentUsage(profile, now) is { Resets: > 0 } usage && !IsFree(usage)
        && (usage.ResetCredits.Count == 0 || usage.ResetCredits.Any(credit =>
            string.Equals(credit.Status, "available", StringComparison.OrdinalIgnoreCase)
            && (credit.Expires is null || credit.Expires > now)));

    private static DateTimeOffset SavedResetDeadline(Profile profile, DateTimeOffset now) =>
        SavedResetAvailable(profile, now)
            ? profile.Usage!.ResetCredits.Where(credit => credit.Expires > now
                && string.Equals(credit.Status, "available", StringComparison.OrdinalIgnoreCase))
                .Select(credit => credit.Expires!.Value).DefaultIfEmpty(DateTimeOffset.MaxValue).Min()
            : DateTimeOffset.MaxValue;

    private IEnumerable<(Profile Profile, DateTimeOffset? End)> ReserveProfiles(Profile active, string identity) =>
        store.Profiles.Where(p => p != active && !p.SignInRequired && p.Problem is null && p.Usage is not null)
            .Select(p => (Profile: p, Info: ProfileStore.TryInfo(p)))
            .Where(r => r.Info is { Full: true } info && info.Identity != identity)
            .Select(r => (r.Profile, SubscriptionDate(r.Profile, r.Info)));

    internal static Profile[] RankReserves(IEnumerable<(Profile Profile, DateTimeOffset? End)> reserves, DateTimeOffset now,
        Profile? workload = null)
    {
        var eligible = reserves.Where(r => HasAvailableQuota(r.Profile, now)
            && !SubscriptionCrossedSinceCheck(r.Profile, r.End, now)).ToArray();
        var rates = workload?.Pace.At(now) ?? default;
        bool comparable = rates != default && eligible.All(r => string.Equals(r.Profile.Usage!.Plan?.Trim(),
            workload?.Usage?.Plan?.Trim(), StringComparison.OrdinalIgnoreCase));
        return eligible.Select(r =>
        {
            var rank = RankQuota(r.Profile, r.End, now);
            var minutes = comparable ? WorkRunway(r.Profile, r.End, rates, now)?.TotalMinutes : null;
            var runway = Math.Floor(Math.Min(PredictionLead.TotalMinutes, minutes ?? 0));
            int weakest = rank.Capacity == 0 ? 0 : 100 - Math.Max(rank.ShortUsed, rank.WeekUsed);
            return (r.Profile, rank, runway, weakest);
        }).OrderBy(r => r.rank.Capacity).ThenByDescending(r => r.runway)
            .ThenByDescending(r => r.weakest).ThenBy(r => r.rank).ThenBy(r => r.Profile.Id).Select(r => r.Profile).ToArray();
    }

    private static Profile[] RankPredictedReserves(Profile active, IEnumerable<(Profile Profile, DateTimeOffset? End)> reserves,
        UsagePace.Rates rates, TimeSpan? current, DateTimeOffset now) =>
        reserves.Where(r => IsBetterRunway(active, r.Profile, r.End, rates, current, now))
            .OrderByDescending(r => WorkRunway(r.Profile, r.End, rates, now))
            .ThenBy(r => RankQuota(r.Profile, r.End, now)).ThenBy(r => r.Profile.Id)
            .Select(r => r.Profile).ToArray();

    private static bool IsBetterRunway(Profile active, Profile target, DateTimeOffset? end, UsagePace.Rates rates,
        TimeSpan? current, DateTimeOffset now) =>
        current is { } time && time <= PredictionLead && HasAvailableQuota(target, now)
        && !SubscriptionCrossedSinceCheck(target, end, now)
        && string.Equals(active.Usage?.Plan?.Trim(), target.Usage?.Plan?.Trim(), StringComparison.OrdinalIgnoreCase)
        && (rates.Short.HasValue || target.Usage!.Short!.Used < 100 - ReserveFloor)
        && (rates.Week.HasValue || target.Usage!.Week!.Used < 100 - ReserveFloor)
        && WorkRunway(target, end, rates, now) >= time + MinimumGain;

    private static bool HasPreparationRunway(Profile target, DateTimeOffset? end, UsagePace.Rates rates, DateTimeOffset now) =>
        WorkRunway(target, end, rates, now) is not { } forecast || forecast >= PredictionLead;

    internal static TimeSpan? WorkRunway(Profile profile, DateTimeOffset? end, UsagePace.Rates rates, DateTimeOffset now)
    {
        if (profile.Usage is not { Short: { } shortLimit, Week: { } week }
            || (rates.Short is null && rates.Week is null)) return null;

        var minutes = Math.Min(WindowMinutes(shortLimit, rates.Short), WindowMinutes(week, rates.Week));
        if (end > now) minutes = Math.Min(minutes, (end.Value - now).TotalMinutes);
        return TimeSpan.FromMinutes(minutes);

        double WindowMinutes(Limit limit, double? observed)
        {
            double cap = TimeSpan.FromDays(7).TotalMinutes;
            if (observed is not { } rate || rate <= 0) return cap;

            var untilEmpty = (100 - limit.Used) / rate;
            if (limit.ResetsAt is { } reset && reset > now && (end is null || end <= now || reset < end))
            {
                var untilReset = (reset - now).TotalMinutes;
                if (untilReset <= untilEmpty)
                    return Math.Min(cap, untilReset + 100 / rate);
            }
            return Math.Min(cap, untilEmpty);
        }
    }

    private void ShowForecast(Profile reserve, TimeSpan remaining)
    {
        Status(L.F("До лимита ≈ {0} · резерв №{1}", ResetTimeLeft(remaining), store.Position(reserve)),
            details: L.T("Прогноз по текущему расходу."));
        showingExitWait = true;
    }

    internal static bool ShouldPrepare(Profile active, DateTimeOffset? activeEnd, Profile target, DateTimeOffset? targetEnd,
        DateTimeOffset now)
    {
        if (!HasAvailableQuota(target, now) || SubscriptionCrossedSinceCheck(target, targetEnd, now)) return false;
        var current = RankQuota(active, activeEnd, now);
        var next = RankQuota(target, targetEnd, now);
        return next.Capacity <= current.Capacity && (next.Capacity < current.Capacity || next.Band is 0 or 1 || (current.Band == 3
                && (next.Band == 2 || next.Expiry < DateTimeOffset.MaxValue || current.Expiry < DateTimeOffset.MaxValue)))
            && next.CompareTo(current) < 0;
    }

    private static (int Capacity, int Band, DateTimeOffset UseBefore, DateTimeOffset Expiry, int ShortUsed, int WeekUsed,
        DateTimeOffset ShortReset, DateTimeOffset WeekReset) RankQuota(Profile profile, DateTimeOffset? end, DateTimeOffset now)
    {
        var shortLimit = profile.Usage!.Short!;
        var week = profile.Usage.Week!;
        var expiry = ExpiryPriority(profile, end, now);
        bool urgent = expiry < DateTimeOffset.MaxValue;
        bool lastShortWindow = urgent && expiry - now <= TimeSpan.FromSeconds(shortLimit.Duration);
        bool hasBuffer = Math.Max(shortLimit.Used, week.Used) < 100 - ReserveFloor;
        var shortReset = UsefulReset(shortLimit, end, now);
        var weekReset = UsefulReset(week, end, now);
        var useBefore = lastShortWindow || !urgent ? expiry : Earlier(expiry, Earlier(
            shortLimit.Used > 0 ? shortReset : DateTimeOffset.MaxValue,
            week.Used > 0 ? weekReset : DateTimeOffset.MaxValue));
        if (urgent && !lastShortWindow && Math.Max(shortLimit.Used, week.Used) > SavedResetMinimumUsage)
            useBefore = Earlier(useBefore, SavedResetDeadline(profile, now));
        int band = lastShortWindow ? 0 : hasBuffer ? (urgent ? 1 : 2) : 3;
        int capacity = 100 - shortLimit.Used >= PreferredShortRemaining && 100 - week.Used > ReserveFloor ? 0 : 1;
        return (capacity, band, useBefore, expiry, shortLimit.Used, week.Used, shortReset, weekReset);
    }

    private static DateTimeOffset Earlier(DateTimeOffset first, DateTimeOffset second) => first < second ? first : second;

    internal static DateTimeOffset ExpiryPriority(Profile profile, DateTimeOffset? subscriptionEnd, DateTimeOffset now)
    {
        if (subscriptionEnd is not { } end || end <= now || profile.Usage?.Week is not { Duration: > 0 } week)
            return DateTimeOffset.MaxValue;

        var window = TimeSpan.FromSeconds(week.Duration);
        var untilReset = week.ResetsAt - now;
        var currentWindowLeft = untilReset > TimeSpan.Zero && untilReset <= window ? untilReset.Value : TimeSpan.Zero;
        var threshold = currentWindowLeft + window;
        if (threshold < PrioritySubscriptionWindow) threshold = PrioritySubscriptionWindow;
        return end - now <= threshold ? end : DateTimeOffset.MaxValue;
    }

    internal static DateTimeOffset UsefulReset(Limit limit, DateTimeOffset? subscriptionEnd, DateTimeOffset now) =>
        limit.ResetsAt is { } reset && reset > now && (subscriptionEnd is null || subscriptionEnd <= now || reset < subscriptionEnd)
            ? reset : DateTimeOffset.MaxValue;

    internal static DateTimeOffset? ReserveReadyAt(Profile profile, DateTimeOffset? subscriptionEnd, DateTimeOffset now)
    {
        if (profile.Usage is not { Short: { } shortLimit, Week: { } week, Plan: { Length: > 0 } } usage || IsFree(usage))
            return null;
        var shortWait = WaitForReset(shortLimit);
        var weekWait = WaitForReset(week);
        if (shortWait is null || weekWait is null || (shortWait == DateTimeOffset.MinValue && weekWait == DateTimeOffset.MinValue))
            return null;
        var both = shortWait > weekWait ? shortWait.Value : weekWait.Value;
        return subscriptionEnd is { } end && end > now && both >= end ? null : both;

        DateTimeOffset? WaitForReset(Limit limit)
        {
            if (ResetSinceCheck(usage, limit, now)) return limit.ResetsAt;
            if (limit.Used < 100) return DateTimeOffset.MinValue;
            return limit.ResetsAt is { } reset && reset > now ? reset : null;
        }
    }

    private static bool ResetSinceCheck(UsageInfo usage, Limit? limit, DateTimeOffset now) =>
        limit?.ResetsAt is { } reset && reset > usage.CheckedAt && reset <= now;

    internal static bool ReserveNeedsRefresh(Profile profile, DateTimeOffset? end, DateTimeOffset now, bool exhausted) =>
        SubscriptionCrossedSinceCheck(profile, end, now)
        || ((exhausted || ExpiryPriority(profile, end, now) < DateTimeOffset.MaxValue)
            && ReserveReadyAt(profile, end, now) is { } reset && reset <= now);

    private static bool SubscriptionCrossedSinceCheck(Profile profile, DateTimeOffset? end, DateTimeOffset now) =>
        profile.Usage is { } usage && !string.IsNullOrWhiteSpace(usage.Plan) && !IsFree(usage)
        && end is { } until && until > usage.CheckedAt && until <= now;

    private static bool Exhausted(UsageInfo usage, Limit? limit, DateTimeOffset now) =>
        limit is { Used: >= 100 } && !ResetSinceCheck(usage, limit, now);

    internal static bool HasAvailableQuota(Profile profile, DateTimeOffset now) =>
        RecentUsage(profile, now) is { Short.Used: < 100, Week.Used: < 100 } usage
        && usage.Allowed != false && !DesktopQuotaBlocked(profile, now) && !string.IsNullOrWhiteSpace(usage.Plan) && !IsFree(usage)
        && !ResetSinceCheck(usage, usage.Short, now) && !ResetSinceCheck(usage, usage.Week, now);

    private static UsageInfo? RecentUsage(Profile profile, DateTimeOffset now) =>
        !profile.SignInRequired && !profile.DesktopUnavailable && profile.Problem is null && profile.Usage is { } usage
            && usage.CheckedAt <= now && usage.CheckedAt >= now - QuotaMaxAge ? usage : null;
}
