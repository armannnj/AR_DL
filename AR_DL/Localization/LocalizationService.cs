using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace AR_DL.Localization;

public sealed record LanguageOption(
    string Code,
    string NativeName,
    string EnglishName,
    string ShortBadge,
    bool IsRtl,
    string WelcomeGreeting)
{
    public string DisplayLabel => $"{NativeName} ({EnglishName})";
    public string DirectionTag => IsRtl ? "RTL" : "LTR";
    public override string ToString() => DisplayLabel;
}

public static class LocalizationService
{
    private const string LocalizationMarkerKey = "__AR_DL_LocalizationDictionary__";

    public static IReadOnlyList<LanguageOption> SupportedLanguages { get; } =
    [
        new("en", "English", "English", "EN", false, "Welcome to AR_DL"),
        new("fa", "فارسی", "Persian", "FA", true, "به AR_DL خوش آمدید"),
        new("ar", "العربية", "Arabic", "AR", true, "مرحبًا بك في AR_DL"),
        new("zh-CN", "简体中文", "Chinese (Simplified)", "中文", false, "欢迎使用 AR_DL"),
        new("es", "Español", "Spanish", "ES", false, "Bienvenido a AR_DL"),
        new("ru", "Русский", "Russian", "RU", false, "Добро пожаловать в AR_DL"),
        new("de", "Deutsch", "German", "DE", false, "Willkommen bei AR_DL"),
        new("fr", "Français", "French", "FR", false, "Bienvenue dans AR_DL")
    ];

    private static IReadOnlyDictionary<string, string> _activeMap = Translations.English;

    public static string CurrentLanguageCode { get; private set; } = "en";
    public static LanguageOption CurrentLanguage { get; private set; } = SupportedLanguages[0];
    public static bool IsRightToLeft => CurrentLanguage.IsRtl;
    public static FlowDirection CurrentFlowDirection => IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public static event Action<LanguageOption>? LanguageChanged;

    public static string DetectSystemDefaultLanguage()
    {
        var name = CultureInfo.CurrentUICulture.Name;
        var two = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

        if (two.Equals("fa", StringComparison.OrdinalIgnoreCase)) return "fa";
        if (two.Equals("ar", StringComparison.OrdinalIgnoreCase)) return "ar";
        if (two.Equals("zh", StringComparison.OrdinalIgnoreCase) || name.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh-CN";
        if (two.Equals("es", StringComparison.OrdinalIgnoreCase)) return "es";
        if (two.Equals("ru", StringComparison.OrdinalIgnoreCase)) return "ru";
        if (two.Equals("de", StringComparison.OrdinalIgnoreCase)) return "de";
        if (two.Equals("fr", StringComparison.OrdinalIgnoreCase)) return "fr";
        return "en";
    }

    public static LanguageOption ResolveLanguage(string? code)
    {
        if (!string.IsNullOrWhiteSpace(code))
        {
            var exact = SupportedLanguages.FirstOrDefault(l => l.Code.Equals(code.Trim(), StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
                return exact;

            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                return SupportedLanguages.First(l => l.Code == "zh-CN");
        }
        return SupportedLanguages[0];
    }

    public static IReadOnlyDictionary<string, string> GetDictionaryFor(string code) => code switch
    {
        "fa" => Translations.Persian,
        "ar" => Translations.Arabic,
        "zh-CN" => Translations.ChineseSimplified,
        "es" => Translations.Spanish,
        "ru" => Translations.Russian,
        "de" => Translations.German,
        "fr" => Translations.French,
        _ => Translations.English
    };

    public static void ApplyLanguage(string? code)
    {
        var lang = ResolveLanguage(code);
        CurrentLanguage = lang;
        CurrentLanguageCode = lang.Code;
        _activeMap = GetDictionaryFor(lang.Code);

        var app = Application.Current;
        if (app is not null)
        {
            var dict = new ResourceDictionary
            {
                [LocalizationMarkerKey] = true,
                ["AppFlowDirection"] = lang.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                ["AppTextAlignment"] = lang.IsRtl ? TextAlignment.Right : TextAlignment.Left,
                ["AppFontFamily"] = new FontFamily(GetFontStackFor(lang.Code))
            };

            // Always populate English fallback first so no DynamicResource can ever resolve empty
            foreach (var kv in Translations.English)
                dict[kv.Key] = kv.Value;

            foreach (var kv in _activeMap)
                dict[kv.Key] = kv.Value;

            var merged = app.Resources.MergedDictionaries;
            for (int i = merged.Count - 1; i >= 0; i--)
            {
                if (merged[i].Contains(LocalizationMarkerKey))
                    merged.RemoveAt(i);
            }
            merged.Add(dict);
        }

        LanguageChanged?.Invoke(lang);
    }

    private static string GetFontStackFor(string code) => code switch
    {
        "fa" or "ar" => "Vazirmatn, Segoe UI Variable, Segoe UI, Tahoma",
        "zh-CN" => "Microsoft YaHei UI, Segoe UI Variable, Segoe UI, Tahoma",
        _ => "Segoe UI Variable, Segoe UI, Tahoma"
    };

    public static string Get(string key)
    {
        if (_activeMap.TryGetValue(key, out var val))
            return val;
        if (Translations.English.TryGetValue(key, out var fallback))
            return fallback;
        return key;
    }

    public static string GetFor(string langCode, string key)
    {
        var map = GetDictionaryFor(langCode);
        if (map.TryGetValue(key, out var val))
            return val;
        if (Translations.English.TryGetValue(key, out var fallback))
            return fallback;
        return key;
    }

    public static string Format(string key, params object[] args)
    {
        string template = Get(key);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, template, args);
        }
        catch
        {
            return template;
        }
    }

    /// <summary>
    /// Preserves internal SQLite queue keys ('صف اصلی', 'صف شبانه') for backward compatibility
    /// while rendering localized queue titles in every supported language.
    /// </summary>
    public static string FormatQueueName(string? internalName)
    {
        if (string.IsNullOrWhiteSpace(internalName))
            return Get("Str_Queue_Main");
        if (string.Equals(internalName, "صف اصلی", StringComparison.Ordinal))
            return Get("Str_Queue_Main");
        if (string.Equals(internalName, "صف شبانه", StringComparison.Ordinal))
            return Get("Str_Queue_Night");
        return internalName;
    }
}

public static class Loc
{
    public static string Get(string key) => LocalizationService.Get(key);
    public static string Format(string key, params object[] args) => LocalizationService.Format(key, args);
    public static string QueueName(string? internalName) => LocalizationService.FormatQueueName(internalName);
}
