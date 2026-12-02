/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FoliTY.App.Ui;

/// <summary>Small personal settings in %APPDATA%\FoliTY\settings.json. Unreadable or missing settings are ignored.</summary>
public static class Settings
{
    public static string StorePath { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FoliTY", "settings.json");

    /// <summary>The language the person chose; null to follow Windows.</summary>
    public static string? Language
    {
        get => Read()?["language"]?.GetValue<string>();
        set
        {
            var o = Read() ?? [];
            o["language"] = value;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
                File.WriteAllText(StorePath, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    private static JsonObject? Read()
    {
        try { return File.Exists(StorePath) ? JsonNode.Parse(File.ReadAllText(StorePath)) as JsonObject : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }
}
