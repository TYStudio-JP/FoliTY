/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using System.Text.Json;

namespace FoliTY.App.Ui;

/// <summary>Recently opened files, kept for this user only (%APPDATA%\FoliTY\recent.json). Losing the list is harmless.</summary>
public static class RecentFiles
{
    private const int Max = 6;

    public static string StorePath { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FoliTY", "recent.json");

    public static IReadOnlyList<string> Load()
    {
        try
        {
            if (!File.Exists(StorePath)) return [];
            return (JsonSerializer.Deserialize<List<string>>(File.ReadAllText(StorePath)) ?? []).Where(File.Exists).Take(Max).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    public static void Add(string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            var list = Load().Where(p => !string.Equals(p, full, StringComparison.OrdinalIgnoreCase)).Prepend(full).Take(Max).ToList();
            Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
            File.WriteAllText(StorePath, JsonSerializer.Serialize(list));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
