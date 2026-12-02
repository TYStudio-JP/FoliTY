/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using FoliTY.PubFormat;
using FoliTY.Render;
using FoliTY.Render.Diagnostics;

// folity-pdf: save Microsoft Publisher (.pub) files as PDF (or PNG images), without Publisher.
const string Usage = """
    folity-pdf — save Microsoft Publisher (.pub) files as PDF, without Publisher.

    usage:
      folity-pdf <file.pub> [output.pdf]            one file (default: same name, .pdf)
      folity-pdf <folder> [output-folder]           every .pub in a folder and its subfolders
      folity-pdf <file.pub> --png [dpi] [folder]    one PNG image per page (default 150 dpi)
      folity-pdf --report <file.pub> [report.zip] [--include-file]
                                                    make a problem report to send us (see below)

    Everything happens on this computer; nothing is sent anywhere.

    Please use it as much as you like. If a file fails, or the PDF looks different from Publisher, tell us at
    tystudiojp@gmail.com — attach the report made by --report (add --include-file to include the .pub itself, only if
    it contains nothing confidential). Every report makes FoliTY better for everyone.
    Exit codes: 0 all converted, 1 some files could not be converted, 2 wrong usage.
    """;

if (args.Length == 0 || args[0] is "-h" or "--help" or "/?")
{
    Console.WriteLine(Usage);
    return args.Length == 0 ? 2 : 0;
}

var version = typeof(PageRenderer).Assembly.GetName().Version?.ToString(3) ?? "?";
if (args[0] == "--report")
{
    if (args.Length < 2) { Console.Error.WriteLine(Usage); return 2; }
    var pub = args[1];
    var zip = args.Length >= 3 && !args[2].StartsWith("--", StringComparison.Ordinal) ? args[2] : Path.ChangeExtension(pub, ".report.zip");
    var include = args.Contains("--include-file");
    var info = ProblemReports.Collect(pub, "folity-pdf", version);
    ProblemReports.WriteZip(info, zip, pub, include);
    Console.WriteLine(ProblemReports.ToText(info));
    Console.WriteLine($"Report written to {zip}" + (include ? " (includes the file itself)." : " (the file itself is not included; add --include-file to include it)."));
    Console.WriteLine($"Please email it to {Feedback.Email}. Thank you!");
    return 0;
}

var input = args[0];
try
{
    if (args.Length >= 2 && args[1] == "--png")
    {
        var dpi = args.Length >= 3 && float.TryParse(args[2], System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 150f;
        var folder = args.Length >= 4 ? args[3] : args.Length == 3 && !float.TryParse(args[2], out _) ? args[2]
            : Path.GetDirectoryName(Path.GetFullPath(input))!;
        return Convert(input, doc =>
        {
            var files = Exporter.ToPng(doc.Doc, folder, Path.GetFileNameWithoutExtension(input), dpi, doc.Renderer);
            return $"{files.Count} PNG file(s) in {folder}";
        }) ? 0 : 1;
    }
    if (Directory.Exists(input))
    {
        var root = Path.GetFullPath(input);
        var outRoot = args.Length >= 2 ? Path.GetFullPath(args[1]) : root;
        var files = Directory.EnumerateFiles(root, "*.pub", new EnumerationOptions { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive })
            .Where(f => !Path.GetFileName(f).StartsWith("~$", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
        var failed = 0;
        foreach (var f in files)
        {
            var dest = Path.ChangeExtension(Path.Combine(outRoot, Path.GetRelativePath(root, f)), ".pdf");
            if (!Convert(f, doc => SavePdf(doc, dest))) failed++;
        }
        Console.WriteLine($"{files.Count - failed} of {files.Count} file(s) converted.");
        Invite(failed);
        return failed == 0 ? 0 : 1;
    }
    var output = args.Length >= 2 ? args[1] : Path.ChangeExtension(input, ".pdf");
    var ok = Convert(input, doc => SavePdf(doc, output));
    Invite(ok ? 0 : 1, input);
    return ok ? 0 : 1;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
{
    Console.Error.WriteLine("error: " + ex.Message);
    return 2;
}

static void Invite(int failed, string? file = null)
{
    Console.WriteLine();
    Console.WriteLine(failed > 0
        ? $"Something went wrong. Please help us fix it: run  folity-pdf --report {(file is null ? "<file.pub>" : Quote(file))}  and email the report to {Feedback.Email}."
        : $"Does the PDF look different from Publisher? Tell us at {Feedback.Email} (folity-pdf --report makes a report to attach).");
}

static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;

static string SavePdf((FoliTY.PubFormat.Model.PubDocument Doc, PageRenderer Renderer) doc, string path)
{
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
    var tmp = path + ".partial";
    Exporter.ToPdf(doc.Doc, tmp, doc.Renderer);
    File.Move(tmp, path, overwrite: true);
    return path;
}

/// <summary>Reads one file, runs <paramref name="save"/>, and reports what could not be reproduced exactly.</summary>
static bool Convert(string path, Func<(FoliTY.PubFormat.Model.PubDocument Doc, PageRenderer Renderer), string> save)
{
    var doc = PubDocumentReader.Read(path);
    if (doc.Pages.Count == 0)
    {
        Console.Error.WriteLine($"{path}: " + (doc.Family switch
        {
            PubFormatFamily.Pub2002Plus or PubFormatFamily.Pub2000 => "no pages were found.",
            _ => "not a Publisher file, or the file is damaged.",
        }));
        return false;
    }
    var renderer = new PageRenderer(doc);
    var result = save((doc, renderer));
    Console.WriteLine($"{path} -> {result} ({doc.Pages.Count} page(s))");
    var rep = renderer.Report;
    foreach (var (from, to) in rep.FontSubstitutions.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        Console.WriteLine($"  font not installed: {from} (used {to}" +
                          (FoliTY.Render.Fonts.FontResolver.IsMetricCompatible(from, to) ? ", same widths: line breaks unchanged)" : ")"));
    if (rep.Overflow.Count > 0)
        Console.WriteLine($"  {rep.Overflow.Count} text frame(s) hold more text than fits (Publisher hides it too)");
    foreach (var u in rep.Unsupported.Order(StringComparer.Ordinal))
        Console.WriteLine($"  approximated: {u}");
    return true;
}
