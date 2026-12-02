/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using FoliTY.PubFormat.Geometry;
using FoliTY.PubFormat.Model;
using FoliTY.Render.Fonts;
using FoliTY.Render.Text;
using FoliTY.Render.Wmf;
using System.Globalization;
using SkiaSharp;

namespace FoliTY.Render;

/// <summary>What could not be reproduced exactly, so users (and IT departments) know what to check.</summary>
public sealed class FidelityReport
{
    public List<string> Notes { get; } = [];
    public Dictionary<string, string> FontSubstitutions { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Story id → characters that did not fit in its frames (Publisher would hide them too).</summary>
    public Dictionary<uint, (int Chars, string Preview)> Overflow { get; } = [];
    public HashSet<string> Unsupported { get; } = [];
}

/// <summary>Draws the pages of a <see cref="PubDocument"/> onto Skia canvases. Units on the canvas are points.</summary>
public sealed class PageRenderer
{
    private const float EmuPerPt = 12700f;
    private readonly PubDocument _doc;
    private readonly FontResolver _fonts;
    private readonly Dictionary<uint, (uint StoryId, StoryLayout Layout)> _layoutByFrame = [];
    private readonly Dictionary<int, SKImage?> _bitmaps = [];
    private readonly Dictionary<int, SKPicture?> _metafiles = [];

    public FidelityReport Report { get; } = new();

    /// <summary>Laid-out text of a frame, in the frame's own coordinates (points from its unrotated top-left).</summary>
    public IReadOnlyList<GlyphRun> RunsOf(uint shapeSeq) =>
        _layoutByFrame.TryGetValue(shapeSeq, out var l) && l.Layout.RunsByFrame.TryGetValue(shapeSeq, out var runs) ? runs : [];

    /// <summary>Story shown in a frame (only for frames that take part in text layout).</summary>
    public uint? StoryOf(uint shapeSeq) => _layoutByFrame.TryGetValue(shapeSeq, out var l) ? l.StoryId : null;

    /// <summary>Frames that show a story, in reading order.</summary>
    public IEnumerable<uint> FramesOf(uint storyId) => ChainOf(_doc, storyId).Select(s => s.SeqNum).Where(_layoutByFrame.ContainsKey);

    /// <summary>Converts a page point (points) into the unrotated coordinates of a shape (points from its top-left).</summary>
    public static SKPoint PageToShape(PubShape s, SKPoint page)
    {
        var b = s.Bounds ?? default;
        float w = b.Width / EmuPerPt, h = b.Height / EmuPerPt, cx = b.X / EmuPerPt + w / 2, cy = b.Y / EmuPerPt + h / 2;
        var m = SKMatrix.CreateRotationDegrees(-(float)s.RotationDegrees);
        var p = m.MapPoint(page.X - cx, page.Y - cy);
        return new SKPoint(p.X + w / 2, p.Y + h / 2);
    }

    /// <summary>Converts a point in a shape's unrotated coordinates back to the page.</summary>
    public static SKPoint ShapeToPage(PubShape s, SKPoint local)
    {
        var b = s.Bounds ?? default;
        float w = b.Width / EmuPerPt, h = b.Height / EmuPerPt, cx = b.X / EmuPerPt + w / 2, cy = b.Y / EmuPerPt + h / 2;
        var m = SKMatrix.CreateRotationDegrees((float)s.RotationDegrees);
        var p = m.MapPoint(local.X - w / 2, local.Y - h / 2);
        return new SKPoint(p.X + cx, p.Y + cy);
    }

    public PageRenderer(PubDocument doc, FontResolver? fonts = null)
    {
        _doc = doc;
        _fonts = fonts ?? new FontResolver();
        LayoutAllStories();
        foreach (var w in doc.Warnings) Report.Notes.Add(w);
    }

    public FontResolver Fonts => _fonts;
    public float PageWidthPt => _doc.PageWidth / EmuPerPt;
    public float PageHeightPt => _doc.PageHeight / EmuPerPt;

    /// <summary>The frames of a story in reading order: follow the "next" links from the first frame of each chain.</summary>
    public static List<PubShape> ChainOf(PubDocument doc, uint storyId)
    {
        var frames = doc.Shapes.Values.Where(s => s.TextId == storyId && s.Kind != ShapeKind.Table).ToList();
        var ordered = new List<PubShape>();
        var seen = new HashSet<uint>();
        foreach (var head in frames.Where(f => f.PreviousLinkedShape is null || !doc.Shapes.ContainsKey(f.PreviousLinkedShape.Value)).OrderBy(f => f.ChainIndex))
        {
            for (var s = head; s is not null && seen.Add(s.SeqNum);)
            {
                ordered.Add(s);
                s = s.NextLinkedShape is { } n && doc.Shapes.TryGetValue(n, out var next) && next.TextId == storyId ? next : null;
            }
        }
        // Frames reachable only through a broken chain are appended in their stored order.
        ordered.AddRange(frames.Where(f => !seen.Contains(f.SeqNum)).OrderBy(f => f.ChainIndex));
        return ordered;
    }

    private void LayoutAllStories()
    {
        var engine = new TextLayoutEngine(_fonts);
        foreach (var story in _doc.Stories.Values)
        {
            var chain = ChainOf(_doc, story.Id);
            if (chain.Count == 0) continue;
            var specs = chain.Where(s => s.Bounds is not null).Select(s => FrameOf(s) with { Exclusions = WrapObstacles(s) }).ToList();
            if (specs.Count == 0) continue;
            var layout = engine.Layout(story, specs);
            if (specs.Count == 1 && story.Paragraphs.SelectMany(p => p.Runs).Any(r => !r.Format.SizeSpecified && r.Text.Trim('\r', ' ').Length > 0))
            {
                // No size is stored anywhere for this text: Publisher sizes it to fit its frame ("best fit").
                // Choose the largest size, in half points, at which the whole story fits.
                double lo = 4, hi = Math.Max(4, specs[0].Height);
                StoryLayout? best = null;
                while (hi - lo > 0.25)
                {
                    var mid = (lo + hi) / 2;
                    var trial = engine.Layout(WithSize(story, mid), specs);
                    if (trial.OverflowChars == 0 && FitsWidth(trial, specs[0])) { lo = mid; best = trial; } else hi = mid;
                }
                var size = Math.Floor(lo * 2) / 2;
                layout = best is null ? layout : engine.Layout(WithSize(story, size), specs);
                Report.Notes.Add($"Story {story.Id}: no font size stored; sized to fit its frame at {size:0.#} pt (Publisher's best fit, inferred).");
            }
            else if (layout.OverflowChars > 0 && specs.Count == 1 && IsSingleParagraph(story) && WiderStandIns(story) is { Count: > 0 } standIns)
            {
                // A heading that no longer fits only because a font is missing and its stand-in is wider: the original
                // fitted (templates do not ship with hidden text), so narrow the stand-in until it fits again. At most by
                // 20%: a bigger gap means something else differs (line height, a real overflow), and the text stays hidden.
                var fits = engine.Layout(Narrowed(story, standIns, MinNarrowing), specs);
                if (fits.OverflowChars == 0 && FitsWidth(fits, specs[0]))
                {
                    double lo = MinNarrowing, hi = 1.0;
                    while (hi - lo > 0.005)
                    {
                        var mid = (lo + hi) / 2;
                        var trial = engine.Layout(Narrowed(story, standIns, mid), specs);
                        if (trial.OverflowChars == 0 && FitsWidth(trial, specs[0])) lo = mid; else hi = mid;
                    }
                    var factor = Math.Floor(lo * 100) / 100;
                    layout = engine.Layout(Narrowed(story, standIns, factor), specs);
                    Report.Notes.Add($"Story {story.Id}: {string.Join(", ", standIns)} not installed; the stand-in was narrowed to " +
                        $"{factor:P0} of its width so the text fits its frame as in the original (inferred).");
                }
            }
            foreach (var s in chain) _layoutByFrame[s.SeqNum] = (story.Id, layout);
            if (layout.OverflowChars > 0) Report.Overflow[story.Id] = (layout.OverflowChars, layout.OverflowPreview);
        }
        foreach (var (k, v) in _fonts.Substitutions) Report.FontSubstitutions[k] = v;
        if (_doc.Shapes.Values.Any(s => s.Kind == ShapeKind.Table && s.TextId is not null))
            Report.Unsupported.Add("Tables are drawn with their text in cells; cell borders and cell formatting are not read yet.");
        if (_doc.Stories.Values.SelectMany(s => s.Paragraphs).Any(p => p.Format.DropCapLines > 0))
            Report.Unsupported.Add("Drop caps are shown as ordinary text.");
    }

    /// <summary>
    /// Objects on the same page that sit in front of the frame push its text aside (Publisher's default "square"
    /// wrapping, with each object's own wrap distances). Returned in the frame's coordinates, in points.
    /// Which stored setting turns wrapping off for an object is not known yet; see docs/format-notes.md.
    /// </summary>
    private List<(double X, double Y, double W, double H)> WrapObstacles(PubShape frame)
    {
        var result = new List<(double, double, double, double)>();
        if (frame.Bounds is not { } fb || frame.RotationDegrees != 0) return result;
        var page = _doc.Pages.Concat(_doc.MasterPages.Values).FirstOrDefault(p => p.DrawingOrder.Contains(frame.SeqNum));
        if (page is null) return result;
        var order = page.DrawingOrder;
        var me = order.IndexOf(frame.SeqNum);
        var spec = FrameOf(frame);
        foreach (var seq in order.Skip(me + 1))
        {
            if (!_doc.Shapes.TryGetValue(seq, out var o) || o.Bounds is not { } ob) continue;
            if (o.TextId is { } t && t == frame.TextId) continue; // another frame of the same story
            // Inferred from the samples (unconfirmed): decorative drawn shapes — borders, rules, freeforms, which carry
            // Contents block 0x01 — do not push text aside, while pictures and text frames always do.
            if (o.UnknownBlocks.ContainsKey(0x01) && o.ImageIndex is null && o.TextId is null) continue;
            double dl = Prop(o, 0x0384), dt = Prop(o, 0x0385), dr = Prop(o, 0x0386), db = Prop(o, 0x0387);
            var x = (ob.X - fb.X - dl) / EmuPerPt;
            var y = (ob.Y - fb.Y - dt) / EmuPerPt;
            var w = (ob.Width + dl + dr) / EmuPerPt;
            var h = (ob.Height + dt + db) / EmuPerPt;
            // Only obstacles that actually overlap the text area matter.
            if (x >= spec.X + spec.Width || x + w <= spec.X || y >= spec.Y + spec.Height || y + h <= spec.Y) continue;
            result.Add((x, y, w, h));
        }
        return result;
    }

    private static double Prop(PubShape s, ushort id) => s.RawProperties.TryGetValue(id, out var v) ? v : 114300; // 0.125 in

    private static Story WithSize(Story s, double size) => s with
    {
        Paragraphs = s.Paragraphs.Select(p => p with
        {
            Runs = p.Runs.Select(r => r.Format.SizeSpecified ? r : r with { Format = r.Format with { SizePt = size } }).ToList(),
        }).ToList(),
    };

    private const double MinNarrowing = 0.8;

    private static bool IsSingleParagraph(Story s) => s.Paragraphs.Count(p => p.PlainText.Trim('\r', '\v', ' ', '\t').Length > 0) == 1;

    /// <summary>Fonts of the story that are not installed and whose stand-in does not share their character widths.</summary>
    private HashSet<string> WiderStandIns(Story s)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in s.Paragraphs.SelectMany(p => p.Runs).Where(r => r.Text.Trim().Length > 0))
        {
            var f = _fonts.Resolve(r.Format.FontName, r.Format.Bold, r.Format.Italic);
            if (f.Substituted && !FontResolver.IsMetricCompatible(f.RequestedFamily, f.ActualFamily)) set.Add(r.Format.FontName);
        }
        return set;
    }

    private static Story Narrowed(Story s, HashSet<string> fonts, double factor) => s with
    {
        Paragraphs = s.Paragraphs.Select(p => p with
        {
            Runs = p.Runs.Select(r => fonts.Contains(r.Format.FontName)
                ? r with { Format = r.Format with { ScalePercent = r.Format.ScalePercent * factor } } : r).ToList(),
        }).ToList(),
    };

    /// <summary>True when no single word sticks out of the frame (best fit must not break words apart).</summary>
    private static bool FitsWidth(StoryLayout layout, FrameSpec f) =>
        layout.RunsByFrame[f.ShapeSeq].All(r => r.X + r.Width <= f.X + f.Width + 0.5);

    private static FrameSpec FrameOf(PubShape s)
    {
        var b = s.Bounds!.Value;
        RectEmu area = new(0, 0, b.Width, b.Height);
        if (s.ShapeType is not (1 or 202 or 75 or 0) && ShapeGeometry.Build(s).TextRect is { } tr) area = tr;
        var x = (area.X + s.MarginLeft) / EmuPerPt;
        var y = (area.Y + s.MarginTop) / EmuPerPt;
        var w = (area.Width - s.MarginLeft - s.MarginRight) / EmuPerPt;
        var h = (area.Height - s.MarginTop - s.MarginBottom) / EmuPerPt;
        return new FrameSpec(s.SeqNum, x, y, Math.Max(0, w), Math.Max(0, h), s.Columns, s.ColumnSpacing / EmuPerPt, s.VerticalAlign);
    }

    public void DrawPage(SKCanvas canvas, int pageIndex)
    {
        var page = _doc.Pages[pageIndex];
        using (var white = new SKPaint { Color = SKColors.White })
            canvas.DrawRect(0, 0, PageWidthPt, PageHeightPt, white);
        if (page.MasterSeqNum is { } m && _doc.MasterPages.TryGetValue(m, out var master))
            foreach (var seq in master.DrawingOrder) DrawShape(canvas, seq, pageIndex + 1);
        foreach (var seq in page.DrawingOrder) DrawShape(canvas, seq, pageIndex + 1);
    }

    /// <param name="pageNumber">Shown by page-number fields (numbering from 1; a custom start number is not read).</param>
    private void DrawShape(SKCanvas canvas, uint seq, int pageNumber)
    {
        if (!_doc.Shapes.TryGetValue(seq, out var s) || s.Bounds is not { } b || s.Kind == ShapeKind.Group) return;
        float x = b.X / EmuPerPt, y = b.Y / EmuPerPt, w = b.Width / EmuPerPt, h = b.Height / EmuPerPt;
        var outline = ShapeGeometry.Build(s);
        using var path = ToPath(outline);

        canvas.Save();
        canvas.Translate(x + w / 2, y + h / 2);
        if (s.RotationDegrees != 0) canvas.RotateDegrees((float)s.RotationDegrees);
        canvas.Save();
        canvas.Scale(s.FlipH ? -1 : 1, s.FlipV ? -1 : 1);
        canvas.Translate(-w / 2, -h / 2);

        var hasFill = s.Fill is not null && !outline.NoFill && !outline.IsOpen;
        if (s.Shadow is { } sh && (hasFill || s.ImageIndex is not null))
        {
            using var sp = new SKPaint { Color = ToSk(sh.Color), IsAntialias = true };
            canvas.Save();
            canvas.Translate(sh.OffsetX / EmuPerPt, sh.OffsetY / EmuPerPt);
            canvas.DrawPath(path, sp);
            canvas.Restore();
        }
        if (hasFill) DrawFill(canvas, path, s.Fill!, w, h);
        if (s.ImageIndex is { } img) DrawPicture(canvas, img, w, h, s);
        DrawStrokes(canvas, path, s, outline, w, h);
        canvas.Restore(); // undo flips: text is never mirrored

        if (s.Kind == ShapeKind.Table) DrawTable(canvas, s, w, h, pageNumber);
        else if (_layoutByFrame.TryGetValue(seq, out var lay) && lay.Layout.RunsByFrame.TryGetValue(seq, out var runs))
        {
            canvas.Translate(-w / 2, -h / 2);
            DrawRuns(canvas, runs, pageNumber);
        }
        canvas.Restore();
    }

    private static SKColor ToSk(Rgba c) => new(c.R, c.G, c.B, c.A);

    private static SKPath ToPath(ShapeOutline o)
    {
        using var p = new SKPathBuilder();
        foreach (var c in o.Commands)
        {
            switch (c)
            {
                case MoveTo m: p.MoveTo((float)(m.X / EmuPerPt), (float)(m.Y / EmuPerPt)); break;
                case LineTo l: p.LineTo((float)(l.X / EmuPerPt), (float)(l.Y / EmuPerPt)); break;
                case CubicTo q:
                    p.CubicTo((float)(q.X1 / EmuPerPt), (float)(q.Y1 / EmuPerPt), (float)(q.X2 / EmuPerPt), (float)(q.Y2 / EmuPerPt),
                        (float)(q.X / EmuPerPt), (float)(q.Y / EmuPerPt));
                    break;
                case ArcTo a:
                    p.ArcTo((float)(a.Rx / EmuPerPt), (float)(a.Ry / EmuPerPt), 0, a.LargeArc ? SKPathArcSize.Large : SKPathArcSize.Small,
                        a.Clockwise ? SKPathDirection.Clockwise : SKPathDirection.CounterClockwise, (float)(a.X / EmuPerPt), (float)(a.Y / EmuPerPt));
                    break;
                case EllipseArc e:
                {
                    var r = new SKRect((float)((e.Cx - e.Rx) / EmuPerPt), (float)((e.Cy - e.Ry) / EmuPerPt),
                        (float)((e.Cx + e.Rx) / EmuPerPt), (float)((e.Cy + e.Ry) / EmuPerPt));
                    if (Math.Abs(e.SweepDeg) >= 359.999) p.AddOval(r);
                    else p.ArcTo(r, (float)e.StartDeg, (float)e.SweepDeg, e.StartsNewFigure);
                    break;
                }
                case ClosePath: p.Close(); break;
            }
        }
        return p.Detach();
    }

    private void DrawFill(SKCanvas canvas, SKPath path, Fill fill, float w, float h)
    {
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
        switch (fill)
        {
            case SolidFill sf:
                paint.Color = ToSk(sf.Color);
                canvas.DrawPath(path, paint);
                break;
            case GradientFill gf when gf.Stops.Count >= 2:
            {
                var colors = gf.Stops.Select(st => ToSk(st.Color)).ToArray();
                var pos = gf.Stops.Select(st => (float)st.Position).ToArray();
                if (gf.Radial)
                {
                    paint.Shader = SKShader.CreateRadialGradient(new SKPoint(w / 2, h / 2), Math.Max(w, h) / 2 * 1.414f, colors, pos, SKShaderTileMode.Clamp);
                }
                else
                {
                    // Office measures the angle counter-clockwise from "top to bottom".
                    var rad = gf.AngleDegrees * Math.PI / 180;
                    var dx = (float)Math.Sin(rad) * w / 2;
                    var dy = (float)Math.Cos(rad) * h / 2;
                    paint.Shader = SKShader.CreateLinearGradient(new SKPoint(w / 2 - dx, h / 2 - dy), new SKPoint(w / 2 + dx, h / 2 + dy),
                        colors, pos, SKShaderTileMode.Clamp);
                }
                canvas.DrawPath(path, paint);
                break;
            }
            case ImageFill imf:
                canvas.Save();
                canvas.ClipPath(path, antialias: true);
                DrawPicture(canvas, imf.ImageIndex, w, h, null, imf.Tile);
                canvas.Restore();
                break;
            case PatternFill pf:
                // Two-colour bitmap patterns: approximate by the average of both colours until patterns are decoded.
                paint.Color = new SKColor((byte)((pf.Foreground.R + pf.Background.R) / 2), (byte)((pf.Foreground.G + pf.Background.G) / 2),
                    (byte)((pf.Foreground.B + pf.Background.B) / 2));
                canvas.DrawPath(path, paint);
                Report.Unsupported.Add("Pattern fills are shown as a flat blend of their two colours.");
                break;
        }
    }

    private void DrawPicture(SKCanvas canvas, int index, float w, float h, PubShape? shape, bool tile = false)
    {
        if (!_doc.Images.TryGetValue(index, out var img))
        {
            Report.Notes.Add($"Picture {index} is referenced but missing from the file.");
            return;
        }
        var dest = new SKRect(0, 0, w, h);
        if (img.Format is ImageFormat.Wmf or ImageFormat.Emf)
        {
            if (!_metafiles.TryGetValue(index, out var pic))
            {
                pic = img.Format == ImageFormat.Wmf ? WmfPlayer.Record(img.Data, Report.Unsupported) : null;
                if (img.Format == ImageFormat.Emf) Report.Unsupported.Add("EMF pictures are not drawn yet.");
                _metafiles[index] = pic;
            }
            if (pic is null) return;
            var cull = pic.CullRect;
            canvas.Save();
            canvas.ClipRect(dest);
            canvas.Translate(0, 0);
            canvas.Scale(w / Math.Max(1e-3f, cull.Width), h / Math.Max(1e-3f, cull.Height));
            canvas.Translate(-cull.Left, -cull.Top);
            canvas.DrawPicture(pic);
            canvas.Restore();
            return;
        }
        if (!_bitmaps.TryGetValue(index, out var bmp))
        {
            bmp = SKImage.FromEncodedData(img.Data);
            if (bmp is null) Report.Unsupported.Add($"{img.Format} pictures could not be decoded.");
            _bitmaps[index] = bmp;
        }
        if (bmp is null) return;
        using var paint = new SKPaint { IsAntialias = true };
        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);
        if (tile)
        {
            paint.Shader = bmp.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, sampling);
            canvas.DrawRect(dest, paint);
        }
        else canvas.DrawImage(bmp, new SKRect(0, 0, bmp.Width, bmp.Height), dest, sampling, paint);
    }

    private static void DrawStrokes(SKCanvas canvas, SKPath path, PubShape s, ShapeOutline outline, float w, float h)
    {
        if (outline.NoStroke || s.Strokes.Count == 0) return;
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke };
        if (s.Strokes.Count == 1 && s.Strokes[0] is { } one)
        {
            Configure(paint, one);
            canvas.DrawPath(path, paint);
            return;
        }
        // Box borders (top, right, bottom, left), drawn inside the frame like Publisher's borders.
        var sides = new (Stroke? Stroke, SKPoint A, SKPoint B, SKPoint Inward)[]
        {
            (s.Strokes.ElementAtOrDefault(0), new(0, 0), new(w, 0), new(0, 1)),
            (s.Strokes.ElementAtOrDefault(1), new(w, 0), new(w, h), new(-1, 0)),
            (s.Strokes.ElementAtOrDefault(2), new(w, h), new(0, h), new(0, -1)),
            (s.Strokes.ElementAtOrDefault(3), new(0, h), new(0, 0), new(1, 0)),
        };
        foreach (var (st, a, b, n) in sides)
        {
            if (st is null) continue;
            Configure(paint, st);
            var half = paint.StrokeWidth / 2;
            canvas.DrawLine(a.X + n.X * half, a.Y + n.Y * half, b.X + n.X * half, b.Y + n.Y * half, paint);
        }
    }

    private static void Configure(SKPaint paint, Stroke st)
    {
        paint.Color = ToSk(st.Color);
        paint.StrokeWidth = Math.Max(0.25f, st.Width / EmuPerPt);
        var u = paint.StrokeWidth;
        paint.PathEffect = st.Dash switch
        {
            DashKind.Dash => SKPathEffect.CreateDash([4 * u, 3 * u], 0),
            DashKind.Dot => SKPathEffect.CreateDash([u, 2 * u], 0),
            DashKind.DashDot => SKPathEffect.CreateDash([4 * u, 2 * u, u, 2 * u], 0),
            DashKind.LongDash => SKPathEffect.CreateDash([8 * u, 3 * u], 0),
            _ => null,
        };
    }

    private void DrawRuns(SKCanvas canvas, List<GlyphRun> runs, int pageNumber)
    {
        using var paint = new SKPaint { IsAntialias = true };
        foreach (var run in runs)
        {
            if (run.Invisible || run.Text.Length == 0) continue;
            // The field keeps the placeholder's place in the line; Publisher would lay the line out again.
            var r = run.Field == TextField.PageNumber ? run with { Text = pageNumber.ToString(CultureInfo.InvariantCulture) } : run;
            using var font = new SKFont(r.Font.Typeface, r.SizePt)
            {
                ScaleX = r.ScaleX, Embolden = r.Font.SyntheticBold, SkewX = r.Font.SyntheticItalic ? -0.2f : 0,
                Subpixel = true, Hinting = SKFontHinting.None, LinearMetrics = true, Edging = SKFontEdging.SubpixelAntialias,
            };
            if (r.Shadow)
            {
                paint.Color = new SKColor(128, 128, 128);
                paint.Style = SKPaintStyle.Fill;
                canvas.DrawText(r.Text, r.X + r.SizePt * 0.06f, r.Baseline + r.SizePt * 0.06f, SKTextAlign.Left, font, paint);
            }
            paint.Color = ToSk(r.Color);
            paint.Style = r.Outline ? SKPaintStyle.Stroke : SKPaintStyle.Fill;
            paint.StrokeWidth = r.Outline ? Math.Max(0.3f, r.SizePt / 40) : 0;
            canvas.DrawText(r.Text, r.X, r.Baseline, SKTextAlign.Left, font, paint);
            if (r.Underline != UnderlineKind.None)
            {
                paint.Style = SKPaintStyle.Fill;
                var thick = Math.Max(0.5f, r.SizePt * (r.Underline == UnderlineKind.Thick ? 0.1f : 0.05f));
                var uy = r.Baseline + r.SizePt * 0.12f;
                canvas.DrawRect(r.X, uy, r.Width, thick, paint);
                if (r.Underline == UnderlineKind.Double) canvas.DrawRect(r.X, uy + thick * 2, r.Width, thick, paint);
            }
        }
    }

    private void DrawTable(SKCanvas canvas, PubShape s, float w, float h, int pageNumber)
    {
        canvas.Translate(-w / 2, -h / 2);
        if (s.Table is not { } t || s.TextId is not { } tid || !_doc.Stories.TryGetValue(tid, out var story)) return;
        var colX = new float[t.ColumnWidths.Count + 1];
        for (var i = 0; i < t.ColumnWidths.Count; i++) colX[i + 1] = colX[i] + t.ColumnWidths[i] / EmuPerPt;
        var rowY = new float[t.RowHeights.Count + 1];
        for (var i = 0; i < t.RowHeights.Count; i++) rowY[i + 1] = rowY[i] + t.RowHeights[i] / EmuPerPt;
        var cellTexts = SplitCells(story);
        var engine = new TextLayoutEngine(_fonts);
        var m = 0.04f * 72; // default cell margin, 0.04 in
        for (var i = 0; i < t.Cells.Count && i < cellTexts.Count; i++)
        {
            var c = t.Cells[i];
            // Damaged files can hold any numbers here: skip cells outside the grid or turned inside out.
            if (c.StartColumn < 0 || c.StartRow < 0 || c.StartColumn > c.EndColumn || c.StartRow > c.EndRow
                || c.EndColumn + 1 >= colX.Length || c.EndRow + 1 >= rowY.Length) continue;
            float cx = colX[c.StartColumn], cy = rowY[c.StartRow], cw = colX[c.EndColumn + 1] - cx, ch = rowY[c.EndRow + 1] - cy;
            var layout = engine.Layout(cellTexts[i], [new FrameSpec(0, cx + m, cy + m, cw - 2 * m, ch - 2 * m, 1, 0, VAlign.Top)]);
            DrawRuns(canvas, layout.RunsByFrame[0], pageNumber);
        }
    }

    /// <summary>Cuts a table story into one story per cell, using the cell end offsets from the Quill stream.</summary>
    private static List<Story> SplitCells(Story story)
    {
        var cells = new List<Story>();
        var ends = story.CellEnds;
        var runs = story.Paragraphs.SelectMany(p => p.Runs.Select(r => (Run: r, p.Format))).ToList();
        var pos = 0;
        var cell = new List<Paragraph>();
        var cur = new List<TextRun>();
        var ei = 0;
        foreach (var (run, pf) in runs)
        {
            var text = run.Text;
            var start = 0;
            while (start < text.Length)
            {
                var end = ei < ends.Count ? ends[ei] : int.MaxValue;
                var take = Math.Min(text.Length - start, Math.Max(0, end - pos));
                if (take > 0) cur.Add(run with { Text = text.Substring(start, take) });
                start += take;
                pos += take;
                if (pos >= end && ei < ends.Count)
                {
                    cell.Add(new Paragraph(cur, pf));
                    cells.Add(new Story(0, cell));
                    cell = [];
                    cur = [];
                    ei++;
                }
                if (take == 0 && pos < end) break;
            }
            if (cur.Count > 0 && text.EndsWith('\r')) { cell.Add(new Paragraph(cur, pf)); cur = []; }
        }
        if (cur.Count > 0) cell.Add(new Paragraph(cur, new ParaFormat()));
        if (cell.Count > 0) cells.Add(new Story(0, cell));
        return cells;
    }
}
