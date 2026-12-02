/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using FoliTY.PubFormat.Model;

namespace FoliTY.Editor.Editing;

/// <summary>
/// Pure functions that edit a story's text. Offsets are UTF-16 positions in <see cref="Story.PlainText"/>, where each
/// paragraph ends with a paragraph mark ('\r'). New text takes the formatting of the character before it (or after it
/// at the very start), the way word processors behave.
/// </summary>
public static class StoryEditing
{
    private readonly record struct Cell(char Ch, CharFormat Char, ParaFormat Para);

    public const char ParagraphMark = '\r';

    public static Story Insert(Story story, int offset, string text)
    {
        if (text.Length == 0) return story;
        var cells = Flatten(story);
        offset = Math.Clamp(offset, 0, cells.Count);
        // Inherit from the character before the caret, except a paragraph mark: then use the next character.
        var basis = offset > 0 && cells[offset - 1].Ch != ParagraphMark ? cells[offset - 1]
            : offset < cells.Count ? cells[offset]
            : offset > 0 ? cells[offset - 1]
            : new Cell(' ', new CharFormat(), new ParaFormat());
        var para = offset < cells.Count ? cells[offset].Para : basis.Para;
        var add = text.Replace("\r\n", "\r").Replace('\n', ParagraphMark).Select(c => new Cell(c, basis.Char, para)).ToList();
        cells.InsertRange(offset, add);
        // Text typed at the end of a table cell belongs to that cell, so every boundary at or after the caret moves.
        var ends = story.CellEnds.Select(e => e >= offset ? e + add.Count : e).ToList();
        return Rebuild(story, cells, ends);
    }

    public static Story Delete(Story story, int start, int length)
    {
        var cells = Flatten(story);
        start = Math.Clamp(start, 0, cells.Count);
        length = Math.Clamp(length, 0, cells.Count - start);
        if (length == 0) return story;
        // When paragraphs are joined, the first paragraph's formatting wins for the joined text.
        var keep = start < cells.Count ? cells[start].Para : null;
        cells.RemoveRange(start, length);
        var ends = story.CellEnds.Select(e => e <= start ? e : e - Math.Min(length, e - start)).ToList();
        if (keep is not null)
            for (var i = start; i < cells.Count && (i == start || cells[i - 1].Ch != ParagraphMark); i++)
                cells[i] = cells[i] with { Para = keep };
        return Rebuild(story, cells, ends);
    }

    /// <summary>Applies a change to the character formatting of a range.</summary>
    public static Story FormatChars(Story story, int start, int length, Func<CharFormat, CharFormat> change)
    {
        var cells = Flatten(story);
        for (var i = Math.Max(0, start); i < Math.Min(cells.Count, start + length); i++)
            cells[i] = cells[i] with { Char = change(cells[i].Char) };
        return Rebuild(story, cells, story.CellEnds);
    }

    /// <summary>Applies a change to every paragraph that touches the range.</summary>
    public static Story FormatParagraphs(Story story, int start, int length, Func<ParaFormat, ParaFormat> change)
    {
        var cells = Flatten(story);
        if (cells.Count == 0) return story;
        var a = Math.Clamp(start, 0, cells.Count - 1);
        var b = Math.Clamp(start + Math.Max(0, length - 1), 0, cells.Count - 1);
        while (a > 0 && cells[a - 1].Ch != ParagraphMark) a--;
        while (b < cells.Count - 1 && cells[b].Ch != ParagraphMark) b++;
        for (var i = a; i <= b; i++) cells[i] = cells[i] with { Para = change(cells[i].Para) };
        return Rebuild(story, cells, story.CellEnds);
    }

    /// <summary>Start of the word containing (or before) an offset, for Ctrl+Left and double-click.</summary>
    public static int WordStart(string text, int offset)
    {
        var i = Math.Clamp(offset, 0, text.Length);
        while (i > 0 && !char.IsLetterOrDigit(text[i - 1])) i--;
        while (i > 0 && char.IsLetterOrDigit(text[i - 1])) i--;
        return i;
    }

    public static int WordEnd(string text, int offset)
    {
        var i = Math.Clamp(offset, 0, text.Length);
        while (i < text.Length && !char.IsLetterOrDigit(text[i])) i++;
        while (i < text.Length && char.IsLetterOrDigit(text[i])) i++;
        return i;
    }

    private static List<Cell> Flatten(Story story)
    {
        var cells = new List<Cell>();
        foreach (var p in story.Paragraphs)
            foreach (var r in p.Runs)
                foreach (var c in r.Text)
                    cells.Add(new Cell(c, r.Format, p.Format));
        return cells;
    }

    private static Story Rebuild(Story story, List<Cell> cells, IReadOnlyList<int> cellEnds)
    {
        var paragraphs = new List<Paragraph>();
        var runs = new List<TextRun>();
        var text = new System.Text.StringBuilder();
        CharFormat? fmt = null;
        ParaFormat? para = null;
        void FlushRun()
        {
            if (text.Length > 0) runs.Add(new TextRun(text.ToString(), fmt!));
            text.Clear();
        }
        foreach (var c in cells)
        {
            para ??= c.Para;
            if (!ReferenceEquals(fmt, c.Char) && fmt != c.Char) { FlushRun(); fmt = c.Char; }
            text.Append(c.Ch);
            if (c.Ch == ParagraphMark)
            {
                FlushRun();
                paragraphs.Add(new Paragraph(runs, para));
                runs = [];
                para = null;
                fmt = null;
            }
        }
        FlushRun();
        if (runs.Count > 0) paragraphs.Add(new Paragraph(runs, para ?? new ParaFormat()));
        return story with { Paragraphs = paragraphs, CellEnds = cellEnds };
    }
}
