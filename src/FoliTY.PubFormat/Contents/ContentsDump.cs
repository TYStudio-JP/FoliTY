/* SPDX-License-Identifier: MPL-2.0
 * Copyright © 2026 TYStudio
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */
using OpenMcdf;

namespace FoliTY.PubFormat.Contents;

/// <summary>Developer diagnostics: prints the chunk directory and the raw blocks of every chunk.</summary>
public static class ContentsDump
{
    public static void Write(string path, TextWriter w, bool allBlocks = true)
    {
        using var fs = File.OpenRead(path);
        using var root = RootStorage.Open(fs, StorageModeFlags.LeaveOpen);
        if (!PubFile.TryReadAll(root, [], "Contents", out var bytes)) { w.WriteLine("no Contents stream"); return; }
        var warnings = new List<string>();
        var r = new ContentsReader(bytes, warnings);
        var chunks = r.ReadDirectory();
        foreach (var c in chunks)
        {
            w.WriteLine($"chunk seq={c.SeqNum} type={c.Type}(0x{c.TypeRaw:x}) parent={c.ParentSeqNum} offset=0x{c.Offset:x} end=0x{c.End:x}");
            if (!allBlocks) continue;
            foreach (var b in r.ChunkBlocks(c.Offset))
                WriteBlock(r, b, w, "  ", 0);
        }
        foreach (var x in warnings) w.WriteLine("warning: " + x);
    }

    private static void WriteBlock(ContentsReader r, Block b, TextWriter w, string indent, int depth)
    {
        if (b.Type == ContentsReader.StringContainer)
        {
            w.WriteLine($"{indent}id=0x{b.Id:x2} type=0x{b.Type:x2} string \"{r.StringOf(b)}\"");
            return;
        }
        if (!b.IsVariable)
        {
            w.WriteLine($"{indent}id=0x{b.Id:x2} type=0x{b.Type:x2} len={b.DataLength} data={b.Data} (0x{b.Data:x})");
            return;
        }
        w.WriteLine($"{indent}id=0x{b.Id:x2} type=0x{b.Type:x2} var len={b.DataLength}");
        if (depth > 6) return;
        // Containers 0x88/0x8a hold children right after the length; list-like 0x80/0x82 have an extra count first.
        var children = b.Type is 0x80 or 0x82 ? r.ListItems(b) : r.Children(b);
        foreach (var c in children)
            WriteBlock(r, c, w, indent + "  ", depth + 1);
    }
}
