using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace SwitcherTool;

public partial class App
{
    // Render only synthetic data. No installation, clipboard, browser, network or desktop session.
    private async Task MakeFrames(string folder, string language)
    {
        folder = Path.GetFullPath(folder);
        var root = Path.Combine(folder, "sample-" + Guid.NewGuid().ToString("N"));
        var store = new ProfileStore(root, Path.Combine(root, "codex", "auth.json"));
        store.LoadForStartup();
        store.SetLanguage(language);
        var now = DateTimeOffset.UtcNow;
        for (int i = 1; i <= 8; i++)
            store.Add(SampleAuth(10 + i, now.AddDays(6), now.AddDays(i switch { 1 => 4, 3 => 1, 7 => 10, _ => 15 + i })));
        store.Activate(store.Profiles.First());
        var view = new MainWindow(store, preview: true) { ShowActivated = false, ShowInTaskbar = false, Left = -30000, Top = -30000, WindowStartupLocation = WindowStartupLocation.Manual };
        view.Show();
        var next = SampleAuth(24, now.AddDays(8), now.AddDays(6));
        await view.DemoStates(folder, next, SaveImage);
        view.Close();
    }
}

public partial class MainWindow
{
    internal async Task DemoStates(string folder, System.Text.Json.Nodes.JsonObject auth, Action<FrameworkElement,string,double> capture)
    {
        var points = new Dictionary<string, double[]>();
        var now = DateTimeOffset.UtcNow;
        void Seed(Profile p, int i)
        {
            p.Usage = new UsageInfo("plus", new Limit(18000, i, now.AddMinutes(135 + i)),
                new Limit(604800, 14 + i * 7 % 81, now.AddHours(65 + i)), i % 2, [], now);
            p.CheckedAuth = p.ProtectedAuth;
        }
        foreach (var p in store.Profiles) Seed(p, p.Number == 3 ? 100 : 14 + p.Number * 9);
        void Shot(string name)
        {
            UpdateLayout();
            capture(this, Path.Combine(folder, name + ".png"), 192);
        }
        void Mark(string id, FrameworkElement element)
        {
            var p = element.TranslatePoint(new Point(), this);
            points[id] = [p.X, p.Y, element.ActualWidth, element.ActualHeight];
        }
        Render(); SetIdleStatus(); await Task.Delay(320);
        Shot("home"); Mark("add", AddAccountButton); Mark("settings", SettingsButton);
        ShowImportPreview(); Shot("login"); Mark("copy", CopyLoginLinkButton);
        ShowCopiedLinkStatus();
        Shot("copied"); HideImport();
        var added = store.Add(auth); Seed(added, 8); selected = added;
        Render(); Status(L.F("Профиль №{0} сохранён", store.Position(added)), true);
        await Task.Delay(340);
        cards[added].Button.BringIntoView();
        UpdateLayout();
        Shot("added"); Mark("use", ActivateButton);
        store.Activate(added); Render(); SetIdleStatus(); Shot("active"); Mark("notes", NotesButton);
        var pin = ((CardFields)((Grid)cards[added].Button.Content).Tag).Pin;
        Mark("pin", pin);
        pin.Opacity = 1; Shot("hover"); pin.ClearValue(OpacityProperty);
        pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!added.Pinned) throw new InvalidOperationException("Pin did not update");
        await Task.Delay(150);
        CardScroll.ScrollToHorizontalOffset(0); UpdateLayout();
        Shot("pinned");
        for (int i = 0; i <= 180; i++)
        {
            double u = i / 180d;
            CardScroll.ScrollToHorizontalOffset(CardScroll.ScrollableWidth * (u*u*(3 - 2*u)));
            UpdateLayout();
            if (i == 0) Mark("strip", CardScroll);
            capture(CardScroll, Path.Combine(folder, "strip" + i + ".png"), 192);
        }
        CardScroll.ScrollToHorizontalOffset(0); UpdateLayout();
        ShowNotes(added);
        WriteNotesFields(new ProfileNotes("profile-24@example.test", "FakePassword", "mail@example.test",
            "FakeMailPassword", "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"));
        Shot("notes"); Mark("code", NotesCodeButton);
        StartNotesCode(NotesCodeButton, new RoutedEventArgs());
        UpdateNotesCode(DateTimeOffset.FromUnixTimeSeconds(45));
        ShowCopyFeedback(NotesCodeButton, L.T("Код скопирован")); Shot("code"); DismissNotes();
        SettingsOpen = true; Shot("settings"); Mark("setup", RuntimeButton);
        SettingsOpen = false; RuntimeOverlay.Visibility = Visibility.Visible;
        UpdateSetup(new CodexRuntime.Status(true, false, L.T("Не найден"))); Shot("setup");
        File.WriteAllText(Path.Combine(folder, "geometry.json"), JsonSerializer.Serialize(points));
    }
}
