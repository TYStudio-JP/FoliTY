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
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace FoliTY.App.Ui;

/// <summary>
/// FoliTY's look: quiet paper tones, ink for text, indigo (藍) for actions and a touch of vermilion (朱) for the mark.
/// Spacing follows a 4-pixel grid; corners are small; lines are hairlines. Everything the screens use is defined here.
/// </summary>
public static class Kit
{
    public static readonly Color PaperColor = Color.Parse("#F5F3EE");    // 生成り — the desk the pages lie on
    public static readonly Color SurfaceColor = Color.Parse("#FBFAF7");
    public static readonly Color CardColor = Colors.White;
    public static readonly Color LineColor = Color.Parse("#E4E0D7");
    public static readonly Color LineStrongColor = Color.Parse("#D2CDC2");
    public static readonly Color InkColor = Color.Parse("#24272B");      // 墨
    public static readonly Color Ink2Color = Color.Parse("#5D626A");
    public static readonly Color Ink3Color = Color.Parse("#949AA3");
    public static readonly Color AiColor = Color.Parse("#1D4F7A");       // 藍
    public static readonly Color AiHoverColor = Color.Parse("#173F62");
    public static readonly Color AiTintColor = Color.Parse("#E7EEF5");
    public static readonly Color ShuColor = Color.Parse("#C8553D");      // 朱
    public static readonly Color MossColor = Color.Parse("#3E7D57");
    public static readonly Color YamabukiColor = Color.Parse("#B7801A"); // 山吹

    public static readonly IBrush Paper = new SolidColorBrush(PaperColor);
    public static readonly IBrush Surface = new SolidColorBrush(SurfaceColor);
    public static readonly IBrush Card = new SolidColorBrush(CardColor);
    public static readonly IBrush Line = new SolidColorBrush(LineColor);
    public static readonly IBrush LineStrong = new SolidColorBrush(LineStrongColor);
    public static readonly IBrush Ink = new SolidColorBrush(InkColor);
    public static readonly IBrush Ink2 = new SolidColorBrush(Ink2Color);
    public static readonly IBrush Ink3 = new SolidColorBrush(Ink3Color);
    public static readonly IBrush Ai = new SolidColorBrush(AiColor);
    public static readonly IBrush AiHover = new SolidColorBrush(AiHoverColor);
    public static readonly IBrush AiTint = new SolidColorBrush(AiTintColor);
    public static readonly IBrush Shu = new SolidColorBrush(ShuColor);
    public static readonly IBrush Moss = new SolidColorBrush(MossColor);
    public static readonly IBrush Yamabuki = new SolidColorBrush(YamabukiColor);
    public static readonly IBrush Hover = new SolidColorBrush(Color.Parse("#EFECE5"));
    public static readonly IBrush Pressed = new SolidColorBrush(Color.Parse("#E6E2D9"));

    /// <summary>
    /// The interface font for the language shown. Chinese, Japanese and Korean share characters drawn differently in
    /// each, so each gets its own font; scripts Segoe UI lacks (Thai, Devanagari) get the Windows font for them. The
    /// Noto names are for Linux and the test machines.
    /// </summary>
    public static FontFamily Font => new(T.Current.Code switch
    {
        "ja" => "Segoe UI Variable Text, Segoe UI, Yu Gothic UI, Meiryo UI, Noto Sans CJK JP, IPAPGothic, sans-serif",
        "zh-Hans" => "Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI, Noto Sans CJK SC, sans-serif",
        "zh-Hant" => "Segoe UI Variable Text, Segoe UI, Microsoft JhengHei UI, Noto Sans CJK TC, sans-serif",
        "ko" => "Segoe UI Variable Text, Segoe UI, Malgun Gothic, Noto Sans CJK KR, sans-serif",
        "th" => "Segoe UI Variable Text, Leelawadee UI, Segoe UI, Noto Sans Thai, Noto Sans, sans-serif",
        "hi" => "Segoe UI Variable Text, Nirmala UI, Segoe UI, Noto Sans Devanagari, Noto Sans, sans-serif",
        "ar" => "Segoe UI, Noto Sans Arabic, Noto Sans, sans-serif",
        "he" => "Segoe UI, Noto Sans Hebrew, Noto Sans, sans-serif",
        _ => "Segoe UI Variable Text, Segoe UI, Inter, Noto Sans, DejaVu Sans, sans-serif",
    });

    /// <summary>Left to right, or right to left for Arabic and Hebrew.</summary>
    public static FlowDirection Flow => T.RightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public const double Body = 13;
    public const double Small = 12;
    public const double Title = 20;
    public const double Display = 26;

    public static readonly BoxShadows CardShadow = BoxShadows.Parse("0 1 2 0 #14000000, 0 4 16 0 #0F000000");
    public static readonly BoxShadows PageShadow = BoxShadows.Parse("0 1 3 0 #1F000000, 0 8 28 0 #14000000");

    // ------------------------------------------------------------------ styles

    public static Styles Styles()
    {
        static Setter S(AvaloniaProperty p, object? v) => new(p, v);
        var presenter = (Selector? x) => x!.Template().OfType<ContentPresenter>().Name("PART_ContentPresenter");
        var styles = new Styles
        {
            new Style(x => x.OfType<Window>()) { Setters = { S(TemplatedControl.FontFamilyProperty, Font), S(TemplatedControl.FontSizeProperty, Body), S(TemplatedControl.ForegroundProperty, Ink), S(TemplatedControl.BackgroundProperty, Paper) } },
            new Style(x => x.OfType<TextBlock>()) { Setters = { S(TextBlock.FontFamilyProperty, Font) } },

            // Quiet buttons for the top bar and tools: no border, a soft fill on hover.
            new Style(x => x.OfType<Button>().Class("quiet")) { Setters = { S(TemplatedControl.BackgroundProperty, Brushes.Transparent), S(TemplatedControl.BorderThicknessProperty, new Thickness(0)), S(TemplatedControl.ForegroundProperty, Ink), S(TemplatedControl.PaddingProperty, new Thickness(10, 6)), S(TemplatedControl.CornerRadiusProperty, new CornerRadius(6)), S(Layoutable.MinHeightProperty, 32.0), S(Layoutable.VerticalAlignmentProperty, VerticalAlignment.Center) } },
            new Style(x => presenter(x.OfType<Button>().Class("quiet").Class(":pointerover"))) { Setters = { S(ContentPresenter.BackgroundProperty, Hover), S(ContentPresenter.ForegroundProperty, Ink) } },
            new Style(x => presenter(x.OfType<Button>().Class("quiet").Class(":pressed"))) { Setters = { S(ContentPresenter.BackgroundProperty, Pressed) } },
            new Style(x => presenter(x.OfType<Button>().Class("quiet").Class(":disabled"))) { Setters = { S(ContentPresenter.BackgroundProperty, Brushes.Transparent), S(ContentPresenter.ForegroundProperty, Ink3) } },

            // The one main action of a screen.
            new Style(x => x.OfType<Button>().Class("primary")) { Setters = { S(TemplatedControl.BackgroundProperty, Ai), S(TemplatedControl.ForegroundProperty, Brushes.White), S(TemplatedControl.BorderThicknessProperty, new Thickness(0)), S(TemplatedControl.PaddingProperty, new Thickness(20, 9)), S(TemplatedControl.CornerRadiusProperty, new CornerRadius(8)), S(TemplatedControl.FontWeightProperty, FontWeight.SemiBold) } },
            new Style(x => presenter(x.OfType<Button>().Class("primary").Class(":pointerover"))) { Setters = { S(ContentPresenter.BackgroundProperty, AiHover), S(ContentPresenter.ForegroundProperty, Brushes.White) } },
            new Style(x => presenter(x.OfType<Button>().Class("primary").Class(":pressed"))) { Setters = { S(ContentPresenter.BackgroundProperty, AiHover) } },
            new Style(x => presenter(x.OfType<Button>().Class("primary").Class(":disabled"))) { Setters = { S(ContentPresenter.BackgroundProperty, Line), S(ContentPresenter.ForegroundProperty, Ink2) } },

            // Secondary actions: outlined.
            new Style(x => x.OfType<Button>().Class("secondary")) { Setters = { S(TemplatedControl.BackgroundProperty, Card), S(TemplatedControl.ForegroundProperty, Ink), S(TemplatedControl.BorderBrushProperty, LineStrong), S(TemplatedControl.BorderThicknessProperty, new Thickness(1)), S(TemplatedControl.PaddingProperty, new Thickness(16, 8)), S(TemplatedControl.CornerRadiusProperty, new CornerRadius(8)) } },
            new Style(x => presenter(x.OfType<Button>().Class("secondary").Class(":pointerover"))) { Setters = { S(ContentPresenter.BackgroundProperty, Hover), S(ContentPresenter.BorderBrushProperty, LineStrong), S(ContentPresenter.ForegroundProperty, Ink) } },

            // Page list: no default selection blue; the selected page gets an indigo ring instead (see MainWindow).
            new Style(x => x.OfType<ListBoxItem>()) { Setters = { S(TemplatedControl.PaddingProperty, new Thickness(0)), S(TemplatedControl.BackgroundProperty, Brushes.Transparent) } },
            new Style(x => presenter(x.OfType<ListBoxItem>().Class(":selected"))) { Setters = { S(ContentPresenter.BackgroundProperty, Brushes.Transparent) } },
            new Style(x => presenter(x.OfType<ListBoxItem>().Class(":pointerover"))) { Setters = { S(ContentPresenter.BackgroundProperty, Brushes.Transparent) } },
            new Style(x => presenter(x.OfType<ListBoxItem>().Class(":selected").Class(":pointerover"))) { Setters = { S(ContentPresenter.BackgroundProperty, Brushes.Transparent) } },

            new Style(x => x.OfType<TextBox>()) { Setters = { S(TemplatedControl.CornerRadiusProperty, new CornerRadius(8)), S(TemplatedControl.BorderBrushProperty, LineStrong), S(TemplatedControl.PaddingProperty, new Thickness(10, 8)) } },
            new Style(x => x.OfType<ToolTip>()) { Setters = { S(TemplatedControl.FontSizeProperty, Small), S(TemplatedControl.FontFamilyProperty, Font) } },
        };
        // Check boxes, focus rings and selections in 藍 instead of the Windows accent colour.
        foreach (var key in new[] { "SystemAccentColor", "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3" })
            styles.Resources[key] = AiColor;
        foreach (var key in new[] { "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3" })
            styles.Resources[key] = Color.Parse("#3A6A94");
        return styles;
    }

    // ------------------------------------------------------------------ building blocks

    public static TextBlock Text(string text, double size = Body, IBrush? brush = null, FontWeight weight = FontWeight.Normal) => new()
    {
        Text = text, FontSize = size, Foreground = brush ?? Ink, FontWeight = weight, TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A button with an icon and, optionally, a label. The tooltip names the keyboard shortcut if there is one.</summary>
    public static Button Quiet(string icon, string? label, string tip, Action click)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(Icons.Make(icon, 18, Ink));
        if (label is not null) content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = content, Classes = { "quiet" } };
        if (label is null) b.Padding = new Thickness(7);
        ToolTip.SetTip(b, tip);
        // Screen readers read this name; icon-only buttons have no other words.
        Avalonia.Automation.AutomationProperties.SetName(b, label ?? tip);
        b.Click += (_, _) => click();
        return b;
    }

    public static Button Primary(string label, Action click, string? icon = null)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (icon is not null) content.Children.Add(Icons.Make(icon, 18, Brushes.White));
        content.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = content, Classes = { "primary" } };
        b.Click += (_, _) => click();
        return b;
    }

    public static Button Secondary(string label, Action click)
    {
        var b = new Button { Content = label, Classes = { "secondary" } };
        b.Click += (_, _) => click();
        return b;
    }

    public static Border CardOf(Control child, double padding = 20) => new()
    {
        Background = Card, CornerRadius = new CornerRadius(12), BorderBrush = Line, BorderThickness = new Thickness(1),
        BoxShadow = CardShadow, Padding = new Thickness(padding), Child = child,
    };

    public static Border Chip(string text, IBrush fg, IBrush bg) => new()
    {
        Background = bg, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2),
        Child = new TextBlock { Text = text, FontSize = Small, Foreground = fg, FontWeight = FontWeight.SemiBold },
    };

    public static Rectangle VRule() => new() { Width = 1, Height = 20, Fill = Line, Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center };

    /// <summary>A dialog window in the same style: paper background, no resize, centred on its owner.</summary>
    public static void AsDialog(Window w, string title, double width, double height)
    {
        w.Title = title;
        w.Width = width;
        w.CanResize = false;
        w.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        w.Background = Paper;
        w.Icon = Brand.WindowIcon();
        w.FlowDirection = Flow;
        // As tall as the words need (languages differ in length and line height); a window with a list sets its own.
        w.SizeToContent = SizeToContent.Height;
        w.MaxHeight = Math.Max(height, 900);
    }
}
