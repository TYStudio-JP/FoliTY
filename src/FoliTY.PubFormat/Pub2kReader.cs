/* SPDX-License-Identifier: MPL-2.0
 * Copyright © 2026 TYStudio
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 *
 * Parts of this file are derived from libmspub (MPL-2.0), MSPUBParser2k.cpp and MSPUBParser97.cpp,
 * https://github.com/LibreOffice/libmspub — see NOTICE.md.
 */
using System.Buffers.Binary;
using System.Text;
using FoliTY.PubFormat.Model;

namespace FoliTY.PubFormat;

/// <summary>
/// Page layout of the older "Contents" format (header byte 0x22): files saved by Publisher 98 and 2000 (text in the
/// Quill stream) and by Publisher 97 (text inside Contents). Shapes are fixed-layout records instead of the block
/// structure of later versions. See docs/format-notes.md, section 9.
/// </summary>
internal static class Pub2kReader
{
    // Chunk type markers (the first two bytes of a chunk).
    private const ushort TextBox97 = 0x0000, Image = 0x0002, Line = 0x0004, Rectangle = 0x0005, AutoShape = 0x0006,
        Ellipse = 0x0007, TextBox = 0x0008, Table = 0x000A, Group = 0x000F, Page = 0x0014, Document = 0x0015,
        ImageData = 0x0021, MasterLink = 0x002C, TableCells = 0x004F, Palette = 0x0047;

    private sealed record Chunk(ushort Id, ushort Parent, int Offset, int End, ushort Type);

    /// <summary>Byte offsets that differ between the Publisher 97 and the 98/2000 layout (libmspub's virtual getters).</summary>
    private sealed record Layout(bool Is97, ushort TextMarker, int TextIdOffset, int FirstLineOffset, int SecondLineOffset,
        int FillTypeOffset, int FillColorOffset)
    {
        public static readonly Layout Pub2000 = new(false, TextBox, 0x58, 0x2C, 0x35, 0x2A, 0x22);
        /// <summary>Publisher 98: as 2000, but the fill and first line sit two bytes earlier (found by comparing the
        /// same document saved by both versions; see docs/format-notes.md 9.3).</summary>
        public static readonly Layout Pub98 = new(false, TextBox, 0x58, 0x2A, 0x35, 0x28, 0x20);
        public static readonly Layout Pub97 = new(true, TextBox97, 0x46, 0x22, 0x2D, 0x20, 0x18);
    }

    /// <summary>Reads pages and shapes. <paramref name="hasQuill"/> selects the 98/2000 layout; without a Quill stream the
    /// file is a Publisher 97 file and its text is read from Contents too.</summary>
    public static PubDocument Read(byte[] c, bool hasQuill, List<string> warnings, out List<RawStory97> text97, out List<Rgba> palette)
    {
        text97 = [];
        palette = [];
        var chunks = ReadDirectory(c, warnings);
        var doc0 = chunks.FirstOrDefault(x => x.Type == Document);
        if (doc0 is null)
        {
            warnings.Add("Contents: no document chunk.");
            return new PubDocument { Family = PubFormatFamily.Pub2000 };
        }
        // Bit 0x40 of the document chunk's byte 0x0A was set in the Publisher 2000 sample and clear in the Publisher 97
        // and 98 samples: the only difference found in their headers (two samples; an assumption, not a known flag).
        var layout = !hasQuill ? Layout.Pub97 : (c[doc0.Offset + 0x0A] & 0x40) != 0 ? Layout.Pub2000 : Layout.Pub98;

        long width = U32(c, doc0.Offset + 0x14), height = U32(c, doc0.Offset + 0x18);
        var banner = layout.Is97 && U16(c, doc0.Offset + 0x12) == 0x0007;
        var doc = new PubDocument { Family = PubFormatFamily.Pub2000, PageWidth = width, PageHeight = height };

        // Palette: eight colours at 0xA0 into each palette chunk.
        foreach (var p in chunks.Where(x => x.Type == Palette))
            for (var j = 0; j < 8 && p.Offset + 0xA0 + 4 * j + 4 <= c.Length; j++)
                palette.Add(ColorBy2kHex(U32(c, p.Offset + 0xA0 + 4 * j)) ?? Rgba.Black);

        // Pictures (Windows metafiles), numbered in the order of their data chunks.
        var imageData = chunks.Where(x => x.Type == ImageData).ToList();
        for (var i = 0; i < imageData.Count; i++)
        {
            var d = imageData[i];
            var len = (int)Math.Min(U32(c, d.Offset + 4), (uint)Math.Max(0, c.Length - (d.Offset + 8)));
            doc.Images[i + 1] = new PubImage(i + 1, ImageFormat.Wmf, c.AsSpan(d.Offset + 8, len).ToArray());
        }

        // Pages: the document's page list, after the master page; empty trailing pages are internal.
        var pagesById = new Dictionary<ushort, Chunk>();
        foreach (var p in chunks.Where(x => x.Type == Page)) pagesById.TryAdd(p.Id, p);
        var pageList = TrailingArray(c, doc0).Where(pagesById.ContainsKey).ToList();
        var childrenOf = chunks.GroupBy(x => x.Parent).ToDictionary(g => g.Key, g => g.ToList());
        bool IsMaster(ushort id) => U16(c, pagesById[id].Offset + 4) != 0
            || (childrenOf.TryGetValue(id, out var k) && k.Any(x => x.Type == MasterLink));
        bool HasShapes(ushort id) => childrenOf.TryGetValue(id, out var k) && k.Any(x => IsShape(x.Type, layout));

        List<ushort> normal;
        if (pageList.Count > 0)
        {
            var master = pageList.FindIndex(IsMaster);
            normal = pageList.Skip(master + 1).ToList();
            if (master >= 0 && pageList.Take(master).Any(HasShapes))
                warnings.Add("Pages before the master page hold shapes; they are not shown.");
            for (var i = normal.Count - 1; i >= 0 && normal.Count - i <= 4 && !HasShapes(normal[i]); i--) normal.RemoveAt(i);
            foreach (var m in pageList.Where(IsMaster).Where(HasShapes))
                warnings.Add($"Master page {m:x} holds shapes; master pages of Publisher 98/2000 files are not drawn yet.");
        }
        else
        {
            // No page list: pages that hold shapes of their own size (the prototype page holds empty shapes only).
            warnings.Add("Contents: no page list in the document chunk; pages were guessed.");
            normal = pagesById.Keys.Where(id => !IsMaster(id) && childrenOf.TryGetValue(id, out var k)
                && k.Any(x => IsShape(x.Type, layout) && HasArea(c, x, layout))).ToList();
        }

        var expanded = new HashSet<ushort>();
        foreach (var pid in normal)
        {
            var page = new PubPage { SeqNum = pid };
            doc.Pages.Add(page);
            var kids = childrenOf.TryGetValue(pid, out var k) ? k.Where(x => IsShape(x.Type, layout)).ToList() : [];
            // Drawing order: the page's own list of shapes; any shape it misses follows in directory order.
            var order = TrailingArray(c, pagesById[pid]);
            var ordered = order.Select(id => kids.FirstOrDefault(x => x.Id == id)).Where(x => x is not null).Select(x => x!).ToList();
            ordered.AddRange(kids.Where(x => !ordered.Contains(x)));
            foreach (var s in ordered) AddShape(c, s, pid, layout, banner, doc, page, palette, imageData, childrenOf, expanded, 0, warnings);
        }

        if (layout.Is97) text97 = ReadText97(c, palette, warnings);
        return doc;
    }

    private static bool IsShape(ushort type, Layout layout) => type switch
    {
        Image or Line or Rectangle or AutoShape or Ellipse or Group => true,
        TextBox => !layout.Is97,
        TextBox97 => layout.Is97,
        Table => !layout.Is97,
        _ => false,
    };

    private static bool HasArea(byte[] c, Chunk s, Layout layout)
    {
        if (s.Offset + 22 > c.Length) return false;
        return BinaryPrimitives.ReadInt32LittleEndian(c.AsSpan(s.Offset + 6)) != BinaryPrimitives.ReadInt32LittleEndian(c.AsSpan(s.Offset + 14))
            || BinaryPrimitives.ReadInt32LittleEndian(c.AsSpan(s.Offset + 10)) != BinaryPrimitives.ReadInt32LittleEndian(c.AsSpan(s.Offset + 18));
    }

    private static void AddShape(byte[] c, Chunk ch, ushort pageId, Layout layout, bool banner, PubDocument doc, PubPage page,
        List<Rgba> palette, List<Chunk> imageData, Dictionary<ushort, List<Chunk>> childrenOf, HashSet<ushort> expanded,
        int depth, List<string> warnings)
    {
        if (depth > 100) return;
        if (doc.Shapes.ContainsKey(ch.Id))
        {
            warnings.Add($"Shape id {ch.Id:x} is used twice; the second one is ignored.");
            return;
        }
        if (ch.Offset + 0x40 > c.Length || ch.End > c.Length)
        {
            warnings.Add($"Shape {ch.Id:x}: truncated.");
            return;
        }
        var o = ch.Offset;
        var kind = ch.Type switch { Group => ShapeKind.Group, Table => ShapeKind.Table, _ => ShapeKind.Shape };
        var s = new PubShape { SeqNum = ch.Id, Kind = kind, ParentSeqNum = ch.Parent };
        doc.Shapes[ch.Id] = s;

        int Coord(int at)
        {
            var v = BinaryPrimitives.ReadInt32LittleEndian(c.AsSpan(o + at));
            // Publisher 97 measures from a point 25 inches (120 for banners) up and left of the page centre.
            return layout.Is97 ? (int)Math.Max(int.MinValue, (long)v - (banner ? 120L : 25L) * 914400) : v;
        }
        long xs = Coord(6), ys = Coord(10), xe = Coord(14), ye = Coord(18);
        (xs, xe) = (Math.Min(xs, xe), Math.Max(xs, xe));
        (ys, ye) = (Math.Min(ys, ye), Math.Max(ys, ye));
        s.Bounds = new RectEmu(doc.PageWidth / 2 + xs, doc.PageHeight / 2 + ys, xe - xs, ye - ys);

        var isRect = false;
        var flagsOffset = 0;
        switch (ch.Type)
        {
            case Group:
                // Children are drawn in directory order; the group itself has no rotation of its own (libmspub).
                if (expanded.Add(ch.Id) && childrenOf.TryGetValue(ch.Id, out var kids))
                    foreach (var k in kids.Where(x => IsShape(x.Type, layout)))
                        AddShape(c, k, pageId, layout, banner, doc, page, palette, imageData, childrenOf, expanded, depth + 1, warnings);
                return;
            case Line:
                s.ShapeType = 20;
                flagsOffset = 0x41;
                break;
            case Image:
                s.ShapeType = 75;
                isRect = true;
                var di = imageData.FindIndex(d => d.Parent == ch.Id);
                if (di >= 0) s.ImageIndex = di + 1;
                break;
            case Rectangle:
                s.ShapeType = 1;
                isRect = true;
                break;
            case AutoShape:
                s.ShapeType = AutoShapeType(c[o + 0x31]) ?? 1;
                if (AutoShapeType(c[o + 0x31]) is null) warnings.Add($"Shape {ch.Id:x}: unknown Publisher 2000 shape {c[o + 0x31]:x}; drawn as a rectangle.");
                flagsOffset = 0x33;
                break;
            case Ellipse:
                s.ShapeType = 3;
                break;
            case Table:
                s.ShapeType = 201;
                isRect = true;
                ReadTable(c, ch, s, childrenOf, warnings);
                break;
            default: // text box
                s.ShapeType = 202;
                isRect = true;
                s.TextId = U16(c, o + layout.TextIdOffset);
                break;
        }

        if (ch.Type is not (Line or Group))
        {
            var r = U16(c, o + 4);
            s.RotationDegrees = r == 0 ? 0 : (360.0 - r / 10.0) % 360.0;
        }
        if (flagsOffset > 0 && o + flagsOffset < c.Length)
        {
            var flags = c[o + flagsOffset];
            s.FlipV = (flags & 0x01) != 0;
            s.FlipH = (flags & 0x12) != 0; // libmspub: "this is a guess"
        }

        if (ch.Type != Image && c[o + layout.FillTypeOffset] == 2)
            s.Fill = new SolidFill(Resolve(U32(c, o + layout.FillColorOffset), palette));

        Stroke? Side(int at)
        {
            var w = c[o + at];
            return w == 0 ? null : new Stroke(Resolve(U32(c, o + at + 1), palette), LineWidthQuarterPoints(w) * 3175L);
        }
        var left = Side(layout.FirstLineOffset);
        if (isRect && ch.Type != Table)
        {
            var at = layout.SecondLineOffset;
            s.Strokes = [Side(at), Side(at + 6), Side(at + 12), left];
            if (s.Strokes.All(x => x is null)) s.Strokes = [];
            // Four equal sides are one outline (as Publisher 2002 and later store them).
            else if (s.Strokes.All(x => x is not null && x == s.Strokes[0])) s.Strokes = [s.Strokes[0]];
        }
        else if (ch.Type != Table && left is not null) s.Strokes = [left];

        page.DrawingOrder.Add(ch.Id);
    }

    /// <summary>Table geometry: column widths and row heights in the table chunk, cells in its 0x4F child.</summary>
    private static void ReadTable(byte[] c, Chunk ch, PubShape s, Dictionary<ushort, List<Chunk>> childrenOf, List<string> warnings)
    {
        var o = ch.Offset;
        s.TextId = U16(c, o + 0x66);
        var cells = new List<TableCell>();
        if (childrenOf.TryGetValue(ch.Id, out var kids) && kids.FirstOrDefault(k => k.Type == TableCells) is { } cc)
        {
            var n = U16(c, cc.Offset + 0x0A);
            var size = U16(c, cc.Offset + 0x0E);
            for (var i = 0; i < n && size >= 6 && cc.Offset + 0x14 + (i + 1) * size <= cc.End; i++)
            {
                var e = cc.Offset + 0x14 + i * size;
                cells.Add(new TableCell(c[e + 2], c[e + 3], c[e + 4], c[e + 5]));
            }
        }
        if (cells.Count == 0)
        {
            warnings.Add($"Table {ch.Id:x}: no cells found; drawn as a plain frame.");
            return;
        }
        var cols = cells.Max(x => x.EndColumn) + 1;
        var rows = cells.Max(x => x.EndRow) + 1;
        // Sizes: an array of (end position, size) pairs, columns first, then rows.
        var count = U16(c, o + 0x74);
        var entry = U16(c, o + 0x78);
        if (count != cols + rows || entry != 8 || o + 0x7E + count * 8 > ch.End)
        {
            warnings.Add($"Table {ch.Id:x}: expected {cols}×{rows} sizes, found {count} entries of {entry} bytes.");
            return;
        }
        // The stored sizes, as for Publisher 2002 and later (the end positions are not used there either).
        var sizes = Enumerable.Range(0, count).Select(i => (long)U32(c, o + 0x7E + i * 8 + 4)).ToList();
        s.Table = new TableGeometry(sizes.Take(cols).ToList(), sizes.Skip(cols).ToList(), cells);
    }

    /// <summary>The array at the end of a chunk: [count u16][count u16][element size u16 = 2][4 bytes][count × u16].</summary>
    private static List<ushort> TrailingArray(byte[] c, Chunk ch)
    {
        var len = ch.End - ch.Offset;
        for (var n = 0; 10 + 2 * n <= len; n++)
        {
            var h = ch.End - 10 - 2 * n;
            if (h < ch.Offset + 2) break;
            if (U16(c, h) == n && U16(c, h + 2) == n && U16(c, h + 4) == 2)
                return Enumerable.Range(0, n).Select(i => U16(c, h + 10 + 2 * i)).ToList();
        }
        return [];
    }

    private static List<Chunk> ReadDirectory(byte[] c, List<string> warnings)
    {
        var list = new List<Chunk>();
        if (c.Length < 0x1A) return list;
        var trailer = (int)Math.Min(U32(c, 0x16), (uint)c.Length);
        if (trailer + 2 > c.Length) return list;
        var n = U16(c, trailer);
        var entries = new List<(ushort id, ushort parent, int offset)>();
        for (var i = 0; i < n && trailer + 2 + 10 * (i + 1) <= c.Length; i++)
        {
            var e = trailer + 2 + 10 * i;
            entries.Add((U16(c, e + 2), U16(c, e + 4), (int)Math.Min(U32(c, e + 6), (uint)c.Length)));
        }
        // A chunk ends where the next one in the file starts (the directory is not always in file order).
        var starts = entries.Select(e => e.offset).Append(trailer).Distinct().Order().ToList();
        foreach (var (id, parent, offset) in entries)
        {
            if (offset + 2 > c.Length) { warnings.Add($"Contents: chunk {id:x} lies outside the stream."); continue; }
            var next = starts.FirstOrDefault(x => x > offset, trailer);
            list.Add(new Chunk(id, parent, offset, Math.Max(offset, next), U16(c, offset)));
        }
        return list;
    }

    private static int LineWidthQuarterPoints(byte w) =>
        w == 0x81 ? 0 : w > 0x81 ? (w - 0x81) / 3 * 4 + (w - 0x81) % 3 + 1 : w * 4;

    /// <summary>Publisher 2000 preset shapes (libmspub getShapeType) as Office Art shape types.</summary>
    private static int? AutoShapeType(byte b) => b switch
    {
        0x01 => 6, 0x03 => 68, 0x04 => 12, 0x05 => 74, 0x06 => 5, 0x07 => 7, 0x09 => 70, 0x0A => 59, 0x0B => 64,
        0x0C => 4, 0x0D => 8, 0x0E => 55, 0x0F => 91, 0x10 => 92, 0x12 => 56, 0x13 => 15, 0x15 => 101, 0x16 => 71,
        0x18 => 9, 0x1C => 72, 0x1D => 95, 0x1E => 10, 0x1F => 11, 0x20 => 16, 0x22 => 73,
        _ => null,
    };

    /// <summary>Resolves a Publisher 2000 colour reference: user palette entry, fixed palette entry or RGB.</summary>
    internal static Rgba Resolve(uint reference, List<Rgba> palette)
    {
        var kind = (reference >> 24) & 0xFF;
        if (kind is 0xC0 or 0xE0)
        {
            var i = (int)(reference & 0xFF);
            return i < palette.Count ? palette[i] : Rgba.Black;
        }
        return ColorBy2kHex(reference) ?? Rgba.Black;
    }

    private static Rgba? ColorBy2kHex(uint hex) => ((hex >> 24) & 0xFF) switch
    {
        0x80 or 0x00 => FixedColor((byte)(hex & 0xFF)),
        0x90 or 0x20 => new Rgba((byte)(hex & 0xFF), (byte)((hex >> 8) & 0xFF), (byte)((hex >> 16) & 0xFF)),
        _ => null,
    };

    private static readonly uint[] Fixed =
    [
        0x000000, 0xFFFFFF, 0xFF0000, 0x00FF00, 0x0000FF, 0xFFFF00, 0x00FFFF, 0xFF00FF, 0x808080, 0xC0C0C0, 0x800000,
        0x008000, 0x000080, 0x808000, 0x008080, 0x800080, 0xFF9933, 0x330033, 0x000099, 0x009900, 0x999900, 0xCC6600,
        0x990000, 0xCC99CC, 0x6666FF, 0x66FF66, 0xFFFF99, 0xFFCC99, 0xFF6666, 0xFF9900, 0x0066FF, 0xFFCC00, 0x990033,
        0x663300, 0x424242, 0xFF9966, 0x993300, 0xFF6600, 0x333300, 0x99CC00, 0xFFFF99, 0x003300, 0x339966, 0xCCFFCC,
        0x003366, 0x33CCCC, 0xCCFFFF, 0x3366FF, 0x00CCFF, 0x99CCFF, 0x333399, 0x666699, 0x993366, 0xCC99FF, 0x333333,
        0x969696,
    ];

    private static Rgba? FixedColor(byte i) =>
        i < Fixed.Length ? new Rgba((byte)(Fixed[i] >> 16), (byte)((Fixed[i] >> 8) & 0xFF), (byte)(Fixed[i] & 0xFF)) : null;

    // ------------------------------------------------------------------ Publisher 97 text (inside Contents)

    internal sealed record RawSpan97(string Text, CharFormat Format);
    internal sealed record RawStory97(uint Id, List<List<RawSpan97>> Paragraphs);

    /// <summary>Publisher 97 keeps all text in one block of Contents: shapes end at 0x0C, paragraphs at CR LF, and
    /// character formatting sits in 512-byte property pages (libmspub parseContentsTextIfNecessary).</summary>
    internal static List<RawStory97> ReadText97(byte[] c, List<Rgba> palette, List<string> warnings)
    {
        var stories = new List<RawStory97>();
        if (c.Length < 0x16) return stories;
        var at = (int)U32(c, 0x12) + 14;
        if (at + 16 > c.Length) { warnings.Add("Publisher 97 text: header outside the stream."); return stories; }
        var textStart = (int)U32(c, at);
        var textEnd = (int)U32(c, at + 4);
        int prop1 = U16(c, at + 8), prop2 = U16(c, at + 10);
        if (textStart < 0 || textEnd < textStart || textEnd > c.Length) { warnings.Add("Publisher 97 text: bad text range."); return stories; }
        var chars = c.AsSpan(textStart, textEnd - textStart).ToArray();
        var spans = SpanInfo97(c, prop1, prop2, palette);

        var encoding = GuessEncoding97(chars, warnings);
        var paraEnds = new List<int>();
        var shapeEnds = new List<int>();
        for (var i = 0; i < chars.Length; i++)
        {
            if (i > 0 && chars[i - 1] == 0x0D && chars[i] == 0x0A) paraEnds.Add(i + 1);
            else if (chars[i] == 0x0C) shapeEnds.Add(i + 1);
        }

        int iPara = 0, iSpan = 0, pos = 0;
        for (var sh = 0; sh < shapeEnds.Count; sh++)
        {
            var shapeEnd = Math.Min(shapeEnds[sh], chars.Length);
            var paras = new List<List<RawSpan97>>();
            while (pos < shapeEnd)
            {
                var paraEnd = iPara < paraEnds.Count ? paraEnds[iPara++] : shapeEnd;
                if (paraEnd > shapeEnd) { iPara--; paraEnd = shapeEnd; }
                var runs = new List<RawSpan97>();
                while (pos < paraEnd)
                {
                    var (spanEnd, format) = iSpan < spans.Count ? spans[iSpan++] : (paraEnd, new CharFormat());
                    if (spanEnd > paraEnd) { iSpan--; spanEnd = paraEnd; }
                    if (spanEnd <= pos) continue;
                    var bytes = new List<byte>();
                    for (var i = pos; i < spanEnd; i++)
                    {
                        var b = chars[i];
                        if (b == 0x0B) bytes.Add((byte)'\v');                       // line break
                        else if (b == 0x0D && i + 1 < spanEnd && chars[i + 1] == 0x0A) { i++; bytes.Add((byte)'\r'); }
                        else if (b is 0x0C or 0x0A) { }                               // shape end / stray LF
                        else bytes.Add(b);
                    }
                    runs.Add(new RawSpan97(encoding.GetString(bytes.ToArray()), format));
                    pos = spanEnd;
                }
                paras.Add(runs);
            }
            stories.Add(new RawStory97((uint)sh, paras));
        }
        return stories;
    }

    private static List<(int End, CharFormat Format)> SpanInfo97(byte[] c, int prop1, int prop2, List<Rgba> palette)
    {
        var ret = new List<(int, CharFormat)>();
        uint baseOffset = 0;
        for (var i = prop1; i < prop2; i++)
        {
            var page = i * 0x200;
            if (page + 0x200 > c.Length) break;
            var n = c[page + 0x1FF];
            var start = U32(c, page);
            if (i == prop1) baseOffset = start;
            var ends = new List<int>();
            var p = page + 4;
            for (var j = 0; j < n && p + 4 <= page + 0x1FF; j++, p += 4) ends.Add((int)(U32(c, p) - baseOffset));
            var styleIndex = new List<byte>();
            for (var j = 0; j < ends.Count && p < page + 0x1FF; j++, p++) styleIndex.Add(c[p]);
            while (p < page + 0x200 && c[p] == 0) p++;
            var styles = new Dictionary<byte, CharFormat>();
            while (p < page + 0x1FF)
            {
                int len = c[p];
                var index = (byte)((p - page) / 2);
                styles[index] = CharStyle97(c, p + 1, Math.Min(len, page + 0x1FF - (p + 1)), palette);
                p += 1 + len;
            }
            for (var j = 0; j < ends.Count; j++)
                ret.Add((ends[j], j < styleIndex.Count && styles.TryGetValue(styleIndex[j], out var f) ? f : new CharFormat()));
        }
        return ret;
    }

    private static CharFormat CharStyle97(byte[] c, int at, int length, List<Rgba> palette)
    {
        var f = new CharFormat();
        var sizeDelta = 0;
        if (length >= 1) f = f with { Bold = (c[at] & 1) != 0, Italic = (c[at] & 2) != 0 };
        if (length >= 9 && (c[at + 8] & 1) != 0) f = f with { Underline = UnderlineKind.Single };
        if (length >= 5) sizeDelta = length >= 6 ? BinaryPrimitives.ReadInt16LittleEndian(c.AsSpan(at + 4)) : (sbyte)c[at + 4];
        if (length >= 16) f = f with { Color = Resolve(U32(c, at + 0x0C), palette) };
        return f with { SizePt = 10 + sizeDelta / 2.0 };
    }

    /// <summary>Publisher 97 text is in the Windows code page of the system that wrote it, and the file does not say
    /// which. Text whose letters are almost all in the upper half of the code page reads as Cyrillic (Windows-1251);
    /// anything else as Windows-1252. This is a guess, so it is reported.</summary>
    private static Encoding GuessEncoding97(byte[] chars, List<string> warnings)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        int high = 0, low = 0;
        foreach (var b in chars)
        {
            if (b >= 0xC0) high++;
            else if (b is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z') low++;
        }
        if (high >= 4 && high > 2 * low)
        {
            warnings.Add("Publisher 97 text: the code page is not stored; the text was read as Cyrillic (Windows-1251) because it looks like it.");
            return Encoding.GetEncoding(1251);
        }
        return Encoding.GetEncoding(1252);
    }

    private static ushort U16(byte[] c, int at) => at >= 0 && at + 2 <= c.Length ? BinaryPrimitives.ReadUInt16LittleEndian(c.AsSpan(at)) : (ushort)0;
    private static uint U32(byte[] c, int at) => at >= 0 && at + 4 <= c.Length ? BinaryPrimitives.ReadUInt32LittleEndian(c.AsSpan(at)) : 0;
}
