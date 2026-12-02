/* SPDX-License-Identifier: MPL-2.0
 * Copyright © 2026 TYStudio
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 *
 * Parts of this file are derived from libmspub (MPL-2.0),
 * https://github.com/LibreOffice/libmspub — see NOTICE.md.
 */
using System.Buffers.Binary;
using FoliTY.PubFormat.Contents;
using FoliTY.PubFormat.Model;

namespace FoliTY.PubFormat.Quill;

/// <summary>Character formatting as stored (unresolved). Booleans are toggles relative to the paragraph's default style.</summary>
internal sealed record RawCharStyle
{
    public bool Bold, Italic, Outline, Shadow, SmallCaps, AllCaps, Emboss, Engrave;
    public UnderlineKind? Underline;
    public double? SizePt;
    public int ColorIndex = -1;
    public uint? FontIndex;
    public SuperSub SuperSub;
    public double? ScalePercent;
    public uint? Lcid;
    /// <summary>Block 0x00: set on field characters (0xFF05 on the "#" of "Page #"; 6 on a hyperlink mark).</summary>
    public uint? FieldCode;
    /// <summary>Blocks not interpreted (id → value), for diagnostics.</summary>
    public Dictionary<byte, uint> Unknown = [];
}

internal sealed record RawParaStyle
{
    public HAlign? Align;
    public (LineSpacingKind Kind, double Amount)? LineSpacing;
    public long? SpaceBefore, SpaceAfter, LeftIndent, RightIndent;
    public long? FirstLineIndent;
    public List<long> Tabs = [];
    public int? DropCapLines, DropCapLetters;
    public uint? DefaultCharStyleIndex;
    public bool IsList;
    public uint BulletChar;
}

internal sealed record RawSpan(string Text, RawCharStyle Style);
internal sealed record RawParagraph(List<RawSpan> Spans, RawParaStyle Style);
internal sealed record RawStory(uint Id, List<RawParagraph> Paragraphs, string Text, List<int> CellEnds);

/// <summary>Everything read from Quill/QuillSub/CONTENTS.</summary>
internal sealed class QuillData
{
    public List<RawStory> Stories { get; } = [];
    public List<string> Fonts { get; } = [];
    /// <summary>Text colours as raw Office colour references (resolved against the document palette later).</summary>
    public List<uint> TextColors { get; } = [];
    public List<RawCharStyle> DefaultCharStyles { get; } = [];
    public List<RawParaStyle> DefaultParaStyles { get; } = [];
}

internal static class QuillReader
{
    private sealed record ChunkRef(string Name, ushort Id, string Name2, uint Offset, uint Length);
    private sealed record SpanRef(uint Last, RawCharStyle Style);
    private sealed record ParaRef(uint Last, RawParaStyle Style);

    public static QuillData Read(byte[] q, List<string> warnings)
    {
        var data = new QuillData();
        var blocks = new ContentsReader(q, warnings); // Quill styles use the same block encoding as Contents
        var chunks = ReadChunkReferences(q, warnings);

        var lengths = new List<uint>();
        var ids = new List<uint>();
        var spans = new List<SpanRef>();
        var paras = new List<ParaRef>();
        var cellEnds = new Dictionary<int, List<int>>();
        ChunkRef? text = null;
        var stshSeen = 0;

        foreach (var c in chunks)
        {
            var o = (int)c.Offset;
            if (o < 0 || o >= q.Length) { warnings.Add($"Quill chunk {c.Name} offset out of range."); continue; }
            switch (c.Name)
            {
                case "TEXT":
                    text = c;
                    break;
                case "STRS":
                {
                    var n = U32(q, o);
                    var start = (long)o + 4 + U32(q, o + 4);
                    for (var i = 0L; i < n && start + 4 * (i + 1) <= q.Length; i++)
                        lengths.Add(U32(q, (int)(start + 4 * i)));
                    break;
                }
                case "SYID":
                {
                    var n = U32(q, o + 4);
                    for (var i = 0L; i < n && o + 8 + 4 * (i + 1) <= q.Length; i++)
                        ids.Add(U32(q, (int)(o + 8 + 4 * i)));
                    break;
                }
                case "PL  ":
                    ReadColors(q, o, blocks, data.TextColors);
                    break;
                case "FDPC":
                    spans.AddRange(ReadFormatRuns(q, o, (int)c.Offset, p => new SpanRef(p.last, ReadCharStyle(blocks, p.styleOffset))));
                    break;
                case "FDPP":
                    paras.AddRange(ReadFormatRuns(q, o, (int)c.Offset, p => new ParaRef(p.last, ReadParaStyle(blocks, p.styleOffset))));
                    break;
                case "STSH":
                    // The second STSH chunk holds the default character/paragraph styles (libmspub's finding).
                    if (stshSeen++ == 1) ReadDefaultStyles(q, o, blocks, data);
                    break;
                case "FONT":
                    ReadFonts(q, o, data.Fonts);
                    break;
                case "TCD ":
                {
                    var n = U32(q, o) + 1;
                    var list = new List<int>();
                    for (var i = 0L; i < n && o + 0xC + 4 * (i + 1) <= q.Length; i++)
                    {
                        // Offsets are in UTF-16 units (not bytes): each one points at the paragraph mark that closes the
                        // cell, except the last, which is the story length. Checked against the text of Sample*.pub, where
                        // 15, 25, 39, 54, 66, 80 are exactly the positions of the closing marks and the length.
                        var v = U32(q, (int)(o + 0xC + 4 * i));
                        list.Add((int)Math.Min(int.MaxValue, i != n - 1 ? v + 1L : v));
                    }
                    cellEnds[c.Id] = list;
                    break;
                }
            }
        }

        if (text is null) { warnings.Add("Quill: no TEXT chunk."); return data; }
        if (ids.Count != lengths.Count)
            warnings.Add($"Quill: {ids.Count} story ids but {lengths.Count} story lengths.");

        // Walk the TEXT chunk once, cutting it into stories, paragraphs and character runs.
        // Run and paragraph boundaries are absolute stream offsets ("last" = offset of the end of the run).
        var pos = (long)text.Offset;
        var si = 0;
        var pi = 0;
        var defaultChar = new RawCharStyle();
        var defaultPara = new RawParaStyle();
        for (var s = 0; s < Math.Min(ids.Count, lengths.Count); s++)
        {
            var storyStart = pos;
            var units = (long)lengths[s];
            if (storyStart + units * 2 > q.Length)
            {
                warnings.Add($"Quill: story {ids[s]} runs past the end of the stream; truncated.");
                units = Math.Max(0, (q.Length - storyStart) / 2);
            }
            var full = System.Text.Encoding.Unicode.GetString(q, (int)storyStart, (int)(units * 2));
            var paragraphs = new List<RawParagraph>();
            var spanList = new List<RawSpan>();
            var runStart = 0;
            for (var k = 0; k < units; k++)
            {
                var consumed = pos + 2 * (k + 1); // absolute offset just after this character
                var spanEnds = si < spans.Count && consumed >= spans[si].Last;
                var paraEnds = pi < paras.Count && consumed >= paras[pi].Last;
                if (spanEnds || paraEnds)
                {
                    var style = si < spans.Count ? spans[si].Style : defaultChar;
                    if (k + 1 > runStart) spanList.Add(new RawSpan(full[runStart..(k + 1)], style));
                    runStart = k + 1;
                    if (spanEnds) si++;
                    if (paraEnds)
                    {
                        if (spanList.Count > 0) paragraphs.Add(new RawParagraph(spanList, paras[pi].Style));
                        spanList = [];
                        pi++;
                    }
                }
            }
            if (runStart < units)
                spanList.Add(new RawSpan(full[runStart..], si < spans.Count ? spans[si].Style : defaultChar));
            if (spanList.Count > 0)
                paragraphs.Add(new RawParagraph(spanList, pi < paras.Count ? paras[pi].Style : defaultPara));
            pos += units * 2;
            data.Stories.Add(new RawStory(ids[s], paragraphs, full, cellEnds.TryGetValue(s, out var ce) ? ce : []));
        }
        return data;
    }

    private static IEnumerable<T> ReadFormatRuns<T>(byte[] q, int o, int chunkOffset, Func<(uint last, int styleOffset), T> make)
    {
        if (o + 8 > q.Length) yield break;
        var n = BinaryPrimitives.ReadUInt16LittleEndian(q.AsSpan(o));
        var lastsAt = o + 8;
        var offsAt = lastsAt + 4 * n;
        if (offsAt + 2 * n > q.Length) yield break;
        for (var i = 0; i < n; i++)
        {
            var last = U32(q, lastsAt + 4 * i);
            var rel = BinaryPrimitives.ReadUInt16LittleEndian(q.AsSpan(offsAt + 2 * i));
            yield return make((last, chunkOffset + rel));
        }
    }

    private static void ReadColors(byte[] q, int o, ContentsReader blocks, List<uint> colors)
    {
        var n = U32(q, o);
        var p = (long)o + 12;
        for (var i = 0L; i < n && p + 4 <= q.Length; i++)
        {
            var len = U32(q, (int)p);
            if (len < 4) break;
            foreach (var b in blocks.Blocks((int)p + 4, (int)Math.Min(q.Length, p + len)))
                if (b.Id == 0x01) colors.Add(b.Data);
            p += len;
        }
    }

    private static void ReadFonts(byte[] q, int o, List<string> fonts)
    {
        var n = U32(q, o + 4);
        var p = (long)o + 8 + 12 + 4L * n;
        for (var i = 0L; i < n && p + 2 <= q.Length; i++)
        {
            var nameLen = BinaryPrimitives.ReadUInt16LittleEndian(q.AsSpan((int)p));
            p += 2;
            if (nameLen > 0)
            {
                if (p + nameLen * 2L > q.Length) break;
                fonts.Add(System.Text.Encoding.Unicode.GetString(q, (int)p, nameLen * 2).TrimEnd('\0'));
                p += nameLen * 2L;
            }
            p += 4;
        }
    }

    private static void ReadDefaultStyles(byte[] q, int o, ContentsReader blocks, QuillData data)
    {
        var n = Math.Min(U32(q, o + 4), (uint)q.Length);
        var offs = (long)o + 8 + 12;
        for (var i = 0L; i < n && offs + 4 * (i + 1) <= q.Length; i++)
        {
            var at = (long)o + 20 + U32(q, (int)(offs + 4 * i)) + 2; // skip a UInt16 before each style
            if (at >= q.Length) continue;
            if (i % 2 == 0) data.DefaultCharStyles.Add(ReadCharStyle(blocks, (int)at));
            else data.DefaultParaStyles.Add(ReadParaStyle(blocks, (int)at));
        }
    }

    internal static RawCharStyle ReadCharStyle(ContentsReader r, int at)
    {
        var s = new RawCharStyle();
        var len = r.U32(at);
        foreach (var b in r.Blocks(at + 4, (int)Math.Min(r.Bytes.Length, at + (long)len)))
        {
            switch (b.Id)
            {
                case 0x02: s.Bold = true; break;
                case 0x03: s.Italic = true; break;
                case 0x04: s.Outline = true; break;
                case 0x05: s.Shadow = true; break;
                case 0x0C: s.SizePt = b.Data * 72.0 / 914400.0; break;
                case 0x0F: s.SuperSub = b.Data switch { 1 => SuperSub.Superscript, 2 => SuperSub.Subscript, _ => SuperSub.None }; break;
                case 0x12: s.Lcid = b.Data; break;
                case 0x00 when !b.IsVariable: s.FieldCode = b.Data; s.Unknown[0x00] = b.Data; break;
                case 0x13: s.SmallCaps = true; break;
                case 0x14: s.AllCaps = true; break;
                case 0x16: s.Emboss = true; break;
                case 0x17: s.Engrave = true; break;
                case 0x1E: s.Underline = ToUnderline(b.Data); break;
                case 0x20: s.ScalePercent = b.Data / 10.0; break;
                case 0x2E: s.ColorIndex = (int)b.Data; break;
                case 0x44:
                    foreach (var c in r.Children(b))
                        if (c.Id == 0x00) { s.ColorIndex = (int)c.Data; break; }
                    break;
                case 0x39: s.Unknown[0x39] = b.Data; break;
                case 0x24:
                    foreach (var c in r.Children(b))
                    {
                        if (c.Type != ContentsReader.GeneralContainer) continue;
                        var first = r.Children(c).FirstOrDefault();
                        s.FontIndex = first.Data;
                        break;
                    }
                    // Publisher 98/2000: no inner container; child 0x00 holds the font index directly (the same
                    // document saved by Publisher 2002 stores the same index in the container).
                    if (s.FontIndex is null)
                        foreach (var c in r.Children(b))
                            if (c.Id == 0x00 && !c.IsVariable) { s.FontIndex = c.Data; break; }
                    break;
                default:
                    if (!b.IsVariable) s.Unknown[b.Id] = b.Data;
                    break;
            }
        }
        return s;
    }

    internal static RawParaStyle ReadParaStyle(ContentsReader r, int at)
    {
        var s = new RawParaStyle();
        var len = r.U32(at);
        foreach (var b in r.Blocks(at + 4, (int)Math.Min(r.Bytes.Length, at + (long)len)))
        {
            switch (b.Id)
            {
                case 0x04:
                    s.Align = (b.Data & 0xFF) switch { 1 => HAlign.Right, 2 => HAlign.Center, 6 => HAlign.Justify, _ => HAlign.Left };
                    break;
                case 0x19: s.DefaultCharStyleIndex = b.Data; break;
                case 0x34:
                    // Odd values: exact spacing in eighths of an EMU; even with bit 1: multiple of single spacing
                    // expressed as EMUs at a 96 pt font (libmspub's reading).
                    if ((b.Data & 1) != 0) s.LineSpacing = (LineSpacingKind.Exactly, (b.Data - 1) / 8.0 * 72 / 914400);
                    else if ((b.Data & 2) != 0) s.LineSpacing = (LineSpacingKind.Multiple, (b.Data - 2) / 914400.0 * 72 / 96);
                    break;
                case 0x12: s.SpaceBefore = b.Data; break;
                case 0x13: s.SpaceAfter = b.Data; break;
                case 0x0C: s.FirstLineIndent = (int)b.Data; break;
                case 0x0D: s.LeftIndent = b.Data; break;
                case 0x0E: s.RightIndent = b.Data; break;
                case 0x08: s.DropCapLines = (int)b.Data; break;
                case 0x2D: s.DropCapLetters = (int)b.Data; break;
                case 0x32:
                    foreach (var arr in r.Children(b).Where(x => x.Id == 0x28))
                        foreach (var entry in r.Children(arr).Where(x => x.Type == ContentsReader.GeneralContainer))
                        {
                            var amount = r.Children(entry).FirstOrDefault();
                            if (amount.Id == 0x00) s.Tabs.Add(amount.Data);
                        }
                    break;
                case 0x57:
                    s.IsList = true;
                    // libmspub reads the parent's value here by mistake; we use the sub-block's own value.
                    foreach (var c in r.Children(b))
                        if (c.Id == 0x01) s.BulletChar = c.Data;
                    break;
            }
        }
        return s;
    }

    private static UnderlineKind ToUnderline(uint v) => (v & 0xFF) switch
    {
        0x0 => UnderlineKind.None,
        0x1 => UnderlineKind.Single,
        0x2 => UnderlineKind.WordsOnly,
        0x3 => UnderlineKind.Double,
        0x4 => UnderlineKind.Dotted,
        0x6 => UnderlineKind.Thick,
        0x7 => UnderlineKind.Dash,
        0x9 => UnderlineKind.DotDash,
        0xA => UnderlineKind.DotDotDash,
        0xB => UnderlineKind.Wave,
        _ => UnderlineKind.Other,
    };

    private static List<ChunkRef> ReadChunkReferences(byte[] q, List<string> warnings)
    {
        var result = new List<ChunkRef>();
        uint listOffset = 0x18;
        var seen = new HashSet<uint>();
        while (listOffset != 0xFFFFFFFF)
        {
            var p = (long)listOffset + 2;
            if (p + 6 > q.Length) { warnings.Add("Quill chunk list offset out of range."); break; }
            var n = BinaryPrimitives.ReadUInt16LittleEndian(q.AsSpan((int)p));
            listOffset = U32(q, (int)p + 2);
            if (!seen.Add(listOffset)) { warnings.Add("Cycle in Quill chunk list."); break; }
            p += 6;
            for (var i = 0; i < n; i++, p += 24)
            {
                if (p + 24 > q.Length) { warnings.Add("Quill chunk reference out of range."); return result; }
                var name = System.Text.Encoding.ASCII.GetString(q, (int)p + 2, 4);
                var id = BinaryPrimitives.ReadUInt16LittleEndian(q.AsSpan((int)p + 6));
                var name2 = System.Text.Encoding.ASCII.GetString(q, (int)p + 12, 4);
                result.Add(new ChunkRef(name, id, name2, U32(q, (int)p + 16), U32(q, (int)p + 20)));
            }
        }
        return result;
    }

    internal static uint U32(byte[] b, int p) =>
        p >= 0 && p + 4 <= b.Length ? BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(p)) : 0;
}
