using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace SwitcherTool;

public partial class MainWindow
{
    private sealed record CardFields(TextBlock Number, TextBlock Plan, TextBlock Short,
        TextBlock Week, TextBlock Resets, Ellipse Indicator, TextBlock[] Captions,
        Border SubscriptionBadge, TextBlock SubscriptionLabel, Button Pin)
    {
        public DateTimeOffset? SubscriptionUntil { get; set; }
    }

    private static bool HasFreePlan(Profile profile) => profile.Usage is { } usage && IsFree(usage);

    private static DateTimeOffset? SubscriptionDate(Profile profile, AuthInfo? info)
    {
        if (info?.SubscriptionUntil is not { } until || HasFreePlan(profile)) return null;
        var plan = ReportedPlan(profile.Usage, info);
        if (string.IsNullOrWhiteSpace(plan) || Plan(plan) is "Free" or "Guest")
            return null;

        return until;
    }

    private static string? SubscriptionNotice(DateTimeOffset until, DateTimeOffset now)
    {
        var remaining = until - now;
        if (remaining > TimeSpan.FromDays(10)) return null;
        if (remaining <= TimeSpan.Zero) return L.T("Уточнить");

        if (remaining >= TimeSpan.FromHours(12))
        {
            var days = (int)Math.Ceiling(remaining.TotalDays);
            var unit = days switch { 1 => L.T("день"), >= 2 and <= 4 => L.T("дня"), _ => L.T("дней") };
            return $"{days} {unit}";
        }
        return remaining >= TimeSpan.FromHours(1)
            ? L.F("{0:0} ч", Math.Ceiling(remaining.TotalHours))
            : L.F("{0:0} мин", Math.Ceiling(remaining.TotalMinutes));
    }

    private static readonly System.Windows.Media.Brush SubscriptionGold = Color("#FFDB83");
    private static readonly System.Windows.Media.Brush SubscriptionGoldBackground = Color("#42351D");
    private static readonly System.Windows.Media.Brush SubscriptionSoon = Color("#FFC078");
    private static readonly System.Windows.Media.Brush SubscriptionSoonBackground = Color("#4C301A");

    private static void UpdateSubscriptionBadge(CardFields fields, DateTimeOffset now)
    {
        if (fields.SubscriptionUntil is not { } until || SubscriptionNotice(until, now) is not { } notice)
        {
            fields.SubscriptionBadge.Visibility = Visibility.Collapsed;
            return;
        }

        var soon = until - now <= TimeSpan.FromDays(1);
        var ink = soon ? SubscriptionSoon : SubscriptionGold;
        var badge = fields.SubscriptionBadge;
        var label = fields.SubscriptionLabel;
        if (badge.Visibility == Visibility.Visible && label.Text == notice && label.Foreground == ink
            && badge.Tag as string == fields.Plan.Text) return;
        label.Foreground = ink;
        label.Text = notice;
        badge.Background = soon ? SubscriptionSoonBackground : SubscriptionGoldBackground;
        badge.Tag = fields.Plan.Text;
        badge.Visibility = Visibility.Visible;
        var available = new Size(double.PositiveInfinity, double.PositiveInfinity);
        fields.Plan.Measure(available);
        label.Measure(available);
        // Fit each translation with equal insets, even for short values like "1 day".
        var room = CardWidth - 22 - fields.Plan.DesiredSize.Width - badge.Margin.Left - badge.Margin.Right;
        if (room < label.DesiredSize.Width + 4)
        {
            badge.Visibility = Visibility.Collapsed;
            return;
        }
        badge.Width = Math.Min(room, label.DesiredSize.Width + 8);
    }

    private static readonly DependencyProperty AnimatedValueProperty = DependencyProperty.RegisterAttached(
        "AnimatedValue", typeof(double), typeof(MainWindow), new PropertyMetadata(double.NaN, (_, args) =>
        {
            if (_ is TextBlock label && args.NewValue is double value && !double.IsNaN(value))
                label.Text = ((int)Math.Round(value)).ToString() + (label.Tag is true ? "%" : "");
        }));

    private static void AnimateNumber(TextBlock label, int? next, bool percent)
    {
        var old = label.Text.TrimEnd('%');
        var from = int.TryParse(old, out var value) ? value : (int?)null;
        label.Tag = percent;
        if (from == next) return;
        label.BeginAnimation(AnimatedValueProperty, null);
        if (next is null)
        {
            label.SetValue(AnimatedValueProperty, double.NaN);
            label.Text = "—";
            return;
        }
        label.SetValue(AnimatedValueProperty, (double)next.Value);
        if (from is not null && SystemParameters.ClientAreaAnimation)
            label.BeginAnimation(AnimatedValueProperty, new DoubleAnimation(from.Value, next.Value,
                TimeSpan.FromMilliseconds(320))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        else if (SystemParameters.ClientAreaAnimation)
            label.BeginAnimation(OpacityProperty, new DoubleAnimation(.4, 1, TimeSpan.FromMilliseconds(180))
            { FillBehavior = FillBehavior.Stop });
    }

    private void RefreshCard(Button button, Profile profile, AuthInfo? info, string? active, int number)
    {
        if (button.Content is not Grid { Tag: CardFields fields }) return;
        var invalid = NeedsSignIn(profile, info);
        var free = !invalid && HasFreePlan(profile);
        var isActive = info is not null && info.Identity == active;
        var usage = invalid ? null : profile.Usage;
        var figure = invalid || free ? "#929792" : "#F0F2F0";
        var muted = invalid || free ? "#767D76" : "#A3A9A4";
        fields.Number.Text = number.ToString("00");
        fields.Pin.Content = profile.Pinned ? "on" : "off";
        var pinHint = profile.Pinned ? L.T("Открепить") : L.T("Закрепить");
        System.Windows.Automation.AutomationProperties.SetName(fields.Pin, pinHint + " · " + number);
        fields.Number.Foreground = Color(isActive && !profile.DesktopUnavailable && usage is not null && profile.Problem is null ? CardAccent : figure);
        fields.Plan.Text = CardStatus(profile, info, invalid);
        fields.Plan.Foreground = Color(profile.DesktopUnavailable ? "#EBC276" : invalid ? (profile.ProtectedCardLabel is null ? "#D48C87" : "#B9C1BA") : free ? figure
            : usage is not null && profile.Problem is null ? CardAccent : muted);
        var figureBrush = Color(figure);
        fields.Short.Foreground = fields.Week.Foreground = fields.Resets.Foreground = figureBrush;
        var captionBrush = Color(muted);
        foreach (var label in fields.Captions) label.Foreground = captionBrush;
        fields.Captions[0].Text = L.T("5 часов");
        fields.Captions[1].Text = L.T("Неделя");
        fields.Captions[2].Text = L.T("Сбросы");
        fields.Indicator.Visibility = invalid && profile.ProtectedCardLabel is null ? Visibility.Visible : Visibility.Collapsed;
        var until = invalid || profile.DesktopUnavailable || usage is null || profile.Problem is not null ? null : SubscriptionDate(profile, info);
        fields.SubscriptionUntil = until;
        UpdateSubscriptionBadge(fields, DateTimeOffset.UtcNow);
        AnimateNumber(fields.Short, usage?.Short is { } shortLimit ? 100 - shortLimit.Used : null, true);
        AnimateNumber(fields.Week, usage?.Week is { } weekLimit ? 100 - weekLimit.Used : null, true);
        AnimateNumber(fields.Resets, usage?.Resets, false);
        SetCardSelected(button, invalid, selected == profile);
        System.Windows.Automation.AutomationProperties.SetName(button, L.F("Профиль {0}", number));
        System.Windows.Automation.AutomationProperties.SetHelpText(button, L.Problem(profile.Problem) ?? fields.Plan.Text);
    }

    private Task<UsageInfo> ReadUsageLive(AuthInfo info) => CodexService.GetUsageAsync(info, usage =>
    {
        if (store.Profiles.FirstOrDefault(p => ProfileStore.IdentityOf(p) == info.Identity) is not { } profile
            || ProfileStore.TryInfo(profile) is not { } saved || !ProfileStore.SameCredentials(saved, info)) return;
        profile.Usage = usage with
        {
            Resets = usage.Resets ?? profile.Usage?.Resets,
            ResetCredits = usage.Resets == 0 ? [] : profile.Usage?.ResetCredits ?? []
        };
        profile.Problem = null;
        SetSessionFailure(profile, SessionFailure.None);
        UpdateCheckedCard(profile, store.AppliedIdentity());
    });

    private void UpdateAutoCountdown()
    {
        if (busy || importing || pendingAutoIdentity is null || skipAutoDelay || !store.AutoSwitch) return;
        var remaining = SwitchDelayMs - (Environment.TickCount64 - pendingSince);
        if (remaining > 0 && pendingReserve is { } reserve
            && store.Profiles.FirstOrDefault(p => ProfileStore.IdentityOf(p) == pendingAutoIdentity) is { } active)
            ShowAutoCountdown(active, reserve, remaining);
    }

    private void UpdateSubscriptionCountdowns(DateTimeOffset now)
    {
        foreach (var card in cards.Values)
            if (card.Button.Content is Grid { Tag: CardFields { SubscriptionUntil: not null } fields })
                UpdateSubscriptionBadge(fields, now);
    }
}
