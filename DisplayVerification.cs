using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;

namespace SwitcherTool;
public partial class MainWindow
{
    internal static void VerifyDisplay(string folder, JsonObject[] accounts, Action<FrameworkElement,string,double> capture)
    {
        foreach (var language in new[] { "ru", "en" })
        {
            var path = Path.Combine(folder, language);
            var store = new ProfileStore(path, Path.Combine(path, "codex", "auth.json")); store.SetLanguage(language);
            foreach (var auth in accounts)
            {
                var p = store.Add(auth);
                p.Usage = new UsageInfo("plus", new Limit(18000, (store.Profiles.Count * 16) % 101, DateTimeOffset.UtcNow.AddHours(3)),
                    new Limit(604800, (store.Profiles.Count * 31) % 100, DateTimeOffset.UtcNow.AddDays(4)), store.Profiles.Count % 2, [], DateTimeOffset.UtcNow);
            }
            Verify(store.Profiles.All(p => p.Usage is { Short.Used: >= 0 and <= 100, Week.Used: >= 0 and <= 100 }),
                "Sample percentages must be valid");
            store.Activate(store.Profiles[0]);
            var view = new MainWindow(store, preview: true) { ShowActivated = false }; view.Show(); view.UpdateLayout();
            var face = new Typeface(view.BrandTitle.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            Verify(face.TryGetGlyphTypeface(out var font) && font.FamilyNames.Values.Any(n => n == "Inter")
                && font.CharacterToGlyphMap.ContainsKey('Ж'), "bundled Inter must actually resolve and contain Cyrillic");
            store.TogglePin(store.Profiles[1]);
            view.Render(); view.SetIdleStatus(); view.UpdateLayout();
            var pinned = (CardFields)((Grid)view.cards[store.Profiles[0]].Button.Content).Tag;
            Verify(pinned.Pin.ActualWidth >= 22 && (string)pinned.Pin.Content == "on",
                "visible pin with accessible target");
            Verify(view.cards.Values.All(c => ((CardFields)((Grid)c.Button.Content).Tag).Pin
                    is { IsVisible: true, Opacity: 1, ToolTip: null }), "always visible pins on all cards");
            Verify(TextOptions.GetTextRenderingMode(view) == TextRenderingMode.Auto &&
                TextOptions.GetTextFormattingMode(view.BrandTitle) == TextFormattingMode.Ideal &&
                TextOptions.GetTextFormattingMode(pinned.Short) == TextFormattingMode.Display &&
                pinned.Short.FontFamily.Source == "Segoe UI" && pinned.Short.FontSize >= 12 &&
                pinned.Captions.All(t => t.FontSize >= 12 && t.ActualWidth + 1 >= t.DesiredSize.Width),
                "Inter title and screen-aligned, readable Windows card labels");
            var until = DateTimeOffset.UtcNow;
            foreach (var delta in new[] { TimeSpan.FromDays(10), TimeSpan.FromDays(9), TimeSpan.FromDays(6),
                        TimeSpan.FromDays(4), TimeSpan.FromDays(2), TimeSpan.FromDays(1), TimeSpan.FromHours(11),
                        TimeSpan.FromMinutes(59), TimeSpan.FromSeconds(1), TimeSpan.Zero })
            {
                pinned.SubscriptionUntil = until + delta;
                UpdateSubscriptionBadge(pinned, until);
                view.UpdateLayout();
                var text = pinned.SubscriptionLabel;
                var probe = new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize,
                    FontWeight = text.FontWeight, TextTrimming = TextTrimming.None };
                TextOptions.SetTextFormattingMode(probe, TextOptions.GetTextFormattingMode(text));
                probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                var badge = pinned.SubscriptionBadge;
                var row = (DockPanel)badge.Parent;
                var start = badge.TranslatePoint(new Point(), row);
                var center = text.TranslatePoint(new Point(text.ActualWidth / 2, text.ActualHeight / 2), badge);
                Verify(start.X >= pinned.Plan.ActualWidth + 3 && Math.Abs(start.X + badge.ActualWidth + badge.Margin.Right - row.ActualWidth) <= 1
                    && Math.Abs(center.X - badge.ActualWidth / 2) <= 1 && Math.Abs(center.Y - badge.ActualHeight / 2) <= 1
                    && badge.ActualWidth - text.ActualWidth is >= 3 and <= 9 && badge.ActualHeight >= text.ActualHeight,
                    $"subscription spacing {language} {text.Text} x={start.X}, label={pinned.Plan.ActualWidth}, center={center}, badge={badge.RenderSize}");
                Verify(text.IsVisible &&
                    probe.DesiredSize.Width <= text.ActualWidth + 1 && probe.DesiredSize.Height <= text.ActualHeight + 1,
                    $"subscription label {language} {text.Text} fits {text.ActualWidth} x {text.ActualHeight} (needs {probe.DesiredSize})");
            }
            pinned.SubscriptionUntil = null;
            UpdateSubscriptionBadge(pinned, until);
            view.UpdateLayout();
            var details = App.VisibleTexts(view.DetailRows).ToArray();
            foreach (var label in language == "ru"
                ? new[] { "Подписка: Plus до ", "Вход:", "Токен до:", "Проверено:", "5 часов:", "Неделя:", "Сбросов:" }
                : new[] { "Subscription: Plus until ", "Sign-in:", "Token expires:", "Checked:", "5 hours:", "Weekly:", "Saved resets:" })
                Verify(details.Any(line => line.StartsWith(label, StringComparison.Ordinal)), "missing profile field " + label);
            Verify(details.Any(line => line.Contains(At(ProfileStore.TryInfo(view.selected!)?.Expires))),
                "token expiry matches the profile");
            Verify(details.Count(t => t.Contains(language == "ru" ? " — сброс через " : " — resets in ")) == 2 &&
                !details.Any(t => t.Contains("(токен)") || t.Contains("(token)")), "plain subscription date and reset separators");
            capture(view, Path.Combine(folder, language + "-pinned.png"), 120);
            var variants = new[] { ("plus", "Plus", 6), ("pro_5x", "Pro 5×", 4), ("free", "Free", 6),
                ("plus", "Plus", 1), ("prolite", "Pro Lite", 10), ("pro", "Pro", 2) };
            for (int i = 0; i < variants.Length; i++)
            {
                var (plan, label, days) = variants[i];
                var profile = store.Profiles[i];
                var original = profile.Usage!;
                profile.Usage = original with { Plan = plan, Allowed = false,
                    Short = original.Short! with { Used = i == 0 ? 100 : 10 },
                    Week = original.Week! with { Used = i == 1 ? 100 : 30 } };
                var info = ProfileStore.TryInfo(profile)! with { SubscriptionUntil = until.AddDays(days) };
                var card = view.cards[profile].Button;
                view.RefreshCard(card, profile, info, store.AppliedIdentity(), i + 1);
                var fields = (CardFields)((Grid)card.Content).Tag;
                view.UpdateLayout();
                Verify(fields.Plan.Text == label && fields.SubscriptionBadge.IsVisible == (plan != "free"),
                    $"plan survives quota exhaustion {language} {label}");
                profile.Usage = original;
            }
            foreach (var percent in new[] { 100, 125, 150, 200 })
                capture(view.CardScroll, Path.Combine(folder, language + "-expiry-" + percent + ".png"), percent * .96);
            view.Render();
            store.TogglePin(store.Profiles[0]); view.Render(); view.SetIdleStatus();
            view.ShowImportPreview();
            view.UpdateLayout();
            var methods = (FrameworkElement)view.SignInMethods.Parent;
            var edge = view.DeviceLoginButton.TranslatePoint(new Point(view.DeviceLoginButton.ActualWidth, 0), methods);
            Verify(view.DeviceLoginButton.ActualWidth > 0 && edge.X <= methods.ActualWidth + 0.1,
                "All sign-in actions must fit the dialog in " + language);
            capture(view, Path.Combine(folder, language + "-login.png"), 120);
            foreach (var percent in new[] { 100, 125, 150, 200 })
                capture(view, Path.Combine(folder, language + "-login-" + percent + ".png"), percent * .96);
            view.ShowCopiedLinkStatus();
            view.UpdateLayout();
            Verify(view.ImportStatus.IsVisible && view.ImportStatus.Text.EndsWith(language == "ru" ? "войдите в аккаунт." : "sign in.")
                && view.ImportStatus.ActualHeight <= view.ImportStatus.FontSize * 2,
                "copied link instructions fit on one line in " + language);
            capture(view, Path.Combine(folder, language + "-copied.png"), 120);
            Verify(!view.LoginDetailsButton.IsVisible, "empty sign-in must not display another account's details");
            view.HideImport();
            view.ShowImport(store.Profiles[0]);
            view.ShowCopiedLinkStatus();
            view.UpdateLayout();
            var detailsButton = view.LoginDetailsButton;
            var actions = view.ImportActions;
            var origin = detailsButton.TranslatePoint(new Point(), actions);
            var sourcesRight = view.CurrentProfileButton.TranslatePoint(new Point(view.CurrentProfileButton.ActualWidth, 0), actions);
            Verify(detailsButton.IsVisible && origin.X - sourcesRight.X >= 7 && Math.Abs(origin.Y - sourcesRight.Y) < 1
                && Math.Abs(detailsButton.ActualHeight - view.CurrentProfileButton.ActualHeight) < 1
                && Math.Abs(origin.X + detailsButton.ActualWidth - actions.ActualWidth) < 1
                && Math.Abs(actions.ActualWidth - view.TokenBox.ActualWidth) < 1,
                "account details fits at the bottom right and aligns with the input and import buttons in " + language);
            foreach (var percent in new[] { 100, 125, 150, 200 })
                capture(view, Path.Combine(folder, language + "-update-" + percent + ".png"), percent * .96);
            view.HideImport();
            view.SettingsOpen = true;
            view.UpdateLayout();
            var check = (Border)view.AutoImportBox.Template.FindName("CheckSurface", view.AutoImportBox);
            var checkX = check.TranslatePoint(new Point(check.ActualWidth / 2, 0), view.SettingsPanel).X;
            var captionX = ((StackPanel)check.Parent).Children[1].TranslatePoint(new Point(), view.SettingsPanel).X;
            foreach (var action in new[] { view.SortCardsButton, view.RuntimeButton })
            {
                var cells = ((Grid)action.Content).Children;
                var icon = (FrameworkElement)cells[0];
                Verify(Math.Abs(icon.TranslatePoint(new Point(icon.ActualWidth / 2, 0), view.SettingsPanel).X - checkX) <= 1
                    && Math.Abs(cells[1].TranslatePoint(new Point(), view.SettingsPanel).X - captionX) <= 1,
                    "settings icons and text share column positions " + action.Name + " " + language);
            }
            foreach (var action in new Control[] { view.AutoImportBox, view.AutoRestartBox, view.AutoResumeBox,
                         view.RuntimeButton, view.SortCardsButton, view.SystemButton, view.RussianButton, view.EnglishButton })
            {
                var point = action.TranslatePoint(new Point(), view.SettingsPanel);
                Verify(action.IsVisible && action.IsEnabled && point.X >= 0 && point.Y >= 0
                    && point.X + action.ActualWidth <= view.SettingsPanel.ActualWidth + 1
                    && point.Y + action.ActualHeight <= view.SettingsPanel.ActualHeight + 1,
                    "available settings action fits the panel " + action.Name + " " + language);
            }
            foreach (var percent in new[] { 100, 125, 150, 200 })
                capture(view, Path.Combine(folder, language + "-settings-" + percent + ".png"), percent * .96);
            foreach (var toggle in new[] { view.AutoImportBox, view.AutoResumeBox, view.AutoRestartBox })
            {
                var tip = (ToolTip)toggle.ToolTip;
                var before = toggle.IsChecked;
                Verify(ToolTipService.GetIsEnabled(toggle) && ToolTipService.GetInitialShowDelay(toggle) == 350
                    && ToolTipService.GetShowsToolTipOnKeyboardFocus(toggle) == true, "hover and keyboard hints on " + toggle.Name);
                tip.PlacementTarget = toggle;
                tip.IsOpen = true;
                try
                {
                    tip.UpdateLayout();
                    var message = (TextBlock)tip.Template.FindName("HintText", tip);
                    Verify(message.Text == (string)tip.Content && message.ActualHeight is > 0 and <= 56
                        && tip.ActualWidth is > 100 and < 340 && tip.ActualHeight <= 76,
                        $"hint size {language} {toggle.Name} {tip.RenderSize} {message.RenderSize}");
                    foreach (var percent in new[] { 100, 125, 150, 200 })
                        capture(tip, Path.Combine(folder, $"{language}-{toggle.Name}-{percent}.png"), percent * .96);
                }
                finally { tip.IsOpen = false; tip.ClearValue(System.Windows.Controls.ToolTip.PlacementTargetProperty); }
                Verify(toggle.IsChecked == before && view.SettingsOpen, "help preserves settings and menu " + toggle.Name);
            }
            view.SettingsOpen = false;
            view.ShowNotesPreview();
            foreach (var percent in new[] { 100, 125, 150, 200 })
                capture(view, Path.Combine(folder, language + "-notes-" + percent + ".png"), percent * .96);
            view.DismissNotes();
            foreach (var percent in new[] { 100, 125, 150, 200 })
                capture(view, Path.Combine(folder, language + "-" + percent + ".png"), percent * .96);
            view.Frame.Width = 790; view.Frame.Height = 504;
            foreach (var size in new[] { new Size(800, 600), new Size(640, 480), new Size(512, 360) })
            {
                double scale = DisplayFit(size.Width, size.Height);
                view.Frame.LayoutTransform = new ScaleTransform(scale, scale); view.Width = 790 * scale; view.Height = 504 * scale; view.UpdateLayout();
                Verify(view.ActualWidth <= size.Width - 15 && view.ActualHeight <= size.Height - 15,
                    "compact fallback keeps the complete window in its work area");
                capture(view, Path.Combine(folder, language + "-compact-" + size.Width + ".png"), 120);
            }
            // When the next card inherits the removed number, keep the active profile
            // and avoid a status message that suggests we deleted that active profile.
            var removed = store.Profiles[2];
            var active = store.Profiles[3];
            store.Activate(active);
            var activeBytes = File.ReadAllBytes(store.ActivePath);
            view.Render();
            Click(view.cards[removed].Button);
            Click(view.DeleteButton);
            Click(view.ConfirmDeleteButton);
            Verify(store.Position(active) == 3 && view.selected == active && !store.Profiles.Contains(removed)
                && File.ReadAllBytes(store.ActivePath).SequenceEqual(activeBytes)
                && view.StatusLabel.Text == (language == "ru" ? "Карточка удалена из списка" : "Card removed from the list"),
                "card renumbering keeps the active account and shows a clear confirmation in " + language);
            view.Close();
        }
        Verify(DisplayFit(1536, 824) == 1 && DisplayFit(1920, 1040) == 1,
            "normal screens retain the original window and six card sizes");
        File.WriteAllText(Path.Combine(folder, "display-result.json"), JsonSerializer.Serialize(new
        { Pass = true, Version = typeof(App).Assembly.GetName().Version?.ToString(3), Font = "Inter 4.1 / Segoe UI", EmbeddedCyrillic = true, SubscriptionLabelsFit = true, LoginFits = true, RasterDpi = new[] {100,125,150,200},
            CompactWorkAreas = new[] {"800x600","640x480","512x360"}, PhysicalMixedDpiMonitorTransitionObserved = false }));
    }
}
