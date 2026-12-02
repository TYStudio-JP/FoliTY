/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using System.Buffers.Binary;
using System.Text;
using FoliTY.Render.Fonts;
using SkiaSharp;

namespace FoliTY.Render.Wmf;

/// <summary>
/// Plays a Windows Metafile (MS-WMF) into a Skia picture. Covers the records clip art in Publisher files uses:
/// pens, brushes, fonts, polygons, polylines, rectangles, ellipses, arcs, text, bitmaps, clipping and saved states.
/// Coordinates follow GDI: device = viewportOrg + (logical − windowOrg) × viewportExt / windowExt.
/// The picture's coordinate space is the first window rectangle (or the placeable header's bounds).
/// </summary>
public static class WmfPlayer
{
    private sealed class Pen { public SKColor Color; public float Width; public bool Null; public int Style; }
    private sealed class Brush { public SKColor Color; public bool Null; }
    private sealed class FontObj { public int Height; public int Weight; public bool Italic, Underline; public string Face = ""; public int Escapement; }

    private sealed class State
    {
        public object? Pen, Brush, Font;
        public double WinOrgX, WinOrgY, WinExtX = 1, WinExtY = 1, VpOrgX, VpOrgY, VpExtX = 1, VpExtY = 1;
        public SKPathFillType FillType = SKPathFillType.EvenOdd;
        public SKColor TextColor = SKColors.Black, BkColor = SKColors.White;
        public bool Transparent;
        public int TextAlign;
        public int Rop2 = 13;
        public double CurX, CurY;
        public State Clone() => (State)MemberwiseClone();
    }

    private static readonly FontResolver Fonts = new();

    /// <summary>
    /// Office stores WMF pictures without the 22-byte "placeable" header that .wmf files and OOXML packages normally
    /// carry. Adds one, with the bounds taken from the first window origin/extent, so other programs know the size.
    /// Returns the input unchanged when it already has the header or the bounds cannot be found.
    /// </summary>
    public static byte[] WithPlaceableHeader(byte[] wmf)
    {
        if (wmf.Length >= 22 && BinaryPrimitives.ReadUInt32LittleEndian(wmf) == 0x9AC6CDD7) return wmf;
        if (wmf.Length < 18) return wmf;
        var start = BinaryPrimitives.ReadUInt16LittleEndian(wmf.AsSpan(2)) * 2;
        short ox = 0, oy = 0, ex = 0, ey = 0;
        var found = false;
        foreach (var (fn, p, _) in Records(wmf, start))
        {
            if (fn == 0x020B) { oy = I16(wmf, p); ox = I16(wmf, p + 2); }
            else if (fn == 0x020C) { ey = I16(wmf, p); ex = I16(wmf, p + 2); found = true; break; }
        }
        if (!found || ex == 0 || ey == 0) return wmf;
        var header = new byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(header, 0x9AC6CDD7);
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(6), Math.Min(ox, (short)(ox + ex)));
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(8), Math.Min(oy, (short)(oy + ey)));
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(10), Math.Max(ox, (short)(ox + ex)));
        BinaryPrimitives.WriteInt16LittleEndian(header.AsSpan(12), Math.Max(oy, (short)(oy + ey)));
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), 1440); // logical units per inch
        ushort checksum = 0;
        for (var i = 0; i < 20; i += 2) checksum ^= BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(i));
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(20), checksum);
        return [.. header, .. wmf];
    }

    public static SKPicture? Record(byte[] wmf, ISet<string> unsupported)
    {
        try
        {
            return RecordCore(wmf, unsupported);
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or InvalidOperationException)
        {
            unsupported.Add($"A WMF picture could not be read ({ex.GetType().Name}).");
            return null;
        }
    }

    private static SKPicture? RecordCore(byte[] d, ISet<string> unsupported)
    {
        var off = 0;
        SKRect? frame = null;
        if (d.Length >= 22 && BinaryPrimitives.ReadUInt32LittleEndian(d) == 0x9AC6CDD7)
        {
            short l = I16(d, 6), t = I16(d, 8), r = I16(d, 10), b = I16(d, 12);
            frame = new SKRect(Math.Min(l, r), Math.Min(t, b), Math.Max(l, r), Math.Max(t, b));
            off = 22;
        }
        if (d.Length < off + 18) return null;
        var headerWords = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(off + 2));
        var numObjects = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(off + 10));
        var start = off + headerWords * 2;

        // Pass 1: find the frame from the first SETWINDOWORG / SETWINDOWEXT when there is no placeable header.
        if (frame is null)
        {
            double ox = 0, oy = 0, ex = 0, ey = 0;
            bool haveExt = false;
            foreach (var (fn, p, _) in Records(d, start))
            {
                if (fn == 0x020B) { oy = I16(d, p); ox = I16(d, p + 2); }
                else if (fn == 0x020C) { ey = I16(d, p); ex = I16(d, p + 2); haveExt = true; break; }
            }
            if (!haveExt) return null;
            frame = new SKRect((float)Math.Min(ox, ox + ex), (float)Math.Min(oy, oy + ey), (float)Math.Max(ox, ox + ex), (float)Math.Max(oy, oy + ey));
        }
        var f = frame.Value;
        if (f.Width <= 0 || f.Height <= 0) return null;

        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(f);
        var objects = new object?[Math.Max(1, (int)numObjects)];
        var st = new State
        {
            Pen = new Pen { Color = SKColors.Black, Width = 0 },
            Brush = new Brush { Color = SKColors.White },
            WinOrgX = f.Left, WinOrgY = f.Top, WinExtX = f.Width, WinExtY = f.Height,
            VpOrgX = f.Left, VpOrgY = f.Top, VpExtX = f.Width, VpExtY = f.Height,
        };
        var stack = new Stack<State>();

        float X(double x) => (float)(st.VpOrgX + (x - st.WinOrgX) * st.VpExtX / st.WinExtX);
        float Y(double y) => (float)(st.VpOrgY + (y - st.WinOrgY) * st.VpExtY / st.WinExtY);
        float ScaleX() => (float)Math.Abs(st.VpExtX / st.WinExtX);

        void Store(object o)
        {
            for (var i = 0; i < objects.Length; i++)
                if (objects[i] is null) { objects[i] = o; return; }
            Array.Resize(ref objects, objects.Length + 1);
            objects[^1] = o;
        }

        SKPaint? FillPaint()
        {
            if (st.Rop2 == 11) return null; // R2_NOP
            if (st.Brush is not Brush b || b.Null) return null;
            return new SKPaint { Color = b.Color, IsAntialias = true, Style = SKPaintStyle.Fill };
        }
        SKPaint? StrokePaint()
        {
            if (st.Rop2 == 11) return null;
            if (st.Pen is not Pen p || p.Null) return null;
            var w = p.Width * ScaleX();
            var paint = new SKPaint { Color = p.Color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(w, 0), StrokeJoin = SKStrokeJoin.Round };
            if (p.Style is 1 or 2 or 3 or 4) // dash, dot, dash-dot, dash-dot-dot (cosmetic patterns)
            {
                var u = Math.Max(1f, paint.StrokeWidth) * (w == 0 ? f.Width / 400f : 1);
                paint.PathEffect = p.Style switch
                {
                    1 => SKPathEffect.CreateDash([6 * u, 2 * u], 0),
                    2 => SKPathEffect.CreateDash([u, u], 0),
                    3 => SKPathEffect.CreateDash([6 * u, 2 * u, u, 2 * u], 0),
                    _ => SKPathEffect.CreateDash([6 * u, 2 * u, u, 2 * u, u, 2 * u], 0),
                };
            }
            if (w == 0) paint.StrokeWidth = 0; // cosmetic (hairline) pen
            return paint;
        }
        void FillAndStroke(SKPath path)
        {
            using (var fp = FillPaint()) if (fp is not null) canvas.DrawPath(path, fp);
            using (var sp = StrokePaint()) if (sp is not null) canvas.DrawPath(path, sp);
        }
        void AddPoints(SKPathBuilder path, int p, int n, bool close)
        {
            for (var i = 0; i < n; i++)
            {
                float x = X(I16(d, p + 4 * i)), y = Y(I16(d, p + 4 * i + 2));
                if (i == 0) path.MoveTo(x, y); else path.LineTo(x, y);
            }
            if (close && n > 2) path.Close();
        }
        SKPath Points(int p, int n, bool close)
        {
            using var b = new SKPathBuilder { FillType = st.FillType };
            AddPoints(b, p, n, close);
            return b.Detach();
        }
        SKPath Build(Action<SKPathBuilder> add)
        {
            using var b = new SKPathBuilder { FillType = st.FillType };
            add(b);
            return b.Detach();
        }
        SKRect Rect(int p) // bottom, right, top, left
        {
            float b = Y(I16(d, p)), r = X(I16(d, p + 2)), t = Y(I16(d, p + 4)), l = X(I16(d, p + 6));
            return new SKRect(Math.Min(l, r), Math.Min(t, b), Math.Max(l, r), Math.Max(t, b));
        }

        foreach (var (fn, p, words) in Records(d, start))
        {
            var bytes = words * 2;
            switch (fn)
            {
                case 0x0000: break; // EOF
                case 0x020B: st.WinOrgY = I16(d, p); st.WinOrgX = I16(d, p + 2); break;
                case 0x020C:
                    st.WinExtY = I16(d, p); st.WinExtX = I16(d, p + 2);
                    if (st.WinExtX == 0) st.WinExtX = 1;
                    if (st.WinExtY == 0) st.WinExtY = 1;
                    break;
                case 0x020D: st.VpOrgY = I16(d, p); st.VpOrgX = I16(d, p + 2); break;
                case 0x020E: st.VpExtY = I16(d, p); st.VpExtX = I16(d, p + 2); break;
                case 0x020F: st.WinOrgY += I16(d, p); st.WinOrgX += I16(d, p + 2); break;  // OFFSETWINDOWORG
                case 0x0211: st.VpOrgY += I16(d, p); st.VpOrgX += I16(d, p + 2); break;    // OFFSETVIEWPORTORG
                case 0x0103: break; // SETMAPMODE: the window/viewport pair already defines the mapping we need
                case 0x0106: st.FillType = U16(d, p) == 2 ? SKPathFillType.Winding : SKPathFillType.EvenOdd; break;
                case 0x0104: st.Rop2 = U16(d, p); break;
                case 0x0102: st.Transparent = U16(d, p) == 1; break;
                case 0x0201: st.BkColor = Color(d, p); break;
                case 0x0209: st.TextColor = Color(d, p); break;
                case 0x012E: st.TextAlign = U16(d, p); break;
                case 0x001E: stack.Push(st.Clone()); canvas.Save(); break; // SAVEDC
                case 0x0127: // RESTOREDC (relative, usually -1)
                {
                    var n = I16(d, p);
                    var count = n < 0 ? -n : 1;
                    for (var i = 0; i < count && stack.Count > 0; i++) { st = stack.Pop(); canvas.Restore(); }
                    break;
                }
                case 0x02FA: // CREATEPENINDIRECT: style, width (POINTS), color
                {
                    var style = U16(d, p);
                    Store(new Pen { Style = style & 0x0F, Null = (style & 0x0F) == 5, Width = I16(d, p + 2), Color = Color(d, p + 6) });
                    break;
                }
                case 0x02FC: // CREATEBRUSHINDIRECT: style, color, hatch
                {
                    var style = U16(d, p);
                    if (style == 2) unsupported.Add("Hatched brushes in WMF pictures are drawn as solid colour.");
                    Store(new Brush { Null = style == 1, Color = Color(d, p + 2) });
                    break;
                }
                case 0x0142: // DIBCREATEPATTERNBRUSH
                    unsupported.Add("Pattern brushes in WMF pictures are drawn as mid-grey.");
                    Store(new Brush { Color = new SKColor(128, 128, 128) });
                    break;
                case 0x02FB: // CREATEFONTINDIRECT
                {
                    var face = Encoding.Latin1.GetString(d, p + 18, Math.Max(0, Math.Min(32, bytes - 18)));
                    var z = face.IndexOf('\0');
                    Store(new FontObj
                    {
                        Height = I16(d, p), Escapement = I16(d, p + 4), Weight = I16(d, p + 8),
                        Italic = d[p + 10] != 0, Underline = d[p + 11] != 0, Face = z >= 0 ? face[..z] : face,
                    });
                    break;
                }
                case 0x00F7: case 0x06FF: Store(new object()); break; // palette, region: occupy a slot
                case 0x012D: // SELECTOBJECT
                {
                    var i = U16(d, p);
                    if (i < objects.Length)
                    {
                        switch (objects[i])
                        {
                            case Pen: st.Pen = objects[i]; break;
                            case Brush: st.Brush = objects[i]; break;
                            case FontObj: st.Font = objects[i]; break;
                        }
                    }
                    break;
                }
                case 0x01F0: // DELETEOBJECT
                {
                    var i = U16(d, p);
                    if (i < objects.Length) objects[i] = null;
                    break;
                }
                case 0x0324: { var n = U16(d, p); using var path = Points(p + 2, n, true); FillAndStroke(path); break; }
                case 0x0325:
                {
                    var n = U16(d, p);
                    using var path = Points(p + 2, n, false);
                    using var sp = StrokePaint();
                    if (sp is not null) canvas.DrawPath(path, sp);
                    break;
                }
                case 0x0538: // POLYPOLYGON
                {
                    var polys = U16(d, p);
                    var q = p + 2 + 2 * polys;
                    using var path = Build(b =>
                    {
                        for (var k = 0; k < polys; k++)
                        {
                            var n = U16(d, p + 2 + 2 * k);
                            AddPoints(b, q, n, true);
                            q += 4 * n;
                        }
                    });
                    FillAndStroke(path);
                    break;
                }
                case 0x041B: { var r = Rect(p); using var path = Build(b => b.AddRect(r)); FillAndStroke(path); break; }
                case 0x0418: { var r = Rect(p); using var path = Build(b => b.AddOval(r)); FillAndStroke(path); break; }
                case 0x061C: // ROUNDRECT: height, width, bottom, right, top, left
                {
                    var rh = Math.Abs(I16(d, p) * (float)(st.VpExtY / st.WinExtY)) / 2;
                    var rw = Math.Abs(I16(d, p + 2) * ScaleX()) / 2;
                    var rr = new SKRoundRect(Rect(p + 4), rw, rh);
                    using var path = Build(b => b.AddRoundRect(rr));
                    FillAndStroke(path);
                    break;
                }
                case 0x0817: case 0x081A: case 0x0830: // ARC, PIE, CHORD
                {
                    float ye = Y(I16(d, p)), xe = X(I16(d, p + 2)), ys = Y(I16(d, p + 4)), xs = X(I16(d, p + 6));
                    var r = Rect(p + 8);
                    float cx = r.MidX, cy = r.MidY;
                    var a0 = (float)(Math.Atan2(ys - cy, xs - cx) * 180 / Math.PI);
                    var a1 = (float)(Math.Atan2(ye - cy, xe - cx) * 180 / Math.PI);
                    var sweep = a1 - a0;                // GDI arcs run counter-clockwise on screen
                    while (sweep >= 0) sweep -= 360;
                    using var path = Build(b =>
                    {
                        if (fn == 0x081A) b.MoveTo(cx, cy);
                        b.ArcTo(r, a0, sweep, fn != 0x081A);
                        if (fn != 0x0817) b.Close();
                    });
                    if (fn != 0x0817) FillAndStroke(path);
                    else { using var sp = StrokePaint(); if (sp is not null) canvas.DrawPath(path, sp); }
                    break;
                }
                case 0x0214: st.CurY = I16(d, p); st.CurX = I16(d, p + 2); break; // MOVETO
                case 0x0213: // LINETO
                {
                    double y = I16(d, p), x = I16(d, p + 2);
                    using var sp = StrokePaint();
                    if (sp is not null) canvas.DrawLine(X(st.CurX), Y(st.CurY), X(x), Y(y), sp);
                    st.CurX = x; st.CurY = y;
                    break;
                }
                case 0x0416: canvas.ClipRect(Rect(p)); break; // INTERSECTCLIPRECT
                case 0x0415: canvas.ClipRect(Rect(p), SKClipOperation.Difference); break; // EXCLUDECLIPRECT
                case 0x0521: // TEXTOUT: count, string (padded), y, x
                {
                    var n = U16(d, p);
                    var s = Encoding.Latin1.GetString(d, p + 2, n);
                    var q = p + 2 + ((n + 1) & ~1);
                    DrawText(canvas, st, s, X(I16(d, q + 2)), Y(I16(d, q)), ScaleX(), (float)(st.VpExtY / st.WinExtY));
                    break;
                }
                case 0x0A32: // EXTTEXTOUT: y, x, count, options, [rect], string
                {
                    double y = I16(d, p), x = I16(d, p + 2);
                    var n = U16(d, p + 4);
                    var opts = U16(d, p + 6);
                    var q = p + 8 + ((opts & 0x0006) != 0 ? 8 : 0);
                    if (q + n > p + bytes) n = (ushort)Math.Max(0, p + bytes - q);
                    var s = Encoding.Latin1.GetString(d, q, n);
                    DrawText(canvas, st, s, X(x), Y(y), ScaleX(), (float)(st.VpExtY / st.WinExtY));
                    break;
                }
                case 0x0B41: // DIBSTRETCHBLT: rop, srcH, srcW, ySrc, xSrc, destH, destW, yDst, xDst, DIB
                    DrawDib(canvas, d, p + 20, bytes - 20, X(I16(d, p + 18)), Y(I16(d, p + 16)), I16(d, p + 14) * ScaleX(), I16(d, p + 12) * (float)(st.VpExtY / st.WinExtY));
                    break;
                case 0x0F43: // STRETCHDIB: rop, usage, srcH, srcW, ySrc, xSrc, destH, destW, yDst, xDst, DIB
                    DrawDib(canvas, d, p + 22, bytes - 22, X(I16(d, p + 20)), Y(I16(d, p + 18)), I16(d, p + 16) * ScaleX(), I16(d, p + 14) * (float)(st.VpExtY / st.WinExtY));
                    break;
                case 0x0940: // DIBBITBLT: rop, ySrc, xSrc, height, width, yDest, xDest, DIB
                    DrawDib(canvas, d, p + 16, bytes - 16, X(I16(d, p + 14)), Y(I16(d, p + 12)), I16(d, p + 10) * ScaleX(), I16(d, p + 8) * (float)(st.VpExtY / st.WinExtY));
                    break;
                case 0x0107: case 0x0626: case 0x0234: case 0x0035: case 0x0108: case 0x0231: break; // no visible effect here
                default:
                    unsupported.Add($"WMF record 0x{fn:x4} is not drawn.");
                    break;
            }
        }
        while (stack.Count > 0) { stack.Pop(); canvas.Restore(); }
        return recorder.EndRecording();
    }

    private static void DrawText(SKCanvas canvas, State st, string s, float x, float y, float sx, float sy)
    {
        if (st.Font is not FontObj f || s.Length == 0) return;
        var resolved = Fonts.Resolve(f.Face.Length > 0 ? f.Face : "Arial", f.Weight >= 600, f.Italic);
        var size = Math.Abs(f.Height * sy);
        if (size <= 0) size = 12 * Math.Abs(sy);
        using var font = new SKFont(resolved.Typeface, size) { ScaleX = resolved.ScaleX, Embolden = resolved.SyntheticBold, SkewX = resolved.SyntheticItalic ? -0.2f : 0 };
        using var paint = new SKPaint { Color = st.TextColor, IsAntialias = true };
        font.GetFontMetrics(out var m);
        var width = font.MeasureText(s);
        var align = st.TextAlign;
        if ((align & 0x06) == 6) x -= width / 2; else if ((align & 0x06) == 2) x -= width;
        if ((align & 0x18) == 0) y -= m.Ascent;          // TA_TOP: y is the top of the text
        else if ((align & 0x18) == 8) y -= m.Descent;    // TA_BOTTOM
        canvas.Save();
        if (f.Escapement != 0) canvas.RotateDegrees(-f.Escapement / 10f, x, y);
        canvas.DrawText(s, x, y, SKTextAlign.Left, font, paint);
        canvas.Restore();
    }

    private static void DrawDib(SKCanvas canvas, byte[] d, int p, int len, float x, float y, float w, float h)
    {
        if (len <= 40 || p + len > d.Length) return;
        var dib = d.AsSpan(p, len).ToArray();
        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(dib);
        var bpp = BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14));
        var colors = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(32));
        if (colors == 0 && bpp <= 8) colors = 1u << bpp;
        var bmp = new byte[dib.Length + 14];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2), (uint)bmp.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10), 14 + headerSize + 4 * colors);
        dib.CopyTo(bmp, 14);
        using var img = SKImage.FromEncodedData(bmp);
        if (img is null) return;
        canvas.DrawImage(img, SKRect.Create(Math.Min(x, x + w), Math.Min(y, y + h), Math.Abs(w), Math.Abs(h)), new SKSamplingOptions(SKFilterMode.Linear));
    }

    private static IEnumerable<(int Fn, int Params, int ParamWords)> Records(byte[] d, int start)
    {
        var p = start;
        while (p + 6 <= d.Length)
        {
            var size = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p));
            var fn = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p + 4));
            if (size < 3 || p + (long)size * 2 > d.Length) yield break;
            yield return (fn, p + 6, (int)size - 3);
            if (fn == 0) yield break;
            p += (int)size * 2;
        }
    }

    private static short I16(byte[] d, int p) => p + 2 <= d.Length ? BinaryPrimitives.ReadInt16LittleEndian(d.AsSpan(p)) : (short)0;
    private static ushort U16(byte[] d, int p) => p + 2 <= d.Length ? BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p)) : (ushort)0;
    private static SKColor Color(byte[] d, int p) => p + 3 <= d.Length ? new SKColor(d[p], d[p + 1], d[p + 2]) : SKColors.Black;
}
