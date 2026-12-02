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
using Avalonia.Layout;
using Avalonia.Media;
using FoliTY.App.Ui;
using static FoliTY.App.Ui.T;

namespace FoliTY.App;

/// <summary>Where people can support FoliTY. Payment is voluntary: every feature works without it.</summary>
public static class Support
{
    /// <summary>The support page, opened in the browser only when someone clicks. Null until the page exists.</summary>
    public const string? Url = null;
}

/// <summary>
/// "FoliTY is free; if it helps you, you can support it." Also shown by a copy built from the public source when someone
/// reaches Word or PowerPoint export or batch conversion, which only the official (free) build contains.
/// </summary>
public sealed class SupportWindow : Window
{
    public SupportWindow(bool featuresMissing = false)
    {
        Kit.AsDialog(this, L("Support FoliTY"), 540, featuresMissing ? 360 : 300);
        var support = Kit.Primary(Support.Url is null ? L("Opening soon") : L("Support FoliTY"), () =>
        {
            if (Support.Url is { } url) _ = Launcher.LaunchUriAsync(new Uri(url));
        });
        support.IsEnabled = Support.Url is not null;
        support.HorizontalAlignment = HorizontalAlignment.Center;
        var mark = Brand.Mark(48);
        mark.HorizontalAlignment = HorizontalAlignment.Center;

        var body = new StackPanel { Margin = new Thickness(32, 28), Spacing = 0 };
        body.Children.Add(mark);
        body.Children.Add(new Border { Height = 16 });
        if (featuresMissing)
        {
            body.Children.Add(Centered(L("Use the official build"), HeadingSize, Kit.Ink, FontWeight.SemiBold));
            body.Children.Add(Centered(L("This copy was built without Word, PowerPoint and batch conversion."), Kit.Body, Kit.Ink2, margin: 6));
            body.Children.Add(new Border { Height = 18 });
        }
        body.Children.Add(Centered(L("FoliTY is free for everyone, including at work."), featuresMissing ? Kit.Body : HeadingSize, Kit.Ink,
            featuresMissing ? FontWeight.Normal : FontWeight.SemiBold));
        body.Children.Add(Centered(L("If it helps you, you can support its development."), Kit.Body, Kit.Ink2, margin: 6));
        body.Children.Add(new Border { Height = 22 });
        body.Children.Add(support);
        Content = body;
    }

    /// <summary>True for the window that explains the missing features (tests).</summary>
    public bool ExplainsMissingFeatures => ((StackPanel)Content!).Children.OfType<TextBlock>().Any(t => t.Text == L("Use the official build"));

    private const double HeadingSize = 17;

    private static TextBlock Centered(string text, double size, IBrush brush, FontWeight weight = FontWeight.Normal, double margin = 0) => new()
    {
        Text = text, FontSize = size, Foreground = brush, FontWeight = weight, TextWrapping = TextWrapping.Wrap,
        TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, margin, 0, 0),
    };
}
