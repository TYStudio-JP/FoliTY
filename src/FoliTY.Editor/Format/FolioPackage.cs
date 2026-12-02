/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using FoliTY.PubFormat;
using FoliTY.PubFormat.Model;

namespace FoliTY.Editor.Format;

/// <summary>Where a document came from, kept for audit trails.</summary>
public sealed record SourceInfo(string FileName, string Sha256, DateTimeOffset ImportedUtc, string SourceFormat);

/// <summary>The manifest at the root of a .folity package.</summary>
public sealed record FolityManifest
{
    public const string CurrentFormat = "folity/1";
    public string Format { get; init; } = CurrentFormat;
    public string Generator { get; init; } = "FoliTY";
    public DateTimeOffset SavedUtc { get; init; }
    public SourceInfo? Source { get; init; }
}

/// <summary>
/// The .folity file: a ZIP archive holding <c>manifest.json</c>, <c>document.json</c> and the pictures under
/// <c>images/</c> in their original bytes. The format is documented in docs/folity-format.md so that files stay
/// readable without this program.
/// </summary>
public static class FolityPackage
{
    public const string Extension = ".folity";

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = null,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PreferredObjectCreationHandling = JsonObjectCreationHandling.Populate,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase), new RgbaConverter() },
    };

    /// <summary>Imports a Publisher file and records where it came from.</summary>
    public static (PubDocument Document, SourceInfo Source) ImportPub(string path)
    {
        var bytes = File.ReadAllBytes(path);
        using var ms = new MemoryStream(bytes);
        var doc = PubDocumentReader.Read(ms);
        var source = new SourceInfo(Path.GetFileName(path), Convert.ToHexStringLower(SHA256.HashData(bytes)), DateTimeOffset.UtcNow,
            doc.Family.ToString());
        return (doc, source);
    }

    public static void Save(PubDocument doc, string path, SourceInfo? source = null)
    {
        // Write to a temporary file first so a failed save never destroys the previous version.
        var tmp = path + ".saving";
        using (var fs = File.Create(tmp))
            Save(doc, fs, source);
        File.Move(tmp, path, overwrite: true);
    }

    public static void Save(PubDocument doc, Stream stream, SourceInfo? source = null)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        // The manifest goes first and uncompressed, so tools can identify the file from its first bytes.
        var manifest = new FolityManifest { SavedUtc = DateTimeOffset.UtcNow, Source = source };
        WriteJson(zip, "manifest.json", manifest, CompressionLevel.NoCompression);
        WriteJson(zip, "document.json", doc, CompressionLevel.Optimal);
        foreach (var img in doc.Images.Values.OrderBy(i => i.Index))
        {
            var e = zip.CreateEntry(ImagePath(img), CompressionLevel.NoCompression);
            using var es = e.Open();
            es.Write(img.Data);
        }
    }

    public static (PubDocument Document, FolityManifest Manifest) Load(string path)
    {
        using var fs = File.OpenRead(path);
        return Load(fs);
    }

    public static (PubDocument Document, FolityManifest Manifest) Load(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var manifest = ReadJson<FolityManifest>(zip, "manifest.json");
        if (!manifest.Format.StartsWith("folity/", StringComparison.Ordinal))
            throw new InvalidDataException($"Not a FoliTY document (format '{manifest.Format}').");
        if (manifest.Format != FolityManifest.CurrentFormat)
            throw new InvalidDataException($"This file was saved by a newer version of FoliTY (format '{manifest.Format}').");
        var doc = ReadJson<PubDocument>(zip, "document.json");
        foreach (var (k, img) in doc.Images.ToList())
        {
            var entry = zip.GetEntry(ImagePath(img)) ?? throw new InvalidDataException($"Picture {img.Index} is missing from the package.");
            using var es = entry.Open();
            using var ms = new MemoryStream();
            es.CopyTo(ms);
            doc.Images[k] = img with { Data = ms.ToArray() };
        }
        return (doc, manifest);
    }

    internal static string ImagePath(PubImage img) => $"images/{img.Index}.{img.Format switch
    {
        ImageFormat.Png => "png",
        ImageFormat.Jpeg or ImageFormat.JpegCmyk => "jpg",
        ImageFormat.Dib => "bmp",
        ImageFormat.Wmf => "wmf",
        ImageFormat.Emf => "emf",
        ImageFormat.Tiff => "tif",
        ImageFormat.Pict => "pict",
        _ => "bin",
    }}";

    private static void WriteJson<T>(ZipArchive zip, string name, T value, CompressionLevel level)
    {
        var e = zip.CreateEntry(name, level);
        using var s = e.Open();
        JsonSerializer.Serialize(s, value, Json);
    }

    private static T ReadJson<T>(ZipArchive zip, string name)
    {
        var e = zip.GetEntry(name) ?? throw new InvalidDataException($"The package has no {name}.");
        using var s = e.Open();
        return JsonSerializer.Deserialize<T>(s, Json) ?? throw new InvalidDataException($"{name} is empty.");
    }

    /// <summary>Colours are written as "#RRGGBB" or "#RRGGBBAA".</summary>
    private sealed class RgbaConverter : JsonConverter<Rgba>
    {
        public override Rgba Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var s = reader.GetString() ?? throw new JsonException("colour expected");
            if (s.Length is not (7 or 9) || s[0] != '#') throw new JsonException($"bad colour '{s}'");
            byte H(int i) => Convert.ToByte(s.Substring(i, 2), 16);
            return new Rgba(H(1), H(3), H(5), s.Length == 9 ? H(7) : (byte)255);
        }

        public override void Write(Utf8JsonWriter writer, Rgba value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }
}
