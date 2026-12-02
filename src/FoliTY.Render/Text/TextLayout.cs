/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using FoliTY.PubFormat.Model;
using FoliTY.Render.Fonts;
using SkiaSharp;

namespace FoliTY.Render.Text;

/// <summary>A text frame (or one link of a chain) to lay text into. Lengths are points, relative to the frame's top-left.</summary>
public sealed record FrameSpec(uint ShapeSeq, double X, double Y, double Width, double Height, int Columns, double ColumnGap, VAlign VAlign)
{
    /// <summary>Areas (frame coordinates, points) that text must flow around: objects in front of the frame.</summary>
    public IReadOnlyList<(double X, double Y, double W, double H)> Exclusions { get; init; } = [];
}

/// <summary>A positioned piece of text with one format. Coordinates are points in the frame's own coordinate space.</summary>
public sealed record GlyphRun(string Text, ResolvedFont Font, float SizePt, float ScaleX, Rgba Color, float X, float Baseline,
    float Width, UnderlineKind Underline, bool Outline, bool Shadow)
{
    /// <summary>Position in the story (UTF-16 index) of the first character; -1 for text added by layout (bullets).</summary>
    public int Offset { get; init; } = -1;
    /// <summary>Line box of the line this run sits on (frame coordinates), for caret drawing and hit testing.</summary>
    public float LineTop { get; init; }
    public float LineBottom { get; init; }
    /// <summary>Spaces and tabs: kept for caret positioning, not drawn.</summary>
    public bool Invisible { get; init; }
    /// <summary>A field: drawn as its value (the page number) instead of <see cref="Text"/>.</summary>
    public TextField? Field { get; init; }
    /// <summary>The horizontal space the line was laid into: its column, and what remained after wrapping around objects.</summary>
    public LineSpace Space { get; init; }

    public SKFont CreateFont() => new(Font.Typeface, SizePt)
    {
        ScaleX = ScaleX, Embolden = Font.SyntheticBold, SkewX = Font.SyntheticItalic ? -0.2f : 0,
        Subpixel = true, Hinting = SKFontHinting.None, LinearMetrics = true,
    };

    /// <summary>Width of the first <paramref name="count"/> characters.</summary>
    public float PrefixWidth(int count)
    {
        if (count <= 0 || Text.Length == 0) return 0;
        if (count >= Text.Length) return Width;
        using var f = CreateFont();
        return f.MeasureText(Text.AsSpan(0, count));
    }
}

/// <summary>Column edges and the part of the column left for the line after text wrapping (frame coordinates, points).
/// <see cref="Pushed"/> is set when the line was moved down below an object.</summary>
public readonly record struct LineSpace(float ColumnLeft, float ColumnRight, float Left, float Right, bool Pushed)
{
    public bool Wrapped => Left > ColumnLeft + 0.5f || Right < ColumnRight - 0.5f || Pushed;
}

public sealed class StoryLayout
{
    public Dictionary<uint, List<GlyphRun>> RunsByFrame { get; } = [];
    /// <summary>Visible characters (not counting spaces or paragraph marks) that did not fit in any frame of the chain.</summary>
    public int OverflowChars { get; set; }
    public string OverflowPreview { get; set; } = "";
    /// <summary>Lines placed in each frame (for diagnostics and tests).</summary>
    public Dictionary<uint, int> LinesByFrame { get; } = [];
}

/// <summary>
/// Lays a story out through a chain of frames: line breaking, alignment, indents, spacing, tabs, bullets, columns and
/// vertical alignment. Text continues from one frame to the next exactly once — never duplicated.
/// </summary>
public sealed class TextLayoutEngine(FontResolver fonts)
{
    private const double EmuPerPt = 12700;
    private const double DefaultTabPt = 36; // 0.5 inch
    private const float Tolerance = 0.5f;

    private sealed class Piece
    {
        public required string Text;
        public required CharFormat Format;
        public required ResolvedFont Font;
        public required SKFont SkFont;
        public float Width;
        public float Ascent, Descent, Leading;
        public float BaselineShift;
        public bool IsSpace, IsTab, IsBullet;
        public int Offset = -1;
    }

    // A breakable unit: a word (one or more formatted pieces) plus the spaces that follow it, or a tab, or a break.
    private sealed class Segment
    {
        public List<Piece> Word { get; } = [];
        public List<Piece> Spaces { get; } = [];
        public bool IsTab, IsBreak;
        public float WordWidth => Word.Sum(p => p.Width);
        public float SpaceWidth => Spaces.Sum(p => p.Width);
    }

    private sealed class Line
    {
        public int StartOffset = -1;
        public ResolvedFont? MarkFont;
        public float MarkSize = 10;
        public List<Piece> Pieces { get; } = [];
        public List<float> Xs { get; } = []; // x of each piece, relative to the line start
        public float Width; // without trailing spaces
        public bool EndsParagraph, ForcedBreak;
        public float Ascent, Descent, Leading;
    }

    private sealed class Column(uint frame, float x, float y, float w, float h, IReadOnlyList<(double X, double Y, double W, double H)> exclusions)
    {
        public uint Frame = frame;
        public IReadOnlyList<(double X, double Y, double W, double H)> Exclusions = exclusions;
        public float X = x, Y = y, W = w, H = h;
        public float Cursor = y;
        public int Lines;
    }

    public StoryLayout Layout(Story story, IReadOnlyList<FrameSpec> frames)
    {
        var result = new StoryLayout();
        var columns = new List<Column>();
        foreach (var f in frames)
        {
            result.RunsByFrame[f.ShapeSeq] = [];
            result.LinesByFrame[f.ShapeSeq] = 0;
            var n = Math.Max(1, f.Columns);
            var gap = (float)f.ColumnGap;
            var cw = (float)((f.Width - gap * (n - 1)) / n);
            for (var i = 0; i < n; i++)
                columns.Add(new Column(f.ShapeSeq, (float)(f.X + i * (cw + gap)), (float)f.Y, Math.Max(0, cw), (float)Math.Max(0, f.Height), f.Exclusions));
        }

        var col = 0;
        var number = 0;
        var overflow = new System.Text.StringBuilder();
        var paraOffset = 0;
        foreach (var para in story.Paragraphs)
        {
            var thisParaOffset = paraOffset;
            paraOffset += para.Runs.Sum(r => r.Text.Length);
            var pf = para.Format;
            number = pf.Numbered ? number + 1 : 0;
            var segments = Segments(para, pf, number, thisParaOffset);
            var markFormat = para.Runs.Count > 0 ? para.Runs[^1].Format : new CharFormat();
            var firstLine = true;
            var spaceBefore = (float)(pf.SpaceBefore / EmuPerPt);
            var si = 0;
            do
            {
                if (col >= columns.Count)
                {
                    foreach (var s in segments.Skip(si))
                        foreach (var p in s.Word.Concat(s.Spaces)) if (!p.IsBullet) overflow.Append(p.Text);
                    break;
                }
                var c = columns[col];
                var indent = (float)(pf.LeftIndent / EmuPerPt) + (firstLine ? (float)(pf.FirstLineIndent / EmuPerPt) : 0);
                var right = (float)(pf.RightIndent / EmuPerPt);
                var top = c.Cursor + (firstLine ? spaceBefore : 0);
                // Lay the line out, then check it against objects the text must wrap around; if the free space at this
                // height is narrower, lay it out again in that space (once more if the height changed).
                var lineStart = si;
                float wrapLeft = 0, wrapRight = 0;
                var pushed = false;
                Line line;
                float height;
                var attempts = 0;
                while (true)
                {
                    si = lineStart;
                    var avail = Math.Max(1, c.W - indent - right - wrapLeft - wrapRight);
                    line = BuildLine(segments, ref si, avail, (float)(pf.LeftIndent / EmuPerPt) - indent, pf);
                    if (line.Pieces.Count == 0)
                    {
                        var mark = MakePiece(" ", markFormat);
                        Metrics(line, mark);
                        line.MarkFont = mark.Font;
                        line.MarkSize = mark.SkFont.Size;
                    }
                    var single = line.Ascent + line.Descent + line.Leading;
                    height = pf.LineSpacingKind == LineSpacingKind.Exactly ? (float)pf.LineSpacing : single * (float)pf.LineSpacing;
                    var free = FreeSpan(c, top, height);
                    if (free is null)
                    {
                        // Fully blocked here: move below the lowest blocking object and try again.
                        top = BlockedUntil(c, top, height);
                        pushed = true;
                        wrapLeft = wrapRight = 0;
                        if (++attempts > 50 || top > c.Y + c.H) break;
                        continue;
                    }
                    var (fl, fr) = free.Value;
                    if (Math.Abs(fl - wrapLeft) < 0.01 && Math.Abs(fr - wrapRight) < 0.01 || ++attempts > 50) break;
                    wrapLeft = fl;
                    wrapRight = fr;
                }
                if (top + height > c.Y + c.H + Tolerance && c.Lines > 0 || c.H <= 0 || top > c.Y + c.H)
                {
                    // Does not fit: rewind this line and continue in the next column or frame.
                    si = lineStart;
                    col++;
                    continue;
                }
                var baseline = top + height - line.Descent;
                // Offset of the paragraph mark, for an empty paragraph's caret.
                var markOffset = thisParaOffset + Math.Max(0, para.Runs.Sum(r => r.Text.Length) - 1);
                var space = new LineSpace(c.X, c.X + c.W, c.X + wrapLeft, c.X + c.W - wrapRight, pushed);
                Place(line, c, indent + wrapLeft, Math.Max(1, c.W - indent - right - wrapLeft - wrapRight), baseline, pf, result, space,
                    top, top + height, markOffset);
                c.Cursor = top + height;
                c.Lines++;
                result.LinesByFrame[c.Frame]++;
                firstLine = false;
                if (si >= segments.Count) c.Cursor += (float)(pf.SpaceAfter / EmuPerPt);
            } while (si < segments.Count);
        }

        // Vertical alignment inside each frame.
        foreach (var f in frames.Where(f => f.VAlign != VAlign.Top))
        {
            var cols = columns.Where(c => c.Frame == f.ShapeSeq).ToList();
            var used = cols.Max(c => c.Cursor - c.Y);
            var free = (float)f.Height - used;
            if (free <= 0) continue;
            var dy = f.VAlign == VAlign.Middle ? free / 2 : free;
            var runs = result.RunsByFrame[f.ShapeSeq];
            for (var i = 0; i < runs.Count; i++)
                runs[i] = runs[i] with { Baseline = runs[i].Baseline + dy, LineTop = runs[i].LineTop + dy, LineBottom = runs[i].LineBottom + dy };
        }

        var text = overflow.ToString().Replace("\r", "").Trim();
        result.OverflowChars = text.Count(ch => !char.IsWhiteSpace(ch) && ch >= ' ');
        result.OverflowPreview = text.Length > 60 ? text[..60] + "\u2026" : text;
        return result;
    }

    private const float MinWrapWidth = 36; // narrower gaps beside an object are left empty, as Publisher does

    /// <summary>Insets from the column's left and right edges that keep a line clear of every exclusion, or null if none fits.</summary>
    private static (float Left, float Right)? FreeSpan(Column c, float top, float height)
    {
        float l = c.X, r = c.X + c.W;
        foreach (var e in c.Exclusions)
        {
            if (e.Y >= top + height || e.Y + e.H <= top || e.X >= r || e.X + e.W <= l) continue;
            var spaceLeft = (float)e.X - l;
            var spaceRight = r - (float)(e.X + e.W);
            // Keep the wider side, provided it is wide enough to be useful.
            if (spaceLeft >= spaceRight && spaceLeft >= MinWrapWidth) r = (float)e.X;
            else if (spaceRight >= MinWrapWidth) l = (float)(e.X + e.W);
            else return null;
        }
        return (l - c.X, c.X + c.W - r);
    }

    private static float BlockedUntil(Column c, float top, float height)
    {
        var next = float.MaxValue;
        foreach (var e in c.Exclusions)
            if (e.Y < top + height && e.Y + e.H > top && e.X < c.X + c.W && e.X + e.W > c.X)
                next = Math.Min(next, (float)(e.Y + e.H));
        return next == float.MaxValue ? top + 1 : next + 0.01f;
    }

    private Line BuildLine(List<Segment> segments, ref int si, float avail, float hangingStart, ParaFormat pf)
    {
        var line = new Line();
        float x = 0;
        while (si < segments.Count)
        {
            var s = segments[si];
            if (s.IsBreak)
            {
                si++;
                line.ForcedBreak = true;
                foreach (var p in s.Word) Metrics(line, p);
                break;
            }
            if (s.IsTab)
            {
                var next = NextTab(x, pf, hangingStart);
                if (next > avail && line.Pieces.Count > 0) break;
                var tab = s.Word[0];
                tab.Width = (float)(next - x);
                Add(line, tab, x);
                x = (float)next;
                si++;
                continue;
            }
            var ww = s.WordWidth;
            if (x + ww > avail + Tolerance && line.Pieces.Count > 0) break;
            if (ww > avail + Tolerance && line.Pieces.Count == 0)
            {
                // A word wider than the whole line: break it between characters.
                SplitLongWord(segments, si, avail);
                s = segments[si];
                ww = s.WordWidth;
            }
            foreach (var p in s.Word) { Add(line, p, x); x += p.Width; }
            line.Width = x;
            foreach (var p in s.Spaces) { Add(line, p, x); x += p.Width; }
            si++;
        }
        if (si >= segments.Count) line.EndsParagraph = true;
        return line;
    }

    private void SplitLongWord(List<Segment> segments, int si, float avail)
    {
        var s = segments[si];
        var head = new Segment();
        var tail = new Segment();
        float x = 0;
        var full = false;
        foreach (var p in s.Word)
        {
            if (full) { tail.Word.Add(p); continue; }
            if (x + p.Width <= avail) { head.Word.Add(p); x += p.Width; continue; }
            // Split this piece at the last character that still fits (at least one character per line).
            var n = 1;
            for (; n < p.Text.Length; n++)
                if (x + p.SkFont.MeasureText(p.Text.AsSpan(0, n + 1)) > avail) break;
            if (x > 0 && x + p.SkFont.MeasureText(p.Text.AsSpan(0, 1)) > avail) n = 0;
            if (n > 0) head.Word.Add(Clone(p, p.Text[..n]));
            if (n < p.Text.Length) tail.Word.Add(Clone(p, p.Text[n..], n));
            full = true;
        }
        if (head.Word.Count == 0) { head.Word.Add(tail.Word[0]); tail.Word.RemoveAt(0); }
        tail.Spaces.AddRange(s.Spaces);
        segments[si] = head;
        if (tail.Word.Count > 0 || tail.Spaces.Count > 0) segments.Insert(si + 1, tail);
        else head.Spaces.AddRange(s.Spaces);
    }

    private static Piece Clone(Piece p, string text, int skip = 0) => new()
    {
        Offset = p.Offset < 0 ? -1 : p.Offset + skip,
        Text = text, Format = p.Format, Font = p.Font, SkFont = p.SkFont, Width = p.SkFont.MeasureText(text),
        Ascent = p.Ascent, Descent = p.Descent, Leading = p.Leading, BaselineShift = p.BaselineShift,
    };

    private static double NextTab(double x, ParaFormat pf, float hangingStart)
    {
        // A hanging indent acts as the first tab stop (as in Publisher and Word).
        if (hangingStart > 0 && x < hangingStart - 0.01) return hangingStart;
        foreach (var t in pf.TabStops.Select(t => t / EmuPerPt - pf.LeftIndent / EmuPerPt).Order())
            if (t > x + 0.01) return t;
        return (Math.Floor(x / DefaultTabPt + 0.0001) + 1) * DefaultTabPt;
    }

    private static void Add(Line line, Piece p, float x)
    {
        line.Pieces.Add(p);
        line.Xs.Add(x);
        Metrics(line, p);
    }

    private static void Metrics(Line line, Piece p)
    {
        line.Ascent = Math.Max(line.Ascent, p.Ascent);
        line.Descent = Math.Max(line.Descent, p.Descent);
        line.Leading = Math.Max(line.Leading, p.Leading);
    }

    private static void Place(Line line, Column c, float left, float avail, float baseline, ParaFormat pf, StoryLayout result,
        LineSpace space, float lineTop, float lineBottom, int fallbackOffset)
    {
        var trailingSpaces = 0f;
        for (var i = line.Pieces.Count - 1; i >= 0 && line.Pieces[i].IsSpace; i--) trailingSpaces += line.Pieces[i].Width;
        var extra = avail - line.Width;
        float offset = 0, perSpace = 0;
        switch (pf.Align)
        {
            case HAlign.Center: offset = extra / 2; break;
            case HAlign.Right: offset = extra; break;
            case HAlign.Justify when !line.EndsParagraph && !line.ForcedBreak:
            {
                var lastTab = line.Pieces.FindLastIndex(p => p.IsTab);
                var gaps = line.Pieces.Where((p, i) => p.IsSpace && i > lastTab && line.Xs[i] < line.Width - 0.01).Count();
                if (gaps > 0 && extra > 0) perSpace = extra / gaps;
                break;
            }
        }
        var runs = result.RunsByFrame[c.Frame];
        var before = runs.Count;
        var stretch = 0f;
        var lastTabIndex = line.Pieces.FindLastIndex(p => p.IsTab);
        for (var i = 0; i < line.Pieces.Count; i++)
        {
            var p = line.Pieces[i];
            var x = c.X + left + offset + line.Xs[i] + stretch;
            if (p.IsSpace && perSpace > 0 && i > lastTabIndex && line.Xs[i] < line.Width - 0.01) stretch += perSpace;
            var invisible = p.IsTab || (p.IsSpace && p.Format.Underline == UnderlineKind.None);
            var width = p.IsSpace && i > lastTabIndex && line.Xs[i] < line.Width - 0.01 ? p.Width + perSpace : p.Width;
            var f = p.Format;
            runs.Add(new GlyphRun(p.Text, p.Font, p.SkFont.Size, p.SkFont.ScaleX, f.Color, x, baseline + p.BaselineShift, invisible ? width : p.Width,
                f.Underline, f.Outline, f.Shadow)
            { Offset = p.Offset, LineTop = lineTop, LineBottom = lineBottom, Invisible = invisible, Space = space, Field = f.Field });
        }
        if (runs.Count == before)
        {
            // An empty line still needs a place for the caret.
            var mark = line.Pieces.FirstOrDefault()?.Offset ?? -1;
            var any = line.Pieces.FirstOrDefault();
            runs.Add(new GlyphRun("", any?.Font ?? line.MarkFont!, any?.SkFont.Size ?? line.MarkSize, 1, Rgba.Black, c.X + left + offset, baseline, 0,
                UnderlineKind.None, false, false)
            { Offset = mark >= 0 ? mark : fallbackOffset, LineTop = lineTop, LineBottom = lineBottom, Invisible = true, Space = space });
        }
    }

    private List<Segment> Segments(Paragraph para, ParaFormat pf, int number, int paraOffset)
    {
        var segs = new List<Segment>();
        if (pf.Bullet is not null || pf.Numbered)
        {
            var first = para.Runs.Count > 0 ? para.Runs[0].Format : new CharFormat();
            var label = pf.Bullet is { } b ? BulletText(b) : $"{number}.";
            var bp = MakePiece(label, first with { Underline = UnderlineKind.None });
            bp.IsBullet = true;
            segs.Add(new Segment { Word = { bp } });
            var tab = MakePiece("\t", first);
            tab.IsTab = true;
            segs.Add(new Segment { IsTab = true, Word = { tab } });
        }

        // 1. Tokens: maximal runs of one character class within one formatted run. Words are also cut after a
        //    hyphen, and every ideograph is its own token, because a line may break there.
        var tokens = new List<(string Text, CharFormat Format, CharKind Kind, int Offset)>();
        var runOffset = paraOffset;
        foreach (var run in para.Runs)
        {
            var thisRunOffset = runOffset;
            runOffset += run.Text.Length;
            var text = Transform(run.Text, run.Format);
            var i = 0;
            while (i < text.Length)
            {
                var kind = Classify(text[i]);
                var j = i + 1;
                if (kind is CharKind.Word or CharKind.Space)
                    while (j < text.Length && Classify(text[j]) == kind && !(kind == CharKind.Word && text[j - 1] == '-')) j++;
                if (kind != CharKind.Skip) tokens.Add((text[i..j], run.Format, kind, thisRunOffset + i));
                i = j;
            }
        }

        // 2. Segments: a word (possibly several formats) plus its trailing spaces; tabs and breaks stand alone.
        Segment? cur = null;
        foreach (var (text, format, kind, offset) in tokens)
        {
            switch (kind)
            {
                case CharKind.Word:
                    var continues = cur is { IsTab: false, IsBreak: false } && cur.Spaces.Count == 0 && cur.Word.Count > 0
                                    && !cur.Word[^1].Text.EndsWith('-') && Classify(cur.Word[^1].Text[^1]) != CharKind.Ideograph;
                    if (!continues) segs.Add(cur = new Segment());
                    cur!.Word.Add(At(MakePiece(text, format), offset));
                    break;
                case CharKind.Ideograph:
                    segs.Add(cur = new Segment());
                    cur.Word.Add(At(MakePiece(text, format), offset));
                    break;
                case CharKind.Space:
                    if (cur is null || cur.IsTab || cur.IsBreak) segs.Add(cur = new Segment());
                    var sp = At(MakePiece(text, format), offset);
                    sp.IsSpace = true;
                    cur.Spaces.Add(sp);
                    break;
                case CharKind.Tab:
                    var tp = At(MakePiece("\t", format), offset);
                    tp.IsTab = true;
                    segs.Add(cur = new Segment { IsTab = true, Word = { tp } });
                    break;
                case CharKind.Break:
                    segs.Add(cur = new Segment { IsBreak = true, Word = { At(MakePiece(" ", format), offset) } });
                    break;
            }
        }
        return segs;
    }

    private static Piece At(Piece p, int offset)
    {
        p.Offset = offset;
        return p;
    }

    private enum CharKind { Word, Ideograph, Space, Tab, Break, Skip }

    private static CharKind Classify(char ch) => ch switch
    {
        ' ' => CharKind.Space,
        '\t' => CharKind.Tab,
        '\v' or '\n' or '\f' or '\u2028' => CharKind.Break,
        '\r' or '\u001F' or '\uFEFF' => CharKind.Skip,
        < ' ' => CharKind.Skip,
        (>= '\u3040' and <= '\u30FF') or (>= '\u3400' and <= '\u9FFF') or (>= '\uF900' and <= '\uFAFF') or (>= '\uFF00' and <= '\uFFEF') => CharKind.Ideograph,
        _ => CharKind.Word,
    };

    /// <summary>Upper-cases one character at a time so story offsets still line up ("ß" stays one character).</summary>
    private static string UpperSameLength(string s) => string.Create(s.Length, s, (span, src) =>
    {
        for (var i = 0; i < src.Length; i++) span[i] = char.ToUpperInvariant(src[i]);
    });

    private static string Transform(string s, CharFormat f)
    {
        s = s.Replace('\u001E', '-'); // non-breaking hyphen
        if (f.AllCaps) s = UpperSameLength(s);
        return s;
    }

    private static string BulletText(char c) => c switch
    {
        '\uF0B7' or '\u00B7' => "\u2022",
        '\uF0A7' => "\u25AA",
        '\uF076' => "\u2756",
        '\uF0D8' => "\u27A2",
        '\uF0FC' => "\u2713",
        >= '\uF000' and <= '\uF0FF' => "\u2022", // Symbol/Wingdings private-use code; not mapped yet
        _ => c.ToString(),
    };

    private Piece MakePiece(string text, CharFormat f)
    {
        var font = fonts.Resolve(f.FontName, f.Bold, f.Italic);
        var size = (float)f.SizePt;
        var shift = 0f;
        if (f.SuperSub == SuperSub.Superscript) { shift = -size * 0.33f; size *= 0.65f; }
        else if (f.SuperSub == SuperSub.Subscript) { shift = size * 0.14f; size *= 0.65f; }
        if (f.SmallCaps) { text = UpperSameLength(text); size *= 0.8f; }
        var sk = new SKFont(font.Typeface, size)
        {
            ScaleX = (float)(f.ScalePercent / 100.0) * font.ScaleX,
            Embolden = font.SyntheticBold,
            SkewX = font.SyntheticItalic ? -0.2f : 0,
            Subpixel = true,
            Hinting = SKFontHinting.None,
            LinearMetrics = true,
        };
        var (ascent, descent, leading) = font.LineMetrics;
        return new Piece
        {
            Text = text, Format = f, Font = font, SkFont = sk,
            Width = text == "\t" ? 0 : sk.MeasureText(text),
            Ascent = ascent * size, Descent = descent * size, Leading = leading * size, BaselineShift = shift,
        };
    }
}
