using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Markup;

namespace SwitcherTool;

// Translates UI resources and format templates, never user input or protocol identifiers.
internal static class L
{
    private static readonly Dictionary<string, string> English = Read();
    internal static string? TestLanguage { get; set; }
    internal static string FromSystem(CultureInfo culture) => culture.TwoLetterISOLanguageName == "ru" ? "ru" : "en";
    internal static string Language { get; private set; } = FromSystem(CultureInfo.CurrentUICulture);
    internal static void Use(string? language)
    {
        Language = language is "ru" or "en" ? language : TestLanguage ?? FromSystem(CultureInfo.CurrentUICulture);
        TranslationSource.Instance.Refresh();
    }
    internal static string T(string text) => Language == "en" && English.TryGetValue(text, out var value) ? value : text;
    internal static string F(string text, params object?[] values) => string.Format(CultureInfo.CurrentCulture, T(text), values);
    // Only application-generated errors enter here, never account or note fields.
    internal static string? Problem(string? text)
    {
        if (text is null) return null;
        const string http = "Данные Codex недоступны (HTTP {0}).";
        foreach (var template in new[] { http, English[http] })
        {
            var parts = template.Split("{0}");
            if (parts.Length == 2 && text.Length >= parts[0].Length + parts[1].Length
                && text.StartsWith(parts[0], StringComparison.Ordinal) && text.EndsWith(parts[1], StringComparison.Ordinal)
                && int.TryParse(text[parts[0].Length..^parts[1].Length], out var code)) return F(http, code);
        }
        if (Language == "en") return T(text);
        return English.FirstOrDefault(e => e.Value == text).Key ?? text;
    }
    internal static bool HasEnglish(string text) => English.ContainsKey(text);
    private static Dictionary<string, string> Read()
    {
        using var stream = typeof(L).Assembly.GetManifestResourceStream("SwitcherTool.Strings.en.json") ?? throw new InvalidDataException("Missing UI language resource.");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }
}
public sealed class TranslationSource : INotifyPropertyChanged
{
    public static TranslationSource Instance { get; } = new();
    public string this[string key] => L.T(key);
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
}
public sealed class TranslationEntry : INotifyPropertyChanged
{
    private readonly string key;
    public TranslationEntry(string key)
    {
        this.key = key;
        TranslationSource.Instance.PropertyChanged += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
    }
    public string Value => L.T(key);
    public event PropertyChangedEventHandler? PropertyChanged;
}
[MarkupExtensionReturnType(typeof(object))]
public sealed class TrExtension : MarkupExtension
{
    private static readonly Dictionary<string, TranslationEntry> Entries = new();
    public string Key { get; set; } = "";
    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        if (!Entries.TryGetValue(Key, out var entry)) Entries[Key] = entry = new TranslationEntry(Key);
        return new Binding(nameof(TranslationEntry.Value)) { Source = entry, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
    }
}
public partial class MainWindow
{
    private void ChangeLanguage(object sender, RoutedEventArgs e)
    {
        if (busy || importing || sender is not Button { Tag: string language }) return;
        try { store.SetLanguage(language == "system" ? null : language); ApplyLanguage(); Render(); SetIdleStatus(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Status(L.T("Ошибка сохранения настроек")); }
    }
    private void ApplyLanguage()
    {
        L.Use(store.Language);
        foreach (var option in new[] { SystemButton, RussianButton, EnglishButton })
        {
            bool active = option.Tag as string == (store.Language ?? "system");
            option.Foreground = Color(active ? "#BAF3A0" : "#B3BBB5");
            option.Background = Color(active ? "#293626" : "Transparent");
        }
    }
}
