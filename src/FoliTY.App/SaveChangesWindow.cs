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
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FoliTY.App.Ui;
using static FoliTY.App.Ui.T;

namespace FoliTY.App;

public enum SaveChoice { Save, Discard, Cancel }

/// <summary>Asked before unsaved changes would be lost: save, don't save, or go back.</summary>
public sealed class SaveChangesWindow : Window
{
    public SaveChangesWindow(string fileName)
    {
        Kit.AsDialog(this, "FoliTY", 440, 0);
        var save = Kit.Primary(L("Save"), () => Close(SaveChoice.Save), "save");
        var discard = Kit.Secondary(L("Don't save"), () => Close(SaveChoice.Discard));
        var cancel = new Button { Content = L("Cancel"), Classes = { "quiet" } };
        cancel.Click += (_, _) => Close(SaveChoice.Cancel);
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(SaveChoice.Cancel); };
        Opened += (_, _) => save.Focus();
        Content = new StackPanel
        {
            Margin = new Thickness(28, 24), Spacing = 6,
            Children =
            {
                new TextBlock { Text = L("Save your changes?"), FontSize = Kit.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = fileName, Foreground = Kit.Ink2, TextTrimming = TextTrimming.CharacterEllipsis },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 18, 0, 0), Children = { save, discard, cancel } },
            },
        };
    }
}
