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
using Avalonia.Controls.Shapes;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Media;

using FoliTY.Render.Branding;

namespace FoliTY.App.Ui;

/// <summary>
/// The FoliTY mark: a sheet of paper with a folded corner and a vermilion seal (落款), on indigo. The same geometry is
/// drawn here for the screen and in tools/gen/gen_icon.py for the program icon.
/// </summary>
public static class Brand
{
    private const string Sheet = BrandArt.Sheet, Fold = BrandArt.Fold, Lines = BrandArt.Lines;

    public static Control Mark(double size)
    {
        var canvas = new Canvas { Width = 64, Height = 64 };
        canvas.Children.Add(new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(14), Background = Kit.Ai });
        canvas.Children.Add(new Path { Data = Geometry.Parse(Sheet), Fill = Brushes.White });
        canvas.Children.Add(new Path { Data = Geometry.Parse(Fold), Fill = new SolidColorBrush(Color.Parse(BrandArt.FoldColor)) });
        canvas.Children.Add(new Path { Data = Geometry.Parse(Lines), Stroke = new SolidColorBrush(Color.Parse(BrandArt.LineColor)), StrokeThickness = 2.2, StrokeLineCap = PenLineCap.Round });
        var seal = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(1.6), Background = Kit.Shu };
        Canvas.SetLeft(seal, 34.5);
        Canvas.SetTop(seal, 38.5);
        canvas.Children.Add(seal);
        // A logo keeps its shape in right-to-left languages: the seal stays at the lower right.
        return new Viewbox { Width = size, Height = size, Child = canvas, FlowDirection = FlowDirection.LeftToRight };
    }

    /// <summary>
    /// The wordmark, drawn from geometry (tools/gen/gen_wordmark.py): "Foli" in ink, the T in TYStudio orange and the Y in
    /// TYStudio blue. <paramref name="size"/> is the font size it replaces: the capitals are about 0.72 of it high.
    /// </summary>
    public static Control Wordmark(double size)
    {
        var canvas = new Canvas { Width = FoliTY.Render.Branding.Wordmark.Width, Height = FoliTY.Render.Branding.Wordmark.Height };
        canvas.Children.Add(new Path { Data = Geometry.Parse("F0 " + FoliTY.Render.Branding.Wordmark.Foli), Fill = Kit.Ink });
        canvas.Children.Add(new Path { Data = Geometry.Parse(FoliTY.Render.Branding.Wordmark.T), Fill = new SolidColorBrush(Color.Parse(FoliTY.Render.Branding.Wordmark.TyOrange)) });
        canvas.Children.Add(new Path { Data = Geometry.Parse(FoliTY.Render.Branding.Wordmark.Y), Fill = new SolidColorBrush(Color.Parse(FoliTY.Render.Branding.Wordmark.TyBlue)) });
        var height = Math.Round(size * 0.72);
        var box = new Viewbox
        {
            Height = height, Width = height * FoliTY.Render.Branding.Wordmark.Width / FoliTY.Render.Branding.Wordmark.Height, Child = canvas,
            FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        Avalonia.Automation.AutomationProperties.SetName(box, "FoliTY");
        return box;
    }

    private static WindowIcon? _icon;

    /// <summary>The window icon, drawn once with the same geometry.</summary>
    public static WindowIcon WindowIcon()
    {
        return _icon ??= new WindowIcon(new MemoryStream(BrandArt.Png(256)));
    }
}
