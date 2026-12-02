/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using SkiaSharp;

namespace FoliTY.Render.Branding;

/// <summary>
/// The FoliTY mark: an indigo (藍) tile with a white sheet, its folded corner, and a small vermilion (朱) seal like the
/// 落款 on a finished work. One geometry on a 64-unit grid, used for the screen, the window icon and the program icon.
/// </summary>
public static class BrandArt
{
    public const string Sheet = "M20 12H38L48 22V50A2 2 0 0 1 46 52H20A2 2 0 0 1 18 50V14A2 2 0 0 1 20 12Z";
    public const string Fold = "M38 12V20A2 2 0 0 0 40 22H48Z";
    public const string Lines = "M23.5 29H34.5M23.5 34.5H30.5";
    public const string Tile = "#1D4F7A", FoldColor = "#BCCEE0", LineColor = "#C9D5E2", Seal = "#C8553D";
    public const float TileRadius = 14, SealX = 34.5f, SealY = 38.5f, SealSize = 9, SealRadius = 1.6f;

    /// <summary>The mark as a PNG of <paramref name="px"/> × <paramref name="px"/> pixels.</summary>
    public static byte[] Png(int px)
    {
        using var surface = SKSurface.Create(new SKImageInfo(px, px, SKColorType.Rgba8888, SKAlphaType.Premul));
        var c = surface.Canvas;
        c.Clear(SKColors.Transparent);
        c.Scale(px / 64f);
        using var paint = new SKPaint { IsAntialias = true };
        paint.Color = SKColor.Parse(Tile);
        c.DrawRoundRect(0, 0, 64, 64, TileRadius, TileRadius, paint);
        paint.Color = SKColors.White;
        using (var sheet = SKPath.ParseSvgPathData(Sheet)) c.DrawPath(sheet, paint);
        paint.Color = SKColor.Parse(FoldColor);
        using (var fold = SKPath.ParseSvgPathData(Fold)) c.DrawPath(fold, paint);
        if (px >= 32) // the text lines only blur at small sizes
        {
            using var stroke = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2.2f, StrokeCap = SKStrokeCap.Round, Color = SKColor.Parse(LineColor) };
            using var lines = SKPath.ParseSvgPathData(Lines);
            c.DrawPath(lines, stroke);
        }
        paint.Color = SKColor.Parse(Seal);
        c.DrawRoundRect(SealX, SealY, SealSize, SealSize, SealRadius, SealRadius, paint);
        using var img = surface.Snapshot();
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Writes a Windows .ico with PNG images at the sizes Windows asks for (16 to 256 pixels).</summary>
    public static void WriteIco(string path, params int[] sizes)
    {
        if (sizes.Length == 0) sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
        var images = sizes.Select(Png).ToArray();
        using var w = new BinaryWriter(File.Create(path));
        w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
        var offset = 6 + 16 * sizes.Length;
        for (var i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0); w.Write((ushort)1); w.Write((ushort)32);
            w.Write(images[i].Length); w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var img in images) w.Write(img);
    }
}
