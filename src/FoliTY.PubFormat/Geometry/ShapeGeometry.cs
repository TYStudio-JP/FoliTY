/* SPDX-License-Identifier: MPL-2.0
 * Copyright © 2026 TYStudio
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 *
 * Parts of this file are derived from libmspub (MPL-2.0),
 * https://github.com/LibreOffice/libmspub — see NOTICE.md.
 */
using FoliTY.PubFormat.Model;

namespace FoliTY.PubFormat.Geometry;

/// <summary>A preset (or file-defined) Office shape: vertices and path segments in a 21600-unit space, driven by formulas.</summary>
/// <param name="Vertices">Flat x,y pairs. Values with bit 31 set refer to formula results.</param>
/// <param name="Segments">Path segment codes (high byte = command, low byte = count).</param>
/// <param name="Calculations">Flat quadruples: flags, arg1, arg2, arg3.</param>
/// <param name="TextRects">Flat quadruples x1,y1,x2,y2 (formula references allowed).</param>
public sealed record PresetShape(string Name, int[] Vertices, int[] Segments, int[] Calculations, int[] DefaultAdjust,
    int[] TextRects, int CoordWidth, int CoordHeight, int AdjustShiftMask);

public abstract record PathCommand;
public sealed record MoveTo(double X, double Y) : PathCommand;
public sealed record LineTo(double X, double Y) : PathCommand;
public sealed record CubicTo(double X1, double Y1, double X2, double Y2, double X, double Y) : PathCommand;
/// <summary>SVG-style elliptical arc to (X, Y).</summary>
public sealed record ArcTo(double Rx, double Ry, bool LargeArc, bool Clockwise, double X, double Y) : PathCommand;
/// <summary>Arc on the ellipse centred at (Cx, Cy) from StartDeg sweeping SweepDeg (screen degrees, clockwise positive).</summary>
public sealed record EllipseArc(double Cx, double Cy, double Rx, double Ry, double StartDeg, double SweepDeg, bool StartsNewFigure) : PathCommand;
public sealed record ClosePath : PathCommand;

/// <summary>Outline of a shape in its own coordinates: (0,0) is the top-left of the unrotated bounds, units are EMU.</summary>
public sealed record ShapeOutline(IReadOnlyList<PathCommand> Commands, bool IsOpen, RectEmu? TextRect, bool NoFill, bool NoStroke);

internal static partial class PresetShapes
{
    private static readonly Dictionary<int, PresetShape?> Cache = [];

    public static PresetShape? Get(int type)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue(type, out var s)) Cache[type] = s = Create(type);
            return s;
        }
    }
}

public static class ShapeGeometry
{
    private const double Kappa = 0.5522847498307936; // control-point ratio for a quarter ellipse

    public static bool IsKnownPreset(int shapeType) => PresetShapes.Get(shapeType) is not null;

    public static ShapeOutline Build(PubShape shape)
    {
        var b = shape.Bounds ?? new RectEmu(0, 0, 0, 0);
        double w = b.Width, h = b.Height;
        PresetShape? preset = null;
        if (shape.Path is { } custom && (shape.ShapeType == 0 || PresetShapes.Get(shape.ShapeType) is null))
            preset = FromCustomPath(custom);
        preset ??= PresetShapes.Get(shape.ShapeType) ?? PresetShapes.Get(1)!;

        var adjust = new List<int>(preset.DefaultAdjust);
        for (var i = 0; i < shape.AdjustValues.Count; i++)
        {
            while (adjust.Count <= i) adjust.Add(0);
            adjust[i] = shape.AdjustValues[i];
        }
        var calc = new Calculator(preset, adjust, w, h);
        double sx = preset.CoordWidth == 0 ? 0 : w / preset.CoordWidth;
        double sy = preset.CoordHeight == 0 ? 0 : h / preset.CoordHeight;
        double X(int v) => sx * calc.Value(v);
        double Y(int v) => sy * calc.Value(v);

        RectEmu? textRect = null;
        if (preset.TextRects.Length >= 4)
        {
            double x1 = X(preset.TextRects[0]), y1 = Y(preset.TextRects[1]), x2 = X(preset.TextRects[2]), y2 = Y(preset.TextRects[3]);
            textRect = new RectEmu((long)Math.Min(x1, x2), (long)Math.Min(y1, y2), (long)Math.Abs(x2 - x1), (long)Math.Abs(y2 - y1));
        }

        var cmds = new List<PathCommand>();
        var v = preset.Vertices;
        var nv = v.Length / 2;
        bool noFill = false, noStroke = false;

        if (preset.Segments.Length == 0)
        {
            // A plain polygon through the vertices (closed), except the line shape which stays open.
            var open = shape.ShapeType == 20 || nv == 2;
            for (var i = 0; i < nv; i++)
            {
                var (px, py) = (X(v[2 * i]), Y(v[2 * i + 1]));
                cmds.Add(i == 0 ? new MoveTo(px, py) : new LineTo(px, py));
            }
            if (!open && nv > 2) cmds.Add(new ClosePath());
            return new ShapeOutline(cmds, open, textRect, false, false);
        }

        var vi = 0;
        (double X, double Y)? last = null;
        var figureOpen = false;
        foreach (var seg in preset.Segments)
        {
            var (op, count) = Decode((ushort)seg);
            switch (op)
            {
                case Op.MoveTo:
                    for (var j = 0; j < count && vi < nv; j++, vi++)
                    {
                        last = (X(v[2 * vi]), Y(v[2 * vi + 1]));
                        cmds.Add(new MoveTo(last.Value.X, last.Value.Y));
                        figureOpen = true;
                    }
                    break;
                case Op.LineTo:
                    for (var j = 0; j < count && vi < nv; j++, vi++)
                    {
                        last = (X(v[2 * vi]), Y(v[2 * vi + 1]));
                        cmds.Add(new LineTo(last.Value.X, last.Value.Y));
                    }
                    break;
                case Op.CurveTo:
                    for (var j = 0; j < count && vi + 2 < nv; j++, vi += 3)
                    {
                        last = (X(v[2 * vi + 4]), Y(v[2 * vi + 5]));
                        cmds.Add(new CubicTo(X(v[2 * vi]), Y(v[2 * vi + 1]), X(v[2 * vi + 2]), Y(v[2 * vi + 3]), last.Value.X, last.Value.Y));
                    }
                    break;
                case Op.QuadrantX:
                case Op.QuadrantY:
                {
                    var firstDirection = true;
                    for (var j = 0; j < count && vi < nv; j++, vi++)
                    {
                        var cur = (X: X(v[2 * vi]), Y: Y(v[2 * vi + 1]));
                        if (last is not { } prev)
                        {
                            cmds.Add(new MoveTo(cur.X, cur.Y));
                            last = cur;
                            figureOpen = true;
                            continue;
                        }
                        // Which corner of the bounding box the quarter ellipse bends towards (libmspub's rule).
                        var horizontalFirst = op == Op.QuadrantX;
                        double dx = cur.X - prev.X, dy = cur.Y - prev.Y;
                        if ((dx < 0 && dy >= 0) || (dx >= 0 && dy < 0))
                        {
                            if (j == 0) firstDirection = true; else if (!firstDirection) horizontalFirst = !horizontalFirst;
                        }
                        else
                        {
                            if (j == 0) firstDirection = false; else if (firstDirection) horizontalFirst = !horizontalFirst;
                        }
                        var corner = horizontalFirst ? (X: cur.X, Y: prev.Y) : (X: prev.X, Y: cur.Y);
                        cmds.Add(new CubicTo(
                            prev.X + (corner.X - prev.X) * Kappa, prev.Y + (corner.Y - prev.Y) * Kappa,
                            cur.X + (corner.X - cur.X) * Kappa, cur.Y + (corner.Y - cur.Y) * Kappa,
                            cur.X, cur.Y));
                        last = cur;
                    }
                    break;
                }
                case Op.ArcTo:
                case Op.Arc:
                case Op.ClockwiseArcTo:
                case Op.ClockwiseArc:
                {
                    var to = op is Op.ArcTo or Op.ClockwiseArcTo;
                    var clockwise = op is Op.ClockwiseArcTo or Op.ClockwiseArc;
                    for (var j = 0; j < count && vi + 3 < nv; j++, vi += 4)
                    {
                        double b1x = X(v[2 * vi]), b1y = Y(v[2 * vi + 1]), b2x = X(v[2 * vi + 2]), b2y = Y(v[2 * vi + 3]);
                        double rx = Math.Abs(b1x - b2x) / 2, ry = Math.Abs(b1y - b2y) / 2, cx = (b1x + b2x) / 2, cy = (b1y + b2y) / 2;
                        var (stx, sty) = RayEllipse(X(v[2 * vi + 4]), Y(v[2 * vi + 5]), rx, ry, cx, cy);
                        var (enx, eny) = RayEllipse(X(v[2 * vi + 6]), Y(v[2 * vi + 7]), rx, ry, cx, cy);
                        if (to && figureOpen) cmds.Add(new LineTo(stx, sty));
                        else { cmds.Add(new MoveTo(stx, sty)); figureOpen = true; }
                        // Angles measured in the usual maths sense (y up), as libmspub does.
                        var a0 = Math.Atan2(cy - sty, stx - cx);
                        var a1 = Math.Atan2(cy - eny, enx - cx);
                        var diff = clockwise ? Mod(a0 - a1, 2 * Math.PI) : Mod(a1 - a0, 2 * Math.PI);
                        cmds.Add(new ArcTo(rx, ry, diff >= Math.PI, clockwise, enx, eny));
                        last = (enx, eny);
                    }
                    break;
                }
                case Op.AngleEllipse:
                    for (var j = 0; j < count && vi + 2 < nv; j++, vi += 3)
                    {
                        double cx = X(v[2 * vi]), cy = Y(v[2 * vi + 1]);
                        double rx = sx * calc.Value(v[2 * vi + 2]), ry = sy * calc.Value(v[2 * vi + 3]);
                        double start = calc.Value(v[2 * vi + 4]), sweep = calc.Value(v[2 * vi + 5]);
                        // Office angles run counter-clockwise; on a y-down canvas that is negative.
                        cmds.Add(new EllipseArc(cx, cy, rx, ry, -start, -sweep, !figureOpen));
                        figureOpen = true;
                        var endRad = -(start + sweep) * Math.PI / 180;
                        last = (cx + rx * Math.Cos(endRad), cy + ry * Math.Sin(endRad));
                    }
                    break;
                case Op.Close:
                    cmds.Add(new ClosePath());
                    figureOpen = false;
                    break;
                case Op.End:
                    figureOpen = false;
                    break;
                case Op.NoFill:
                    noFill = true;
                    break;
                case Op.NoStroke:
                    noStroke = true;
                    break;
            }
        }
        return new ShapeOutline(cmds, false, textRect, noFill, noStroke);
    }

    private enum Op { MoveTo, LineTo, CurveTo, QuadrantX, QuadrantY, ArcTo, Arc, ClockwiseArcTo, ClockwiseArc, AngleEllipse, Close, End, NoFill, NoStroke }

    private static (Op, int) Decode(ushort s) => (s >> 8) switch
    {
        0xAA => (Op.NoFill, 0),
        0xAB => (Op.NoStroke, 0),
        0xAD or 0xB3 or 0x20 or 0xAF => (Op.CurveTo, s & 0xFF),
        0xA2 => (Op.AngleEllipse, (s & 0xFF) / 3),
        0xA3 => (Op.ArcTo, (s & 0xFF) / 4),
        0xA4 => (Op.Arc, (s & 0xFF) / 4),
        0xA5 => (Op.ClockwiseArcTo, (s & 0xFF) / 4),
        0xA6 => (Op.ClockwiseArc, (s & 0xFF) / 4),
        0xA7 => (Op.QuadrantX, s & 0xFF),
        0xA8 => (Op.QuadrantY, s & 0xFF),
        0xAC or 0xAE or 0x00 => (Op.LineTo, s & 0xFF),
        0x40 => (Op.MoveTo, Math.Max(1, s & 0xFF)),
        0x60 => (Op.Close, 0),
        0x80 => (Op.End, 0),
        _ => (Op.MoveTo, 1),
    };

    private static double Mod(double x, double m) { x %= m; return x < 0 ? x + m : x; }

    /// <summary>Point where the ray from the ellipse centre through (x, y) meets the ellipse.</summary>
    private static (double, double) RayEllipse(double x0, double y0, double rx, double ry, double cx, double cy)
    {
        double x = x0 - cx, y = y0 - cy, xo, yo;
        if (x != 0 && y != 0)
        {
            xo = rx * ry / Math.Sqrt(ry * ry + rx * rx * (y / x) * (y / x));
            if (x < 0) xo = -xo;
            yo = xo * y / x;
        }
        else if (y != 0) { xo = 0; yo = y > 0 ? ry : -ry; }
        else if (x != 0) { yo = 0; xo = x > 0 ? rx : -rx; }
        else { xo = yo = 0; }
        return (xo + cx, yo + cy);
    }

    private static PresetShape FromCustomPath(CustomPath p)
    {
        var verts = new int[p.Vertices.Count * 2];
        for (var i = 0; i < p.Vertices.Count; i++)
        {
            verts[2 * i] = (int)p.Vertices[i].X;
            verts[2 * i + 1] = (int)p.Vertices[i].Y;
        }
        var segs = p.Segments.Select(s => (int)s).ToArray();
        return new PresetShape("CUSTOM", verts, segs, [], [], [], (int)Math.Max(1, p.GeoWidth), (int)Math.Max(1, p.GeoHeight), 0);
    }

    /// <summary>Evaluates the formula table of a preset shape (MS-ODRAW "SG" formulas).</summary>
    private sealed class Calculator(PresetShape s, List<int> adjust, double width, double height)
    {
        private readonly double?[] _cache = new double?[s.Calculations.Length / 4];
        private readonly bool[] _active = new bool[s.Calculations.Length / 4];

        /// <summary>A vertex coordinate: literal, or (bit 31 set) the result of a formula.</summary>
        public double Value(int raw) => (raw & unchecked((int)0x80000000)) != 0 ? Formula(raw & 0x7FFFFFFF) : raw;

        private double Special(int arg)
        {
            if (arg is >= 327 and <= 336)
            {
                var i = arg - 327;
                if (i >= adjust.Count) return 0;
                return ((s.AdjustShiftMask >> i) & 1) != 0 ? adjust[i] >> 16 : adjust[i];
            }
            if (arg == 0x600) return height != 0 ? width / height : 0;
            if ((arg & 0x400) != 0) return Formula(arg & 0xFF);
            return arg switch { 322 => s.CoordWidth, 323 => s.CoordHeight, _ => 0 };
        }

        private double Formula(int index)
        {
            if (index < 0 || index >= _cache.Length) return 0;
            if (_cache[index] is { } done) return done;
            if (_active[index]) return 0; // recursion is not allowed
            _active[index] = true;
            var f = s.Calculations[4 * index];
            double a = (f & 0x2000) != 0 ? Special(s.Calculations[4 * index + 1]) : s.Calculations[4 * index + 1];
            double b = (f & 0x4000) != 0 ? Special(s.Calculations[4 * index + 2]) : s.Calculations[4 * index + 2];
            double c = (f & 0x8000) != 0 ? Special(s.Calculations[4 * index + 3]) : s.Calculations[4 * index + 3];
            _active[index] = false;
            const double Deg = Math.PI / 180;
            var r = (f & 0xFF) switch
            {
                0 or 14 => a + b - c,
                1 => a * b / (c == 0 ? 1 : c),
                2 => (a + b) / 2,
                3 => Math.Abs(a),
                4 => Math.Min(a, b),
                5 => Math.Max(a, b),
                6 => a != 0 ? b : c,
                7 => Math.Sqrt(a * b * c),
                8 => Math.Atan2(b, a) / Deg,
                9 => a * Math.Sin(b * Deg),
                10 => a * Math.Cos(b * Deg),
                11 => a * Math.Cos(Math.Atan2(c, b)),
                12 => a * Math.Sin(Math.Atan2(c, b)),
                13 => Math.Sqrt(a),
                15 => b == 0 ? 0 : c * Math.Sqrt(1 - (a / b) * (a / b)),
                16 => a * Math.Tan(b),
                0x80 => Math.Sqrt(c * c - a * a),
                0x81 => Math.Cos(c * Deg) * (a - 10800) + Math.Sin(c * Deg) * (b - 10800) + 10800,
                0x82 => -(Math.Sin(c * Deg) * (a - 10800) - Math.Cos(c * Deg) * (b - 10800)) + 10800,
                _ => 0,
            };
            if (double.IsNaN(r) || double.IsInfinity(r)) r = 0;
            _cache[index] = r;
            return r;
        }
    }
}
