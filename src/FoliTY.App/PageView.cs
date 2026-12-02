/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using FoliTY.Editor.Editing;
using FoliTY.PubFormat.Model;
using FoliTY.Render;
using SkiaSharp;

namespace FoliTY.App;

/// <summary>
/// Shows one page of the open document and turns mouse and keyboard input into editing commands.
/// The page itself is drawn by FoliTY's renderer into a bitmap; selection, handles and the caret are drawn on top.
/// </summary>
public sealed class PageView : Control
{
    private const float EmuPerPt = 12700f;
    public const double DipPerPt = 96.0 / 72.0;
    private const double HandleSize = 7;

    private EditorSession? _session;
    private WriteableBitmap? _page;
    private (int ViewVersion, int ContentVersion, int Page, double Scale, double RenderScaling) _pageKey = (-1, -1, -1, 0, 0);
    private int _contentVersion;
    private readonly DispatcherTimer _blink;
    private bool _caretVisible = true;

    // Mouse gesture state
    private enum Gesture { None, Move, Resize, SelectText }
    private Gesture _gesture;
    private Point _pressPage;          // in points
    private RectEmu _startBounds;
    private int _handle = -1;          // 0..7 clockwise from top-left
    private RectEmu? _preview;         // ghost rectangle while moving/resizing
    private DateTime _lastClick;
    private Point _lastClickPos;
    private int _clicks;

    public static readonly StyledProperty<double> ZoomProperty = AvaloniaProperty.Register<PageView, double>(nameof(Zoom), 1.0);

    public double Zoom
    {
        get => GetValue(ZoomProperty);
        set => SetValue(ZoomProperty, Math.Clamp(value, 0.25, 4.0));
    }

    /// <summary>True while the caret is in a text frame (typing edits text instead of moving shapes).</summary>
    public bool IsEditingText => _session?.Caret is not null;

    public PageView()
    {
        Focusable = true;
        ClipToBounds = true;
        _blink = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) };
        _blink.Tick += (_, _) => { _caretVisible = !_caretVisible; InvalidateVisual(); };
    }

    public EditorSession? Session
    {
        get => _session;
        set
        {
            if (_session is not null) _session.Changed -= OnSessionChanged;
            _session = value;
            if (_session is not null) _session.Changed += OnSessionChanged;
            _contentVersion++;
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    /// <summary>Call after the document content changed outside this view (for example undo from a menu).</summary>
    public void Refresh()
    {
        _contentVersion++;
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void OnSessionChanged()
    {
        _caretVisible = true;
        if (_session?.Caret is not null) _blink.Start(); else _blink.Stop();
        InvalidateVisual();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ZoomProperty) { InvalidateMeasure(); InvalidateVisual(); }
    }

    private double Scale => Zoom * DipPerPt; // DIPs per point
    public const double PageMargin = 32; // the desk around the page

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_session is null || _session.Document.Pages.Count == 0) return new Size(0, 0);
        var r = _session.Renderer;
        return new Size(r.PageWidthPt * Scale + 2 * PageMargin, r.PageHeightPt * Scale + 2 * PageMargin);
    }

    // ------------------------------------------------------------------ coordinates

    private Point ToPage(Point view) => new((view.X - PageMargin) / Scale, (view.Y - PageMargin) / Scale);
    private Point ToView(SKPoint page) => new(page.X * Scale + PageMargin, page.Y * Scale + PageMargin);

    private Point[] Corners(PubShape s, RectEmu? bounds = null)
    {
        var b = bounds ?? s.Bounds ?? default;
        var probe = new PubShape { SeqNum = s.SeqNum, Bounds = b, RotationDegrees = s.RotationDegrees };
        float w = b.Width / EmuPerPt, h = b.Height / EmuPerPt;
        return new[] { new SKPoint(0, 0), new SKPoint(w, 0), new SKPoint(w, h), new SKPoint(0, h) }
            .Select(p => ToView(PageRenderer.ShapeToPage(probe, p))).ToArray();
    }

    // ------------------------------------------------------------------ drawing

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(FoliTY.App.Ui.Kit.Paper, new Rect(Bounds.Size));
        if (_session is null || _session.Document.Pages.Count == 0) return;
        var r = _session.Renderer;
        var pageRect = new Rect(PageMargin, PageMargin, r.PageWidthPt * Scale, r.PageHeightPt * Scale);
        // A soft shadow, as paper lying on a desk: a close, darker edge and a wide, faint spread.
        ctx.DrawRectangle(Brushes.White, null, new RoundedRect(pageRect), FoliTY.App.Ui.Kit.PageShadow);
        var bmp = PageBitmap();
        if (bmp is not null) ctx.DrawImage(bmp, pageRect);

        DrawOverflowMarkers(ctx);
        DrawHighlight(ctx);
        DrawSelection(ctx);
        DrawTextSelection(ctx);
        DrawCaret(ctx);
    }

    // ------------------------------------------------------------------ what to check

    private IReadOnlyCollection<uint> _highlight = [];
    private DateTime _highlightStart;
    private DispatcherTimer? _pulse;

    /// <summary>Frames to point out on the page (for example after choosing an item under "what to check"). They glow
    /// for a moment, then keep a quiet outline until something else is chosen.</summary>
    public IReadOnlyCollection<uint> Highlighted
    {
        get => _highlight;
        set
        {
            _highlight = value;
            _highlightStart = DateTime.UtcNow;
            if (value.Count > 0)
            {
                _pulse ??= new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
                {
                    if (DateTime.UtcNow - _highlightStart > PulseLength) _pulse!.Stop();
                    InvalidateVisual();
                });
                _pulse.Start();
            }
            InvalidateVisual();
        }
    }

    private static readonly TimeSpan PulseLength = TimeSpan.FromMilliseconds(1400);
    private static readonly Color Amber = Color.FromRgb(0xED, 0x7E, 0x3A); // TYStudio orange

    /// <summary>The frames on this page whose story has text that does not fit (Publisher's overflow box), with the
    /// number of hidden characters: the last frame of each such chain.</summary>
    public IEnumerable<(uint Frame, int Chars)> OverflowFrames()
    {
        if (_session is null) return [];
        var r = _session.Renderer;
        var page = _session.Document.Pages[_session.PageIndex];
        var onPage = page.DrawingOrder.ToHashSet();
        if (page.MasterSeqNum is { } m && _session.Document.MasterPages.TryGetValue(m, out var master)) onPage.UnionWith(master.DrawingOrder);
        return r.Report.Overflow
            .Select(kv => (Frame: r.FramesOf(kv.Key).LastOrDefault(), kv.Value.Chars))
            .Where(x => x.Frame != 0 && onPage.Contains(x.Frame))
            .ToList();
    }

    private void DrawOverflowMarkers(DrawingContext ctx)
    {
        var fill = new SolidColorBrush(Amber);
        foreach (var (frame, chars) in OverflowFrames())
        {
            if (!_session!.Document.Shapes.TryGetValue(frame, out var s) || s.Bounds is null) continue;
            var corner = Corners(s)[2]; // bottom right
            var text = new FormattedText($"+{chars}", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(FontFamily.Default, FontStyle.Normal, FontWeight.SemiBold), 11, Brushes.White);
            var w = text.Width + 12;
            var box = new Rect(corner.X - w, corner.Y - 9, w, 18);
            ctx.DrawRectangle(fill, null, new RoundedRect(box, 9), new BoxShadows(new BoxShadow { OffsetY = 1, Blur = 4, Color = Color.FromArgb(60, 0, 0, 0) }));
            ctx.DrawText(text, new Point(box.X + 6, box.Y + (18 - text.Height) / 2));
        }
    }

    private void DrawHighlight(DrawingContext ctx)
    {
        if (_session is null || _highlight.Count == 0) return;
        var t = (DateTime.UtcNow - _highlightStart).TotalMilliseconds / PulseLength.TotalMilliseconds;
        // Two soft pulses that settle into a steady outline (ease-out; nothing moves for people who are done looking).
        var glow = t >= 1 ? 0 : Math.Pow(1 - t, 2) * (0.5 + 0.5 * Math.Cos(t * Math.PI * 4));
        foreach (var seq in _highlight)
        {
            if (!_session.Document.Shapes.TryGetValue(seq, out var s) || s.Bounds is null) continue;
            var c = Corners(s);
            var outline = new PolylineGeometry(c, true);
            if (glow > 0.01)
                ctx.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(110 * glow), Amber.R, Amber.G, Amber.B)), 3 + 10 * glow, lineJoin: PenLineJoin.Round), outline);
            ctx.DrawGeometry(null, new Pen(new SolidColorBrush(Amber), 2, lineJoin: PenLineJoin.Round), outline);
        }
    }

    private WriteableBitmap? PageBitmap()
    {
        var session = _session!;
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var key = (_contentVersion, session.ContentVersion, session.PageIndex, Scale, scaling);
        if (_page is not null && key == _pageKey) return _page;
        var r = session.Renderer;
        var px = Scale * scaling; // device pixels per point
        var w = Math.Max(1, (int)Math.Ceiling(r.PageWidthPt * px));
        var h = Math.Max(1, (int)Math.Ceiling(r.PageHeightPt * px));
        var bmp = _page is not null && _page.PixelSize == new PixelSize(w, h) ? _page
            // Always 96 DPI: Avalonia then treats the bitmap's size in pixels and in DIPs alike, and DrawImage scales
            // the whole bitmap into the page rectangle. (A higher DPI made it draw only a corner of the bitmap.)
            : new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = bmp.Lock())
        {
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info, fb.Address, fb.RowBytes);
            surface.Canvas.Clear(SKColors.White);
            surface.Canvas.Scale((float)px);
            r.DrawPage(surface.Canvas, session.PageIndex);
            surface.Canvas.Flush();
        }
        if (!ReferenceEquals(_page, bmp)) _page?.Dispose();
        _page = bmp;
        _pageKey = key;
        return bmp;
    }

    private static readonly IPen SelectionPen = new Pen(new SolidColorBrush(Color.FromRgb(0x1A, 0x73, 0xE8)), 1.5);
    private static readonly IPen GhostPen = new Pen(new SolidColorBrush(Color.FromRgb(0x1A, 0x73, 0xE8)), 1, new DashStyle([4, 3], 0));
    private static readonly IBrush HandleFill = Brushes.White;

    private void DrawSelection(DrawingContext ctx)
    {
        if (_session?.SelectedShape is not { } seq || !_session.Document.Shapes.TryGetValue(seq, out var s) || s.Bounds is null) return;
        var c = Corners(s);
        DrawPolygon(ctx, c, SelectionPen);
        if (_preview is { } ghost) DrawPolygon(ctx, Corners(s, ghost), GhostPen);
        if (IsEditingText || s.RotationDegrees != 0) return; // handles only for unrotated shapes outside text editing
        foreach (var h in HandlePoints(c))
            ctx.DrawRectangle(HandleFill, SelectionPen, new Rect(h.X - HandleSize / 2, h.Y - HandleSize / 2, HandleSize, HandleSize));
    }

    private static Point[] HandlePoints(Point[] c) =>
    [
        c[0], Mid(c[0], c[1]), c[1], Mid(c[1], c[2]), c[2], Mid(c[2], c[3]), c[3], Mid(c[3], c[0]),
    ];

    private static Point Mid(Point a, Point b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);

    private static void DrawPolygon(DrawingContext ctx, Point[] pts, IPen pen)
    {
        for (var i = 0; i < pts.Length; i++) ctx.DrawLine(pen, pts[i], pts[(i + 1) % pts.Length]);
    }

    private void DrawTextSelection(DrawingContext ctx)
    {
        if (_session is null) return;
        var brush = new SolidColorBrush(Color.FromArgb(70, 0x1A, 0x73, 0xE8));
        foreach (var (frame, rect) in _session.SelectionRects())
        {
            var s = _session.Document.Shapes[frame];
            var pts = new[] { new SKPoint(rect.Left, rect.Top), new SKPoint(rect.Right, rect.Top), new SKPoint(rect.Right, rect.Bottom), new SKPoint(rect.Left, rect.Bottom) }
                .Select(p => ToView(PageRenderer.ShapeToPage(s, p))).ToArray();
            var geo = new PolylineGeometry(pts, true);
            ctx.DrawGeometry(brush, null, geo);
        }
    }

    private void DrawCaret(DrawingContext ctx)
    {
        if (_session?.CaretLocation() is not { } loc || !_caretVisible || _session.Caret is { HasSelection: true }) return;
        var s = _session.Document.Shapes[loc.FrameSeq];
        var top = ToView(PageRenderer.ShapeToPage(s, new SKPoint(loc.X, loc.Top)));
        var bottom = ToView(PageRenderer.ShapeToPage(s, new SKPoint(loc.X, loc.Bottom)));
        ctx.DrawLine(new Pen(Brushes.Black, 1.5), top, bottom);
    }

    // ------------------------------------------------------------------ mouse

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_highlight.Count > 0) Highlighted = []; // pointing at the page ends "show me"
        if (_session is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        var view = e.GetPosition(this);
        var page = ToPage(view);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        CountClicks(view);
        e.Pointer.Capture(this);
        _pressPage = page;
        _gesture = Gesture.None;

        // 1. A handle of the selected shape starts a resize.
        if (!IsEditingText && _session.SelectedShape is { } sel && _session.Document.Shapes[sel] is { RotationDegrees: 0, Bounds: { } sb } selShape)
        {
            var handles = HandlePoints(Corners(selShape));
            for (var i = 0; i < handles.Length; i++)
            {
                if (Math.Abs(handles[i].X - view.X) <= HandleSize && Math.Abs(handles[i].Y - view.Y) <= HandleSize)
                {
                    _gesture = Gesture.Resize;
                    _handle = i;
                    _startBounds = sb;
                    return;
                }
            }
        }

        var hit = _session.HitTest((float)page.X, (float)page.Y);
        var isText = hit is { } h && _session.Renderer.StoryOf(h) is not null;

        // 2. Text: a second click on a selected text frame (or a double-click) puts the caret there.
        if (isText && (_clicks >= 2 || hit == _session.SelectedShape || IsEditingText && shift))
        {
            if (_clicks == 2) _session.SelectWordAt((float)page.X, (float)page.Y);
            else if (_clicks >= 3) { _session.ClickText((float)page.X, (float)page.Y); _session.SelectAllText(); }
            else _session.ClickText((float)page.X, (float)page.Y, extend: shift);
            _gesture = Gesture.SelectText;
            return;
        }

        // 3. Otherwise select the shape (or nothing) and get ready to move it.
        _session.Select(hit);
        if (hit is { } m && _session.Document.Shapes[m].Bounds is { } mb)
        {
            _gesture = Gesture.Move;
            _startBounds = mb;
        }
    }

    private void CountClicks(Point view)
    {
        var now = DateTime.UtcNow;
        var near = Math.Abs(view.X - _lastClickPos.X) < 4 && Math.Abs(view.Y - _lastClickPos.Y) < 4;
        _clicks = near && (now - _lastClick).TotalMilliseconds < 500 ? _clicks + 1 : 1;
        _lastClick = now;
        _lastClickPos = view;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_session is null || _gesture == Gesture.None) return;
        var page = ToPage(e.GetPosition(this));
        long dx = (long)((page.X - _pressPage.X) * EmuPerPt), dy = (long)((page.Y - _pressPage.Y) * EmuPerPt);
        switch (_gesture)
        {
            case Gesture.Move:
                if (Math.Abs(dx) + Math.Abs(dy) < EmuPerPt * 1.5) return; // ignore tiny jitters of a click
                _preview = _startBounds with { X = _startBounds.X + dx, Y = _startBounds.Y + dy };
                break;
            case Gesture.Resize:
                _preview = Resized(_startBounds, _handle, dx, dy, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                break;
            case Gesture.SelectText:
                _session.ClickText((float)page.X, (float)page.Y, extend: true);
                break;
        }
        InvalidateVisual();
    }

    /// <summary>New bounds when dragging a handle (0..7 clockwise from top-left). Shift keeps the proportions.</summary>
    public static RectEmu Resized(RectEmu b, int handle, long dx, long dy, bool keepRatio)
    {
        long l = b.X, t = b.Y, r = b.Right, bo = b.Bottom;
        if (handle is 0 or 6 or 7) l += dx;
        if (handle is 2 or 3 or 4) r += dx;
        if (handle is 0 or 1 or 2) t += dy;
        if (handle is 4 or 5 or 6) bo += dy;
        if (keepRatio && handle is 0 or 2 or 4 or 6 && b.Width > 0 && b.Height > 0)
        {
            var ratio = (double)b.Width / b.Height;
            var w = Math.Abs(r - l);
            var h = (long)(w / ratio);
            if (handle is 0 or 2) t = bo - h; else bo = t + h;
        }
        return new RectEmu(Math.Min(l, r), Math.Min(t, bo), Math.Abs(r - l), Math.Abs(bo - t));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        e.Pointer.Capture(null);
        if (_session is not null && _preview is { } p && _session.SelectedShape is { } seq)
        {
            if (_gesture == Gesture.Move) _session.MoveShape(seq, p.X - _startBounds.X, p.Y - _startBounds.Y);
            else if (_gesture == Gesture.Resize) _session.SetBounds(seq, p);
        }
        _preview = null;
        _gesture = Gesture.None;
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ keyboard

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        if (_session?.Caret is null || string.IsNullOrEmpty(e.Text)) return;
        // Control characters arrive as key presses, not text.
        var text = new string(e.Text.Where(c => c >= ' ' || c == '\t').ToArray());
        if (text.Length == 0) return;
        _session.TypeText(text);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_session is null) return;
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        e.Handled = true;
        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.Z when shift: _session.Redo(); return;
                case Key.Z: _session.Undo(); return;
                case Key.Y: _session.Redo(); return;
                case Key.A when IsEditingText: _session.SelectAllText(); return;
                case Key.B when IsEditingText: _session.FormatSelection(f => f with { Bold = !f.Bold }, "Bold"); return;
                case Key.I when IsEditingText: _session.FormatSelection(f => f with { Italic = !f.Italic }, "Italic"); return;
                case Key.U when IsEditingText:
                    _session.FormatSelection(f => f with { Underline = f.Underline == UnderlineKind.None ? UnderlineKind.Single : UnderlineKind.None }, "Underline");
                    return;
                case Key.C when IsEditingText: _ = CopyAsync(cut: false); return;
                case Key.X when IsEditingText: _ = CopyAsync(cut: true); return;
                case Key.V when IsEditingText: _ = PasteAsync(); return;
            }
        }
        if (IsEditingText)
        {
            switch (e.Key)
            {
                case Key.Left: _session.MoveCaret(-1, shift, ctrl); return;
                case Key.Right: _session.MoveCaret(+1, shift, ctrl); return;
                case Key.Up: _session.MoveCaretLine(-1, shift); return;
                case Key.Down: _session.MoveCaretLine(+1, shift); return;
                case Key.Home: _session.MoveCaretToLineEdge(end: false, shift); return;
                case Key.End: _session.MoveCaretToLineEdge(end: true, shift); return;
                case Key.Back: _session.Backspace(ctrl); return;
                case Key.Delete: _session.DeleteForward(ctrl); return;
                case Key.Enter: _session.NewParagraph(); return;
                case Key.Tab: _session.TypeText("\t"); return;
                case Key.Escape: _session.Select(_session.SelectedShape); ClearCaret(); return;
            }
        }
        else if (_session.SelectedShape is { } seq)
        {
            var step = (long)(EmuPerPt * (shift ? 10 : 1));
            switch (e.Key)
            {
                case Key.Left: _session.MoveShape(seq, -step, 0); return;
                case Key.Right: _session.MoveShape(seq, step, 0); return;
                case Key.Up: _session.MoveShape(seq, 0, -step); return;
                case Key.Down: _session.MoveShape(seq, 0, step); return;
                case Key.Escape: _session.Select(null); return;
                case Key.Enter when _session.Renderer.StoryOf(seq) is not null:
                    // Enter on a selected text frame starts editing at the end of its text.
                    var b = _session.Document.Shapes[seq].Bounds!.Value;
                    _session.ClickText((b.X + b.Width / 2) / EmuPerPt, (b.Y + b.Height) / EmuPerPt - 1);
                    return;
            }
        }
        e.Handled = false;
    }

    private void ClearCaret()
    {
        // Leaving text editing keeps the frame selected.
        var seq = _session?.SelectedShape;
        _session?.Select(null);
        _session?.Select(seq);
    }

    private async Task CopyAsync(bool cut)
    {
        var text = _session?.SelectedText();
        if (string.IsNullOrEmpty(text) || TopLevel.GetTopLevel(this)?.Clipboard is not { } clip) return;
        await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clip, text);
        if (cut) _session!.DeleteSelection();
    }

    private async Task PasteAsync()
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clip) return;
        var text = await Avalonia.Input.Platform.ClipboardExtensions.TryGetTextAsync(clip);
        if (!string.IsNullOrEmpty(text)) _session?.TypeText(text);
    }
}
