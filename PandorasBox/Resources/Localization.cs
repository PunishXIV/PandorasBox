using ECommons.DalamudServices;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Resources;

namespace PandorasBox.Resources;

/// <summary>Picks which language of the *Strings.resx files is used: the one chosen in the settings, or else Dalamud's own.</summary>
internal static class Localization {
    /// <summary>Every translated language by Dalamud's code for it, with its own name for itself.</summary>
    public static readonly (string Code, string Name)[] Languages = [
        ("en", "English"),
        ("de", "Deutsch"),
        ("ja", "日本語"),
        ("fr", "Français"),
        ("it", "Italiano"),
        ("es", "Español"),
        ("ko", "한국어"),
        ("no", "Norsk"),
        ("ru", "Русский"),
        ("zh", "简体中文"),
        ("tw", "繁體中文"),
    ];

    private static Action? onChanged;

    public static CultureInfo Culture { get; private set; } = CultureInfo.InvariantCulture;

    /// <param name="onLanguageChanged">Called after the text has switched, for anything that keeps text rather than looking it up as it draws.</param>
    public static void Init(Action onLanguageChanged) {
        onChanged = onLanguageChanged;
        Svc.PluginInterface.LanguageChanged += OnDalamudLanguageChanged;
        SetCulture(ChosenCulture);
    }

    public static void Dispose() {
        Svc.PluginInterface.LanguageChanged -= OnDalamudLanguageChanged;
        onChanged = null;
    }

    /// <summary>The *Strings.resx that has a key, for looking up text whose category isn't known.</summary>
    public static ResourceManager StringsWith(string key) =>
        StringsClasses
            .Select(x => new ResourceManager(x.FullName!, x.Assembly))
            .First(x => x.GetString(key, CultureInfo.InvariantCulture) is not null);

    private static IEnumerable<Type> StringsClasses => typeof(Localization).Assembly.GetTypes().Where(IsStringsClass);

    public static bool IsCurrent(string languageCode) => Culture.Equals(CultureFor(languageCode));

    /// <summary>All the text in the current language, for building a font that can show it.</summary>
    public static string AllText() =>
        string.Concat(StringsClasses
            .Select(x => new ResourceManager(x.FullName!, x.Assembly).GetResourceSet(Culture, true, true)!)
            .SelectMany(x => x.Cast<DictionaryEntry>())
            .Select(x => x.Value));

    /// <summary>Uses a language's text, or Dalamud's language when null.</summary>
    public static void Choose(string? languageCode) {
        PandorasBox.Config.Language = languageCode;
        PandorasBox.Config.Save();
        // Not while a window is still drawing with the old text and fonts.
        Svc.Framework.RunOnTick(SwitchToChosenLanguage);
    }

    private static void OnDalamudLanguageChanged(string _) => SwitchToChosenLanguage();

    private static void SwitchToChosenLanguage() {
        if (Culture.Equals(ChosenCulture)) return;
        SetCulture(ChosenCulture);
        onChanged?.Invoke();
    }

    private static CultureInfo ChosenCulture => CultureFor(PandorasBox.Config.Language ?? Svc.PluginInterface.UiLanguage);

    private static void SetCulture(CultureInfo culture) {
        Culture = culture;
        foreach (var stringsClass in StringsClasses)
            stringsClass.GetProperty("Culture", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, Culture);
    }

    private static bool IsStringsClass(Type type) =>
        type.Namespace?.StartsWith(typeof(Localization).Namespace!) == true && type.Name.EndsWith("Strings");

    private static CultureInfo CultureFor(string languageCode) => languageCode switch {
        // English is the resx without a suffix, and is also what any other code falls back to.
        "en" => CultureInfo.InvariantCulture,
        "zh" => CultureInfo.GetCultureInfo("zh-Hans"),
        "tw" => CultureInfo.GetCultureInfo("zh-Hant"),
        _ when Languages.Any(x => x.Code == languageCode) => CultureInfo.GetCultureInfo(languageCode),
        _ => CultureInfo.InvariantCulture,
    };
}
