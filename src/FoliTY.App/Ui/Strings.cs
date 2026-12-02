/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace FoliTY.App.Ui;

/// <summary>A language FoliTY can be shown in. <see cref="Native"/> is how its speakers write its name.</summary>
public sealed record Language(string Code, string Native, string English, bool RightToLeft = false, string Aliases = "");

/// <summary>
/// The words on screen. English is the key; each language is a JSON file in Ui/Locales (embedded). Only words people
/// read on screen are translated. Left as they are on purpose: product and format names (FoliTY, PDF,
/// Word, PowerPoint, .pub), file names and paths, keyboard shortcuts, the technical notes for IT, the trademark notice,
/// and the contents of problem reports (those are read by the developer).
/// </summary>
public static class T
{
    public static readonly IReadOnlyList<Language> Languages =
    [
        new("en", "English", "English"),
        new("ja", "日本語", "Japanese", Aliases: "nihongo"),
        new("zh-Hans", "简体中文", "Chinese (Simplified)", Aliases: "中文 汉语 zhongwen putonghua mandarin"),
        new("zh-Hant", "繁體中文", "Chinese (Traditional)", Aliases: "中文 漢語 zhongwen taiwan hong kong"),
        new("ko", "한국어", "Korean", Aliases: "hangugeo"),
        new("es", "Español", "Spanish", Aliases: "castellano"),
        new("fr", "Français", "French"),
        new("de", "Deutsch", "German"),
        new("it", "Italiano", "Italian"),
        new("pt-BR", "Português (Brasil)", "Portuguese (Brazil)"),
        new("pt-PT", "Português (Portugal)", "Portuguese (Portugal)"),
        new("nl", "Nederlands", "Dutch", Aliases: "vlaams flemish"),
        new("pl", "Polski", "Polish"),
        new("ru", "Русский", "Russian", Aliases: "russkiy"),
        new("uk", "Українська", "Ukrainian", Aliases: "ukrainska"),
        new("tr", "Türkçe", "Turkish"),
        new("ar", "العربية", "Arabic", true, "arabiya"),
        new("he", "עברית", "Hebrew", true, "ivrit"),
        new("hi", "हिन्दी", "Hindi"),
        new("id", "Bahasa Indonesia", "Indonesian"),
        new("vi", "Tiếng Việt", "Vietnamese"),
        new("th", "ไทย", "Thai"),
        new("sv", "Svenska", "Swedish"),
        new("da", "Dansk", "Danish"),
        new("nb", "Norsk bokmål", "Norwegian", Aliases: "norsk nynorsk"),
        new("fi", "Suomi", "Finnish"),
        new("cs", "Čeština", "Czech"),
        new("hu", "Magyar", "Hungarian"),
        new("ro", "Română", "Romanian"),
        new("el", "Ελληνικά", "Greek", Aliases: "ellinika"),
    ];

    /// <summary>Every English text shown through <see cref="L"/>. Each language file has exactly these keys.</summary>
    public static readonly IReadOnlyList<string> Keys =
    [
        // Main window
        "Open", "Open a file", "Save", "Save as…", "Export", "Images (PNG)", "Batch convert", "Undo", "Redo", "Bold", "Italic",
        "Larger", "Smaller", "Zoom out", "Zoom in", "Fit", "More", "Report a problem", "About FoliTY", "Language",
        "Same as Windows", "Open a Publisher file", "or drop it here", "Recent", "Thank you for choosing FoliTY.", "Shown as stored",
        "Fonts replaced: {0}", "Frames overflowing: {0}", "Items approximated: {0}", "Looks different from Publisher? Let us know.",
        "Unsaved", "Publisher files", "FoliTY document", "Save your changes?", "Don't save", "Cancel", "Print", "Find",
        // Support (voluntary; every feature is free)
        "Support FoliTY", "FoliTY is free for everyone, including at work.", "If it helps you, you can support its development.",
        "Opening soon", "Use the official build", "This copy was built without Word, PowerPoint and batch conversion.",
        // Problem report
        "Something went wrong", "Help us improve FoliTY", "What happened? (optional)", "Include the file (only if nothing confidential)",
        "Save report and write email", "Nothing is sent automatically.", "Thank you for helping.",
        // About, license
        "License agreement", "Open-source notices", "Source code offer", "Works on this computer only. Nothing is sent anywhere.",
        // Batch convert
        "Save to", "Formats", "Convert all again", "Convert", "Stop", "Open report", "Choose…", "Choose both folders.",
        "Choose at least one format.", "Searching…", "Stopped", "Converted",
        "Needs review", "Failed", "Unchanged",
    ];

    private static Dictionary<string, string> _texts = [];

    /// <summary>The language shown now.</summary>
    public static Language Current { get; private set; } = Languages[0];

    /// <summary>The language chosen by the person, or null to follow Windows.</summary>
    public static string? Chosen { get; private set; }

    public static bool RightToLeft => Current.RightToLeft;

    /// <summary>Raised after the language changed; windows rebuild their words.</summary>
    public static event Action? Changed;

    static T()
    {
        var forced = Environment.GetEnvironmentVariable("FOLITY_LANG");
        Chosen = Settings.Language;
        Apply(Find(forced) ?? Find(Chosen) ?? FromWindows());
    }

    /// <summary>The language Windows is shown in, if FoliTY has it; otherwise English.</summary>
    public static Language FromWindows() => FromCulture(CultureInfo.CurrentUICulture);

    public static Language FromCulture(CultureInfo culture)
    {
        for (var c = culture; !string.IsNullOrEmpty(c.Name); c = c.Parent)
        {
            var name = c.Name;
            if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
                return Find(name is "zh-TW" or "zh-HK" or "zh-MO" || name.Contains("Hant", StringComparison.OrdinalIgnoreCase) ? "zh-Hant" : "zh-Hans")!;
            if (name.StartsWith("pt", StringComparison.OrdinalIgnoreCase))
                return Find(name.Equals("pt-BR", StringComparison.OrdinalIgnoreCase) || name.Equals("pt", StringComparison.OrdinalIgnoreCase) ? "pt-BR" : "pt-PT")!;
            if (name is "no" or "nn" || name.StartsWith("nn-", StringComparison.Ordinal) || name.StartsWith("no-", StringComparison.Ordinal)) return Find("nb")!;
            if (Find(name) is { } exact) return exact;
            if (c.Parent == c) break;
        }
        return Languages[0];
    }

    public static Language? Find(string? code) =>
        code is null ? null : Languages.FirstOrDefault(l => l.Code.Equals(code, StringComparison.OrdinalIgnoreCase));

    /// <summary>Shows FoliTY in this language (null: follow Windows) and remembers the choice.</summary>
    public static void Choose(string? code)
    {
        Chosen = Find(code)?.Code;
        Settings.Language = Chosen;
        Apply(Find(Chosen) ?? FromWindows());
    }

    /// <summary>Switches the language without remembering it (tests, screenshots).</summary>
    public static void Use(string code) => Apply(Find(code) ?? Languages[0]);

    private static void Apply(Language language)
    {
        Current = language;
        _texts = Load(language.Code);
        Changed?.Invoke();
    }

    /// <summary>The translations of one language (empty for English).</summary>
    public static Dictionary<string, string> Load(string code)
    {
        if (code == "en") return [];
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream($"FoliTY.App.Ui.Locales.{code}.json");
        return s is null ? [] : JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? [];
    }

    /// <summary>The text in the language shown (English if a translation is missing).</summary>
    public static string L(string english) => _texts.TryGetValue(english, out var t) && t.Length > 0 ? t : english;

    /// <summary>Languages matching what was typed: their own name, the English name, the code, or the name in the
    /// language Windows uses. Accents and case are ignored ("francais" finds Français).</summary>
    public static IEnumerable<Language> Search(string? text)
    {
        var q = Fold(text ?? "");
        if (q.Length == 0) return Languages;
        return Languages.Where(l => Fold($"{l.Native} {l.English} {l.Code} {l.Aliases} {LocalName(l)}").Contains(q, StringComparison.Ordinal));
    }

    private static string LocalName(Language l)
    {
        try { return CultureInfo.GetCultureInfo(l.Code).DisplayName; }
        catch (CultureNotFoundException) { return ""; }
    }

    private static string Fold(string s)
    {
        var sb = new StringBuilder();
        foreach (var ch in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString().Normalize(NormalizationForm.FormC).Trim();
    }
}
