/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FoliTY.PubFormat;

namespace FoliTY.Render.Diagnostics;

/// <summary>Where problem reports go. Nothing is ever sent automatically: people send reports themselves.</summary>
public static class Feedback
{
    public const string Email = "tystudiojp@gmail.com";

    /// <summary>The public issue tracker, once the open-source repository is published; null until then.</summary>
    public static string? IssuesUrl => null;

    public const string Invitation =
        "FoliTY is young and learns from real files. If a file opens incorrectly, looks different from Publisher, or " +
        "anything else goes wrong, please tell us: " + Email + ". Every report makes FoliTY better for everyone.";
}

/// <summary>What a problem report contains. Shown to the person before anything is sent.</summary>
public sealed record ProblemInfo
{
    public required string Product { get; init; }
    public required string Version { get; init; }
    public required string Os { get; init; }
    public required string Runtime { get; init; }
    public required DateTimeOffset CreatedUtc { get; init; }
    public string? FileName { get; init; }
    public long? FileBytes { get; init; }
    public string? FileSha256 { get; init; }
    public string? FormatFamily { get; init; }
    public int? Pages { get; init; }
    public List<string> ReaderWarnings { get; init; } = [];
    public Dictionary<string, string> FontsReplaced { get; init; } = [];
    public int OverflowFrames { get; init; }
    public List<string> Approximated { get; init; } = [];
    public string? Error { get; init; }
    public string? ErrorDetails { get; init; }
    public string? Description { get; init; }
}

/// <summary>
/// Builds problem reports: a .zip with <c>report.txt</c> (readable), <c>report.json</c> (the same, for tools) and, only if
/// the person chooses, the original file. Paths are reduced to file names and the user's folders are masked, so a report
/// holds nothing about the computer beyond the operating system and program versions.
/// </summary>
public static class ProblemReports
{
    // Readable as it is (no \u escapes), because people are asked to look at the report before they send it.
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Reads (and lays out) the file again to record what happens with it; never throws.</summary>
    public static ProblemInfo Collect(string? path, string product, string version, Exception? error = null, string? description = null)
    {
        var info = new ProblemInfo
        {
            Product = product, Version = version, Os = RuntimeInformation.OSDescription, Runtime = RuntimeInformation.FrameworkDescription,
            CreatedUtc = DateTimeOffset.UtcNow, Description = description,
            Error = error is null ? null : $"{error.GetType().Name}: {Mask(error.Message, path)}",
            ErrorDetails = error is null ? null : Mask(error.ToString(), path),
        };
        if (path is null || !File.Exists(path)) return info;
        try
        {
            var bytes = File.ReadAllBytes(path);
            info = info with
            {
                FileName = Path.GetFileName(path), FileBytes = bytes.Length, FileSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            };
            var doc = PubDocumentReader.Read(new MemoryStream(bytes));
            info = info with { FormatFamily = doc.Family.ToString(), Pages = doc.Pages.Count, ReaderWarnings = doc.Warnings.Select(w => Mask(w, path)).ToList() };
            if (doc.Pages.Count == 0) return info;
            var r = new PageRenderer(doc);
            return info with
            {
                FontsReplaced = new Dictionary<string, string>(r.Report.FontSubstitutions), OverflowFrames = r.Report.Overflow.Count,
                Approximated = r.Report.Unsupported.Order(StringComparer.Ordinal).ToList(),
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The failure itself is what the report is about.
            return info with
            {
                Error = info.Error ?? $"{ex.GetType().Name}: {Mask(ex.Message, path)}",
                ErrorDetails = info.ErrorDetails ?? Mask(ex.ToString(), path),
            };
        }
    }

    /// <summary>Replaces the file's folder and the user's home folder with placeholders.</summary>
    internal static string Mask(string text, string? path)
    {
        if (path is not null && Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } dir)
            text = text.Replace(dir, "<folder>", StringComparison.OrdinalIgnoreCase);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 3) text = text.Replace(home, "<home>", StringComparison.OrdinalIgnoreCase);
        if (Environment.UserName.Length > 2) text = text.Replace(Environment.UserName, "<user>", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    public static string ToText(ProblemInfo i)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{i.Product} problem report — {i.CreatedUtc:yyyy-MM-dd HH:mm} UTC");
        sb.AppendLine($"Version: {i.Product} {i.Version}; {i.Os}; {i.Runtime}");
        if (i.Description is { Length: > 0 }) sb.AppendLine().AppendLine("What happened:").AppendLine(i.Description);
        if (i.FileName is not null)
        {
            sb.AppendLine().AppendLine($"File: {i.FileName} ({i.FileBytes:N0} bytes, SHA-256 {i.FileSha256})");
            sb.AppendLine($"Format: {i.FormatFamily}; pages: {i.Pages}");
        }
        foreach (var w in i.ReaderWarnings) sb.AppendLine($"Reader warning: {w}");
        foreach (var (k, v) in i.FontsReplaced.OrderBy(kv => kv.Key, StringComparer.Ordinal)) sb.AppendLine($"Font not installed: {k} (used {v})");
        if (i.OverflowFrames > 0) sb.AppendLine($"Text frames with more text than fits: {i.OverflowFrames}");
        foreach (var a in i.Approximated) sb.AppendLine($"Approximated: {a}");
        if (i.Error is not null) sb.AppendLine().AppendLine($"Error: {i.Error}").AppendLine(i.ErrorDetails);
        return sb.ToString();
    }

    /// <summary>Writes the report .zip. The original file is included only when <paramref name="includeFile"/> is set.</summary>
    public static string WriteZip(ProblemInfo info, string zipPath, string? originalFile, bool includeFile)
    {
        var tmp = zipPath + ".partial";
        using (var fs = File.Create(tmp))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            void Add(string name, string text)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                w.Write(text);
            }
            Add("report.txt", ToText(info));
            Add("report.json", JsonSerializer.Serialize(info, Json));
            if (includeFile && originalFile is not null && File.Exists(originalFile))
                zip.CreateEntryFromFile(originalFile, "file/" + Path.GetFileName(originalFile));
        }
        File.Move(tmp, zipPath, overwrite: true);
        return zipPath;
    }

    /// <summary>A mailto: link with a short summary; the person attaches the .zip themselves.</summary>
    public static string MailtoUri(ProblemInfo info)
    {
        var subject = $"{info.Product} problem: {info.FileName ?? "general"}";
        var body = new StringBuilder();
        body.AppendLine("Please attach the problem report (.zip) to this email.").AppendLine();
        body.AppendLine("What happened (and what you expected):").AppendLine().AppendLine();
        body.AppendLine("---");
        var text = ToText(info with { ErrorDetails = null });
        body.Append(text.Length > 1200 ? text[..1200] + "…" : text);
        return $"mailto:{Feedback.Email}?subject={Uri.EscapeDataString(subject)}&body={Uri.EscapeDataString(body.ToString())}";
    }
}
