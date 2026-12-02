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
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using FoliTY.App.Ui;
using FoliTY.Editor.Editing;
using FoliTY.Editor.Format;
using FoliTY.Render;
using SkiaSharp;
using static FoliTY.App.Ui.T;

namespace FoliTY.App;

/// <summary>
/// The main window. Without a document it is a quiet start screen (open, drop, recent files). With one: a slim top
/// bar, the pages on the left, the page in the middle, and a status line that says at a glance how faithfully the
/// file is shown. Tools appear only when they apply (the text bar only while editing text).
/// </summary>
public sealed class MainWindow : Window
{
    private readonly PageView _view = new() { HorizontalAlignment = HorizontalAlignment.Center };
    internal PageView View => _view;
    private readonly ListBox _pages = new() { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(12, 16) };
    private readonly ContentControl _main = new();
    private readonly Grid _workspace = new() { ColumnDefinitions = new ColumnDefinitions("164,*") };
    private readonly ScrollViewer _canvas;
    // The parts with words are built by BuildChrome, again whenever the language changes.
    private TextBlock _fileName = null!, _pageLabel = null!, _zoomLabel = null!;
    private Border _unsaved = null!, _textBar = null!, _statusBar = null!;
    private Button _fidelity = null!, _undo = null!, _redo = null!, _save = null!, _export = null!, _batch = null!;
    private Control[] _documentTools = [];
    private EditorSession? _session;

    public MainWindow()
    {
        Title = "FoliTY";
        Width = 1240;
        Height = 860;
        MinWidth = 760;
        MinHeight = 520;
        Icon = Brand.WindowIcon();
        Background = Kit.Paper;

        // ------------------------------------------------------------ workspace (no words; kept across languages)
        _pages.SelectionChanged += (_, _) =>
        {
            MarkSelectedThumbnail();
            if (_session is null || _pages.SelectedIndex < 0 || _pages.SelectedIndex == _session.PageIndex) return;
            _session.PageIndex = _pages.SelectedIndex;
            _session.Select(null);
            _view.Refresh();
            UpdateStatus();
        };
        var rail = new Border { Background = Kit.Surface, BorderBrush = Kit.Line, BorderThickness = new Thickness(0, 0, 1, 0), Child = new ScrollViewer { Content = _pages } };
        _canvas = new ScrollViewer
        {
            Content = _view, Background = Kit.Paper,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            // The page is the document, not the interface: never mirrored, also when the interface is right to left.
            FlowDirection = FlowDirection.LeftToRight,
        };
        _workspace.Children.Add(rail);
        var stage = new Grid { Children = { _canvas, BuildFindBar() } };
        Grid.SetColumn(stage, 1);
        _workspace.Children.Add(stage);

        BuildChrome();

        // ------------------------------------------------------------ drop a file anywhere to open it
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            var ok = DroppedFile(e) is not null;
            e.DragEffects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            _dropHint.IsVisible = ok;
        });
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => _dropHint.IsVisible = false);
        AddHandler(DragDrop.DropEvent, (_, e) => { _dropHint.IsVisible = false; if (DroppedFile(e) is { } f) _ = OpenFileAsync(f); });

        KeyDown += (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
            if (e.Key == Key.S) { _ = SaveAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift)); e.Handled = true; }
            else if (e.Key == Key.O) { _ = OpenAsync(); e.Handled = true; }
            else if (e.Key == Key.P && _session is not null) { _ = PrintAsync(); e.Handled = true; }
            else if (_session is not null && e.Key is Key.OemPlus or Key.Add) { SetZoom(_view.Zoom * 1.25); e.Handled = true; }
            else if (_session is not null && e.Key is Key.OemMinus or Key.Subtract) { SetZoom(_view.Zoom / 1.25); e.Handled = true; }
            else if (_session is not null && e.Key is Key.D0 or Key.NumPad0) { FitWidth(); e.Handled = true; }
            else if (_session is not null && e.Key == Key.F) { OpenFind(); e.Handled = true; }
        };
        // Ctrl + mouse wheel zooms, as in other programs.
        _canvas.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (_session is null || !e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
            SetZoom(_view.Zoom * (e.Delta.Y > 0 ? 1.1 : 1 / 1.1));
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        // Never lose unsaved work by closing the window.
        Closing += async (_, e) =>
        {
            if (_leaving || _session is not { IsDirty: true }) return;
            e.Cancel = true;
            if (await ReadyToLeaveAsync()) { _leaving = true; Close(); }
        };
        T.Changed += Relocalize;
        Closed += (_, _) => T.Changed -= Relocalize;
        ShowWelcome();
        UpdateStatus();
    }

    // ------------------------------------------------------------------ find

    private readonly TextBox _findBox = new() { MinWidth = 220, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(4, 6) };
    private readonly TextBlock _findCount = new() { MinWidth = 44, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Foreground = Kit.Ink3, FontSize = Kit.Small, FlowDirection = FlowDirection.LeftToRight };
    private Border _findBar = null!;
    private Button _findPrev = null!, _findNext = null!, _findClose = null!;
    private IReadOnlyList<(uint Frame, uint StoryId, int Start, int Length)> _found = [];
    private int _foundIndex = -1;

    /// <summary>A small card over the page: type to find, Enter for the next match, Shift+Enter for the previous one, Esc
    /// to close. Each match is selected in its frame, on its page, and the frame glows.</summary>
    private Control BuildFindBar()
    {
        _findPrev = Kit.Quiet("chevron-up", null, "", () => StepFind(-1));
        _findNext = Kit.Quiet("chevron", null, "", () => StepFind(1));
        _findClose = Kit.Quiet("close", null, "", CloseFind);
        _findBox.TextChanged += (_, _) => RunFind();
        _findBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { StepFind(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1); e.Handled = true; }
            else if (e.Key == Key.Escape) { CloseFind(); e.Handled = true; }
        };
        _findBar = new Border
        {
            IsVisible = false, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 14, 22, 0),
            Background = Kit.Card, BorderBrush = Kit.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 2, 4, 2),
            BoxShadow = Kit.CardShadow,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 2,
                Children = { Icons.Make("search", 16, Kit.Ink3), _findBox, _findCount, _findPrev, _findNext, _findClose },
            },
        };
        LocalizeFind();
        return _findBar;
    }

    private void LocalizeFind()
    {
        _findBox.Watermark = L("Find");
        Avalonia.Automation.AutomationProperties.SetName(_findBox, L("Find"));
        foreach (var (b, tip) in new[] { (_findPrev, $"{L("Find")} (Shift+Enter)"), (_findNext, $"{L("Find")} (Enter)"), (_findClose, $"{L("Cancel")} (Esc)") })
        {
            ToolTip.SetTip(b, tip);
            Avalonia.Automation.AutomationProperties.SetName(b, tip);
        }
    }

    public void OpenFind()
    {
        if (_session is null) return;
        _findBar.IsVisible = true;
        if (_session.SelectedText() is { Length: > 0 and < 80 } selected && !selected.Contains('\r')) _findBox.Text = selected;
        _findBox.Focus();
        _findBox.SelectAll();
    }

    private void CloseFind()
    {
        _findBar.IsVisible = false;
        _view.Highlighted = [];
        _view.Focus();
    }

    private void RunFind()
    {
        _found = _session?.Find(_findBox.Text ?? "") ?? [];
        _foundIndex = -1;
        if (_found.Count > 0)
        {
            // Start from the page being shown, so typing does not jump away from where the person is reading.
            var here = _session!.PageIndex;
            _foundIndex = Math.Max(0, _found.ToList().FindIndex(f => _session.Document.Pages.Skip(here).Any(p => p.DrawingOrder.Contains(f.Frame))));
            ShowMatch();
        }
        else _view.Highlighted = [];
        UpdateFindCount();
    }

    /// <summary>Goes to the next (+1) or previous (-1) match, wrapping around.</summary>
    public void StepFind(int step)
    {
        if (_found.Count == 0) return;
        _foundIndex = ((_foundIndex + step) % _found.Count + _found.Count) % _found.Count;
        ShowMatch();
        UpdateFindCount();
    }

    private void ShowMatch()
    {
        var (frame, story, start, length) = _found[_foundIndex];
        ShowFrames([frame]);
        _session!.SelectText(frame, story, start, length);
        _view.Refresh();
    }

    private void UpdateFindCount()
    {
        var empty = string.IsNullOrEmpty(_findBox.Text);
        _findCount.Text = empty ? "" : $"{(_found.Count == 0 ? 0 : _foundIndex + 1)} / {_found.Count}";
        _findCount.Foreground = !empty && _found.Count == 0 ? Kit.Shu : Kit.Ink3;
        _findPrev.IsEnabled = _findNext.IsEnabled = _found.Count > 1;
    }

    /// <summary>The find box (tests).</summary>
    internal TextBox FindBox => _findBox;
    internal string FindCount => _findCount.Text ?? "";

    /// <summary>A new language: rebuild the words, keep the document, its edits and the page shown.</summary>
    private void Relocalize()
    {
        LocalizeFind();
        BuildChrome();
        if (_session is null) ShowWelcome();
        else { _main.Content = _workspace; _statusBar.IsVisible = true; }
        UpdateStatus();
    }

    private void BuildChrome()
    {
        (_main.Parent as Panel)?.Children.Remove(_main);
        FlowDirection = Kit.Flow;
        _fileName = new() { FontSize = Kit.Body, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 380 };
        // Numbers like "1 / 4" read left to right in every language, also inside a right-to-left interface.
        _pageLabel = new() { Foreground = Kit.Ink2, FontSize = Kit.Small, VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
        _zoomLabel = new() { FlowDirection = FlowDirection.LeftToRight, Foreground = Kit.Ink2, FontSize = Kit.Small, VerticalAlignment = VerticalAlignment.Center, MinWidth = 40, TextAlignment = TextAlignment.Center };

        // ------------------------------------------------------------ top bar
        _undo = Kit.Quiet("undo", null, $"{L("Undo")} (Ctrl+Z)", () => { _session?.Undo(); _view.Focus(); });
        _redo = Kit.Quiet("redo", null, $"{L("Redo")} (Ctrl+Y)", () => { _session?.Redo(); _view.Focus(); });
        var open = Kit.Quiet("open", L("Open"), $"{L("Open a file")} (Ctrl+O)", () => _ = OpenAsync());
        _save = Kit.Quiet("save", L("Save"), $"{L("Save")} (Ctrl+S)", () => _ = SaveAsync(false));
        _export = Kit.Quiet("export", L("Export"), L("Export"), () => { });
        ((StackPanel)_export.Content!).Children.Add(Icons.Make("chevron", 14, Kit.Ink2));
        _export.Flyout = ExportMenu();
        _batch = Kit.Quiet("batch", L("Batch convert"), L("Batch convert"), OpenBatch);
        // The globe is understood in every language, so anyone can find their own even in a language they cannot read.
        var language = Kit.Quiet("globe", null, $"{L("Language")} · {T.Current.Native}", ShowLanguages);
        var more = Kit.Quiet("more", null, L("More"), () => { });
        more.Flyout = MoreMenu();
        _unsaved = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = Kit.Shu, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        ToolTip.SetTip(_unsaved, L("Unsaved"));

        var brand = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { Brand.Mark(26), Brand.Wordmark(20) } };
        brand.FlowDirection = FlowDirection.LeftToRight; // the name is written left to right in every language
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { _fileName, _unsaved } };
        var docRule = Kit.VRule();
        var titleRule = Kit.VRule();
        var print = Kit.Quiet("print", null, $"{L("Print")} (Ctrl+P)", () => _ = PrintAsync());
        var find = Kit.Quiet("search", null, $"{L("Find")} (Ctrl+F)", OpenFind);
        _documentTools = [_undo, _redo, docRule, find, open, _save, print, _export, titleRule];
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { _undo, _redo, docRule, find, open, _save, print, _export, _batch, Kit.VRule(), language, more } };
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), Margin = new Thickness(18, 0, 10, 0), Height = 56 };
        top.Children.Add(brand);
        titleRule.Margin = new Thickness(16, 0);
        Grid.SetColumn(titleRule, 1);
        top.Children.Add(titleRule);
        Grid.SetColumn(title, 2);
        top.Children.Add(title);
        Grid.SetColumn(actions, 3);
        top.Children.Add(actions);
        var topBar = new Border { Background = Kit.Card, BorderBrush = Kit.Line, BorderThickness = new Thickness(0, 0, 0, 1), Child = top };

        // ------------------------------------------------------------ text bar (only while editing text)
        Button Tool(string text, string tip, Action click, FontWeight weight = FontWeight.Normal, FontStyle style = FontStyle.Normal)
        {
            var b = new Button { Content = new TextBlock { Text = text, FontWeight = weight, FontStyle = style, FontSize = 14 }, Classes = { "quiet" }, MinWidth = 34 };
            ToolTip.SetTip(b, tip);
            b.Click += (_, _) => click();
            return b;
        }
        _textBar = new Border
        {
            Background = Kit.Surface, BorderBrush = Kit.Line, BorderThickness = new Thickness(0, 0, 0, 1), IsVisible = false,
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4),
                Children =
                {
                    Tool("B", $"{L("Bold")} (Ctrl+B)", () => Format(f => f with { Bold = !f.Bold }, "Bold"), FontWeight.Bold),
                    Tool("I", $"{L("Italic")} (Ctrl+I)", () => Format(f => f with { Italic = !f.Italic }, "Italic"), style: FontStyle.Italic),
                    Kit.VRule(),
                    Tool("A＋", L("Larger"), () => Format(f => f with { SizePt = Math.Round(f.SizePt + 1, 1), SizeSpecified = true }, "Font size")),
                    Tool("A－", L("Smaller"), () => Format(f => f with { SizePt = Math.Max(1, Math.Round(f.SizePt - 1, 1)), SizeSpecified = true }, "Font size")),
                },
            },
        };

        // ------------------------------------------------------------ status bar
        _fidelity = new Button { Classes = { "quiet" }, Padding = new Thickness(10, 4), MinHeight = 26 };
        var zoomOut = Kit.Quiet("minus", null, $"{L("Zoom out")} (Ctrl+-)", () => SetZoom(_view.Zoom / 1.25));
        var zoomIn = Kit.Quiet("plus", null, $"{L("Zoom in")} (Ctrl++)", () => SetZoom(_view.Zoom * 1.25));
        var fit = Kit.Quiet("fit", null, $"{L("Fit")} (Ctrl+0)", FitWidth);
        foreach (var b in new[] { zoomOut, zoomIn, fit }) { b.MinHeight = 26; b.Padding = new Thickness(4); }
        var zoom = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, Children = { zoomOut, _zoomLabel, zoomIn, fit } };
        var status = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), Margin = new Thickness(18, 0, 10, 0), Height = 36 };
        status.Children.Add(_pageLabel);
        Grid.SetColumn(_fidelity, 1);
        status.Children.Add(_fidelity);
        Grid.SetColumn(zoom, 2);
        status.Children.Add(zoom);
        _statusBar = new Border { Background = Kit.Surface, BorderBrush = Kit.Line, BorderThickness = new Thickness(0, 1, 0, 0), Child = status };

        var root = new DockPanel();
        DockPanel.SetDock(topBar, Dock.Top);
        DockPanel.SetDock(_textBar, Dock.Top);
        DockPanel.SetDock(_statusBar, Dock.Bottom);
        root.Children.Add(topBar);
        root.Children.Add(_textBar);
        root.Children.Add(_statusBar);
        root.Children.Add(_main);
        (_dropHint.Parent as Panel)?.Children.Remove(_dropHint); // rebuilt when the language changes
        Content = new Grid { Children = { root, _dropHint } };
    }

    /// <summary>Shown while a Publisher or FoliTY file is dragged over the window: the whole window is the target. No words,
    /// so it reads the same in every language.</summary>
    private readonly Border _dropHint = new()
    {
        IsVisible = false, IsHitTestVisible = false, Margin = new Thickness(14), CornerRadius = new CornerRadius(18),
        Background = new SolidColorBrush(Color.FromArgb(0xE6, 0xF5, 0xF3, 0xEE)),
        BorderBrush = new SolidColorBrush(Color.Parse(FoliTY.Render.Branding.Wordmark.TyBlue)), BorderThickness = new Thickness(2.5),
        Child = new Border
        {
            Width = 96, Height = 96, CornerRadius = new CornerRadius(48), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.Parse(FoliTY.Render.Branding.Wordmark.TyBlue)),
            Child = new Viewbox { Width = 44, Height = 44, Child = Icons.Make("open", 24, Brushes.White) },
        },
    };

    /// <summary>True while the drop hint is shown (tests).</summary>
    internal bool DropHintShown => _dropHint.IsVisible;

    /// <summary>The language list: pick one, or type to find it.</summary>
    private void ShowLanguages() => new LanguageWindow().Show(this);

    public EditorSession? Session => _session;
    public PageView PageView => _view;

    private static string? DroppedFile(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => p is not null &&
            (p.EndsWith(".pub", StringComparison.OrdinalIgnoreCase) || p.EndsWith(FolityPackage.Extension, StringComparison.OrdinalIgnoreCase)));

    // ------------------------------------------------------------------ start screen

    private void ShowWelcome()
    {
        var recent = RecentFiles.Load();
        var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 0, Width = 440 };
        var mark = Brand.Mark(64);
        mark.HorizontalAlignment = HorizontalAlignment.Center;
        stack.Children.Add(mark);
        stack.Children.Add(new TextBlock { Text = L("Open a Publisher file"), FontSize = Kit.Display, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24, 0, 6), Foreground = Kit.Ink });
        stack.Children.Add(new TextBlock { Text = L("or drop it here"), Foreground = Kit.Ink3, HorizontalAlignment = HorizontalAlignment.Center });
        var openButton = Kit.Primary(L("Open a file"), () => _ = OpenAsync(), "open");
        openButton.HorizontalAlignment = HorizontalAlignment.Center;
        openButton.Margin = new Thickness(0, 28, 0, 0);
        stack.Children.Add(openButton);
        if (recent.Count > 0)
        {
            stack.Children.Add(new TextBlock { Text = L("Recent"), FontSize = Kit.Small, Foreground = Kit.Ink3, Margin = new Thickness(4, 40, 0, 8) });
            var list = new StackPanel { Spacing = 2 };
            foreach (var path in recent)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                row.Children.Add(Icons.Make("page", 20, Kit.Ink2));
                row.Children.Add(new StackPanel
                {
                    Children =
                    {
                        new TextBlock { Text = Path.GetFileName(path), Foreground = Kit.Ink, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360 },
                        new TextBlock { Text = Path.GetDirectoryName(path), Foreground = Kit.Ink3, FontSize = Kit.Small, TextTrimming = TextTrimming.PathSegmentEllipsis, MaxWidth = 360 },
                    },
                });
                var item = new Button { Content = row, Classes = { "quiet" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 8) };
                item.Click += (_, _) => _ = OpenFileAsync(path);
                list.Children.Add(item);
            }
            stack.Children.Add(Kit.CardOf(list, 6));
        }
        var thanks = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 28),
            Children =
            {
                new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(1), Background = Kit.Shu, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = L("Thank you for choosing FoliTY."), Foreground = Kit.Ink2, FontSize = Kit.Small },
            },
        };
        _main.Content = new Grid { Background = Kit.Paper, Children = { stack, thanks } };
        _statusBar.IsVisible = false;
    }

    // ------------------------------------------------------------------ menus

    private MenuFlyout ExportMenu()
    {
        MenuItem Item(string text, Func<Task> run)
        {
            var m = new MenuItem { Header = new TextBlock { Text = text, MinWidth = 140 } };
            m.Click += (_, _) => _ = run();
            return m;
        }
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            menu.Items.Add(Item("PDF", ExportPdfAsync));
            menu.Items.Add(Item(L("Images (PNG)"), ExportPngAsync));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Word", ExportDocxAsync));
            menu.Items.Add(Item("PowerPoint", ExportPptxAsync));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(L("Save as…"), () => SaveAsync(true)));
        };
        return menu;
    }

    private MenuFlyout MoreMenu()
    {
        MenuItem Item(string text, Action run)
        {
            var m = new MenuItem { Header = text };
            m.Click += (_, _) => run();
            return m;
        }
        return new MenuFlyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight,
            Items =
            {
                Item(L("Support FoliTY"), () => ShowSupport(new SupportWindow())),
                Item(L("Report a problem"), () => new ReportWindow(CurrentFile).Show(this)),
                new Separator(),
                Item(L("About FoliTY"), () => new AboutWindow().Show(this)),
            },
        };
    }

    // ------------------------------------------------------------------ zoom

    private void SetZoom(double z)
    {
        _view.Zoom = Math.Clamp(z, 0.1, 8);
        UpdateStatus();
    }

    private void FitWidth()
    {
        if (_session is null) return;
        var available = _canvas.Bounds.Width - 2 * PageView.PageMargin - 24;
        if (available <= 0) return;
        SetZoom(available / (_session.Renderer.PageWidthPt * PageView.DipPerPt));
    }

    /// <summary>
    /// True when this build contains Word and PowerPoint export and batch conversion (the official build does; a copy
    /// built from the public source does not, and then explains where to get the official build).
    /// </summary>
    public bool RequireOfficialBuild()
    {
        if (ConvertFeaturesLoader.Features is not null) return true;
        ShowSupport(new SupportWindow(featuresMissing: true));
        return false;
    }

    /// <summary>The last support window shown (for tests).</summary>
    public SupportWindow? LastSupport { get; private set; }

    private void ShowSupport(SupportWindow w)
    {
        LastSupport = w;
        w.Show(this);
    }

    private void OpenBatch()
    {
        if (RequireOfficialBuild()) ConvertFeaturesLoader.Features!.CreateBatchWindow().Show(this);
    }

    /// <summary>The file being shown, for problem reports.</summary>
    public string? CurrentFile { get; private set; }

    /// <summary>Opens a file from the Open dialog or the command line. A file that cannot be opened leads to a problem
    /// report window instead of an error message the person can do nothing with.</summary>
    public bool TryLoad(string path)
    {
        try
        {
            Load(path);
            if (_session!.Document.Pages.Count == 0)
            {
                ShowReport(new ReportWindow(path, new InvalidDataException("No pages could be shown from this file.")));
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowReport(new ReportWindow(path, ex));
            return false;
        }
    }

    /// <summary>The last problem window opened by <see cref="TryLoad"/> (for tests).</summary>
    public ReportWindow? LastReport { get; private set; }

    private void ShowReport(ReportWindow w)
    {
        LastReport = w;
        // A file given on the command line is opened before this window is shown; wait for it.
        if (IsVisible) w.Show(this);
        else
        {
            void Shown(object? sender, EventArgs e) { Opened -= Shown; w.Show(this); }
            Opened += Shown;
        }
    }

    public void Load(string path)
    {
        if (_session is not null) _session.Changed -= OnChanged;
        CurrentFile = path;
        _session = EditorSession.Open(path);
        _session.Changed += OnChanged;
        _view.Session = _session;
        _view.Zoom = 1;
        _main.Content = _workspace;
        _statusBar.IsVisible = true;
        RebuildThumbnails();
        _pages.SelectedIndex = 0;
        RecentFiles.Add(path);
        UpdateStatus();
        _view.Focus();
    }

    private void OnChanged()
    {
        UpdateStatus();
        if (_session is not null && _session.ContentVersion != _thumbVersion) RebuildThumbnails();
    }

    private int _thumbVersion = -1;

    private void RebuildThumbnails()
    {
        if (_session is null) return;
        _thumbVersion = _session.ContentVersion;
        var selected = _pages.SelectedIndex;
        var items = new List<Control>();
        // Pages with text that does not fit get a small orange dot: a hint without words, the same in every language.
        var r = _session.Renderer;
        var issues = r.Report.Overflow.Keys.Select(k => PageOf(r.FramesOf(k).LastOrDefault())).Where(p => p is not null).Select(p => p!.Value)
            .GroupBy(p => p).ToDictionary(g => g.Key, g => g.Count());
        for (var i = 0; i < _session.Document.Pages.Count; i++)
        {
            var thumb = new Grid { Children = { new Image { Source = Thumbnail(i), Width = 112, Stretch = Stretch.Uniform, Tag = "thumbnail" } } };
            if (issues.TryGetValue(i, out var n))
            {
                var dot = new Border
                {
                    Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(Color.Parse(FoliTY.Render.Branding.Wordmark.TyOrange)),
                    BorderBrush = Brushes.White, BorderThickness = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 5, 5, 0), Tag = "issues",
                };
                ToolTip.SetTip(dot, string.Format(L("Frames overflowing: {0}"), n));
                thumb.Children.Add(dot);
            }
            var frame = new Border
            {
                Child = thumb,
                BorderBrush = Kit.Line, BorderThickness = new Thickness(1), Padding = new Thickness(0), Background = Kit.Card,
                BoxShadow = BoxShadows.Parse("0 1 2 0 #12000000"), Tag = "frame",
            };
            items.Add(new StackPanel
            {
                Margin = new Thickness(0, 0, 0, 14), Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    frame,
                    new TextBlock { Text = $"{i + 1}", HorizontalAlignment = HorizontalAlignment.Center, FontSize = Kit.Small, Foreground = Kit.Ink3 },
                },
            });
        }
        _pages.ItemsSource = items;
        _pages.SelectedIndex = Math.Clamp(selected, 0, items.Count - 1);
        MarkSelectedThumbnail();
    }

    /// <summary>The current page gets an indigo frame; the others a hairline.</summary>
    private void MarkSelectedThumbnail()
    {
        if (_pages.ItemsSource is not List<Control> items) return;
        for (var i = 0; i < items.Count; i++)
            if (items[i] is StackPanel { Children: [Border frame, TextBlock number] })
            {
                var on = i == _pages.SelectedIndex;
                frame.BorderBrush = on ? Kit.Ai : Kit.Line;
                frame.BorderThickness = new Thickness(on ? 2 : 1);
                frame.Margin = new Thickness(on ? 0 : 1);
                number.Foreground = on ? Kit.Ai : Kit.Ink3;
                number.FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
            }
    }

    private WriteableBitmap Thumbnail(int page)
    {
        var r = _session!.Renderer;
        var scale = 112f / Math.Max(1, r.PageWidthPt) * 2; // twice the display size for sharpness
        int w = Math.Max(1, (int)(r.PageWidthPt * scale)), h = Math.Max(1, (int)(r.PageHeightPt * scale));
        var bmp = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul); // see PageView
        using var fb = bmp.Lock();
        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul), fb.Address, fb.RowBytes);
        surface.Canvas.Clear(SKColors.White);
        surface.Canvas.Scale(scale);
        r.DrawPage(surface.Canvas, page);
        surface.Canvas.Flush();
        return bmp;
    }

    private void Format(Func<FoliTY.PubFormat.Model.CharFormat, FoliTY.PubFormat.Model.CharFormat> change, string label)
    {
        _session?.FormatSelection(change, label);
        _view.Focus();
    }

    private void UpdateStatus()
    {
        _undo.IsEnabled = _session?.CanUndo == true;
        _redo.IsEnabled = _session?.CanRedo == true;
        // Before a file is open only what can be used is shown: the start screen carries the main action.
        foreach (var c in _documentTools) c.IsVisible = _session is not null;
        _textBar.IsVisible = _session?.Caret is not null;
        if (_session is null)
        {
            Title = "FoliTY";
            _fileName.Text = "";
            _unsaved.IsVisible = false;
            return;
        }
        var name = _session.FilePath is { } p ? Path.GetFileName(p) : _session.Source?.FileName ?? "Untitled";
        Title = $"{(_session.IsDirty ? "• " : "")}{name} — FoliTY";
        _fileName.Text = name;
        _unsaved.IsVisible = _session.IsDirty;
        _pageLabel.Text = $"{_session.PageIndex + 1} / {_session.Document.Pages.Count}";
        _zoomLabel.Text = $"{Math.Round(_view.Zoom * 100)}%";

        // At a glance: a green tick when everything is shown as stored; otherwise what to check, details on click.
        var rep = _session.Renderer.Report;
        var parts = new List<string>();
        if (rep.FontSubstitutions.Count > 0) parts.Add(string.Format(L("Fonts replaced: {0}"), rep.FontSubstitutions.Count));
        if (rep.Overflow.Count > 0) parts.Add(string.Format(L("Frames overflowing: {0}"), rep.Overflow.Count));
        if (rep.Unsupported.Count > 0) parts.Add(string.Format(L("Items approximated: {0}"), rep.Unsupported.Count));
        var ok = parts.Count == 0;
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        content.Children.Add(Icons.Make(ok ? "check" : "notice", 16, ok ? Kit.Moss : Kit.Yamabuki));
        content.Children.Add(new TextBlock { Text = ok ? L("Shown as stored") : string.Join(" · ", parts), FontSize = Kit.Small, Foreground = Kit.Ink2, VerticalAlignment = VerticalAlignment.Center });
        _fidelity.Content = content;
        _fidelity.Flyout = ok ? null : FidelityDetails(rep);
    }

    /// <summary>
    /// What to check, item by item. Choosing an item goes to its page and makes the frames concerned glow, so nobody has
    /// to hunt for them: text that does not fit (with its first words), each replaced font, and what is drawn
    /// approximately.
    /// </summary>
    private Flyout FidelityDetails(FidelityReport rep)
    {
        var flyout = new Flyout { Placement = PlacementMode.Top };
        var list = new StackPanel { Spacing = 2, MaxWidth = 460 };
        void Heading(string text) => list.Children.Add(new TextBlock { Text = text, FontSize = Kit.Small, FontWeight = FontWeight.SemiBold, Foreground = Kit.Ink, Margin = new Thickness(0, list.Children.Count == 0 ? 0 : 10, 0, 2) });
        void Item(int? page, string text, IReadOnlyCollection<uint> frames)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (page is { } p)
                row.Children.Add(new Border
                {
                    MinWidth = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = Kit.AiTint, Padding = new Thickness(5, 0),
                    Child = new TextBlock { Text = (p + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), FontSize = 11, Foreground = Kit.Ai, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                });
            row.Children.Add(new TextBlock { Text = text, FontSize = Kit.Small, Foreground = Kit.Ink2, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 400, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Content = row, Classes = { "quiet" }, Padding = new Thickness(6, 4), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, IsEnabled = frames.Count > 0 };
            b.Click += (_, _) => { flyout.Hide(); ShowFrames(frames); };
            list.Children.Add(b);
        }

        var doc = _session!.Document;
        var r = _session.Renderer;
        if (rep.Overflow.Count > 0)
        {
            Heading(string.Format(L("Frames overflowing: {0}"), rep.Overflow.Count));
            foreach (var (story, (chars, preview)) in rep.Overflow.OrderBy(kv => PageOf(r.FramesOf(kv.Key).LastOrDefault()) ?? int.MaxValue))
            {
                var last = r.FramesOf(story).LastOrDefault();
                Item(PageOf(last), $"\u201C{preview.Trim()}\u201D  +{chars}", last == 0 ? [] : [last]);
            }
        }
        if (rep.FontSubstitutions.Count > 0)
        {
            Heading(string.Format(L("Fonts replaced: {0}"), rep.FontSubstitutions.Count));
            foreach (var (from, to) in rep.FontSubstitutions.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                var frames = FramesUsingFont(from);
                Item(frames.Count > 0 ? PageOf(frames.First()) : null, $"{from}  →  {to}", frames);
            }
        }
        if (rep.Unsupported.Count > 0)
        {
            Heading(string.Format(L("Items approximated: {0}"), rep.Unsupported.Count));
            foreach (var u in rep.Unsupported.Order(StringComparer.Ordinal)) Item(null, u, []);
        }
        var report = new Button { Content = L("Looks different from Publisher? Let us know."), Classes = { "quiet" }, Foreground = Kit.Ai, Padding = new Thickness(6, 6), Margin = new Thickness(0, 8, 0, 0) };
        report.Click += (_, _) => new ReportWindow(CurrentFile).Show(this);
        list.Children.Add(report);
        flyout.Content = new ScrollViewer { Content = list, MaxHeight = 420 };
        return flyout;
    }

    /// <summary>The page (index) a shape is on; a shape on a master page counts as on the page being shown.</summary>
    private int? PageOf(uint seq)
    {
        if (_session is null || seq == 0) return null;
        var pages = _session.Document.Pages;
        for (var i = 0; i < pages.Count; i++)
            if (pages[i].DrawingOrder.Contains(seq)) return i;
        return _session.Document.MasterPages.Values.Any(m => m.DrawingOrder.Contains(seq)) ? _session.PageIndex : null;
    }

    /// <summary>Text frames with text in <paramref name="font"/> (as requested by the publication), in page order.</summary>
    private List<uint> FramesUsingFont(string font)
    {
        var r = _session!.Renderer;
        return _session.Document.Shapes.Keys
            .Where(seq => r.RunsOf(seq).Any(g => g.Text.Trim().Length > 0 && string.Equals(g.Font.RequestedFamily, font, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(seq => PageOf(seq) ?? int.MaxValue).ToList();
    }

    /// <summary>Goes to the page of the first frame, brings it into view and makes the frames on that page glow.</summary>
    public void ShowFrames(IReadOnlyCollection<uint> frames)
    {
        if (_session is null || frames.Count == 0 || PageOf(frames.First()) is not { } page) return;
        if (page != _session.PageIndex) _pages.SelectedIndex = page;
        var onPage = frames.Where(f => PageOf(f) == page).ToList();
        _view.Highlighted = onPage;
        if (_session.Document.Shapes.TryGetValue(onPage[0], out var s) && s.Bounds is { } b)
        {
            var scale = _view.Zoom * PageView.DipPerPt / 12700.0;
            var rect = new Rect(PageView.PageMargin + b.X * scale - 40, PageView.PageMargin + b.Y * scale - 40, b.Width * scale + 80, b.Height * scale + 80);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _view.BringIntoView(rect), Avalonia.Threading.DispatcherPriority.Background);
        }
    }

    // ------------------------------------------------------------------ files

    private static FilePickerFileType PubOrFolio => new(L("Publisher files")) { Patterns = ["*.pub", "*.folity"] };
    private static FilePickerFileType FolityType => new(L("FoliTY document")) { Patterns = ["*.folity"] };
    private static readonly FilePickerFileType PdfType = new("PDF") { Patterns = ["*.pdf"] };
    private static readonly FilePickerFileType PptxType = new("PowerPoint presentation") { Patterns = ["*.pptx"] };

    private async Task ExportPptxAsync()
    {
        if (_session is null || !RequireOfficialBuild()) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "PowerPoint", SuggestedFileName = Path.GetFileNameWithoutExtension(_session.Source?.FileName ?? "Untitled") + ".pptx",
            DefaultExtension = "pptx", FileTypeChoices = [PptxType],
        });
        if (file?.TryGetLocalPath() is { } path) ConvertFeaturesLoader.Features!.ExportPowerPoint(_session.Document, path, _session.Renderer);
    }

    private static readonly FilePickerFileType DocxType = new("Word document") { Patterns = ["*.docx"] };

    private async Task ExportDocxAsync()
    {
        if (_session is null || !RequireOfficialBuild()) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Word", SuggestedFileName = Path.GetFileNameWithoutExtension(_session.Source?.FileName ?? "Untitled") + ".docx",
            DefaultExtension = "docx", FileTypeChoices = [DocxType],
        });
        if (file?.TryGetLocalPath() is { } path) ConvertFeaturesLoader.Features!.ExportWord(_session.Document, path, _session.Renderer);
    }

    private async Task OpenAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = L("Open a file"), FileTypeFilter = [PubOrFolio] });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { } path) await OpenFileAsync(path);
    }

    private bool _leaving;
    private DateTime _lastRescue = DateTime.MinValue;

    /// <summary>Answers the "save your changes?" question in tests instead of showing the window.</summary>
    internal Func<Task<SaveChoice>>? AskToSave { get; set; }

    /// <summary>True when the current document may be put away: it has no unsaved changes, or the person saved them
    /// or chose not to.</summary>
    public async Task<bool> ReadyToLeaveAsync()
    {
        if (_session is not { IsDirty: true } session) return true;
        var name = session.FilePath is { } p ? Path.GetFileName(p) : session.Source?.FileName ?? "Untitled";
        var choice = AskToSave is { } ask ? await ask() : await new SaveChangesWindow(name).ShowDialog<SaveChoice?>(this) ?? SaveChoice.Cancel;
        return choice switch { SaveChoice.Save => await SaveAsync(false), SaveChoice.Discard => true, _ => false };
    }

    /// <summary>Opens a file, first asking about unsaved changes to the one open now.</summary>
    public async Task<bool> OpenFileAsync(string path) => await ReadyToLeaveAsync() && TryLoad(path);

    /// <summary>Set when saving is done without asking for a name (tests).</summary>
    internal string? SaveAsPathForTests { get; set; }

    /// <summary>After an unexpected error: keeps a copy of unsaved work in the recovery folder, lists it first under
    /// Recent, and opens a problem report. Never throws.</summary>
    public string? Rescue(Exception error)
    {
        // One rescue at a time: an error that repeats on every redraw must not open a window each time.
        if (DateTime.UtcNow - _lastRescue < TimeSpan.FromSeconds(10)) return null;
        _lastRescue = DateTime.UtcNow;
        string? copy = null;
        try
        {
            if (_session is { IsDirty: true } s)
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FoliTY", "Recovery");
                Directory.CreateDirectory(dir);
                var stem = Path.GetFileNameWithoutExtension(s.FilePath ?? s.Source?.FileName ?? "Untitled");
                copy = Path.Combine(dir, $"{stem} ({DateTime.Now:yyyy-MM-dd HHmmss}){FolityPackage.Extension}");
                FolityPackage.Save(s.Document, copy, s.Source);
                RecentFiles.Add(copy);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { copy = null; }
        try { ShowReport(new ReportWindow(CurrentFile, error)); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        return copy;
    }

    private async Task<bool> SaveAsync(bool askName)
    {
        if (_session is null) return false;
        var path = askName ? null : _session.FilePath;
        if (path is null)
        {
            var suggested = Path.GetFileNameWithoutExtension(_session.Source?.FileName ?? "Untitled") + FolityPackage.Extension;
            if (SaveAsPathForTests is { } testPath) path = testPath;
            else
            {
                var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = L("Save as…"), SuggestedFileName = suggested, DefaultExtension = "folity", FileTypeChoices = [FolityType],
                });
                path = file?.TryGetLocalPath();
            }
        }
        if (path is null) return false;
        _session.Save(path);
        return true;
    }

    private async Task ExportPngAsync()
    {
        if (_session is null) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = L("Images (PNG)") });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } dir)
            Exporter.ToPng(_session.Document, dir, Path.GetFileNameWithoutExtension(_session.Source?.FileName ?? "page"), 150, _session.Renderer);
    }

    /// <summary>Opens the test hook instead of the PDF viewer (tests).</summary>
    internal Func<string, Task>? OpenForPrinting { get; set; }

    /// <summary>Prints through the PDF viewer Windows uses: the pages exactly as shown, with every printer setting the
    /// viewer offers. Returns the PDF made for it.</summary>
    public async Task<string?> PrintAsync()
    {
        if (_session is null) return null;
        var dir = Path.Combine(Path.GetTempPath(), "FoliTY", "Print");
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.EnumerateFiles(dir, "*.pdf"))
            try { if (File.GetLastWriteTimeUtc(old) < DateTime.UtcNow.AddDays(-1)) File.Delete(old); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var stem = Path.GetFileNameWithoutExtension(_session.FilePath ?? _session.Source?.FileName ?? "Untitled");
        var pdf = Path.Combine(dir, $"{stem} ({DateTime.Now:HHmmss}).pdf");
        Exporter.ToPdf(_session.Document, pdf, _session.Renderer);
        if (OpenForPrinting is { } open) await open(pdf);
        else await Launcher.LaunchFileInfoAsync(new FileInfo(pdf));
        return pdf;
    }

    private async Task ExportPdfAsync()
    {
        if (_session is null) return;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "PDF", SuggestedFileName = Path.GetFileNameWithoutExtension(_session.Source?.FileName ?? "Untitled") + ".pdf",
            DefaultExtension = "pdf", FileTypeChoices = [PdfType],
        });
        if (file?.TryGetLocalPath() is { } path) Exporter.ToPdf(_session.Document, path, _session.Renderer);
    }
}
