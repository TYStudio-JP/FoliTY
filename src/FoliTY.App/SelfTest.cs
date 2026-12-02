/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using FoliTY.Editor.Editing;
using FoliTY.Editor.Format;
using FoliTY.Render;

namespace FoliTY.App;

/// <summary>
/// <c>FoliTY.exe --selftest &lt;file.pub&gt; &lt;outDir&gt;</c>: runs the real application (real window, real fonts, real
/// renderer) through a fixed script and writes <c>selftest.json</c>, a window screenshot and every page as PNG.
/// IT departments can run it on their own machines before rolling FoliTY out; we run it on Windows in CI.
/// The exit code is 0 when every step passed.
/// </summary>
public static class SelfTest
{
    private sealed record Step(string Name, bool Ok, long Ms, string? Detail);

    public static void Run(IClassicDesktopStyleApplicationLifetime desktop, string file, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var steps = new List<Step>();
        var window = new MainWindow();
        desktop.MainWindow = window;
        window.Show();

        void Do(string name, Func<string?> action)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var detail = action(); // run first, then read the clock
                steps.Add(new Step(name, true, sw.ElapsedMilliseconds, detail));
            }
            catch (Exception ex) { steps.Add(new Step(name, false, sw.ElapsedMilliseconds, $"{ex.GetType().Name}: {ex.Message}")); }
        }

        // Give the window a moment to appear and lay out, then run the script on the UI thread.
        DispatcherTimer.RunOnce(() =>
        {
            Do("open", () => { window.Load(file); return $"{window.Session!.Document.Pages.Count} pages"; });
            var s = window.Session;
            Dispatcher.UIThread.RunJobs();

            Do("screenshot", () => Screenshot(window, Path.Combine(outDir, "window.png")));

            Do("edit text", () =>
            {
                var frame = s!.Document.Pages[0].DrawingOrder.First(seq => s.Renderer.StoryOf(seq) is not null);
                var b = s.Document.Shapes[frame].Bounds!.Value;
                if (!s.ClickText((b.X + b.Width / 2) / 12700f, (b.Y + 6 * 12700) / 12700f)) throw new InvalidOperationException("no caret");
                var story = s.Caret!.Value.StoryId;
                var before = s.Document.Stories[story].PlainText;
                s.TypeText("Windows ");
                if (!s.Document.Stories[story].PlainText.Contains("Windows ")) throw new InvalidOperationException("typing had no effect");
                s.Undo();
                if (s.Document.Stories[story].PlainText != before) throw new InvalidOperationException("undo did not restore the text");
                return $"story {story}";
            });

            var folity = Path.Combine(outDir, "roundtrip.folity");
            Do("save .folity", () => { s!.Save(folity); return $"{new FileInfo(folity).Length} bytes"; });
            Do("reload .folity", () =>
            {
                var back = EditorSession.Open(folity);
                if (back.Document.Pages.Count != s!.Document.Pages.Count) throw new InvalidOperationException("page count changed");
                return back.Source?.Sha256;
            });
            Do("export PDF", () => { var p = Path.Combine(outDir, "export.pdf"); Exporter.ToPdf(s!.Document, p, s.Renderer); return $"{new FileInfo(p).Length} bytes"; });
            Do("export PowerPoint", () =>
            {
                var p = Path.Combine(outDir, "export.pptx");
                if (ConvertFeaturesLoader.Features is not { } features) return "skipped: this build has no Word/PowerPoint export (built from the public source)";
                features.ExportPowerPoint(s!.Document, p, s.Renderer);
                return Checked(p);
            });
            Do("export Word", () =>
            {
                var p = Path.Combine(outDir, "export.docx");
                if (ConvertFeaturesLoader.Features is not { } features) return "skipped: this build has no Word/PowerPoint export (built from the public source)";
                features.ExportWord(s!.Document, p, s.Renderer);
                return Checked(p);
            });
            Do("render pages", () => string.Join(", ", Exporter.ToPng(s!.Document, outDir, "page", 96, s.Renderer).Select(Path.GetFileName)));

            var report = s?.Renderer.Report;
            var result = new
            {
                ok = steps.All(x => x.Ok),
                os = RuntimeInformation.OSDescription,
                runtime = RuntimeInformation.FrameworkDescription,
                renderScaling = window.RenderScaling,
                file = Path.GetFileName(file),
                steps,
                fontSubstitutions = report?.FontSubstitutions,
                overflow = report?.Overflow.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value.Chars),
                unsupported = report?.Unsupported,
                // Raw data for comparing line heights across platforms: what Skia reports (per em) and the font's own tables.
                fonts = s?.Renderer.Fonts.Resolved.DistinctBy(f => (f.ActualFamily, f.Typeface.FontWeight, f.Typeface.FontSlant)).Select(f =>
                {
                    using var sk = new SkiaSharp.SKFont(f.Typeface, 1000);
                    sk.GetFontMetrics(out var m);
                    return new
                    {
                        requested = f.RequestedFamily, actual = f.ActualFamily, typefaceFamily = f.Typeface.FamilyName,
                        weight = f.Typeface.FontWeight, skiaAscent = -m.Ascent, skiaDescent = m.Descent, skiaLeading = m.Leading,
                        tables = FoliTY.Render.Fonts.FontTables.Read(f.Typeface),
                    };
                }).ToList(),
            };
            File.WriteAllText(Path.Combine(outDir, "selftest.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
            desktop.Shutdown(result.ok ? 0 : 1);
        }, TimeSpan.FromSeconds(1));

        // A hung step must not hang the caller (for example a CI job).
        DispatcherTimer.RunOnce(() =>
        {
            File.WriteAllText(Path.Combine(outDir, "selftest.json"), JsonSerializer.Serialize(new { ok = false, error = "timeout", steps }));
            desktop.Shutdown(2);
        }, TimeSpan.FromMinutes(3));
    }

    /// <summary>Confirms an Office output was written and is a valid Office package.</summary>
    private static string Checked(string path)
    {
        var bytes = new FileInfo(path).Length;
        using (var zip = System.IO.Compression.ZipFile.OpenRead(path))
            if (zip.GetEntry("[Content_Types].xml") is null) throw new InvalidDataException("not an Office package");
        return $"{bytes} bytes, valid package";
    }

    private static string Screenshot(MainWindow window, string path)
    {
        var size = new PixelSize(Math.Max(1, (int)window.Bounds.Width), Math.Max(1, (int)window.Bounds.Height));
        using var bmp = new RenderTargetBitmap(size, new Vector(96, 96));
        bmp.Render(window);
        bmp.Save(path, PngBitmapEncoderOptions.Default);
        return $"{size.Width}×{size.Height}";
    }
}
