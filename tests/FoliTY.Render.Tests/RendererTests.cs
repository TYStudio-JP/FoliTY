/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 */
using FoliTY.PubFormat;
using FoliTY.PubFormat.Model;

namespace FoliTY.Render.Tests;

/// <summary>Renders documents built in code, so the tests need no sample files.</summary>
public sealed class RendererTests : IDisposable
{
    private const long Inch = 914400;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "folity-render-" + Guid.NewGuid().ToString("N")[..8]);

    public RendererTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    /// <summary>A letter-size page with one text frame of the given size holding the given text.</summary>
    private static PubDocument OnePage(string text, long frameWidth, long frameHeight, int pages = 1)
    {
        var doc = new PubDocument { Family = PubFormatFamily.Pub2002Plus, PageWidth = (long)(8.5 * Inch), PageHeight = 11 * Inch };
        doc.Stories[1] = new Story(1, [new Paragraph([new TextRun(text + "\r", new CharFormat { FontName = "Arial", SizePt = 12 })], new ParaFormat())]);
        doc.Shapes[10] = new PubShape { SeqNum = 10, ShapeType = 202, Bounds = new RectEmu(Inch, Inch, frameWidth, frameHeight), TextId = 1 };
        for (var i = 0; i < pages; i++)
        {
            var page = new PubPage { SeqNum = (uint)(100 + i) };
            if (i == 0) page.DrawingOrder.Add(10);
            doc.Pages.Add(page);
        }
        return doc;
    }

    [Fact]
    public void SavesAPdfWithOnePagePerPublisherPage()
    {
        var doc = OnePage("Hello, Publisher.", 4 * Inch, Inch, pages: 3);
        var path = Path.Combine(_dir, "out.pdf");
        Exporter.ToPdf(doc, path);
        var pdf = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path));
        Assert.StartsWith("%PDF-", pdf);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Count(pdf, @"/Type\s*/Page(?![a-zA-Z])"));
    }

    [Fact]
    public void SavesOnePngPerPageAtTheRequestedResolution()
    {
        var files = Exporter.ToPng(OnePage("Hello.", 4 * Inch, Inch, pages: 2), _dir, "page", 72);
        Assert.Equal(2, files.Count);
        using var image = SkiaSharp.SKBitmap.Decode(files[0]);
        Assert.Equal(612, image.Width);  // 8.5 in at 72 dpi
        Assert.Equal(792, image.Height); // 11 in at 72 dpi
    }

    [Fact]
    public void LongTextWrapsInsideItsFrame()
    {
        var text = string.Join(" ", Enumerable.Repeat("FoliTY reads Publisher files.", 12));
        var renderer = new PageRenderer(OnePage(text, 2 * Inch, 4 * Inch));
        var runs = renderer.RunsOf(10).Where(r => !r.Invisible).ToList();
        Assert.True(runs.Select(r => r.Baseline).Distinct().Count() > 3, "text should take several lines");
        Assert.All(runs, r => Assert.InRange(r.X + r.Width, 0, 2 * 72 + 0.5));
        Assert.Empty(renderer.Report.Overflow);
    }

    [Fact]
    public void TextThatDoesNotFitIsReportedNotLost()
    {
        var text = string.Join(" ", Enumerable.Repeat("Too much text for a small frame.", 40));
        var renderer = new PageRenderer(OnePage(text, Inch, Inch / 2));
        Assert.True(renderer.Report.Overflow.ContainsKey(1));
        Assert.True(renderer.Report.Overflow[1].Chars > 0);
    }
}
