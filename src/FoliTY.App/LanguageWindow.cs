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

/// <summary>
/// Choosing the language: every language in its own name (so it can be found without reading the current one), and a
/// search box for typing it in any form — "日本語", "japanese", "ja", "francais". Choosing applies at once.
/// </summary>
public sealed class LanguageWindow : Window
{
    private readonly TextBox _search = new() { MinHeight = 40 };
    private readonly StackPanel _list = new() { Spacing = 2 };
    private readonly List<(Button Row, string? Code)> _rows = [];

    public LanguageWindow()
    {
        Kit.AsDialog(this, L("Language"), 440, 600);
        SizeToContent = SizeToContent.Manual; // the list scrolls
        Height = 600;
        var glass = Icons.Make("search", 18, Kit.Ink3);
        glass.Margin = new Thickness(10, 0, 2, 0);
        _search.InnerLeftContent = glass;
        Avalonia.Automation.AutomationProperties.SetName(_search, L("Language"));
        _search.PlaceholderText = "English · 日本語 · Español · 中文 · العربية …";
        _search.TextChanged += (_, _) => Fill();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _rows.FirstOrDefault(r => r.Row.IsVisible) is { Row: not null } first) { Pick(first.Code); e.Handled = true; }
            else if (e.Key == Key.Down && _rows.FirstOrDefault(r => r.Row.IsVisible).Row is { } row) { row.Focus(); e.Handled = true; }
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };

        var scroller = new ScrollViewer { Content = _list, Margin = new Thickness(0, 12, 0, 0) };
        var panel = new DockPanel { Margin = new Thickness(24, 20, 24, 20) };
        DockPanel.SetDock(_search, Dock.Top);
        panel.Children.Add(_search);
        panel.Children.Add(Kit.CardOf(scroller, 6));
        Content = panel;
        Fill();
        Opened += (_, _) => _search.Focus();
    }

    /// <summary>The rows shown now (tests).</summary>
    public IReadOnlyList<string?> VisibleCodes => _rows.Where(r => r.Row.IsVisible).Select(r => r.Code).ToList();

    public void Search(string text) { _search.Text = text; Fill(); }

    private void Fill()
    {
        _list.Children.Clear();
        _rows.Clear();
        var query = _search.Text;
        if (string.IsNullOrWhiteSpace(query))
        {
            var windows = FromWindows();
            Add(L("Same as Windows"), windows.Native, null, Chosen is null);
            _list.Children.Add(new Border { Height = 1, Background = Kit.Line, Margin = new Thickness(10, 4) });
        }
        foreach (var l in T.Search(query))
            Add(l.Native, l.Native == l.English ? "" : l.English, l.Code, Chosen == l.Code);
        if (_rows.Count == 0)
            _list.Children.Add(new TextBlock { Text = "—", Foreground = Kit.Ink3, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16) });
    }

    private void Add(string name, string detail, string? code, bool current)
    {
        var row = new DockPanel();
        var check = Icons.Make("check", 18, Kit.Ai);
        check.Opacity = current ? 1 : 0;
        check.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(check, Dock.Left);
        row.Children.Add(check);
        var hint = new TextBlock { Text = detail, Foreground = Kit.Ink3, FontSize = Kit.Small, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        DockPanel.SetDock(hint, Dock.Right);
        row.Children.Add(hint);
        // Each name in its own script and direction, whatever the language shown now.
        var lang = code is null ? null : Find(code);
        row.Children.Add(new TextBlock
        {
            Text = name, Foreground = current ? Kit.Ai : Kit.Ink, FontWeight = current ? FontWeight.SemiBold : FontWeight.Normal,
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI, Microsoft JhengHei UI, Malgun Gothic, Yu Gothic UI, Leelawadee UI, Nirmala UI, Noto Sans, Noto Sans CJK JP, Noto Sans Arabic, Noto Sans Hebrew, Noto Sans Thai, Noto Sans Devanagari, sans-serif"),
            FlowDirection = lang?.RightToLeft == true ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var button = new Button
        {
            Content = row, Classes = { "quiet" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 9),
        };
        button.Click += (_, _) => Pick(code);
        _rows.Add((button, code));
        _list.Children.Add(button);
    }

    /// <summary>Shows FoliTY in this language (null: as Windows) and closes.</summary>
    public void Pick(string? code)
    {
        Choose(code);
        Close();
    }
}
