using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace SwitcherTool;

public partial class MainWindow : Window
{
    private readonly ProfileStore store;
    private readonly UsageJournal? journal;
    private readonly bool preview;
    private Profile? selected;
    private (TextBlock Short, TextBlock Week, UsageInfo? Usage)? resetDetails;
    private Profile? replacement;
    private readonly Dictionary<Profile, (Button Button, bool Invalid, int Index)> cards = new();
    private bool busy;
    private bool importing;
    private bool autoChecking;
    private bool canOpenDesktop;
    private bool? desktopStatusOpen;
    private bool ready;
    private bool automaticRunning;
    private Profile? pendingDelete;
    private readonly LimitRefreshSchedule limitRefresh = new(TimeProvider.System);
    private readonly DispatcherTimer autoTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer countdownTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Func<AuthInfo, Task<UsageInfo>> readUsage;
    private readonly Func<AuthInfo, Task<UsageInfo>> readQuota;
    private readonly Func<JsonObject, Task<JsonObject>> refreshAuth;
    private string? lastActive;
    private string? lastApplied;
    private (string Access, DateTimeOffset Until)? autoRetry;

    internal MainWindow(ProfileStore store, bool preview = false, Func<AuthInfo, Task<UsageInfo>>? readUsage = null,
        Func<JsonObject, Task<JsonObject>>? refreshAuth = null, Guid? resumeSignIn = null, UsageJournal? journal = null)
    {
        this.store = store;
        this.journal = journal;
        this.preview = preview;
        this.readUsage = readUsage ?? ReadUsageLive;
        readQuota = readUsage ?? (info => CodexService.GetUsageAsync(info, includeResetDetails: false));
        this.refreshAuth = refreshAuth ?? CodexService.RefreshAsync;
        InitializeComponent();
        ApplyLanguage();
        Deactivated += (_, _) => SettingsOpen = false;
        PreviewMouseDown += (_, e) =>
        {
            if (SettingsOpen && e.OriginalSource is DependencyObject target
                && target != SettingsButton && !SettingsButton.IsAncestorOf(target)
                && target != SettingsPanel && !SettingsPanel.IsAncestorOf(target))
                SettingsOpen = false;
        };
        WireCardDrag();
        CardScroll.AddHandler(System.Windows.Controls.Primitives.ScrollBar.ScrollEvent,
            new System.Windows.Controls.Primitives.ScrollEventHandler((_, _) => StopWheelScroll()));
        Closed += (_, _) => StopWheelScroll();
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) StopWheelScroll();
        };
        DataObject.AddPastingHandler(TokenBox, PasteAndImport);
        TokenBox.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
            {
                args.Handled = true;
                _ = SaveImport(() => Clipboard.GetText());
            }
            else if (args.Key == Key.Enter)
            {
                args.Handled = true;
                _ = SaveImport(() => TokenBox.Password);
            }
        };
        lastActive = store.ActiveIdentity();
        selected = store.Profiles.FirstOrDefault(p => lastActive is not null && ProfileStore.TryInfo(p)?.Identity == lastActive)
            ?? store.Profiles.FirstOrDefault();
        AutoImportBox.IsChecked = store.AutoImport;
        AutoRestartBox.IsChecked = store.AutoRestart;
        AutoResumeBox.IsChecked = store.AutoResume;

        ready = true;
        journal?.Started(store.AutoSwitch);
        SetIdleStatus();
        if (!preview)
        {
            AttachDisplayScaling();
            AttachTray();
            autoTimer.Tick += async (_, _) =>
            {
                if (ImportOverlay.Visibility == Visibility.Visible && !importing && browserLogin is null)
                    UpdateCurrentProfileButton();
                await RunAutomaticChecks();
            };
            Loaded += async (_, _) =>
            {
                if (selected is { } initial && cards.TryGetValue(initial, out var item))
                    item.Button.BringIntoView();
                if (resumeSignIn is { } attempt) await ResumeBrowserLogin(attempt);
                else if (store.AutoImport && store.Profiles.Count == 0 && !File.Exists(store.ActivePath))
                    _ = ShowSystemAccount();
                autoTimer.Start();
                countdownTimer.Start();
                await RunAutomaticChecks();
                if (resumeSignIn is not null && selected is { Usage: not null } restored)
                    Status(L.F("Профиль №{0} готов", store.Position(restored)), true);
            };
            Closed += (_, _) =>
            {
                autoTimer.Stop();
                countdownTimer.Stop();
                browserLogin?.Cancel();
                if (completedLogin is { } pending) BrowserSignIn.Discard(pending);
                dragScrollTimer?.Stop();
            };
        }
        countdownTimer.Tick += (_, _) =>
        {
            UpdateAutoCountdown();
            UpdateSubscriptionCountdowns(DateTimeOffset.UtcNow);
            UpdateResetDetails(DateTimeOffset.UtcNow);
            UpdateNotesCode(DateTimeOffset.UtcNow);
        };
        Deactivated += (_, _) => HideNotesCode();
        Render();
        Closing += (_, args) =>
        {
            if (!preview && !exitFromTray)
            {
                args.Cancel = true;
                HideToTray();
                return;
            }
            if (!busy && !importing) return;
            args.Cancel = true;
            Status(L.T("Идёт проверка профилей…"));
        };
    }

    private static Brush Color(string value) =>
        (Brush)new BrushConverter().ConvertFromString(value)!;

    private static TextBlock Text(string value, int size = 13, string color = "#A3A9A4",
        FontWeight? weight = null) => new()
    {
        Text = value, FontSize = size, Foreground = Color(color), FontWeight = weight ?? FontWeights.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis
    };

    private void Render()
    {
        var offset = CardScroll.HorizontalOffset;
        TrackResumeOwner();
        var active = lastApplied = store.AppliedIdentity();
        foreach (var card in store.Profiles)
            if (card.DesktopUnavailable && ProfileStore.IdentityOf(card) != active) card.DesktopUnavailable = false;
        var focused = CardRow.Children.OfType<Button>().FirstOrDefault(button => button.IsKeyboardFocusWithin)?.Tag;
        var ordered = store.DisplayProfiles();
        foreach (var removed in cards.Keys.Except(ordered).ToArray())
        {
            CardRow.Children.Remove(cards[removed].Button);
            cards.Remove(removed);
        }
        for (int i = 0; i < ordered.Count; i++)
        {
            var profile = ordered[i];
            var info = ProfileStore.TryInfo(profile);
            var invalid = NeedsSignIn(profile, info);
            Button card;
            if (cards.TryGetValue(profile, out var previous) && previous.Invalid == invalid)
            {
                card = previous.Button;
                RefreshCard(card, profile, info, active, i + 1);
            }
            else
            {
                if (previous.Button is not null) CardRow.Children.Remove(previous.Button);
                card = Card(profile, info, info != null && info.Identity == active, number: i + 1);
            }
            if (CardRow.Children.IndexOf(card) != i)
            {
                CardRow.Children.Remove(card);
                CardRow.Children.Insert(i, card);
            }
            cards[profile] = (card, invalid, i);
        }
        if (focused is Profile profileWithFocus && cards.TryGetValue(profileWithFocus, out var focusCard))
            focusCard.Button.Focus();
        CardScroll.ScrollToHorizontalOffset(offset);
        CountLabel.Text = store.Profiles.Count.ToString();
        if (store.Profiles.Count > 0) { SystemAccount.Text = ""; SystemAccount.Visibility = Visibility.Collapsed; }
        EmptyPanel.Visibility = store.Profiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateControls();
        RenderDetail(active);
    }

    private void UpdateCheckedCard(Profile profile, string? active)
    {
        if (!cards.TryGetValue(profile, out var previous)) return;
        var info = ProfileStore.TryInfo(profile);
        if (previous.Invalid == NeedsSignIn(profile, info))
        {
            RefreshCard(previous.Button, profile, info, active, previous.Index + 1);
            if (selected == profile) RenderDetail(active);
            return;
        }
        var card = Card(profile, info, info != null && info.Identity == active, number: previous.Index + 1);
        var focused = previous.Button.IsKeyboardFocusWithin;
        CardRow.Children.RemoveAt(previous.Index);
        CardRow.Children.Insert(previous.Index, card);
        cards[profile] = (card, NeedsSignIn(profile, info), previous.Index);
        if (focused) card.Focus();
        if (selected == profile) RenderDetail(active);
    }

    private void UpdateControls()
    {
        CheckAllButton.IsEnabled = !busy && !resumeSending && !autoChecking && store.Profiles.Any(p => p.ProtectedAuth is not null);
        AutoResumeBox.IsEnabled = !busy && !importing && !resumeSending;
        AutoRestartBox.IsEnabled = SortCardsButton.IsEnabled = !busy && !importing;
        AutoImportBox.IsEnabled = SettingsButton.IsEnabled = !busy && !importing;

        if (busy || importing) SettingsOpen = false;
        CheckButton.IsEnabled = !busy && !resumeSending && !autoChecking && selected?.ProtectedAuth is not null;
        DeleteButton.IsEnabled = !busy && !resumeSending;
        ReplaceButton.IsEnabled = NotesButton.IsEnabled = !busy && !resumeSending && selected?.ProtectedCardLabel is null;
        AddAccountButton.IsEnabled = !busy && !importing && !resumeSending;
        UpdateSelectionAction(store.AppliedIdentity());
    }

    private const double CardWidth = 115;
    private bool SettingsOpen
    {
        get => SettingsOverlay.Visibility == Visibility.Visible;
        set => SettingsOverlay.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ToggleSettings(object sender, RoutedEventArgs e)
    {
        SettingsOpen = !SettingsOpen;
        if (SettingsOpen && !preview) AutoImportBox.Focus();
    }

    private void SettingsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        SettingsOpen = false;
        SettingsButton.Focus();
        e.Handled = true;
    }

    private const double CardGap = 8;
    private const string CardAccent = "#BAF3A0";
    private const string CardWarning = "#F17A76";

    private static bool NeedsSignIn(Profile profile, AuthInfo? info) =>
        info is null || profile.SignInRequired || info.Expires <= DateTimeOffset.UtcNow;

    private Button Card(Profile profile, AuthInfo? info, bool active, bool interactive = true, int? number = null)
    {
        var displayNumber = number ?? store.Position(profile);
        var invalid = NeedsSignIn(profile, info);
        var usage = invalid ? null : profile.Usage;
        var figure = invalid ? "#929792" : "#F0F2F0";
        var muted = invalid ? "#767D76" : "#A3A9A4";
        var grid = new Grid();
        for (int i = 0; i < 5; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(i == 0 ? 25 : 19) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var numberLabel = Text(displayNumber.ToString("00"), 19, figure, FontWeights.SemiBold);
        numberLabel.FontFamily = BrandTitle.FontFamily;
        TextOptions.SetTextFormattingMode(numberLabel, TextFormattingMode.Ideal);
        Cell(grid, numberLabel, 0, 0);
        var signInDot = new System.Windows.Shapes.Ellipse
        {
            Width = 5, Height = 5, Fill = Color(CardWarning),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = invalid ? Visibility.Visible : Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 24, 0)
        };
        Grid.SetColumnSpan(signInDot, 2);
        grid.Children.Add(signInDot);
        var pin = new Button { Style = (Style)FindResource("PinProfile"), IsHitTestVisible = interactive, Focusable = interactive };
        Grid.SetColumnSpan(pin, 2);
        grid.Children.Add(pin);
        if (interactive) pin.Click += (_, e) =>
        {
            e.Handled = true;
            ToggleCardPin(profile);
        };
        var status = Text(CardStatus(profile, info, invalid), 12,
            invalid ? "#D48C87" : usage != null && profile.Problem is null ? CardAccent : muted);
        var subscriptionLabel = new TextBlock
        {
            FontSize = 11, FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var subscriptionBadge = new Border
        {
            MinHeight = 14, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(4, 0, -1, 0), IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
            Child = subscriptionLabel
        };
        var planRow = new DockPanel();
        DockPanel.SetDock(subscriptionBadge, Dock.Right);
        planRow.Children.Add(subscriptionBadge);
        status.VerticalAlignment = VerticalAlignment.Center;
        planRow.Children.Add(status);
        Grid.SetRow(planRow, 1);
        Grid.SetColumnSpan(planRow, 2);
        grid.Children.Add(planRow);

        TextBlock[] captions = [Text(L.T("5 часов"), 12, muted), Text(L.T("Неделя"), 12, muted), Text(L.T("Сбросы"), 12, muted)];
        var shortValue = Text(Percent(usage?.Short), 12, figure);
        var weekValue = Text(Percent(usage?.Week), 12, figure);
        var resetsValue = Text(usage?.Resets?.ToString() ?? "—", 12, figure);
        for (int i = 0; i < captions.Length; i++) Cell(grid, captions[i], i + 2, 0);
        Cell(grid, shortValue, 2, 1);
        Cell(grid, weekValue, 3, 1);
        Cell(grid, resetsValue, 4, 1);
        grid.Tag = new CardFields(numberLabel, status, shortValue, weekValue, resetsValue,
            signInDot, captions, subscriptionBadge, subscriptionLabel, pin);

        var button = new Button
        {
            Style = (Style)FindResource("ButtonBase"),
            Content = grid, Width = CardWidth, Height = 120, Padding = new Thickness(9, 7, 9, 5),
            Margin = new Thickness(0, 0, CardGap, 0),
            Tag = profile
        };
        grid.Width = CardWidth - 22;
        RefreshCard(button, profile, info, active ? info?.Identity : null, displayNumber);
        if (!interactive) return button;
        System.Windows.Automation.AutomationProperties.SetName(button, L.F("Профиль {0}", displayNumber));
        if (invalid) System.Windows.Automation.AutomationProperties.SetHelpText(button, L.T("Нужен вход"));
        button.Click += (_, _) =>
        {
            if (selected is { } previous && cards.TryGetValue(previous, out var previousCard))
                SetCardSelected(previousCard.Button, previousCard.Invalid, false);
            selected = profile;
            SetCardSelected(button, invalid, true);
            RenderDetail(store.AppliedIdentity());
        };
        WireCard(button, profile);
        return button;
    }

    private static void SetCardSelected(Button button, bool invalid, bool selected)
    {
        if (button.Tag is Profile profile && (profile.ProtectedCardLabel != null || (!invalid && HasFreePlan(profile))))
        {
            button.BorderBrush = Color(selected ? "#778078" : "#2B2C29");
            button.Background = Color(selected ? "#222623" : "#131514");
            return;
        }
        button.BorderBrush = Color(invalid ? (selected ? "#856460" : "#2B2C29") : (selected ? "#91BE7D" : "#2C302D"));
        button.Background = Color(invalid ? (selected ? "#201B1A" : "#131514") : (selected ? "#20291F" : "#171A18"));
    }

    private static void Cell(Grid grid, TextBlock value, int row, int column)
    {
        Grid.SetRow(value, row);
        Grid.SetColumn(value, column);
        value.VerticalAlignment = VerticalAlignment.Center;
        if (column == 1) value.HorizontalAlignment = HorizontalAlignment.Right;
        grid.Children.Add(value);
    }

    private static string CardStatus(Profile profile, AuthInfo? info, bool invalid)
    {
        if (profile.SessionFailure == SessionFailure.Revoked) return L.T("Нужен вход");
        if (invalid) return L.T("Нужен вход");
        if (profile.DesktopUnavailable) return L.T("Сбой входа");
        if (profile.Usage is { } usage) return Plan(ReportedPlan(usage, info));
        if (profile.Problem is not null) return L.T("Ошибка");
        return info is { Full: true } ? L.T("Не проверен") : L.T("Только лимиты");
    }

    private static string? ReportedPlan(UsageInfo? usage, AuthInfo? info) =>
        string.IsNullOrWhiteSpace(usage?.Plan) || usage.Plan.Trim().Equals("unknown", StringComparison.OrdinalIgnoreCase)
            ? info?.Plan : usage.Plan;

    private static string Plan(string? value)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value)) return L.T("Неизвестно");
        // Only display a multiplier supplied with the plan. Percentages are not a plan identifier.
        var key = value.ToLowerInvariant().Replace('×', 'x').Replace(' ', '_').Replace('-', '_');
        var tier = System.Text.RegularExpressions.Regex.Match(key, @"^(plus|pro)_?([1-9][0-9]{0,2})x$");
        if (tier.Success) return (tier.Groups[1].Value == "plus" ? "Plus " : "Pro ") + tier.Groups[2].Value + "×";
        return key switch
        {
            "plus" => "Plus",
            "pro" => "Pro",
            "prolite" or "pro_lite" => "Pro Lite",
            "promax" or "pro_max" => "Pro Max",
            "free" or "free_workspace" => "Free",
            "go" => "Go",
            "guest" => "Guest",
            "team" or "business" or "self_serve_business_usage_based" => "Business",
            "self_serve_business_prolite" => "Business Pro Lite",
            "enterprise" or "ent26" or "enterprise_cbp_automation" or "enterprise_cbp_usage_based" => "Enterprise",
            "education" or "edu" => "Edu",
            "edu_plus" => "Edu Plus",
            "edu_pro" => "Edu Pro",
            "unknown" => L.T("Неизвестно"),
            _ => value.Length <= 22 ? value : L.T("Другой")
        };
    }

    private static string Percent(Limit? window) => window is null ? "—" : $"{100 - window.Used}%";
    private static string At(DateTimeOffset? date) => date?.ToLocalTime().ToString("dd.MM.yyyy HH:mm") ?? "—";

    private async Task RefreshDesktopAction()
    {
        if (!IsVisible || selected == null || store.Profiles.Count == 0) return;
        var card = selected;
        bool? closed;
        try { closed = await Task.Run(() => !CodexDesktopRestart.IsDesktopStopped() ? false
            : InstalledCodex.HasDesktop() ? true : (bool?)null); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        { return; }
        if (selected == card && CanCheckProfiles()) UpdateDesktopAction(closed);
    }

    private void UpdateDesktopAction(bool? closed)
    {
        if (closed.HasValue && desktopStatusOpen == closed) SetIdleStatus();
        if ((closed == true) == canOpenDesktop) return;
        canOpenDesktop = closed == true;
        UpdateSelectionAction(store.AppliedIdentity());
    }

    private void UpdateSelectionAction(string? active)
    {
        ActivateButton.Tag = null;
        if (selected is not { } profile) { ActivateButton.IsEnabled = false; return; }
        var info = ProfileStore.TryInfo(profile);
        bool signIn = NeedsSignIn(profile, info) || profile.DesktopUnavailable;
        bool applied = info != null && info.Identity == active;
        bool verified = applied && !signIn && profile.Usage != null && profile.Problem == null;
        if (verified && canOpenDesktop) ActivateButton.Tag = profile;
        ActivateButton.IsEnabled = !busy && !importing && !resumeSending && !autoChecking
            && (signIn || (!verified || canOpenDesktop) && info is { Full: true });
        ActivateButton.Content = profile.ProtectedCardLabel != null && info == null ? L.T("Войти через Codex")
            : signIn ? L.T("Войти заново") : verified && canOpenDesktop ? L.T("Открыть Codex") : verified ? L.T("Выбран")
            : applied ? L.T("Проверить вход") : L.T("Выбрать");
    }

    private void RenderDetail(string? active)
    {
        NoSelection.Visibility = selected is null ? Visibility.Visible : Visibility.Collapsed;
        DetailPanel.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;

        DeleteButton.IsEnabled = NotesButton.IsEnabled = !busy && !resumeSending;
        resetDetails = null;
        if (selected is not { } profile) return;

        var info = ProfileStore.TryInfo(profile);
        var needsSignIn = NeedsSignIn(profile, info);
        var usage = needsSignIn ? null : profile.Usage;
        bool isApplied = info != null && info.Identity == active;
        bool isActive = isApplied && !profile.DesktopUnavailable && usage is not null && profile.Problem is null;
        ProfileTitle.Text = L.F("Профиль №{0}", store.Position(profile)) + (isActive ? L.T(" — выбран") : "");
        var pending = profile.ProtectedCardLabel != null && info is null;
        CheckButton.Visibility = ReplaceButton.Visibility = NotesButton.Visibility =
            pending ? Visibility.Collapsed : Visibility.Visible;
        ProfileIdentity.Text = info?.Email ?? ProfileStore.PendingAddress(profile) ?? (info is null ? L.T("Вход не выполнен") : L.T("Аккаунт ChatGPT"));
        CheckButton.IsEnabled = !busy && !resumeSending && !autoChecking && info is not null;
        NotesButton.IsEnabled = ReplaceButton.IsEnabled = !busy && !resumeSending && !pending;
        UpdateSelectionAction(active);
        DetailRows.Children.Clear();

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
        var right = new StackPanel();
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);
        DetailRows.Children.Add(grid);

        if (pending)
        {
            Detail(left, L.T("Вход не перенесён"));
            return;
        }

        var plan = ReportedPlan(usage, info);
        var title = !string.IsNullOrWhiteSpace(plan) ? Plan(plan) : L.T("не подтверждён");
        var authStatus = profile.SessionFailure == SessionFailure.Revoked ? L.T("сеанс завершён. Войдите заново.")
            : profile.DesktopUnavailable ? L.T("недоступен в Codex. Проверьте подключение или войдите заново.")
            : L.Problem(profile.Problem) ?? (needsSignIn ? L.T("нужен повторный вход")
            : usage != null ? L.T("подтверждён") : L.T("ожидает проверки"));
        if (info?.SubscriptionUntil is { } until && title is not ("Free" or "Guest"))
            Detail(left, L.F("Подписка: {0} до {1}", title, At(until)), wrap: true);
        else
            Detail(left, L.F("Тариф: {0}", title));
        Detail(left, L.F("Вход: {0}", authStatus), wrap: true);
        if (!needsSignIn) Detail(left, L.F("Токен до: {0}", At(info?.Expires)));

        if (usage != null) Detail(left, $"{(profile.Problem is null ? L.T("Проверено") : L.T("Последняя проверка"))}: {usage.CheckedAt.ToLocalTime():dd.MM.yyyy HH:mm:ss}");

        resetDetails = (Detail(right, ""), Detail(right, ""), usage);
        UpdateResetDetails(DateTimeOffset.UtcNow);
        Detail(right, L.F("Сбросов: {0}", usage?.Resets?.ToString() ?? L.T("нет данных")));
        if (usage != null)
        {
            foreach (var credit in usage.ResetCredits.Where(c => c.Status == "available"))
                Detail(right, L.F("Сброс до: {0}", At(credit.Expires)));
        }
    }

    private void UpdateResetDetails(DateTimeOffset now)
    {
        if (resetDetails is not { } rows) return;
        ResetLine(rows.Short, L.T("5 часов"), rows.Usage?.Short);
        ResetLine(rows.Week, L.T("Неделя"), rows.Usage?.Week);

        void ResetLine(TextBlock line, string name, Limit? limit)
        {
            line.Text = $"{name}: {(limit is null && rows.Usage is not null ? L.T("нет данных") : Percent(limit))}";
            if (limit?.ResetsAt is not { } reset) { System.Windows.Automation.AutomationProperties.SetHelpText(line, ""); return; }
            line.Text += reset > now ? L.F(" — сброс через {0}", ResetTimeLeft(reset - now)) : L.T(" — ожидаю обновления");
            System.Windows.Automation.AutomationProperties.SetHelpText(line, L.F("Сброс {0}", At(reset)));
        }
    }

    internal static string ResetTimeLeft(TimeSpan remaining)
    {
        remaining = TimeSpan.FromMinutes(Math.Max(1, Math.Ceiling(remaining.TotalMinutes)));
        if (remaining.TotalDays >= 1)
            return remaining.Hours == 0 ? L.F("{0} дн.", remaining.Days) : L.F("{0} дн. {1} ч", remaining.Days, remaining.Hours);
        if (remaining.TotalHours >= 1)
            return remaining.Minutes == 0 ? L.F("{0} ч", remaining.Hours) : L.F("{0} ч {1} мин", remaining.Hours, remaining.Minutes);
        return L.F("{0} мин", remaining.Minutes);
    }

    private static TextBlock Detail(Panel parent, string value, bool wrap = false)
    {
        var block = Text(value);
        if (wrap) block.TextWrapping = TextWrapping.Wrap;
        block.Margin = new Thickness(0, 0, 0, 4);
        parent.Children.Add(block);
        return block;
    }

    private void Status(string message, bool good = false, string? details = null, bool canSkipCountdown = false,
        bool? desktopOpen = null)
    {
        desktopStatusOpen = desktopOpen;
        showingExitWait = false;
        StatusLabel.Text = message;
        var help = string.IsNullOrWhiteSpace(details) || details == message ? null : details;
        StatusLabel.ToolTip = help;
        System.Windows.Automation.AutomationProperties.SetHelpText(StatusLabel, help ?? "");
        StatusLabel.Visibility = canSkipCountdown ? Visibility.Hidden : Visibility.Visible;
        SwitchNowButton.Visibility = canSkipCountdown ? Visibility.Visible : Visibility.Collapsed;
        SwitchNowButton.ToolTip = canSkipCountdown ? L.T("Нажмите, чтобы переключить сейчас.") : null;
        StatusDot.Fill = Color(good ? "#BAF3A0" : "#818A82");
    }

    private void DragCaption(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        for (var source = e.OriginalSource as DependencyObject; source is Visual; source = VisualTreeHelper.GetParent(source))
            if (source is Button) return;
        DragMove();
    }

    private void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();

    private void ShowImport(Profile? profile)
    {
        if (busy || resumeSending) return;
        replacement = profile;
        BrowserLoginButton.Content = L.T("Войти через Codex");
        LoginDetailsButton.Visibility = profile is { ProtectedCardLabel: null } ? Visibility.Visible : Visibility.Collapsed;
        TokenBox.Clear();
        ImportTitle.Text = profile is null ? L.T("Добавить аккаунт") : L.F("Обновить профиль №{0}", store.Position(profile));
        ImportStatus.Text = profile != null ? ProfileStore.PendingAddress(profile) ?? "" : "";
        ImportOverlay.Visibility = Visibility.Visible;
        UpdateCurrentProfileButton();
        MainArea.IsEnabled = false;
        TokenBox.Focus();
    }

    internal void ShowImportPreview() => ShowImport(null);
    private void AddProfile(object sender, RoutedEventArgs e) => ShowImport(null);
    private void ReplaceProfile(object sender, RoutedEventArgs e) => ShowImport(selected);

    private void HideImport()
    {
        if (loginDetailsOpen) DismissNotes();
        browserLogin?.Cancel();
        browserLink = null;
        copyRequested = false;
        HideDevicePrompt();
        if (completedLogin is { } pending) BrowserSignIn.Discard(pending);
        completedLogin = null;
        BrowserLoginButton.Content = L.T("Войти через Codex");
        TokenBox.Clear();
        ImportOverlay.Visibility = Visibility.Collapsed;
        LoginDetailsButton.Visibility = Visibility.Collapsed;
        MainArea.IsEnabled = true;
        replacement = null;
    }

    private void CancelImport(object sender, RoutedEventArgs e) => HideImport();

    private void ShowSavedAccount()
    {
        if (selected is not { } saved) return;
        StopWheelScroll();
        Render();
        UpdateLayout();
        if (cards.TryGetValue(saved, out var item))
        {
            var card = item.Button;
            var left = card.TranslatePoint(new Point(), CardScroll).X;
            var right = left + card.ActualWidth;
            if (left < 0 || right > CardScroll.ViewportWidth)
                CardScroll.ScrollToHorizontalOffset(CardScroll.HorizontalOffset + left
                    - Math.Max(0, (CardScroll.ViewportWidth - card.ActualWidth) / 2));
        }
        Status(L.F("Профиль №{0} сохранён", store.Position(saved)), true);
    }

    private async Task SaveImport(Func<string> getSource)
    {
        if (importing || browserLogin != null) return;
        importing = true;
        try
        {
            var target = replacement;
            var auth = AuthDocument.Read(getSource());
            TokenBox.Clear();

            ImportStatus.Text = L.T("Проверяю аккаунт в Codex…");
            ImportOverlay.IsEnabled = false;
            await CheckAndSaveImport(auth, target, CancellationToken.None);
            HideImport();
            ShowSavedAccount();
        }
        catch (InvalidDataException e) { ImportStatus.Text = e.Message; }
        catch (AuthCheckException e) { ImportStatus.Text = e.Message; }
        catch (JsonException) { ImportStatus.Text = L.T("Некорректный JSON."); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        { ImportStatus.Text = L.T("Codex не ответил. Повторите попытку."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException
            or System.Runtime.InteropServices.ExternalException or FormatException or ArgumentException)
        { ImportStatus.Text = L.T("Не удалось сохранить вход."); }
        finally
        {
            TokenBox.Clear();
            ImportOverlay.IsEnabled = true;
            importing = false;
            UpdateControls();
        }
    }

    private async Task CheckAndSaveImport(JsonObject auth, Profile? target, CancellationToken cancellation)
    {
        store.ValidateImport(auth, target);
        var info = AuthDocument.Inspect(auth);
        if (info.Expires <= DateTimeOffset.UtcNow)
            throw new InvalidDataException(L.T("Токен истёк. Войдите в Codex снова."));
        var usage = await readUsage(info);
        cancellation.ThrowIfCancellationRequested();
        selected = store.Add(auth, target);
        selected.Usage = usage;
    }

    private void PasteAndImport(object sender, DataObjectPastingEventArgs e)
    {
        var source = e.SourceDataObject.GetData(DataFormats.UnicodeText) as string;
        e.CancelCommand();
        _ = SaveImport(() => source ?? "");
    }

    private async void ImportToken(object sender, RoutedEventArgs e) => await SaveImport(() => TokenBox.Password);
    private async void ImportClipboard(object sender, RoutedEventArgs e) => await SaveImport(() => Clipboard.GetText());
    private AuthInfo? CurrentImportCandidate()
    {
        if (store.Active() is not { } auth) return null;
        var current = AuthDocument.Inspect(auth);
        if (!current.Full || current.Expires <= DateTimeOffset.UtcNow) return null;
        if (replacement is { } profile && ProfileStore.TryInfo(profile) is { } saved
            && (saved.Identity != current.Identity
                || (profile.SignInRequired && ProfileStore.SameCredentials(saved, current)))) return null;
        return current;
    }

    private void UpdateCurrentProfileButton()
    {
        var available = CurrentImportCandidate() is not null;
        CurrentProfileButton.IsEnabled = available;
    }

    private async void ImportActive(object sender, RoutedEventArgs e)
    {
        if (CurrentImportCandidate() is not { } candidate) return;
        await SaveImport(() =>
        {
            var raw = File.ReadAllText(store.ActivePath);
            if (!ProfileStore.SameCredentials(candidate, AuthDocument.Inspect(AuthDocument.Read(raw))))
                throw new InvalidDataException(L.T("Вход изменился. Повторите «Из Codex»."));
            return raw;
        });
    }

    private async void ImportFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = L.T("Файлы авторизации (*.json;*.txt)|*.json;*.txt|Все файлы (*.*)|*.*"),
            FileName = "auth.json"
        };
        if (dialog.ShowDialog(this) == true)
            await SaveImport(() => File.ReadAllText(dialog.FileName));
    }

    private void RemoveProfile(object sender, RoutedEventArgs e)
    {
        if (selected is not { } profile || busy || importing || resumeSending) return;
        pendingDelete = profile;
        DeleteTitle.Text = L.F("Удалить профиль №{0}?", store.Position(profile));
        MainArea.IsEnabled = false;
        DeleteOverlay.Visibility = Visibility.Visible;
        CancelDeleteButton.Focus();
    }

    private void CancelDelete(object sender, RoutedEventArgs e) => HideDelete();

    private void HideDelete()
    {
        pendingDelete = null;
        DeleteOverlay.Visibility = Visibility.Collapsed;
        MainArea.IsEnabled = true;
    }

    private void ConfirmDelete(object sender, RoutedEventArgs e)
    {
        if (pendingDelete is not { } profile) return;
        HideDelete();
        try
        {
            var oldPosition = store.Position(profile);
            store.RemoveProfiles([profile]);
            var ordered = store.DisplayProfiles();
            selected = ordered.ElementAtOrDefault(oldPosition - 1) ?? ordered.LastOrDefault();
            Render();
            Status(L.T("Карточка удалена из списка"), true);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            Status(L.T("Не удалось удалить профиль"));
        }
    }

    private void SetIdleStatus()
    {
        var identity = store.AppliedIdentity();
        var active = store.Profiles.FirstOrDefault(p => identity is not null && ProfileStore.IdentityOf(p) == identity);
        if (active is not null && NeedsSignIn(active, ProfileStore.TryInfo(active))) Status(L.T("Нужен повторный вход"));
        else if (active?.DesktopUnavailable == true) Status(L.T("Вход в Codex недоступен"));
        else if (active?.Usage is not null && active.Problem is null) Status(L.F("Активный профиль №{0}", store.Position(active)), true);
        else if (active is not null) Status(L.T("Проверяю вход Codex…"));
        else if (store.Profiles.Count == 0) Status(L.T("Добавьте аккаунт"));
        else Status(L.T("Выберите профиль"));
    }

    private void AutoImportChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || AutoImportBox.IsChecked == store.AutoImport) return;
        try
        {
            store.SetAutoImport(AutoImportBox.IsChecked == true);
            if (!store.AutoImport) { SystemAccount.Text = ""; SystemAccount.Visibility = Visibility.Collapsed; }
            else if (!preview && store.Profiles.Count == 0 && !File.Exists(store.ActivePath)) _ = ShowSystemAccount();
            autoRetry = null;
            Status(store.AutoImport ? L.T("Автодобавление включено") : L.T("Автодобавление выключено"), store.AutoImport);
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            ready = false;
            AutoImportBox.IsChecked = store.AutoImport;
            ready = true;
            Status(L.T("Ошибка сохранения настроек"));
        }
    }

    private DateTimeOffset nextIdentityProbe;
    private async Task ShowSystemAccount()
    {
        nextIdentityProbe = DateTimeOffset.UtcNow.AddMinutes(2);
        try
        {
            var mail = await Task.Run(BrowserSignIn.ReadCurrentEmail);
            if (!store.AutoImport || store.Profiles.Count != 0 || File.Exists(store.ActivePath)) return;
            SystemAccount.Text = mail ?? "";
            SystemAccount.Visibility = mail is null ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception e) when (IsBrowserLoginError(e) || e is OperationCanceledException or InvalidOperationException)
        { /* Codex is optional. Leave the normal Add button available. */ }
    }

    private async Task WatchActive()
    {
        if (busy || importing || autoChecking || draggingProfile is not null || !MainArea.IsEnabled) return;
        if (store.AutoImport && !preview && store.Profiles.Count == 0 && !File.Exists(store.ActivePath)
            && DateTimeOffset.UtcNow >= nextIdentityProbe) _ = ShowSystemAccount();
        var auth = store.Active();
        var info = auth is null ? null : AuthDocument.Inspect(auth);
        if (lastActive != info?.Identity || lastApplied != store.AppliedIdentity())
        {
            if (lastActive != info?.Identity && journal is { } log)
                log.ActiveChanged(store.Profiles.FirstOrDefault(p => info is not null && ProfileStore.IdentityOf(p) == info.Identity), manual: false);
            lastActive = info?.Identity;
            Render();
            SetIdleStatus();
        }
        if (auth != null)
        {
            try
            {
                if (store.SyncActive(auth) is { } synced)
                {
                    Render();
                    Status(L.F("Вход обновлён · №{0}", store.Position(synced)), true);
                    await CheckProfiles([synced]);
                    return;
                }
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or CryptographicException)
            {
                Status(L.T("Ошибка сохранения входа"));
                return;
            }
        }
        if (info is null || !store.ShouldAutoImport(info)) return;
        if (autoRetry is { } retry && retry.Access == info.Access && retry.Until > DateTimeOffset.UtcNow) return;

        autoChecking = true;
        UpdateControls();
        try
        {
            var usage = await readUsage(info);
            if (!store.ShouldAutoImport(info) || (busy || importing || !MainArea.IsEnabled)
                || store.Active() is not { } current
                || !ProfileStore.SameCredentials(info, AuthDocument.Inspect(current))) return;
            var added = store.Add(auth!);
            added.Usage = usage;
            RecordQuota(added, usage, info);
            selected = added;
            Render();
            Status(L.F("Добавлен профиль №{0}", store.Position(added)), true);
        }
        catch (Exception failure) when (failure is AuthCheckException or HttpRequestException or TaskCanceledException
            or IOException or UnauthorizedAccessException or CryptographicException or JsonException
            or InvalidDataException or FormatException or ArgumentException)
        {
            autoRetry = (info.Access, DateTimeOffset.UtcNow.AddMinutes(1));
            Status(L.T("Вход не подтверждён. Проверим снова."));
        }
        finally { autoChecking = false; UpdateControls(); RenderDetail(store.AppliedIdentity()); }
    }

    private void SortCardsOnce(object sender, RoutedEventArgs e)
    {
        if (!ready || !CanReorderCards()) return;
        try
        {
            store.SortCardsOnce();
            SettingsOpen = false;
            StopWheelScroll();
            Render();
            CardScroll.ScrollToHorizontalOffset(0);
            Status(L.T("Карточки отсортированы"), true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { Status(L.T("Ошибка сохранения порядка")); }
    }

    private async void Activate(object sender, RoutedEventArgs e)
    {
        if (preview) return;
        if (canOpenDesktop && ActivateButton.Tag is Profile)
        {
            await OpenSelectedDesktop(CodexDesktopRestart.IsDesktopStopped, CodexDesktopRestart.StartClosedDesktop);
            return;
        }
        await SelectCurrent(CodexDesktopRestart.Switch, CodexDesktopRestart.IsDesktopStopped);
    }

    private async Task OpenSelectedDesktop(Func<bool> stopped, Func<Task<bool>> launch)
    {
        if (selected is not { } profile || busy || importing || autoChecking || resumeSending || !MainArea.IsEnabled) return;
        busy = true;
        UpdateControls();
        try
        {
            if (NeedsSignIn(profile, ProfileStore.TryInfo(profile)) || ProfileStore.IdentityOf(profile) is not { } identity
                || identity != store.AppliedIdentity())
            {
                SetIdleStatus();
                return;
            }
            if (!stopped())
            {
                canOpenDesktop = false;
                SetIdleStatus();
                return;
            }
            Status(L.T("Открываю Codex…"));
            if (await launch())
            {
                canOpenDesktop = false;
                Status(L.T("Codex открыт"), true, desktopOpen: true);
            }
            else Status(L.T("Профиль выбран. Откройте Codex"));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        { Status(L.T("Профиль выбран. Откройте Codex")); }
        finally { busy = false; Render(); }
    }

    private async Task SelectCurrent(Func<Action, Action, Task<CodexRestartResult>> restartDesktop, Func<bool> stopped,
        Func<Task<bool>>? startClosed = null)
    {
        if (selected is not { } profile || busy || importing || autoChecking || resumeSending || !MainArea.IsEnabled) return;
        if (NeedsSignIn(profile, ProfileStore.TryInfo(profile)) || profile.DesktopUnavailable)
        {
            ShowImport(profile);
            return;
        }
        if (ProfileStore.IdentityOf(profile) is { } identity && identity == store.AppliedIdentity())
        {
            await CheckProfiles([profile]);
            return;
        }
        var activeBeforeCheck = store.ActiveIdentity();
        var outgoing = activeBeforeCheck is null ? null
            : store.Profiles.FirstOrDefault(p => ProfileStore.IdentityOf(p) == activeBeforeCheck);
        ResetAutoSwitch();
        bool restart = store.AutoRestart;
        busy = true;
        Render();
        Status(L.F("Проверяю профиль №{0}…", store.Position(profile)));
        try
        {
            if (!HasRecentVerifiedUsage(profile) && !await VerifyManualChoice(profile))
            {
                ShowProfileCheckError(profile);
                return;
            }
            if (restart)
            {
                if (store.ActiveIdentity() != activeBeforeCheck)
                    throw new InvalidDataException(L.T("За время проверки Codex сменил аккаунт. Повторите выбор."));
                bool alreadyClosed = stopped();
                if (outgoing is not null && outgoing != profile && !outgoing.SignInRequired && store.AutoResume)
                    await CaptureContinuation(outgoing, profile, afterExit: alreadyClosed);
                CodexRestartResult result;
                if (alreadyClosed)
                {
                    // Activate checks the desktop state again at commit time. Never close an app
                    // that someone opened after the initial check.
                    SelectProfile();
                    Status(L.T("Открываю Codex…"));
                    var launch = startClosed ?? CodexDesktopRestart.StartClosedDesktop;
                    result = await launch() ? CodexRestartResult.Restarted : CodexRestartResult.NeedsLaunch;
                }
                else
                {
                    Status(L.T("Закрываю Codex…"));
                    result = await restartDesktop(SelectProfile, () => Status(L.T("Открываю Codex…")));
                }
                lastActive = store.ActiveIdentity();
                switch (result)
                {
                    case CodexRestartResult.NeedsClose:
                        Status(L.T("Codex остался открыт"));
                        break;
                    case CodexRestartResult.Restarted:
                        canOpenDesktop = false;
                        if (outgoing is not null && outgoing != profile && !outgoing.SignInRequired && store.AutoResume)
                        {
                            RetargetContinuation(outgoing, profile);
                            nextContinuationCheck = DateTimeOffset.MinValue;
                            await ContinueAfterSwitch(profile);
                        }
                        Status(L.F("Codex запущен с профилем №{0}", store.Position(profile)), true, desktopOpen: true);
                        break;
                    case CodexRestartResult.NeedsLaunch:
                        Status(L.F("Профиль выбран. Откройте Codex"));
                        break;
                }
            }
            else
            {
                SelectProfile();
                lastActive = store.ActiveIdentity();
                bool closed = stopped();
                Status(closed ? L.T("Профиль выбран. Откройте Codex") : L.T("Профиль выбран. Перезапустите Codex"), true,
                    desktopOpen: closed ? false : null);
            }

            void SelectProfile()
            {
                store.Activate(profile, activeBeforeCheck, enforceExpectedActive: true,
                    canCommit: restart ? stopped : null);
                lastActive = store.ActiveIdentity();
                journal?.ActiveChanged(profile, manual: true);
                manualChoiceUntil = DateTimeOffset.UtcNow.AddHours(5);
                nextActiveQuotaCheck = DateTimeOffset.MinValue;
                Render();
            }
        }
        catch (InvalidDataException failure) { Status(L.T("Профиль не переключён"), details: failure.Message); }
        catch (Exception failure) when (failure is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {
            Status(store.AppliedIdentity() == ProfileStore.IdentityOf(profile)
                ? L.T("Профиль выбран. Откройте Codex") : L.T("Профиль не переключён"));
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or CryptographicException)
        { Status(L.T("Не удалось записать auth.json")); }
        finally
        {
            busy = false;
            Render();
        }
    }

    // Retry an interrupted quota read once. Never retry a rejected session, a refresh,
    // a rate limit, or a request for a sign-in which has changed in the meantime.
    private async Task<bool> VerifyManualChoice(Profile profile)
    {
        var revision = profile.ProtectedAuth;
        if (await CheckProfile(profile, quotaOnly: true)) return true;
        if (!profile.TemporaryReadFailure || profile.SignInRequired || !ReferenceEquals(revision, profile.ProtectedAuth))
            return false;
        Status(L.T("Нет ответа. Повторяю проверку…"));
        await Task.Delay(500);
        if (!ReferenceEquals(revision, profile.ProtectedAuth) || profile.SignInRequired
            || ProfileStore.TryInfo(profile)?.Expires <= DateTimeOffset.UtcNow) return false;
        return await CheckProfile(profile, quotaOnly: true);
    }

    private async Task RunAutomaticChecks()
    {
        if (automaticRunning || !CanCheckProfiles()) return;
        automaticRunning = true;
        try
        {
            await WatchActive();
            if (!CanCheckProfiles()) return;
            await RefreshDesktopAction();
            if (!CanCheckProfiles()) return;
            await CheckDesktopSession();
            if (!CanCheckProfiles()) return;
            if (limitRefresh.IsDue && store.Profiles.Any(p => p.ProtectedAuth is not null))
                await CheckProfiles(store.Profiles.Where(p => p.ProtectedAuth is not null).ToArray(), all: true, background: true);
            if (CanCheckProfiles()) await RunAutoSwitch();
            if (store.AutoResume && pendingAutoIdentity is null && CanCheckProfiles()) await CheckResume();
        }
        finally { automaticRunning = false; }
    }

    private async void CheckAll(object sender, RoutedEventArgs e) =>
        await CheckProfiles(store.Profiles.Where(p => p.ProtectedAuth is not null).ToArray(), all: true);

    private async void CheckCurrent(object sender, RoutedEventArgs e)
    {
        if (selected is { } profile) await CheckProfiles([profile]);
    }

    private bool CanCheckProfiles() => !busy && !importing && !autoChecking
        && MainArea.IsEnabled && draggingProfile is null && !preview && !resumeSending;

    private async Task CheckProfiles(Profile[] profiles, bool all = false, bool background = false)
    {
        if (!CanCheckProfiles() || profiles.Length == 0) return;
        if (all) limitRefresh.BatchStarted();
        busy = true;
        UpdateControls();
        if (!background || pendingAutoIdentity is null)
            Status(profiles.Length == 1 ? L.T("Проверяю профиль…") : L.F("Обновляю лимиты · 0/{0}", profiles.Length));
        var active = store.AppliedIdentity();
        var completed = 0;
        var confirmed = 0;
        try
        {
            await CheckInParallel(profiles.OrderByDescending(p => active is not null && ProfileStore.IdentityOf(p) == active),
                async profile =>
                {
                    if (await CheckProfile(profile)) confirmed++;
                    completed++;
                    UpdateCheckedCard(profile, store.AppliedIdentity());
                    if (profiles.Length > 1 && (!background || pendingAutoIdentity is null))
                        Status(L.F("Обновляю лимиты · {0}/{1}", completed, profiles.Length));
                });
            if (active != null && store.Profiles.Any(p => p.DesktopUnavailable && ProfileStore.IdentityOf(p) == active))
                Status(L.T("Вход в Codex недоступен"));
            else if (background && pendingAutoIdentity is not null) UpdateAutoCountdown();
            else if (profiles.Length == 1 && confirmed == 0)
                ShowProfileCheckError(profiles[0]);
            else
                Status(L.F("Лимиты обновлены · {0}/{1}", confirmed, profiles.Length), confirmed > 0);
        }
        finally
        {
            busy = false;
            var currentActive = store.AppliedIdentity();
            if (currentActive != active) Render();
            else
            {
                UpdateControls();
                RenderDetail(currentActive);
            }
        }
    }

    internal static Task CheckInParallel(IEnumerable<Profile> profiles, Func<Profile, Task> check)
    {
        var pending = new Queue<Profile>(profiles);
        return Task.WhenAll(Enumerable.Range(0, Math.Min(4, pending.Count)).Select(_ => Work()));

        // Workers resume on the window dispatcher, including when they save encrypted profiles.
        async Task Work()
        {
            while (pending.TryDequeue(out var profile)) await check(profile);
        }
    }

    private void ShowProfileCheckError(Profile profile) =>
        Status(profile.SignInRequired ? L.T("Нужен повторный вход") : L.T("Проверка не удалась"), details: L.Problem(profile.Problem));

    private static bool HasRecentVerifiedUsage(Profile profile) => profile.Problem is null && !profile.SignInRequired
        && profile.Usage is { } usage && DateTimeOffset.UtcNow - usage.CheckedAt is var age && age >= TimeSpan.Zero && age < TimeSpan.FromSeconds(15)
        && ReferenceEquals(profile.CheckedAuth, profile.ProtectedAuth)
        && ProfileStore.TryInfo(profile)?.Expires > DateTimeOffset.UtcNow.AddMinutes(1);

    private async Task<bool> CheckProfile(Profile profile, bool quotaOnly = false)
    {
        profile.TemporaryReadFailure = false;
        try
        {
            if (ProfileStore.Open(profile) is not { } auth) return false;
            var info = AuthDocument.Inspect(auth);
            if (ReadCurrent(info) is { } active)
            {
                store.SyncActive(active);
                auth = ProfileStore.Open(profile)!;
                info = AuthDocument.Inspect(auth);
            }

            if (profile.SessionFailure == SessionFailure.Revoked)
            {
                profile.Problem ??= L.T("Сеанс завершён. Войдите заново через браузер.");
                profile.CheckedAuth = null;
                profile.Usage = null;
                return false;
            }
            if (info.Expires <= DateTimeOffset.UtcNow)
            {
                info = await Refresh(profile, auth);
                return await VerifyUsage(profile, info, quotaOnly);
            }

            try { return await VerifyUsage(profile, info, quotaOnly); }
            catch (Exception issue) when (issue is HttpRequestException or TaskCanceledException
                or AuthCheckException { Temporary: true })
            {
                profile.TemporaryReadFailure = true;
                throw;
            }
            catch (AuthCheckException failure) when (failure.AccessRejected && info.Full)
            {
                var current = ReadCurrent(info);
                if (current is not null) store.SyncActive(current);
                var saved = ProfileStore.Open(profile)!;
                var savedInfo = AuthDocument.Inspect(saved);
                if (!ProfileStore.SameCredentials(info, savedInfo))
                    return await VerifyUsage(profile, savedInfo, quotaOnly);
                RejectAccess(profile, failure.Message);
                UpdateCheckedCard(profile, store.AppliedIdentity());
                var refreshed = await Refresh(profile, saved);
                return await VerifyUsage(profile, refreshed, quotaOnly);
            }
        }
        catch (Exception failure) when (failure is AuthCheckException or HttpRequestException or TaskCanceledException
            or IOException or UnauthorizedAccessException or CryptographicException or JsonException or InvalidDataException
            or FormatException or ArgumentException)
        {
            if (failure is AuthCheckException authFailure)
            {
                if (authFailure.SignInRequired) SetSessionFailure(profile, SessionFailure.Revoked);
                else if (authFailure.AccessRejected) SetSessionFailure(profile, SessionFailure.AccessRejected);
            }
            profile.CheckedAuth = null;
            if (profile.SignInRequired)
            {
                profile.Usage = null;
            }
            profile.Problem = failure is AuthCheckException ? failure.Message : L.T("Проверка недоступна. Повторите попытку.");
            journal?.QuotaFailed(profile, profile.SessionFailure switch
            {
                SessionFailure.Revoked => UsageJournal.Failure.NeedsSignIn,
                SessionFailure.AccessRejected => UsageJournal.Failure.Rejected,
                _ => UsageJournal.Failure.Unavailable
            });
            return false;
        }
    }

    private void SetSessionFailure(Profile profile, SessionFailure failure)
    {
        if (failure != SessionFailure.None)
        {
            profile.DesktopUnavailable = false;
            profile.Usage = null;
            profile.CheckedAuth = null;
        }
        try { store.RecordSessionFailure(profile, failure); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The card still reflects the server result if the local vault cannot be written.
        }
    }

    private void RejectAccess(Profile profile, string message)
    {
        SetSessionFailure(profile, SessionFailure.AccessRejected);
        profile.Problem = message;
        profile.Usage = null;
        profile.CheckedAuth = null;
    }

    private JsonObject? ReadCurrent(AuthInfo info) => store.Active() is { } active
        && AuthDocument.Inspect(active).Identity == info.Identity ? active : null;

    private async Task<bool> VerifyUsage(Profile profile, AuthInfo info, bool quotaOnly = false)
    {
        var previous = profile.Usage;
        var usage = await (quotaOnly ? readQuota(info) : readUsage(info));
        profile.Usage = quotaOnly ? usage with
        {
            Resets = usage.Resets ?? previous?.Resets,
            ResetCredits = usage.Resets == 0 ? [] : previous?.ResetCredits ?? []
        } : usage;
        profile.Problem = null;
        SetSessionFailure(profile, SessionFailure.None);
        profile.CheckedAuth = profile.ProtectedAuth;
        RecordQuota(profile, profile.Usage, info);
        return true;
    }

    private void RecordQuota(Profile profile, UsageInfo usage, AuthInfo info)
    {
        profile.Pace.Observe(usage);
        journal?.Quota(profile, usage, profile.Pace.At(usage.CheckedAt), SubscriptionDate(profile, info), info.Identity == lastActive);
    }

    private async Task<AuthInfo> Refresh(Profile profile, JsonObject auth)
    {
        var info = AuthDocument.Inspect(auth);
        if (ReadCurrent(info) is { } current)
        {
            store.SyncActive(current);
            var latest = ProfileStore.TryInfo(profile)!;
            if (!ProfileStore.SameCredentials(info, latest)) return latest;
            var live = AuthDocument.Inspect(current);
            if (ProfileStore.SameCredentials(info, live) || (info.Refresh is not null && info.Refresh == live.Refresh))
                throw new AuthCheckException(L.T("Войдите в Codex заново."), accessRejected: true);
        }

        var next = await refreshAuth(auth);
        var updated = AuthDocument.Inspect(next);
        if (updated.Identity != info.Identity)
            throw new AuthCheckException(L.T("Токен обновился для другого аккаунта. Переключение остановлено."));
        store.SaveUpdatedAuth(profile, next);
        return updated;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && NotesOverlay.Visibility == Visibility.Visible)
        {
            DismissNotes();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && DeleteOverlay.Visibility == Visibility.Visible)
        {
            HideDelete();
            e.Handled = true;
        }
        if (e.Key == Key.Escape && !importing && ImportOverlay.Visibility == Visibility.Visible)
        {
            HideImport();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }
}
