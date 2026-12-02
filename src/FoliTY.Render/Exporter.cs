/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using FoliTY.PubFormat.Model;
using SkiaSharp;

namespace FoliTY.Render;

/// <summary>Writes rendered pages to PNG files or a single PDF.</summary>
public static class Exporter
{
    public static IReadOnlyList<string> ToPng(PubDocument doc, string outDir, string baseName, float dpi = 150, PageRenderer? renderer = null)
    {
        renderer ??= new PageRenderer(doc);
        Directory.CreateDirectory(outDir);
        var files = new List<string>();
        var scale = dpi / 72f;
        for (var i = 0; i < doc.Pages.Count; i++)
        {
            var w = (int)Math.Ceiling(renderer.PageWidthPt * scale);
            var h = (int)Math.Ceiling(renderer.PageHeightPt * scale);
            using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.White);
            canvas.Scale(scale);
            renderer.DrawPage(canvas, i);
            using var image = surface.Snapshot();
            using var data = image.Encode(SKEncodedImageFormat.Png, 100);
            var path = Path.Combine(outDir, $"{baseName}-p{i + 1}.png");
            using var fs = File.Create(path);
            data.SaveTo(fs);
            files.Add(path);
        }
        return files;
    }

    public static void ToPdf(PubDocument doc, string path, PageRenderer? renderer = null)
    {
        renderer ??= new PageRenderer(doc);
        using var fs = File.Create(path);
        using var pdf = SKDocument.CreatePdf(fs);
        for (var i = 0; i < doc.Pages.Count; i++)
        {
            var canvas = pdf.BeginPage(renderer.PageWidthPt, renderer.PageHeightPt);
            renderer.DrawPage(canvas, i);
            pdf.EndPage();
        }
        pdf.Close();
    }
}
