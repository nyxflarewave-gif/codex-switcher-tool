using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

namespace SwitcherTool;
public partial class MainWindow
{
    internal static async Task VerifyNotesLayout(string folder, JsonObject auth, Action<FrameworkElement,string,double> capture)
    {
        foreach (var language in new[] { "ru", "en" })
        {
            var path = Path.Combine(folder, language);
            var store = new ProfileStore(path, Path.Combine(path, "auth.json")); store.Add(auth); store.SetLanguage(language);
            var view = new MainWindow(store, preview: true) { ShowActivated = false }; view.Show(); view.ShowNotesPreview();
            view.NotesLogin.Text = "alexander.long-address-89@example.test";
            view.NotesMail.Text = "recovery.address.for.work@example.test";
            view.NotesPassword.Password = "ShortPassExample";
            view.NotesMailPassword.Password = "AnotherFixturePassword";
            view.UpdateLayout();
            await view.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Verify(Math.Abs(view.NotesPanel.ActualWidth - 600) < 1 && view.NotesPanel.ActualHeight <= 480,
                "notes use the wider bounded panel without changing the app dimensions");
            Verify(view.NotesTitle.Text == L.F("Данные аккаунта №{0}", 1) &&
                view.NotesIdentity.Text == ProfileStore.TryInfo(store.Profiles[0])?.Email && view.DetailsSeparator.IsVisible,
                "heading uses the profile identity and display position in " + language);
            var heading = view.DetailsHeading;
            var emailStart = view.NotesIdentity.TranslatePoint(new Point(), heading);
            var titleEnd = view.NotesTitle.TranslatePoint(new Point(view.NotesTitle.ActualWidth, 0), heading);
            Verify(emailStart.X > titleEnd.X && emailStart.X + view.NotesIdentity.ActualWidth <= heading.ActualWidth + .5
                && Math.Abs(emailStart.Y + view.NotesIdentity.ActualHeight / 2 - (titleEnd.Y + view.NotesTitle.ActualHeight / 2)) <= 1
                && view.NotesIdentity.ActualHeight <= 2 * view.NotesIdentity.FontSize, "title and email share a row");
            Verify(Math.Abs(view.NotesLogin.ActualWidth - view.NotesMail.ActualWidth) < .5
                && view.NotesLogin.ActualWidth > view.NotesPassword.ActualWidth + 75,
                "login/email fields share a wider column while passwords share the second column");
            CheckAddress(view.NotesLogin); CheckAddress(view.NotesMail);
            Verify(Math.Abs(view.NotesTwoFactor.ActualWidth - view.NotesLogin.ActualWidth) < .5 &&
                Math.Abs(view.NotesCodeButton.TranslatePoint(new Point(), view).X -
                    view.NotesPassword.TranslatePoint(new Point(), view).X) < 1, "2FA actions use the same columns");
            var start = view.NotesLogin.GetRectFromCharacterIndex(0).Left;
            Verify(start >= 9 && start <= 13, "input padding is applied once, not doubled by the control template");
            Verify(RowTop(view.NotesLogin) == RowTop(view.NotesPassword) && RowTop(view.NotesMail) == RowTop(view.NotesMailPassword),
                "input rows align to the same top edge");
            foreach (var percent in new[] { 100, 125, 150, 200 })
                capture(view, Path.Combine(folder, language + "-notes-" + percent + ".png"), percent * .96);
            view.NotesLogin.Text = "a.very.long.account.address.with.multiple.sections.and.labels@subdomain.example.test";
            view.NotesMail.Text = "a.second.long.recovery.email.for.this.account@another-subdomain.example.test";
            view.NotesIdentity.Text = view.NotesLogin.Text;
            view.UpdateLayout();
            await view.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Verify(view.NotesPassword.Password.Length > 0 && view.NotesMailPassword.Password.Length > 0, "layout changes preserve both secrets");
            Verify(view.NotesIdentity.ActualHeight > 2 * view.NotesIdentity.FontSize &&
                view.NotesIdentity.TranslatePoint(new Point(view.NotesIdentity.ActualWidth, 0), view.NotesPanel).X
                    < view.PasteNotesButton.TranslatePoint(new Point(), view.NotesPanel).X, "long heading keeps action space");
            CheckAddress(view.NotesLogin); CheckAddress(view.NotesMail);
            Verify(view.NotesLogin.LineCount > 1 && Math.Abs(view.NotesLogin.ActualHeight - view.NotesPassword.ActualHeight) < 1,
                "long addresses wrap without truncation and the paired password field follows row height");
            var value = view.NotesLogin.Text;
            var parsed = view.ReadNotesFields();
            Verify(parsed.Login == value && !parsed.Login.Contains('\n'), "visual wrapping never adds line breaks to stored/copied credentials");
            double height = view.NotesPanel.ActualHeight;
            view.NotesStatus.Text = L.T("Скопировано"); view.UpdateLayout();
            Verify(Math.Abs(view.NotesPanel.ActualHeight - height) < .5, "copy feedback does not resize the form");
            capture(view, Path.Combine(folder, language + "-long-address.png"), 120);
            view.NotesLogin.Text = new string('a', 240) + "@example.test"; view.UpdateLayout();
            Verify(view.NotesPanel.ActualHeight <= 480.5 && Math.Abs(view.Width - 790) < .5 && Math.Abs(view.Height - 504) < .5,
                $"extreme input stays bounded: panel={view.NotesPanel.ActualHeight}, window={view.Width}x{view.Height}");
            view.DismissNotes(); view.Close();

            double RowTop(FrameworkElement element) => Math.Round(element.TranslatePoint(new Point(), view).Y, 1);
        }
        File.WriteAllText(Path.Combine(folder, "notes-layout-result.json"), JsonSerializer.Serialize(new
        { Pass = true, Version = typeof(App).Assembly.GetName().Version?.ToString(3), WiderLoginColumn = true, SinglePadding = true, LongAddressWrapping = true,
            CopyFeedbackStable = true, PreservedRawValue = true, Dpi = new[] { 100,125,150,200 }, Languages = new[] { "ru", "en" } }));

        static void CheckAddress(TextBox field)
        {
            var last = field.GetRectFromCharacterIndex(field.Text.Length - 1, true);
            Verify(!last.IsEmpty && last.Right <= field.ActualWidth - 8 && last.Bottom <= field.ActualHeight + .5,
                "the address end must be visible inside its field");
        }
    }
}
