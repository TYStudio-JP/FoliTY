/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using SkiaSharp;

namespace FoliTY.Render.Fonts;

/// <summary>A font request resolved to an installed typeface, remembering whether a substitute had to be used.</summary>
/// <param name="ScaleX">Horizontal scale applied to every glyph: below 1 when a condensed font is imitated by narrowing a
/// regular one (see <see cref="FontResolver"/>).</param>
public sealed record ResolvedFont(SKTypeface Typeface, string RequestedFamily, string ActualFamily, bool Substituted, bool SyntheticBold, bool SyntheticItalic)
{
    public float ScaleX { get; init; } = 1;

    /// <summary>Ascent, descent and line gap per em, for line heights (see <see cref="FontTables.GdiLineMetrics"/>).</summary>
    public (float Ascent, float Descent, float Leading) LineMetrics { get; init; } = (0.9f, 0.2f, 0);
}

/// <summary>
/// Finds an installed typeface for a Publisher font name. The real font is always preferred (on Windows the fonts a
/// publication was made with are normally installed). Only when it is missing do we fall back to a substitute,
/// chosen for matching widths first (so line breaks stay where Publisher put them), then for appearance.
/// Every substitution is recorded so the fidelity report can list it.
/// </summary>
public sealed class FontResolver
{
    // Substitutes, best first; only installed ones are considered. Entries marked (metric) have the same advance widths
    // as the original. Each Linux metric clone is followed by the Windows font it clones, so a machine that has either
    // breaks lines in the same places. "Family@0.82" means the family narrowed to 82 %: Arial narrowed so has, within
    // 0.2 %, the average width of the Arial Narrow metric clones (measured, docs/format-notes.md §8); it stands in for
    // condensed fonts where no real condensed face is installed (Windows without Office has none).
    private const string ArialNarrowed = "Arial@0.82";
    // Arial-metric narrowing comes first on every platform: Windows without Office has no narrow face at all, and
    // the narrow clones on Linux have different vertical metrics (Nimbus Sans Narrow: win box 1.40 em against
    // Arial's 1.15 em), so taking them would make Linux lay out differently from the computers we ship to.
    private static readonly string[] NarrowSans = [ArialNarrowed, "Liberation Sans@0.82", "Liberation Sans Narrow", "Nimbus Sans Narrow"];
    private static readonly Dictionary<string, string[]> Substitutes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Times New Roman"] = ["Liberation Serif", "Tinos", "Nimbus Roman"],          // metric
        ["Arial"] = ["Liberation Sans", "Arimo", "Nimbus Sans"],                         // metric
        ["Helvetica"] = ["Liberation Sans", "Nimbus Sans", "Arial"],                     // metric
        ["Courier New"] = ["Liberation Mono", "Cousine", "Nimbus Mono PS"],              // metric
        ["Arial Narrow"] = NarrowSans,
        ["Calibri"] = ["Carlito"],                                                       // metric
        ["Cambria"] = ["Caladea"],                                                       // metric
        ["Georgia"] = ["Gelasio", "C059", "DejaVu Serif"],
        // EB Garamond's average width is 0.380 em; Times New Roman (0.403) is the closest standard Windows font.
        ["Garamond"] = ["EB Garamond", "P052", "Liberation Serif", "Times New Roman"],
        ["Book Antiqua"] = ["P052", "TeX Gyre Pagella", "Palatino Linotype", "Liberation Serif", "Times New Roman"],
        ["Palatino Linotype"] = ["P052", "TeX Gyre Pagella", "Book Antiqua", "Liberation Serif"],
        ["Bookman Old Style"] = ["URW Bookman", "Liberation Serif", "Times New Roman"],
        ["Century Schoolbook"] = ["C059", "Liberation Serif", "Georgia"],
        ["Century Gothic"] = ["URW Gothic", "Liberation Sans", "Arial"],
        ["Gill Sans MT"] = ["Gillius ADF", "Carlito", "Calibri", "Liberation Sans", "Arial"],
        ["Franklin Gothic Book"] = ["Libre Franklin", "Liberation Sans", "Arial"],
        ["Franklin Gothic Medium"] = ["Libre Franklin", "Liberation Sans", "Arial"],
        ["Franklin Gothic Demi"] = ["Libre Franklin", "Liberation Sans", "Arial"],
        ["Franklin Gothic Heavy"] = ["Libre Franklin", "Liberation Sans", "Arial"],
        ["Franklin Gothic Medium Cond"] = NarrowSans,
        ["Franklin Gothic Demi Cond"] = NarrowSans,
        ["Tahoma"] = ["DejaVu Sans", "Verdana"],
        ["Verdana"] = ["DejaVu Sans", "Tahoma"],
        ["Trebuchet MS"] = ["DejaVu Sans", "Liberation Sans", "Arial"],
        ["Segoe UI"] = ["Inter", "DejaVu Sans", "Arial"],
        ["Rockwell Condensed"] = NarrowSans,
        ["Rockwell"] = ["DejaVu Serif", "Liberation Serif", "Georgia"],
        ["Elephant"] = ["DejaVu Serif", "Liberation Serif", "Georgia"],
        ["Comic Sans MS"] = ["Comic Neue", "DejaVu Sans"],
        ["Symbol"] = ["Standard Symbols PS", "OpenSymbol"],
    };

    // Pairs with identical advance widths: text set in either breaks into the same lines.
    private static readonly Dictionary<string, string[]> MetricClones = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Times New Roman"] = ["Liberation Serif", "Tinos", "Nimbus Roman"],
        ["Arial"] = ["Liberation Sans", "Arimo", "Nimbus Sans"],
        ["Helvetica"] = ["Liberation Sans", "Arimo", "Nimbus Sans", "Arial"],
        ["Courier New"] = ["Liberation Mono", "Cousine", "Nimbus Mono PS"],
        ["Arial Narrow"] = ["Liberation Sans Narrow", "Nimbus Sans Narrow"],
        ["Calibri"] = ["Carlito"],
        ["Cambria"] = ["Caladea"],
        ["Georgia"] = ["Gelasio"],
    };

    /// <summary>True when <paramref name="actual"/> has the same character widths as <paramref name="requested"/>, so the
    /// substitution changes the look of the letters but not where lines break.</summary>
    public static bool IsMetricCompatible(string requested, string actual) =>
        MetricClones.TryGetValue(requested, out var list) && list.Contains(actual, StringComparer.OrdinalIgnoreCase);

    // Weight implied by the family name (Publisher lists e.g. "Franklin Gothic Demi" as its own family).
    private static readonly (string Word, SKFontStyleWeight Weight)[] WeightWords =
    [
        ("Heavy", SKFontStyleWeight.Black), ("Black", SKFontStyleWeight.Black), ("Demi", SKFontStyleWeight.SemiBold),
        ("Medium", SKFontStyleWeight.Medium),
    ];

    // Fonts that are narrower than any metric-compatible substitute we know: ask for a condensed face.
    private static readonly HashSet<string> NarrowOriginals = new(StringComparer.OrdinalIgnoreCase) { "Tahoma", "Trebuchet MS" };

    private readonly SKFontManager _fm = SKFontManager.Default;
    private readonly HashSet<string> _installed;
    private readonly Dictionary<(string, bool, bool), ResolvedFont> _cache = [];
    private readonly Dictionary<string, string> _substitutions = new(StringComparer.OrdinalIgnoreCase);

    public FontResolver() : this(null) { }

    /// <param name="hide">Families to treat as not installed (tests use it to imitate another machine).</param>
    internal FontResolver(IEnumerable<string>? hide)
    {
        _installed = new HashSet<string>(_fm.FontFamilies, StringComparer.OrdinalIgnoreCase);
        if (hide is not null) _installed.ExceptWith(hide);
    }

    /// <summary>Every font resolved so far (for diagnostics).</summary>
    public IReadOnlyList<ResolvedFont> Resolved
    {
        get { lock (_cache) return _cache.Values.ToList(); }
    }

    /// <summary>Requested family → family actually used, for every substitution made so far.</summary>
    public IReadOnlyDictionary<string, string> Substitutions => _substitutions;

    public ResolvedFont Resolve(string family, bool bold, bool italic)
    {
        var key = (family, bold, italic);
        lock (_cache)
        {
            if (_cache.TryGetValue(key, out var hit)) return hit;
            var r = ResolveUncached(family, bold, italic);
            _cache[key] = r;
            if (r.Substituted) _substitutions[family] = r.ActualFamily;
            return r;
        }
    }

    private ResolvedFont ResolveUncached(string family, bool bold, bool italic)
    {
        var weight = bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal;
        var narrowFromName = family.Contains("Cond", StringComparison.OrdinalIgnoreCase) || family.Contains("Narrow", StringComparison.OrdinalIgnoreCase)
                             || NarrowOriginals.Contains(family);
        foreach (var (word, w) in WeightWords)
            if (family.Contains(word, StringComparison.OrdinalIgnoreCase) && !bold) { weight = w; break; }
        var style = new SKFontStyle(weight, narrowFromName ? SKFontStyleWidth.Condensed : SKFontStyleWidth.Normal,
            italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);

        if (_installed.Contains(family) && _fm.MatchFamily(family, style) is { } exact)
            return Finish(exact, family, family, false, weight, italic);

        IEnumerable<string> candidates = Substitutes.TryGetValue(family, out var list) ? list : [];
        candidates = candidates.Concat(Generic(family));
        foreach (var entry in candidates)
        {
            var at = entry.IndexOf('@');
            var c = at < 0 ? entry : entry[..at];
            if (!_installed.Contains(c) || _fm.MatchFamily(c, style) is not { } tf) continue;
            var r = Finish(tf, family, c, true, weight, italic);
            // Narrow a regular face only; if the match is already condensed, use it as it is.
            if (at > 0 && tf.FontWidth >= (int)SKFontStyleWidth.Normal)
            {
                var scale = float.Parse(entry[(at + 1)..], System.Globalization.CultureInfo.InvariantCulture);
                r = r with { ActualFamily = $"{c} narrowed to {scale * 100:0}%", ScaleX = scale };
            }
            return r;
        }
        var fallback = _fm.MatchFamily(null, style) ?? SKTypeface.Default;
        return Finish(fallback, family, fallback.FamilyName, true, weight, italic);
    }

    private static ResolvedFont Finish(SKTypeface tf, string requested, string actual, bool substituted, SKFontStyleWeight weight, bool italic)
    {
        var syntheticBold = (int)weight >= (int)SKFontStyleWeight.SemiBold && tf.FontWeight < (int)SKFontStyleWeight.SemiBold;
        var syntheticItalic = italic && tf.FontSlant == SKFontStyleSlant.Upright;
        return new ResolvedFont(tf, requested, actual, substituted, syntheticBold, syntheticItalic) { LineMetrics = LineMetricsOf(tf) };
    }

    private static (float, float, float) LineMetricsOf(SKTypeface tf)
    {
        if (FontTables.Read(tf)?.GdiLineMetrics() is { } gdi) return gdi;
        // No OS/2 table (Type 1 fonts and the like): what the platform's font engine reports.
        using var f = new SKFont(tf, 1000) { LinearMetrics = true, Hinting = SKFontHinting.None };
        f.GetFontMetrics(out var m);
        return (-m.Ascent / 1000, m.Descent / 1000, m.Leading / 1000);
    }

    /// <summary>Last-resort guesses from words in the family name.</summary>
    private static IEnumerable<string> Generic(string family)
    {
        var f = family.ToLowerInvariant();
        if (f.Contains("mono") || f.Contains("courier") || f.Contains("typewriter")) return ["Liberation Mono", "DejaVu Sans Mono", "Courier New"];
        // East Asian families first: several of them have "Gothic" in the name too.
        if (f.Contains("mincho") || f.Contains("ming") || f.Contains("song") || f.Contains("batang"))
            return ["Noto Serif CJK JP", "IPAPMincho", "IPAMincho", "Yu Mincho", "MS Mincho", "Noto Sans CJK JP", "Yu Gothic", "MS Gothic"];
        if (f.Contains("ms gothic") || f.Contains("ms pgothic") || f.Contains("ms ui gothic") || f.Contains("yu gothic") || f.Contains("meiryo") || f.Contains("gulim") || f.Contains("hei"))
            return ["Noto Sans CJK JP", "IPAPGothic", "IPAGothic", "Yu Gothic", "Meiryo", "MS Gothic"];
        if (f.Contains("cond") || f.Contains("narrow") || f.Contains("compressed")) return NarrowSans;
        if (f.Contains("sans") || f.Contains("gothic") || f.Contains("arial") || f.Contains("helvet") || f.Contains("grotesk"))
            return ["Liberation Sans", "DejaVu Sans", "Arial"];
        return ["Liberation Serif", "DejaVu Serif", "Times New Roman"];
    }
}
