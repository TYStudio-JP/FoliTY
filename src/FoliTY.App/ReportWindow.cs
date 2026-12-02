/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FoliTY.App.Ui;
using FoliTY.Render.Diagnostics;
using static FoliTY.App.Ui.T;

namespace FoliTY.App;

/// <summary>
/// Makes a problem report the person can look at and email to us. Nothing is sent by FoliTY itself: the report is a .zip
/// saved where the person chooses, and the email is written in their own mail program.
/// </summary>
public sealed class ReportWindow : Window
{
    private readonly string? _file;
    private readonly Exception? _error;
    private readonly TextBox _description = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 96 };
    private readonly CheckBox _includeFile = new();
    private readonly StackPanel _status = new() { Orientation = Orientation.Horizontal, Spacing = 8, MinHeight = 22 };

    public static string Version =>
        typeof(ReportWindow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "?";

    public ReportWindow(string? file, Exception? error = null)
    {
        _file = file;
        _error = error;
        Kit.AsDialog(this, L("Report a problem"), 560, 400);
        _description.PlaceholderText = L("What happened? (optional)");
        _includeFile.Content = L("Include the file (only if nothing confidential)");
        _includeFile.IsEnabled = file is not null;
        var save = Kit.Primary(L("Save report and write email"), () => _ = SaveAsync(), "mail");

        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        head.Children.Add(Icons.Make(error is null ? "mail" : "notice", 26, error is null ? Kit.Ai : Kit.Shu));
        head.Children.Add(new TextBlock { Text = error is null ? L("Help us improve FoliTY") : L("Something went wrong"), FontSize = Kit.Title, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var body = new StackPanel { Spacing = 14, Margin = new Thickness(32, 28) };
        body.Children.Add(head);
        if (file is not null) body.Children.Add(new TextBlock { Text = Path.GetFileName(file), Foreground = Kit.Ink2, TextTrimming = TextTrimming.CharacterEllipsis });
        body.Children.Add(_description);
        body.Children.Add(_includeFile);
        body.Children.Add(Kit.Text(L("Nothing is sent automatically.") + "  " + Feedback.Email, Kit.Small, Kit.Ink3));
        body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { save } });
        body.Children.Add(_status);
        Content = body;
    }

    private async Task SaveAsync()
    {
        var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L("Report a problem"), DefaultExtension = "zip",
            SuggestedFileName = (_file is null ? "FoliTY" : Path.GetFileNameWithoutExtension(_file)) + " - report.zip",
            FileTypeChoices = [new FilePickerFileType("Zip") { Patterns = ["*.zip"] }],
        });
        if (target?.TryGetLocalPath() is not { } path) return;
        var info = CreateReport(path);
        await Launcher.LaunchUriAsync(new Uri(ProblemReports.MailtoUri(info)));
    }

    /// <summary>Writes the report .zip (also used by tests) and returns what it contains.</summary>
    public ProblemInfo CreateReport(string zipPath)
    {
        var info = ProblemReports.Collect(_file, "FoliTY", Version, _error, _description.Text);
        ProblemReports.WriteZip(info, zipPath, _file, _includeFile.IsChecked == true);
        _status.Children.Clear();
        _status.Children.Add(Icons.Make("check", 18, Kit.Moss));
        _status.Children.Add(new TextBlock { Text = L("Thank you for helping."), VerticalAlignment = VerticalAlignment.Center });
        return info;
    }

    public void SetDescription(string text) => _description.Text = text;
    public void SetIncludeFile(bool include) => _includeFile.IsChecked = include;
}
