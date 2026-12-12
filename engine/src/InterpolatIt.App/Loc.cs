using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Markup;

namespace InterpolatIt.App;

/// <summary>A language the interface is translated into, with its name in that language.</summary>
public sealed record LanguageChoice(string Code, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// The interface texts in the chosen language (Languages/*.json, embedded), with English for anything missing.
/// XAML binds to the indexer (see <see cref="TExtension"/>), so switching the language updates every bound text;
/// texts set from code are set again by their owner on <see cref="Changed"/>.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    // English first: the instance below starts with it (static fields are set in the order they are written).
    private static readonly IReadOnlyDictionary<string, string> English = Load("en") ?? new Dictionary<string, string>();

    public static Loc Instance { get; } = new();

    /// <summary>The languages offered, English first, then by their own name.</summary>
    public static IReadOnlyList<LanguageChoice> Languages { get; } =
    [
        new("en", "English"),
        new("bg", "Български"),
        new("cs", "Čeština"),
        new("da", "Dansk"),
        new("de", "Deutsch"),
        new("et", "Eesti"),
        new("el", "Ελληνικά"),
        new("es", "Español"),
        new("fr", "Français"),
        new("hr", "Hrvatski"),
        new("it", "Italiano"),
        new("lv", "Latviešu"),
        new("lt", "Lietuvių"),
        new("hu", "Magyar"),
        new("nl", "Nederlands"),
        new("nb", "Norsk bokmål"),
        new("pl", "Polski"),
        new("pt", "Português"),
        new("ro", "Română"),
        new("ru", "Русский"),
        new("sk", "Slovenčina"),
        new("sl", "Slovenščina"),
        new("fi", "Suomi"),
        new("sv", "Svenska"),
        new("uk", "Українська"),
    ];

    private IReadOnlyDictionary<string, string> _texts = English;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after the language has changed, for texts that are set from code.</summary>
    public event Action? Changed;

    public string Language { get; private set; } = "en";

    public string this[string key] => _texts.TryGetValue(key, out string? text) || English.TryGetValue(key, out text) ? text : key;

    /// <summary>Switches to a language code such as "de" ("de-AT" works too); unknown codes give English.</summary>
    public void Use(string? language)
    {
        string code = Normalize(language);
        if (code == Language) return;
        Language = code;
        _texts = code == "en" ? English : Load(code) ?? English;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
        Changed?.Invoke();
    }

    /// <summary>A supported language code for a tag, or "en".</summary>
    public static string Normalize(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return "en";
        string code = language.Split('-', '_')[0].ToLowerInvariant();
        if (code is "no" or "nn") code = "nb";
        return Languages.Any(choice => choice.Code == code) ? code : "en";
    }

    /// <summary>The text for a key in the current language, with {0}, {1} ... filled in.</summary>
    public static string T(string key, params object?[] values)
    {
        string text = Instance[key];
        return values.Length == 0 ? text : string.Format(CultureInfo.CurrentCulture, text, values);
    }

    /// <summary>The texts of one language, or null when it is not embedded.</summary>
    internal static IReadOnlyDictionary<string, string>? Load(string code)
    {
        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Languages/{code}.json");
        if (stream is null) return null;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
    }

    /// <summary>The keys every language file must have (those of English).</summary>
    internal static IEnumerable<string> Keys => English.Keys;
}

/// <summary><c>{local:T key}</c>: the text for a key, updated when the language changes.</summary>
public sealed class TExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider)
        => new Binding($"[{Key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
