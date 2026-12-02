/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FoliTY.App.Ui;
using static FoliTY.App.Ui.T;

namespace FoliTY.App;

/// <summary>Version, the promise that nothing leaves the computer, thanks, and the license documents.</summary>
public sealed class AboutWindow : Window
{
    public static string LegalFolder => Path.Combine(AppContext.BaseDirectory, "legal");

    public AboutWindow()
    {
        Kit.AsDialog(this, L("About FoliTY"), 460, 500);
        var version = typeof(AboutWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";
        Button Link(string label, string file)
        {
            var path = Path.Combine(LegalFolder, file);
            var b = new Button { Content = label, Classes = { "quiet" }, Foreground = Kit.Ai, Padding = new Thickness(8, 4), IsEnabled = File.Exists(path), HorizontalAlignment = HorizontalAlignment.Center };
            b.Click += (_, _) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            return b;
        }
        Button SupportLink()
        {
            var b = new Button { Content = L("Support FoliTY"), Classes = { "quiet" }, Foreground = Kit.Ai, Padding = new Thickness(8, 4), HorizontalAlignment = HorizontalAlignment.Center };
            b.Click += (_, _) => new SupportWindow().Show(this);
            return b;
        }
        var mark = Brand.Mark(64);
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        var word = Brand.Wordmark(30);
        word.HorizontalAlignment = HorizontalAlignment.Center;
        Content = new StackPanel
        {
            Margin = new Thickness(32, 32, 32, 24), Spacing = 0,
            Children =
            {
                mark,
                new Border { Height = 14 },
                word,
                new TextBlock { Text = $"{version} · TYStudio", Foreground = Kit.Ink3, FontSize = Kit.Small, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 20) },
                new TextBlock { Text = L("Thank you for choosing FoliTY."), HorizontalAlignment = HorizontalAlignment.Center, Foreground = Kit.Ink },
                new TextBlock { Text = L("Works on this computer only. Nothing is sent anywhere."), HorizontalAlignment = HorizontalAlignment.Center, Foreground = Kit.Ink2, FontSize = Kit.Small, Margin = new Thickness(0, 6, 0, 18), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center },
                SupportLink(),
                Link(L("License agreement"), "EULA.md"),
                Link(L("Open-source notices"), "THIRD-PARTY-NOTICES.txt"),
                Link(L("Source code offer"), "SOURCE-OFFER.txt"),
                new TextBlock
                {
                    // A legal notice: kept in English, like the license documents it sits with.
                    Text = "Microsoft and Microsoft Publisher are trademarks of the Microsoft group of companies. FoliTY is not affiliated with Microsoft.",
                    FontSize = 11, Foreground = Kit.Ink3, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 18, 0, 0),
                },
            },
        };
    }
}
