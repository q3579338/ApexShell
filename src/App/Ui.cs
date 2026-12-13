using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Markup;
using SshWorkbench.Core;

namespace SshWorkbench.Desktop;

// Only authored UI strings are passed here. User text, command data and terminal output
// are opaque arguments, never inputs to a translation or a script conversion.
internal static class Ui
{
    private static readonly Dictionary<string, Phrase> phrases = new(StringComparer.Ordinal);
    private static readonly Lazy<Dictionary<string, string>> english = new(() => LoadCatalog(".en.json"));
    private static readonly Lazy<Dictionary<string, string>> traditional = new(() => LoadCatalog("zh-TW.json"));
    private static volatile string language = "zh-CN";
    internal static string Language => language;
    internal static event Action? Changed;

    static Ui() => CoreMessages.Translate = T;

    internal static string Resolve(string? code, CultureInfo? culture = null)
    {
        if (code != "system") return code is "en" or "zh-TW" ? code : "zh-CN";
        var name = (culture ?? CultureInfo.CurrentUICulture).Name;
        if (!name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "en";
        return name.Contains("Hant", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith("-TW") || name.EndsWith("-HK") || name.EndsWith("-MO") ? "zh-TW" : "zh-CN";
    }

    internal static void SetLanguage(string? code)
    {
        string next = Resolve(code);
        if (next == language) return;
        language = next;
        foreach (var phrase in phrases.Values.ToArray()) phrase.Refresh();
        Changed?.Invoke();
    }

    // A non-sensitive hint lets the unlock dialog use the selected language before
    // encrypted preferences are accessible. The workspace preferences take priority.
    private const string Hint = "ui-language.txt";
    internal static void ReadLanguage(string directory) => SetLanguage(ReadHint(directory));

    private static string? ReadHint(string directory)
    {
        string? code = null;
        try
        {
            var f = new FileInfo(Path.Combine(directory, Hint));
            if (f.Exists && f.Length <= 16 && !f.Attributes.HasFlag(FileAttributes.ReparsePoint))
                code = File.ReadAllText(f.FullName).Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return code;
    }

    internal static void RememberLanguage(string directory, string code)
    {
        if (code is not ("zh-CN" or "zh-TW" or "en" or "system")) return;
        string path = Path.Combine(directory, Hint);
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            if ((ReadHint(directory) ?? "zh-CN") == code) return;
            try
            {
                File.WriteAllText(temp, code);
                File.Move(temp, path, true);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static Dictionary<string, string> LoadCatalog(string suffix)
    {
        var assembly = typeof(Ui).Assembly;
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Locales/") && n.EndsWith(suffix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(resource)!;
            foreach (var entry in JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!)
                result.TryAdd(entry.Key, entry.Value);
        }
        return result;
    }

    internal static string T(string text) => language switch
    {
        "en" => english.Value.GetValueOrDefault(text, text),
        "zh-TW" => traditional.Value.GetValueOrDefault(text, text),
        _ => text
    };

    internal static string F(FormattableString text) =>
        string.Format(CultureInfo.CurrentCulture, T(text.Format), text.GetArguments());

    internal static string ImportNote(string note)
    {
        if (language == "zh-CN") return note;
        string[] parts = note.Contains('。') ? note.Split('。', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s + "。").ToArray() : note.Split('、');
        if (parts.Any(p => !english.Value.ContainsKey(p))) return note;
        return string.Join(language == "en" ? (note.Contains('。') ? " " : ", ") : (note.Contains('。') ? "" : "、"), parts.Select(T));
    }

    internal static Phrase For(string text)
    {
        if (!phrases.TryGetValue(text, out var phrase)) phrases[text] = phrase = new Phrase(text);
        return phrase;
    }

    internal sealed class Phrase(string text) : INotifyPropertyChanged
    {
        public string Value => T(text);
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Refresh() => PropertyChanged?.Invoke(this, new(nameof(Value)));
    }
}

[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension : MarkupExtension
{
    public string Text { get; set; } = "";
    public TrExtension() { }
    public TrExtension(string text) => Text = text;
    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding(nameof(Ui.Phrase.Value)) { Source = Ui.For(Text), Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
