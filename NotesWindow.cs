using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace SwitcherTool;

public partial class MainWindow
{
    private Profile? notesProfile;
    private TotpKey? notesKey;
    private DispatcherTimer? clipboardExpiry;
    private DispatcherTimer? copyFeedbackTimer;
    private Button? copyFeedbackButton;
    private bool notesCopyRunning;
    private bool loginDetailsOpen;

    public static readonly DependencyProperty NotesCopyConfirmedProperty = DependencyProperty.RegisterAttached(
        "NotesCopyConfirmed", typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    public static bool GetNotesCopyConfirmed(DependencyObject target) => (bool)target.GetValue(NotesCopyConfirmedProperty);
    public static void SetNotesCopyConfirmed(DependencyObject target, bool value) => target.SetValue(NotesCopyConfirmedProperty, value);

    private void OpenProfileNotes(object sender, RoutedEventArgs e)
    {
        if (selected is { } profile && !busy && !importing) ShowNotes(profile);
    }

    private void OpenLoginDetails(object sender, RoutedEventArgs e)
    {
        if (ImportOverlay.Visibility != Visibility.Visible || !ImportOverlay.IsEnabled || busy || importing ||
            replacement is not { ProtectedCardLabel: null } profile || !store.Profiles.Contains(profile)) return;
        ShowNotes(profile, fromLogin: true);
    }

    private void ConfigureNotes(bool fromLogin)
    {
        loginDetailsOpen = fromLogin;
        PasteNotesButton.Visibility = SaveNotesButton.Visibility = CancelNotesButton.Visibility =
            fromLogin ? Visibility.Collapsed : Visibility.Visible;
        ReturnToLoginButton.Visibility = fromLogin ? Visibility.Visible : Visibility.Collapsed;
        LoginOutcome.Text = fromLogin && browserLogin is not null
            ? L.T("После входа окно закроется, и карточка аккаунта выделится.")
            : "";
        NotesLogin.IsReadOnly = NotesMail.IsReadOnly = fromLogin;
        foreach (var box in new[] { NotesPassword, NotesMailPassword, NotesTwoFactor })
            box.Focusable = box.IsHitTestVisible = !fromLogin;
    }

    internal void ShowNotesPreview()
    {
        if (selected is not { } profile) return;
        ShowNotes(profile);
        WriteNotesFields(new ProfileNotes("demo@example.test", "FixturePassword", "mail@example.test",
            "FixtureMailPassword", "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ"));
        StartNotesCode(NotesCodeButton, new RoutedEventArgs());
        UpdateNotesCode(DateTimeOffset.FromUnixTimeSeconds(45));
        ShowCopyFeedback(NotesCodeButton, L.T("Код скопирован"));
    }

    private void ShowNotes(Profile profile, bool fromLogin = false)
    {
        try
        {
            var notes = ProfileStore.OpenNotes(profile);
            notes.Validate();
            ConfigureNotes(fromLogin);
            NotesCodeButton.Content = L.T("Получить код");
            notesProfile = profile;
            var email = ProfileStore.TryInfo(profile)?.Email ?? "";
            if (fromLogin && string.IsNullOrWhiteSpace(notes.Login)) notes = notes with { Login = email };
            WriteNotesFields(notes);
            NotesTitle.Text = L.F("Данные аккаунта №{0}", store.Position(profile));
            NotesIdentity.Text = email;
            DetailsSeparator.Visibility = string.IsNullOrWhiteSpace(email) ? Visibility.Collapsed : Visibility.Visible;
            NotesStatus.Text = fromLogin && profile.ProtectedNotes == null ? L.T("Нет сохранённых данных для входа.") : "";
            if (fromLogin) ImportOverlay.Visibility = Visibility.Hidden;
            NotesOverlay.Visibility = Visibility.Visible;
            MainArea.IsEnabled = false;
            if (!preview)
            {
                if (fromLogin) ReturnToLoginButton.Focus();
                else NotesLogin.Focus();
            }
        }
        catch (Exception error) when (error is CryptographicException or JsonException or InvalidDataException)
        {
            if (fromLogin) ImportStatus.Text = L.T("Не удалось открыть данные аккаунта.");
            else Status(L.T("Не удалось открыть данные аккаунта."));
        }
    }

    private ProfileNotes ReadNotesFields() => new(NotesLogin.Text.Trim(), NotesPassword.Password,
        NotesMail.Text.Trim(), NotesMailPassword.Password, NotesTwoFactor.Password.Trim());

    private void WriteNotesFields(ProfileNotes notes)
    {
        NotesLogin.Text = notes.Login;
        if (NotesPassword.Password != notes.Password) NotesPassword.Password = notes.Password;
        NotesMail.Text = notes.Mail;
        if (NotesMailPassword.Password != notes.MailPassword) NotesMailPassword.Password = notes.MailPassword;
        if (NotesTwoFactor.Password != notes.TwoFactor) NotesTwoFactor.Password = notes.TwoFactor;
    }

    private void PasteProfileNotes(object sender, RoutedEventArgs e)
    {
        if (loginDetailsOpen) return;
        try { ParseNotesIntoFields(Clipboard.GetText()); }
        catch (ExternalException) { NotesStatus.Text = L.T("Буфер занят."); }
    }

    private void ParseNotesIntoFields(string source)
    {
        if (notesProfile is not { } profile) return;
        try
        {
            var incoming = ProfileNotes.Parse(source, ProfileStore.TryInfo(profile)?.Email);
            WriteNotesFields(ReadNotesFields().Merge(incoming));
            NotesStatus.Text = L.T("Поля заполнены.");
        }
        catch (InvalidDataException error) { NotesStatus.Text = L.T(error.Message); }
    }

    private void SaveProfileNotes(object sender, RoutedEventArgs e)
    {
        if (loginDetailsOpen || notesProfile is not { } profile) return;
        try
        {
            store.SaveNotes(profile, ReadNotesFields());
            DismissNotes();
            Status(L.T("Данные аккаунта сохранены"), true);
        }
        catch (InvalidDataException error) { NotesStatus.Text = L.T(error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        { NotesStatus.Text = L.T("Не удалось сохранить данные."); }
    }

    private void CloseProfileNotes(object sender, RoutedEventArgs e) => DismissNotes();

    private void DismissNotes()
    {
        if (notesProfile is null) return;
        notesProfile = null;
        ClearCopyFeedback();
        HideNotesCode();
        WriteNotesFields(new ProfileNotes());
        NotesIdentity.Text = "";
        NotesStatus.Text = "";
        NotesOverlay.Visibility = Visibility.Collapsed;
        if (loginDetailsOpen)
        {
            ConfigureNotes(false);
            ImportOverlay.Visibility = Visibility.Visible;
            if (!preview) LoginDetailsButton.Focus();
        }
        MainArea.IsEnabled = ImportOverlay.Visibility != Visibility.Visible;
    }

    private void NotesKeyChanged(object sender, RoutedEventArgs e) => HideNotesCode();

    private async void StartNotesCode(object sender, RoutedEventArgs e)
    {
        if (notesProfile is null) return;
        if (notesKey is not null)
        {
            HideNotesCode();
            return;
        }
        try
        {
            notesKey = TotpKey.Parse(NotesTwoFactor.Password.Trim());
            NotesCodeRow.Visibility = Visibility.Visible;
            NotesCodeButton.Content = L.T("Скрыть код");
            var now = DateTimeOffset.UtcNow;
            UpdateNotesCode(now);
            if (!preview) await CopyCurrentNotesCode(NotesCodeButton, now);
        }
        catch (InvalidDataException error) { NotesStatus.Text = L.T(error.Message); }
    }

    private void UpdateNotesCode(DateTimeOffset now)
    {
        if (notesKey is null) return;
        var (code, seconds) = notesKey.At(now);
        var split = code.Length / 2;
        NotesCodeLabel.Text = L.F("{0} {1}  —  {2} с", code[..split], code[split..], seconds);
    }

    private void HideNotesCode()
    {
        notesKey?.Dispose();
        notesKey = null;
        if (NotesCodeRow is null) return;
        NotesCodeLabel.Text = "";
        NotesCodeRow.Visibility = Visibility.Collapsed;
        NotesCodeButton.Content = L.T("Получить код");
    }

    private async void CopyNotesField(object sender, RoutedEventArgs e)
    {
        if (notesProfile is null || sender is not Button button) return;
        if (button.Tag is "code")
        {
            await CopyCurrentNotesCode(button, DateTimeOffset.UtcNow);
            return;
        }
        var value = (button.Tag as string) switch
        {
            "login" => NotesLogin.Text,
            "password" => NotesPassword.Password,
            "mail" => NotesMail.Text,
            "mail-password" => NotesMailPassword.Password,
            "key" => NotesTwoFactor.Password,
            _ => ""
        };
        if (value.Length == 0)
        {
            ClearCopyFeedback();
            NotesStatus.Text = L.T("Поле пустое.");
            return;
        }
        await CopyNotesValue(button, value, 30, L.T("Скопировано"));
    }

    private Task CopyCurrentNotesCode(Button button, DateTimeOffset now)
    {
        if (notesKey is null) return Task.CompletedTask;
        var (code, seconds) = notesKey.At(now);
        return CopyNotesValue(button, code, Math.Min(seconds, 30), L.T("Код скопирован"));
    }

    private async Task CopyNotesValue(Button button, string value, int seconds, string success)
    {
        if (notesCopyRunning || notesProfile is not { } target) return;
        notesCopyRunning = true;
        ClearCopyFeedback();
        NotesStatus.Text = "";
        try
        {
            var sequence = await WriteAndVerifyNotesClipboard(value, TryWriteClipboard);
            if (sequence is { } confirmed)
            {
                ScheduleClipboardClear(confirmed, seconds);
                if (notesProfile == target) ShowCopyFeedback(button, success);
            }
            else if (notesProfile == target)
                NotesStatus.Text = L.T("Не удалось скопировать.");
        }
        finally { notesCopyRunning = false; }
    }

    private static async Task<uint?> WriteAndVerifyNotesClipboard(string value, Func<string, uint?> tryWrite)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                return tryWrite(value);
            }
            catch (ExternalException) { }
            if (attempt < 2) await Task.Delay(55);
        }
        return null;
    }

    private static uint? TryWriteClipboard(string value)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, value, false);
        using var exclusion = new MemoryStream(new byte[4]);
        data.SetData("ExcludeClipboardContentFromMonitorProcessing", exclusion, false);
        Clipboard.SetDataObject(data, true);
        uint sequence = GetClipboardSequenceNumber();
        var copied = Clipboard.GetText(TextDataFormat.UnicodeText);
        return GetClipboardSequenceNumber() == sequence && string.Equals(copied, value, StringComparison.Ordinal)
            ? sequence : null;
    }

    private void ScheduleClipboardClear(uint sequence, int seconds)
    {
        clipboardExpiry?.Stop();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
        clipboardExpiry = timer;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            clipboardExpiry = null;
            if (GetClipboardSequenceNumber() != sequence) return;
            try { Clipboard.Clear(); }
            catch (ExternalException) { }
        };
        timer.Start();
    }

    private void ShowCopyFeedback(Button button, string message)
    {
        ClearCopyFeedback();
        copyFeedbackButton = button;
        SetNotesCopyConfirmed(button, true);
        NotesStatus.Text = message;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2500) };
        copyFeedbackTimer = timer;
        timer.Tick += (_, _) =>
        {
            if (NotesStatus.Text == message) NotesStatus.Text = "";
            ClearCopyFeedback();
        };
        timer.Start();
    }

    private void ClearCopyFeedback()
    {
        copyFeedbackTimer?.Stop();
        copyFeedbackTimer = null;
        if (copyFeedbackButton is { } button) SetNotesCopyConfirmed(button, false);
        copyFeedbackButton = null;
    }

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
}
