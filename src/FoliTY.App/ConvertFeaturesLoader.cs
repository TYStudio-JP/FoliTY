/* SPDX-License-Identifier: PolyForm-Noncommercial-1.0.0
 * Copyright © 2026 TYStudio
 * Required Notice: Copyright © 2026 TYStudio (tystudiojp@gmail.com)
 *
 * Free for noncommercial use under the PolyForm Noncommercial License 1.0.0 (LICENSES/PolyForm-Noncommercial-1.0.0.txt):
 * personal use, study, education, non-profit organizations and government. Other uses of this source code need written
 * permission from TYStudio: tystudiojp@gmail.com. (The FoliTY app itself is free for everyone, commercial use included.)
 */
using System.Reflection;
using System.Runtime.Loader;
using Avalonia.Controls;
using FoliTY.PubFormat.Model;
using FoliTY.Render;

namespace FoliTY.App;

/// <summary>Word and PowerPoint export and batch conversion (free). They live in FoliTY.Convert.dll, which only the official build contains.</summary>
public interface IConvertFeatures
{
    /// <summary>Writes an editable Word document; returns notes about what could not be carried over.</summary>
    string ExportWord(PubDocument doc, string path, PageRenderer renderer);

    /// <summary>Writes an editable PowerPoint presentation; returns notes about what could not be carried over.</summary>
    string ExportPowerPoint(PubDocument doc, string path, PageRenderer renderer);

    /// <summary>The window that converts whole folders.</summary>
    Window CreateBatchWindow();
}

public static class ConvertFeaturesLoader
{
    private static readonly Lazy<IConvertFeatures?> Instance = new(Load);

    /// <summary>These features, or null in a build without them (for example one built from the public source).</summary>
    public static IConvertFeatures? Features => Instance.Value;

    private static IConvertFeatures? Load()
    {
        var dir = AppContext.BaseDirectory;
        var path = Path.Combine(dir, "FoliTY.Convert.dll");
        if (!File.Exists(path)) return null;
        // Its own dependencies (the Office file libraries) sit next to it but are not in FoliTY's dependency list.
        AssemblyLoadContext.Default.Resolving += (ctx, name) =>
        {
            var candidate = Path.Combine(dir, name.Name + ".dll");
            return File.Exists(candidate) ? ctx.LoadFromAssemblyPath(candidate) : null;
        };
        try
        {
            var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
            var type = assembly.GetTypes().FirstOrDefault(t => typeof(IConvertFeatures).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false });
            return type is null ? null : (IConvertFeatures?)Activator.CreateInstance(type);
        }
        catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or ReflectionTypeLoadException or TargetInvocationException)
        {
            return null; // a damaged or mismatched add-on: run without these features
        }
    }
}
