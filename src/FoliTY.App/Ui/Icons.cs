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

namespace FoliTY.App.Ui;

/// <summary>FoliTY's own line icons, drawn on a 24-unit grid with 1.6-unit round strokes so they read as one family.</summary>
public static class Icons
{
    private static readonly Dictionary<string, string> Paths = new()
    {
        ["open"] = "M3.5 7.5V17.5A2 2 0 0 0 5.5 19.5H18.5A2 2 0 0 0 20.5 17.5V10A2 2 0 0 0 18.5 8H12L10 5.5H5.5A2 2 0 0 0 3.5 7.5Z",
        ["save"] = "M12 4V14M12 14L8 10M12 14L16 10M5 15.5V17.5A2 2 0 0 0 7 19.5H17A2 2 0 0 0 19 17.5V15.5",
        ["export"] = "M12 14.5V4M12 4L8 8M12 4L16 8M5 13V17.5A2 2 0 0 0 7 19.5H17A2 2 0 0 0 19 17.5V13",
        ["batch"] = "M8.5 4.5H17.5A2 2 0 0 1 19.5 6.5V15.5M6.5 7.5H14.5A2 2 0 0 1 16.5 9.5V17.5A2 2 0 0 1 14.5 19.5H6.5A2 2 0 0 1 4.5 17.5V9.5A2 2 0 0 1 6.5 7.5Z",
        ["undo"] = "M9 6L5 10L9 14M5 10H14.5A4.5 4.5 0 0 1 14.5 19H11",
        ["redo"] = "M15 6L19 10L15 14M19 10H9.5A4.5 4.5 0 0 0 9.5 19H13",
        ["more"] = "M6 12H6.01M12 12H12.01M18 12H18.01",
        ["chevron"] = "M7 10L12 15L17 10",
        ["chevron-up"] = "M7 14L12 9L17 14",
        ["close"] = "M7 7L17 17M17 7L7 17",
        ["minus"] = "M7 12H17",
        ["plus"] = "M12 7V17M7 12H17",
        ["fit"] = "M4.5 9V6.5A2 2 0 0 1 6.5 4.5H9M15 4.5H17.5A2 2 0 0 1 19.5 6.5V9M19.5 15V17.5A2 2 0 0 1 17.5 19.5H15M9 19.5H6.5A2 2 0 0 1 4.5 17.5V15",
        ["check"] = "M5.5 12.5L10 17L18.5 8",
        ["notice"] = "M12 8.5V13M12 16.5H12.01M10.3 4.6L3.4 16.5A2 2 0 0 0 5.1 19.5H18.9A2 2 0 0 0 20.6 16.5L13.7 4.6A2 2 0 0 0 10.3 4.6Z",
        ["mail"] = "M4.5 7.5L12 13L19.5 7.5M5.5 5.5H18.5A2 2 0 0 1 20.5 7.5V16.5A2 2 0 0 1 18.5 18.5H5.5A2 2 0 0 1 3.5 16.5V7.5A2 2 0 0 1 5.5 5.5Z",
        ["globe"] = "M21 12A9 9 0 1 1 3 12A9 9 0 0 1 21 12ZM3.5 9H20.5M3.5 15H20.5M12 3C9.6 5.6 8.6 8.6 8.6 12C8.6 15.4 9.6 18.4 12 21M12 3C14.4 5.6 15.4 8.6 15.4 12C15.4 15.4 14.4 18.4 12 21",
        ["search"] = "M16.5 10.5A6 6 0 1 1 4.5 10.5A6 6 0 0 1 16.5 10.5ZM15 15L20 20",
        ["print"] = "M7 9V4H17V9M7 17H5A2 2 0 0 1 3 15V11A2 2 0 0 1 5 9H19A2 2 0 0 1 21 11V15A2 2 0 0 1 19 17H17M7 14H17V20H7Z",
        ["key"] = "M11.5 12A3.5 3.5 0 1 1 4.5 12A3.5 3.5 0 0 1 11.5 12ZM11.5 12H20M17 12V15M20 12V14.5",
        ["lock"] = "M7.5 11V8.5A4.5 4.5 0 0 1 16.5 8.5V11M6.5 11H17.5A1.5 1.5 0 0 1 19 12.5V18.5A1.5 1.5 0 0 1 17.5 20H6.5A1.5 1.5 0 0 1 5 18.5V12.5A1.5 1.5 0 0 1 6.5 11Z",
        ["page"] = "M7 3.5H13.5L18 8V19A1.5 1.5 0 0 1 16.5 20.5H7A1.5 1.5 0 0 1 5.5 19V5A1.5 1.5 0 0 1 7 3.5ZM13.5 3.5V8H18",
    };

    public static Control Make(string name, double size, IBrush brush) => new Path
    {
        Data = StreamGeometry.Parse(Paths[name]),
        Stroke = brush,
        StrokeThickness = name == "more" ? 2.6 : 1.6,
        StrokeLineCap = PenLineCap.Round,
        StrokeJoin = PenLineJoin.Round,
        Width = size,
        Height = size,
        Stretch = Stretch.None,
        RenderTransform = new ScaleTransform(size / 24, size / 24),
        RenderTransformOrigin = RelativePoint.TopLeft,
        // Right-to-left languages mirror only icons that point along the reading direction (undo, redo).
        FlowDirection = name is "undo" or "redo" ? T.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight : FlowDirection.LeftToRight,
    };
}
