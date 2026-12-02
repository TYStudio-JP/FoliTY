/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using SkiaSharp;

namespace FoliTY.Render;

/// <summary>
/// Minimal stand-in for SkiaSharp 4's SKPathBuilder. We stay on SkiaSharp 3.119 because the Avalonia UI framework is
/// built against it; delete this file when moving to SkiaSharp 4 (the call sites already use the 4.x shape).
/// </summary>
internal sealed class SKPathBuilder : IDisposable
{
    private SKPath? _path = new();

    private SKPath P => _path ?? throw new ObjectDisposedException(nameof(SKPathBuilder));

    public SKPathFillType FillType { get => P.FillType; set => P.FillType = value; }
    public void MoveTo(float x, float y) => P.MoveTo(x, y);
    public void LineTo(float x, float y) => P.LineTo(x, y);
    public void CubicTo(float x1, float y1, float x2, float y2, float x, float y) => P.CubicTo(x1, y1, x2, y2, x, y);
    public void ArcTo(float rx, float ry, float xAxisRotate, SKPathArcSize size, SKPathDirection dir, float x, float y) => P.ArcTo(rx, ry, xAxisRotate, size, dir, x, y);
    public void ArcTo(SKRect oval, float startAngle, float sweepAngle, bool forceMoveTo) => P.ArcTo(oval, startAngle, sweepAngle, forceMoveTo);
    public void AddOval(SKRect rect, SKPathDirection dir = SKPathDirection.Clockwise) => P.AddOval(rect, dir);
    public void AddRect(SKRect rect) => P.AddRect(rect);
    public void AddRoundRect(SKRoundRect rect) => P.AddRoundRect(rect);
    public void Close() => P.Close();

    /// <summary>Returns the built path; the builder cannot be used afterwards.</summary>
    public SKPath Detach()
    {
        var p = P;
        _path = null;
        return p;
    }

    public void Dispose() => _path?.Dispose();
}
