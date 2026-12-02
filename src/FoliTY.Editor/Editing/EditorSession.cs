/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using FoliTY.Editor.Format;
using FoliTY.PubFormat.Model;
using FoliTY.Render;
using FoliTY.Render.Fonts;
using FoliTY.Render.Text;
using SkiaSharp;

namespace FoliTY.Editor.Editing;

/// <summary>Caret (and selection) inside a story. The selection runs between <see cref="Anchor"/> and <see cref="Offset"/>.</summary>
public readonly record struct TextCaret(uint StoryId, int Offset, int Anchor)
{
    public int Start => Math.Min(Offset, Anchor);
    public int End => Math.Max(Offset, Anchor);
    public bool HasSelection => Offset != Anchor;
}

/// <summary>Where to draw the caret: a frame and a vertical line in that frame's own coordinates (points).</summary>
public readonly record struct CaretLocation(uint FrameSeq, float X, float Top, float Bottom);

/// <summary>
/// An open document being edited: selection, caret, edits with undo/redo, saving. Independent of any UI toolkit,
/// so every behaviour can be tested without a window. Page coordinates are points from the page's top-left.
/// </summary>
public sealed class EditorSession
{
    private const float EmuPerPt = 12700f;
    private readonly FontResolver _fonts;
    private readonly Stack<IEdit> _undo = new();
    private readonly Stack<IEdit> _redo = new();
    private PageRenderer? _renderer;
    private bool _coalesceTyping;

    public PubDocument Document { get; }
    public SourceInfo? Source { get; private set; }
    public string? FilePath { get; private set; }
    public bool IsDirty { get; private set; }
    public int PageIndex { get; set; }
    public uint? SelectedShape { get; private set; }
    public TextCaret? Caret { get; private set; }
    /// <summary>Increases whenever the document content changes (not on selection or caret moves).</summary>
    public int ContentVersion { get; private set; }

    /// <summary>Raised after anything visible changed (content, selection or caret).</summary>
    public event Action? Changed;

    public EditorSession(PubDocument document, SourceInfo? source = null, string? filePath = null, FontResolver? fonts = null)
    {
        Document = document;
        Source = source;
        FilePath = filePath;
        _fonts = fonts ?? new FontResolver();
    }

    public static EditorSession Open(string path, FontResolver? fonts = null)
    {
        if (path.EndsWith(FolityPackage.Extension, StringComparison.OrdinalIgnoreCase))
        {
            var (doc, manifest) = FolityPackage.Load(path);
            return new EditorSession(doc, manifest.Source, path, fonts);
        }
        var (pub, source) = FolityPackage.ImportPub(path);
        // An imported .pub is never overwritten: saving asks for a .folity name.
        return new EditorSession(pub, source, null, fonts);
    }

    public PageRenderer Renderer => _renderer ??= new PageRenderer(Document, _fonts);

    public void Save(string path)
    {
        FolityPackage.Save(Document, path, Source);
        FilePath = path;
        IsDirty = false;
        Changed?.Invoke();
    }

    // ---------------------------------------------------------------- selection and hit testing

    /// <summary>The front-most shape of the current page under a point (master page shapes are not selectable here).</summary>
    public uint? HitTest(float x, float y)
    {
        var page = Document.Pages[PageIndex];
        for (var i = page.DrawingOrder.Count - 1; i >= 0; i--)
        {
            var seq = page.DrawingOrder[i];
            if (!Document.Shapes.TryGetValue(seq, out var s) || s.Bounds is not { } b) continue;
            var local = PageRenderer.PageToShape(s, new SKPoint(x, y));
            const float slop = 3; // points, so thin lines can be picked
            if (local.X >= -slop && local.Y >= -slop && local.X <= b.Width / EmuPerPt + slop && local.Y <= b.Height / EmuPerPt + slop)
                return seq;
        }
        return null;
    }

    public void Select(uint? shape)
    {
        SelectedShape = shape;
        if (shape is null || Caret is { } c && !Renderer.FramesOf(c.StoryId).Contains(shape.Value)) Caret = null;
        _coalesceTyping = false;
        Changed?.Invoke();
    }

    /// <summary>
    /// Every place <paramref name="query"/> occurs in text shown on the pages, in page order, then reading order. Case
    /// and accents are ignored the way the current language does ("resume" finds "Résumé"). Text that does not fit its
    /// frame is not shown, so it is not found; table text is found in its table.
    /// </summary>
    public IReadOnlyList<(uint Frame, uint StoryId, int Start, int Length)> Find(string query)
    {
        var found = new List<(uint Frame, uint StoryId, int Start, int Length, int Page, int Order)>();
        if (string.IsNullOrWhiteSpace(query)) return [];
        var compare = System.Globalization.CultureInfo.CurrentCulture.CompareInfo;
        var options = System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace;
        var placeOf = new Dictionary<uint, (int Page, int Order)>();
        for (var p = 0; p < Document.Pages.Count; p++)
            for (var i = 0; i < Document.Pages[p].DrawingOrder.Count; i++) placeOf.TryAdd(Document.Pages[p].DrawingOrder[i], (p, i));
        foreach (var story in Document.Stories.Values)
        {
            var text = story.PlainText;
            var frames = Renderer.FramesOf(story.Id).ToList();
            var table = Document.Shapes.Values.FirstOrDefault(s => s.Kind == ShapeKind.Table && s.TextId == story.Id);
            for (var at = 0; at < text.Length;)
            {
                var rel = compare.IndexOf(text.AsSpan(at), query.AsSpan(), options, out var length);
                if (rel < 0 || length == 0) break;
                var i = at + rel;
                uint frame = table?.SeqNum ?? frames.FirstOrDefault(f =>
                    Renderer.RunsOf(f).Any(g => g.Offset >= 0 && g.Offset <= i && i < g.Offset + Math.Max(1, g.Text.Length)));
                if (frame != 0 && placeOf.TryGetValue(frame, out var place)) found.Add((frame, story.Id, i, length, place.Page, place.Order));
                at = i + length;
            }
        }
        return found.OrderBy(f => f.Page).ThenBy(f => f.Order).ThenBy(f => f.Start).Select(f => (f.Frame, f.StoryId, f.Start, f.Length)).ToList();
    }

    /// <summary>Selects a range of text in a frame (for example a search result); for a table, the table itself.</summary>
    public void SelectText(uint frame, uint storyId, int start, int length)
    {
        SelectedShape = frame;
        Caret = Document.Shapes.TryGetValue(frame, out var s) && s.Kind == ShapeKind.Table ? null : new TextCaret(storyId, start + length, start);
        _coalesceTyping = false;
        Changed?.Invoke();
    }

    /// <summary>Click inside a text frame: select it and put the caret at the nearest character boundary.</summary>
    public bool ClickText(float x, float y, bool extend = false)
    {
        var hit = HitTest(x, y);
        if (hit is not { } seq || Renderer.StoryOf(seq) is not { } story) return false;
        var local = PageRenderer.PageToShape(Document.Shapes[seq], new SKPoint(x, y));
        var offset = OffsetAt(seq, local.X, local.Y);
        SelectedShape = seq;
        Caret = new TextCaret(story, offset, extend && Caret is { } c && c.StoryId == story ? c.Anchor : offset);
        _coalesceTyping = false;
        Changed?.Invoke();
        return true;
    }

    /// <summary>Selects the word under a point (double-click).</summary>
    public bool SelectWordAt(float x, float y)
    {
        if (!ClickText(x, y) || Caret is not { } c) return false;
        var text = Document.Stories[c.StoryId].PlainText;
        var start = StoryEditing.WordStart(text, Math.Min(text.Length, c.Offset + 1));
        var end = StoryEditing.WordEnd(text, start);
        Caret = c with { Anchor = start, Offset = end };
        Changed?.Invoke();
        return true;
    }

    private int OffsetAt(uint frame, float x, float y)
    {
        var runs = Renderer.RunsOf(frame).Where(r => r.Offset >= 0).ToList();
        if (runs.Count == 0) return 0;
        // Pick the line containing y (or the nearest one), then the character boundary nearest to x.
        var lines = runs.GroupBy(r => (r.LineTop, r.LineBottom)).OrderBy(g => g.Key.LineTop).ToList();
        var line = lines.FirstOrDefault(g => y >= g.Key.LineTop && y < g.Key.LineBottom)
                   ?? lines.MinBy(g => Math.Min(Math.Abs(y - g.Key.LineTop), Math.Abs(y - g.Key.LineBottom)))!;
        return NearestOffset(line.OrderBy(r => r.X).ToList(), x);
    }

    private static int NearestOffset(List<GlyphRun> line, float x)
    {
        var best = line[0].Offset;
        var bestDist = float.MaxValue;
        foreach (var r in line)
        {
            for (var k = 0; k <= r.Text.Length; k++)
            {
                var d = Math.Abs(r.X + r.PrefixWidth(k) - x);
                if (d < bestDist) { bestDist = d; best = r.Offset + k; }
            }
        }
        return best;
    }

    /// <summary>Where the caret is drawn, or null when its position is not on screen (text that overflows its frames).</summary>
    public CaretLocation? CaretLocation()
    {
        if (Caret is not { } c) return null;
        return Locate(c.StoryId, c.Offset);
    }

    private CaretLocation? Locate(uint story, int offset)
    {
        CaretLocation? fallback = null;
        foreach (var frame in Renderer.FramesOf(story))
        {
            foreach (var r in Renderer.RunsOf(frame).Where(r => r.Offset >= 0))
            {
                if (offset < r.Offset || offset > r.Offset + r.Text.Length) continue;
                var loc = new CaretLocation(frame, r.X + r.PrefixWidth(offset - r.Offset), r.LineTop, r.LineBottom);
                // Prefer the run that contains the offset over one that merely ends there (start of the next line).
                if (offset < r.Offset + r.Text.Length || r.Text.Length == 0) return loc;
                fallback ??= loc;
            }
        }
        return fallback;
    }

    /// <summary>Selection highlight rectangles, per frame, in frame coordinates.</summary>
    public IEnumerable<(uint Frame, SKRect Rect)> SelectionRects()
    {
        if (Caret is not { HasSelection: true } c) yield break;
        foreach (var frame in Renderer.FramesOf(c.StoryId))
            foreach (var r in Renderer.RunsOf(frame).Where(r => r.Offset >= 0 && r.Text.Length > 0))
            {
                var a = Math.Max(c.Start, r.Offset);
                var b = Math.Min(c.End, r.Offset + r.Text.Length);
                if (a >= b) continue;
                yield return (frame, new SKRect(r.X + r.PrefixWidth(a - r.Offset), r.LineTop, r.X + r.PrefixWidth(b - r.Offset), r.LineBottom));
            }
    }

    // ---------------------------------------------------------------- caret movement

    public void MoveCaret(int delta, bool extend = false, bool byWord = false)
    {
        if (Caret is not { } c) return;
        var text = Document.Stories[c.StoryId].PlainText;
        int target;
        if (!extend && c.HasSelection) target = delta < 0 ? c.Start : c.End;
        else if (byWord) target = delta < 0 ? StoryEditing.WordStart(text, c.Offset) : StoryEditing.WordEnd(text, c.Offset);
        else target = Math.Clamp(c.Offset + delta, 0, LastPosition(text));
        SetCaret(c, target, extend);
    }

    /// <summary>Up/down: the same x on the previous or next line, across linked frames.</summary>
    public void MoveCaretLine(int direction, bool extend = false)
    {
        if (Caret is not { } c || CaretLocation() is not { } here) return;
        var lines = StoryLines(c.StoryId);
        var i = lines.FindIndex(l => l.Frame == here.FrameSeq && Math.Abs(l.Top - here.Top) < 0.01f);
        var j = i + direction;
        if (i < 0 || j < 0 || j >= lines.Count)
        {
            SetCaret(c, direction < 0 ? 0 : LastPosition(Document.Stories[c.StoryId].PlainText), extend);
            return;
        }
        SetCaret(c, NearestOffset(lines[j].Runs, here.X), extend);
    }

    public void MoveCaretToLineEdge(bool end, bool extend = false)
    {
        if (Caret is not { } c || CaretLocation() is not { } here) return;
        var line = StoryLines(c.StoryId).FirstOrDefault(l => l.Frame == here.FrameSeq && Math.Abs(l.Top - here.Top) < 0.01f);
        if (line.Runs is null) return;
        var target = end ? line.Runs.Max(r => r.Offset + r.Text.Length) : line.Runs.Min(r => r.Offset);
        // The end of a wrapped line is before its trailing space, so the caret stays on that line.
        var text = Document.Stories[c.StoryId].PlainText;
        if (end && target > 0 && target <= text.Length && target < LastPosition(text) && text[target - 1] == ' ') target--;
        SetCaret(c, target, extend);
    }

    private List<(uint Frame, float Top, List<GlyphRun> Runs)> StoryLines(uint story) =>
        Renderer.FramesOf(story)
            .SelectMany(f => Renderer.RunsOf(f).Where(r => r.Offset >= 0).GroupBy(r => r.LineTop).OrderBy(g => g.Key)
                .Select(g => (f, g.Key, g.OrderBy(r => r.X).ToList())))
            .ToList();

    private void SetCaret(TextCaret c, int offset, bool extend)
    {
        Caret = new TextCaret(c.StoryId, offset, extend ? c.Anchor : offset);
        _coalesceTyping = false;
        Changed?.Invoke();
    }

    /// <summary>The last caret position: before the final paragraph mark.</summary>
    private static int LastPosition(string text) => text.Length > 0 && text[^1] == StoryEditing.ParagraphMark ? text.Length - 1 : text.Length;

    // ---------------------------------------------------------------- text edits

    public void TypeText(string text)
    {
        if (Caret is not { } c || text.Length == 0) return;
        var story = Document.Stories[c.StoryId];
        var edited = c.HasSelection ? StoryEditing.Delete(story, c.Start, c.End - c.Start) : story;
        edited = StoryEditing.Insert(edited, c.Start, text);
        var after = new TextCaret(c.StoryId, c.Start + text.Replace("\r\n", "\r").Length, c.Start + text.Replace("\r\n", "\r").Length);
        var coalesce = _coalesceTyping && !c.HasSelection && !text.Contains(StoryEditing.ParagraphMark) && _undo.TryPeek(out var top) && top is StoryEdit;
        Apply(new StoryEdit(c.StoryId, story, edited, c, after, "Typing"), coalesce);
        _coalesceTyping = !text.Contains(StoryEditing.ParagraphMark) && !text.Contains('\n');
    }

    public void NewParagraph() => TypeText(StoryEditing.ParagraphMark.ToString());

    public void Backspace(bool byWord = false)
    {
        if (Caret is not { } c) return;
        if (c.HasSelection) { DeleteSelection(); return; }
        if (c.Offset == 0) return;
        var text = Document.Stories[c.StoryId].PlainText;
        var start = byWord ? StoryEditing.WordStart(text, c.Offset) : c.Offset - 1;
        DeleteRange(c, start, c.Offset - start);
    }

    public void DeleteForward(bool byWord = false)
    {
        if (Caret is not { } c) return;
        if (c.HasSelection) { DeleteSelection(); return; }
        var text = Document.Stories[c.StoryId].PlainText;
        if (c.Offset >= LastPosition(text)) return; // never delete the story's final paragraph mark
        var end = byWord ? StoryEditing.WordEnd(text, c.Offset) : c.Offset + 1;
        DeleteRange(c, c.Offset, Math.Min(end, LastPosition(text)) - c.Offset);
    }

    public void DeleteSelection()
    {
        if (Caret is { HasSelection: true } c) DeleteRange(c, c.Start, c.End - c.Start);
    }

    private void DeleteRange(TextCaret c, int start, int length)
    {
        if (length <= 0) return;
        var story = Document.Stories[c.StoryId];
        var edited = StoryEditing.Delete(story, start, length);
        Apply(new StoryEdit(c.StoryId, story, edited, c, new TextCaret(c.StoryId, start, start), "Delete"), false);
        _coalesceTyping = false;
    }

    public void SelectAllText()
    {
        if (Caret is not { } c) return;
        Caret = c with { Anchor = 0, Offset = LastPosition(Document.Stories[c.StoryId].PlainText) };
        Changed?.Invoke();
    }

    /// <summary>Changes the character formatting of the selection (bold, size, colour …).</summary>
    public void FormatSelection(Func<CharFormat, CharFormat> change, string label)
    {
        if (Caret is not { HasSelection: true } c) return;
        var story = Document.Stories[c.StoryId];
        Apply(new StoryEdit(c.StoryId, story, StoryEditing.FormatChars(story, c.Start, c.End - c.Start, change), c, c, label), false);
    }

    public void FormatParagraphs(Func<ParaFormat, ParaFormat> change, string label)
    {
        if (Caret is not { } c) return;
        var story = Document.Stories[c.StoryId];
        Apply(new StoryEdit(c.StoryId, story, StoryEditing.FormatParagraphs(story, c.Start, Math.Max(1, c.End - c.Start), change), c, c, label), false);
    }

    /// <summary>Text currently selected, for copying.</summary>
    public string SelectedText() =>
        Caret is { HasSelection: true } c ? Document.Stories[c.StoryId].PlainText[c.Start..c.End].Replace("\r", Environment.NewLine) : "";

    // ---------------------------------------------------------------- shape edits

    public void MoveShape(uint seq, long dxEmu, long dyEmu)
    {
        if (!Document.Shapes.TryGetValue(seq, out var s) || s.Bounds is not { } b || (dxEmu == 0 && dyEmu == 0)) return;
        SetBounds(seq, b with { X = b.X + dxEmu, Y = b.Y + dyEmu }, "Move");
    }

    public void SetBounds(uint seq, RectEmu bounds, string label = "Resize")
    {
        if (!Document.Shapes.TryGetValue(seq, out var s) || s.Bounds is not { } before) return;
        // Never let a shape collapse to nothing: keep at least 1 pt in each direction.
        bounds = bounds with { Width = Math.Max(12700, bounds.Width), Height = Math.Max(12700, bounds.Height) };
        if (before == bounds) return;
        Apply(new BoundsEdit(seq, before, bounds, label), false);
        _coalesceTyping = false;
    }

    // ---------------------------------------------------------------- undo / redo

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoLabel => _undo.TryPeek(out var e) ? e.Label : null;
    public string? RedoLabel => _redo.TryPeek(out var e) ? e.Label : null;

    public void Undo()
    {
        if (!_undo.TryPop(out var e)) return;
        e.Revert(this);
        _redo.Push(e);
        _coalesceTyping = false;
        Touched();
    }

    public void Redo()
    {
        if (!_redo.TryPop(out var e)) return;
        e.Apply(this);
        _undo.Push(e);
        _coalesceTyping = false;
        Touched();
    }

    private void Apply(IEdit edit, bool coalesce)
    {
        edit.Apply(this);
        if (coalesce && _undo.TryPop(out var previous) && previous is StoryEdit p && edit is StoryEdit n)
            edit = n with { Before = p.Before, CaretBefore = p.CaretBefore };
        _undo.Push(edit);
        _redo.Clear();
        Touched();
    }

    private void Touched()
    {
        IsDirty = true;
        ContentVersion++;
        _renderer = null; // the layout depends on the content; rebuild lazily
        Changed?.Invoke();
    }

    private interface IEdit
    {
        string Label { get; }
        void Apply(EditorSession s);
        void Revert(EditorSession s);
    }

    private sealed record StoryEdit(uint StoryId, Story Before, Story After, TextCaret CaretBefore, TextCaret CaretAfter, string Label) : IEdit
    {
        public void Apply(EditorSession s) { s.Document.Stories[StoryId] = After; s.Caret = CaretAfter; }
        public void Revert(EditorSession s) { s.Document.Stories[StoryId] = Before; s.Caret = CaretBefore; }
    }

    private sealed record BoundsEdit(uint Seq, RectEmu Before, RectEmu After, string Label) : IEdit
    {
        public void Apply(EditorSession s) { s.Document.Shapes[Seq].Bounds = After; s.SelectedShape = Seq; }
        public void Revert(EditorSession s) { s.Document.Shapes[Seq].Bounds = Before; s.SelectedShape = Seq; }
    }
}
