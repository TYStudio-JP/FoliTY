/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using System.Buffers.Binary;
using SkiaSharp;

namespace FoliTY.Render.Fonts;

/// <summary>
/// Vertical metrics read straight from a font's own tables (head, hhea, OS/2), in font units. Skia reports metrics
/// through the platform's font engine (FreeType on Linux, DirectWrite on Windows), which do not always agree; the
/// raw tables are the same everywhere.
/// </summary>
public sealed record FontTables(
    int UnitsPerEm,
    int HheaAscender, int HheaDescender, int HheaLineGap,
    int? TypoAscender, int? TypoDescender, int? TypoLineGap,
    int? WinAscent, int? WinDescent, bool UseTypoMetrics)
{
    /// <summary>
    /// Line metrics per em as Windows GDI computes them (and as Skia on Windows reports them; checked on Windows build
    /// 10.0.26100 for Arial, Times New Roman, Georgia, Calibri and Sylfaen): ascent = usWinAscent, descent =
    /// usWinDescent, and an external leading of hhea.lineGap minus whatever the win box already adds over the hhea box.
    /// Publisher is a GDI program; using the same numbers on every platform also keeps line breaks identical between
    /// Windows and the Linux build machine.
    /// </summary>
    public (float Ascent, float Descent, float Leading)? GdiLineMetrics()
    {
        if (WinAscent is not { } a || WinDescent is not { } d) return null;
        var hheaHeight = HheaAscender - HheaDescender;
        var external = Math.Max(0, HheaLineGap - (a + d - hheaHeight));
        return ((float)a / UnitsPerEm, (float)d / UnitsPerEm, (float)external / UnitsPerEm);
    }

    private static uint Tag(string s) => (uint)(s[0] << 24 | s[1] << 16 | s[2] << 8 | s[3]);

    /// <summary>Null when the font has no head/hhea tables (Type 1 fonts, for example).</summary>
    public static FontTables? Read(SKTypeface tf)
    {
        if (!tf.TryGetTableData(Tag("head"), out var head) || head.Length < 20) return null;
        if (!tf.TryGetTableData(Tag("hhea"), out var hhea) || hhea.Length < 10) return null;
        int upm = BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(18));
        if (upm == 0) return null;
        int I16(byte[] b, int o) => BinaryPrimitives.ReadInt16BigEndian(b.AsSpan(o));
        int U16(byte[] b, int o) => BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(o));
        if (tf.TryGetTableData(Tag("OS/2"), out var os2) && os2.Length >= 78)
            return new FontTables(upm, I16(hhea, 4), I16(hhea, 6), I16(hhea, 8),
                I16(os2, 68), I16(os2, 70), I16(os2, 72), U16(os2, 74), U16(os2, 76), (U16(os2, 62) & 0x80) != 0);
        return new FontTables(upm, I16(hhea, 4), I16(hhea, 6), I16(hhea, 8), null, null, null, null, null, false);
    }
}
