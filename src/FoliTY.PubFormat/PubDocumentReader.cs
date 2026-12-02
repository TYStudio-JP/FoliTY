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
using FoliTY.PubFormat.Contents;
using FoliTY.PubFormat.Escher;
using FoliTY.PubFormat.Model;
using FoliTY.PubFormat.Quill;
using OpenMcdf;

namespace FoliTY.PubFormat;

/// <summary>Reads a Publisher file into a <see cref="PubDocument"/>: pages, shapes, linked text frames, stories and pictures.</summary>
public static class PubDocumentReader
{
    // Contents block ids inside shape chunks.
    // Quill character block 0x00 on the "#" of the "Page #" headers of the newsletter template (pages 2 and 3).
    private const uint PageNumberField = 0xFF05;
    private const byte ShapeWidth = 0xAA, ShapeHeight = 0xAB, ShapeTextId = 0x27, ShapeVAlign = 0x35,
        ShapeChainIndex = 0x28, ShapePrevLinked = 0x36, ShapeNextLinked = 0x37;

    public static PubDocument Read(string path)
    {
        using var fs = File.OpenRead(path);
        return Read(fs);
    }

    public static PubDocument Read(Stream stream)
    {
        var warnings = new List<string>();
        RootStorage root;
        try
        {
            root = RootStorage.Open(stream, StorageModeFlags.LeaveOpen);
        }
        catch (Exception ex) when (ex is FileFormatException or IOException or InvalidDataException)
        {
            var bad = new PubDocument { Family = PubFormatFamily.Unknown };
            bad.Warnings.Add("Not an OLE compound file: " + ex.Message);
            return bad;
        }

        using (root)
        {
            var family = PubFile.DetectFamily(root);
            PubFile.TryReadAll(root, ["Quill", "QuillSub"], "CONTENTS", out var quillBytes);
            PubFile.TryReadAll(root, [], "Contents", out var contentsBytes);
            PubFile.TryReadAll(root, ["Escher"], "EscherStm", out var escherBytes);
            PubFile.TryReadAll(root, ["Escher"], "EscherDelayStm", out var delayBytes);

            var quill = quillBytes.Length > 0 ? QuillReader.Read(quillBytes, warnings) : new QuillData();
            if (family == PubFormatFamily.Pub2000)
            {
                // Publisher 97, 98 and 2000: fixed-layout shape records; text in Quill (98/2000) or in Contents (97).
                var d = Pub2kReader.Read(contentsBytes, quillBytes.Length > 0, warnings, out var text97, out var palette2k);
                if (quillBytes.Length > 0)
                {
                    d.Fonts.AddRange(quill.Fonts);
                    // Quill colour references in these files are Publisher 2000 references, not text-colour indices.
                    AddStories(d, quill, [], warnings, raw => Pub2kReader.Resolve(raw, palette2k));
                }
                else
                {
                    foreach (var st in text97)
                        d.Stories[st.Id] = new Story(st.Id, st.Paragraphs.Select(p => new Model.Paragraph(
                            p.Select(r => new TextRun(r.Text, r.Format)).ToList(), new ParaFormat())).ToList());
                }
                CheckChains(d, warnings);
                d.Warnings.AddRange(warnings);
                return d;
            }
            if (family != PubFormatFamily.Pub2002Plus)
            {
                var d = new PubDocument { Family = family };
                AddStories(d, quill, [], warnings);
                d.Warnings.AddRange(warnings);
                d.Warnings.Add("Unrecognised format; nothing but text (if any) was read.");
                return d;
            }

            var contents = new ContentsReader(contentsBytes, warnings);
            var chunks = contents.ReadDirectory();
            var bySeq = chunks.GroupBy(c => c.SeqNum).ToDictionary(g => g.Key, g => g.First());

            // Palette (Contents) — used by colour references with the 0x08 flag.
            var palette = new List<Rgba?>();
            foreach (var c in chunks.Where(c => c.Type == ChunkType.Palette))
                ReadPalette(contents, c, palette);

            // Document chunk: page size and page order.
            long width = 0, height = 0;
            var pageList = new List<uint>();
            var docChunk = chunks.FirstOrDefault(c => c.Type == ChunkType.Document);
            if (docChunk is null) warnings.Add("Contents: no document chunk.");
            else
            {
                foreach (var b in contents.ChunkBlocks(docChunk.Offset))
                {
                    if (b.Id == 0x12 && b.IsVariable)
                        foreach (var s in contents.Children(b))
                        {
                            if (s.Id == 0x01) width = s.Data;
                            else if (s.Id == 0x02) height = s.Data;
                        }
                    else if (b.Id == 0x02 && b.IsVariable)
                        pageList.AddRange(contents.Children(b).Where(s => s.Id == 0x00).Select(s => s.Data));
                }
            }

            var doc = new PubDocument { Family = family, PageWidth = width, PageHeight = height };
            doc.Fonts.AddRange(quill.Fonts);

            // Pages.
            var pageInfo = new Dictionary<uint, (bool master, string name, uint? applied, uint? bg, List<uint> shapes)>();
            foreach (var c in chunks.Where(c => c.Type == ChunkType.Page))
            {
                string name = "";
                uint? applied = null, bg = null;
                var list = new List<uint>();
                foreach (var b in contents.ChunkBlocks(c.Offset))
                {
                    switch (b.Id)
                    {
                        case 0x0A when !b.IsVariable: bg = b.Data; break;
                        case 0x02 when b.IsVariable:
                            list.AddRange(contents.Children(b).Where(s => s.Type == ContentsReader.ShapeSeqNum).Select(s => s.Data));
                            break;
                        case 0x0E when b.Type == ContentsReader.StringContainer: name = contents.StringOf(b); break;
                        case 0x0D when !b.IsVariable: applied = b.Data; break;
                    }
                }
                pageInfo[c.SeqNum] = (name.Length > 0, name, applied, bg, list);
            }

            // Publisher keeps a few empty internal pages at the end of the page list. libmspub hard-codes their
            // sequence numbers, which differs between files; we drop pages that are empty and sit in the last
            // four slots of the page list instead (observed in every sample with this format).
            var normal = pageList.Where(s => pageInfo.TryGetValue(s, out var p) && !p.master).ToList();
            var trailingInternal = new HashSet<uint>();
            for (var i = normal.Count - 1; i >= 0 && normal.Count - i <= 4; i--)
            {
                var p = pageInfo[normal[i]];
                if (p.shapes.Count > 0 || p.bg is not null) break;
                trailingInternal.Add(normal[i]);
            }
            foreach (var seq in pageInfo.Keys.Where(k => pageInfo[k].master))
            {
                var p = pageInfo[seq];
                doc.MasterPages[seq] = new PubPage { SeqNum = seq, IsMaster = true, MasterName = p.name, BackgroundShape = p.bg };
            }
            foreach (var seq in normal.Where(s => !trailingInternal.Contains(s)))
            {
                var p = pageInfo[seq];
                doc.Pages.Add(new PubPage { SeqNum = seq, MasterSeqNum = p.applied, BackgroundShape = p.bg });
            }
            // Pages that exist as chunks but are missing from the document's page list are reported, not shown.
            foreach (var seq in pageInfo.Keys.Where(k => !pageInfo[k].master && !pageList.Contains(k)))
                warnings.Add($"Page chunk {seq} is not in the document's page list; ignored.");

            // Shapes from Contents.
            foreach (var c in chunks.Where(c => c.Type is ChunkType.Shape or ChunkType.AltShape or ChunkType.Group or ChunkType.Logo or ChunkType.Table))
            {
                var kind = c.Type switch
                {
                    ChunkType.Table => ShapeKind.Table,
                    ChunkType.Group or ChunkType.Logo => ShapeKind.Group,
                    _ => ShapeKind.Shape,
                };
                var shape = new PubShape { SeqNum = c.SeqNum, Kind = kind, ParentSeqNum = c.ParentSeqNum };
                if (kind == ShapeKind.Table) ReadTable(contents, c, chunks, shape, warnings);
                else ReadShapeBlocks(contents, c, shape);
                doc.Shapes[c.SeqNum] = shape;
            }

            // Escher: geometry, appearance, drawing order.
            var escher = new EscherReader(escherBytes, warnings);
            if (escherBytes.Length > 0) escher.Read();
            else warnings.Add("No Escher stream; shapes have no positions.");
            if (delayBytes.Length > 0)
                foreach (var (k, v) in EscherReader.ReadDelay(delayBytes, warnings)) doc.Images[k] = v;

            var colors = new ColorResolver(palette);
            var backgroundShapes = doc.Pages.Select(p => p.BackgroundShape).Concat(doc.MasterPages.Values.Select(p => p.BackgroundShape))
                .Where(x => x is not null).Select(x => x!.Value).ToHashSet();
            var order = new List<uint>();
            foreach (var e in escher.Shapes)
            {
                if (!doc.Shapes.TryGetValue(e.SeqNum, out var shape))
                {
                    // Escher can describe a shape whose Contents chunk we did not keep (e.g. unknown chunk type).
                    shape = new PubShape { SeqNum = e.SeqNum, Kind = ShapeKind.Other };
                    doc.Shapes[e.SeqNum] = shape;
                }
                ApplyEscher(e, shape, colors, escher.DelayIndices, backgroundShapes.Contains(e.SeqNum), width, height, warnings);
                if (!e.IsGroupLeader) order.Add(e.SeqNum);
            }

            // Drawing order per page: Escher order, filtered by the page each shape belongs to.
            uint? PageOf(uint seq)
            {
                for (var hops = 0; hops < 64 && bySeq.TryGetValue(seq, out var c); hops++)
                {
                    if (c.Type == ChunkType.Page) return c.SeqNum;
                    if (c.ParentSeqNum == seq) return null;
                    seq = c.ParentSeqNum;
                }
                return null;
            }
            var pagesBySeq = doc.Pages.ToDictionary(p => p.SeqNum).Concat(doc.MasterPages).ToDictionary(kv => kv.Key, kv => kv.Value);
            foreach (var seq in order)
            {
                if (pagesBySeq.TryGetValue(PageOf(seq) ?? 0, out var page)) page.DrawingOrder.Add(seq);
            }
            // Background shapes are drawn first even when Escher lists them later.
            foreach (var page in pagesBySeq.Values.Where(p => p.BackgroundShape is not null))
            {
                var bg = page.BackgroundShape!.Value;
                page.DrawingOrder.Remove(bg);
                if (doc.Shapes.ContainsKey(bg)) page.DrawingOrder.Insert(0, bg);
            }

            AddStories(doc, quill, palette, warnings);
            CheckChains(doc, warnings);
            doc.Warnings.AddRange(warnings);
            return doc;
        }
    }

    private static void ReadPalette(ContentsReader r, ChunkRef c, List<Rgba?> palette)
    {
        foreach (var b in r.ChunkBlocks(c.Offset))
        {
            if (b.Type != 0xA0) continue;
            foreach (var sub in r.Children(b))
            {
                if (sub.Type == ContentsReader.GeneralContainer)
                {
                    foreach (var e in r.Children(sub))
                        if (e.Id == 0x01) palette.Add(new Rgba((byte)(e.Data & 0xFF), (byte)((e.Data >> 8) & 0xFF), (byte)((e.Data >> 16) & 0xFF)));
                }
                else if (sub.Type == 0x78)
                {
                    palette.Add(null);
                }
            }
        }
    }

    private static void ReadShapeBlocks(ContentsReader r, ChunkRef c, PubShape shape)
    {
        foreach (var b in r.ChunkBlocks(c.Offset))
        {
            if (b.IsVariable) continue;
            switch (b.Id)
            {
                case ShapeTextId: shape.TextId = b.Data; break;
                case ShapeVAlign: shape.VerticalAlign = b.Data switch { 1 => VAlign.Middle, 2 => VAlign.Bottom, _ => VAlign.Top }; break;
                case ShapePrevLinked: shape.PreviousLinkedShape = b.Data; break;
                case ShapeNextLinked: shape.NextLinkedShape = b.Data; break;
                case ShapeChainIndex: shape.ChainIndex = (int)b.Data; break;
                case ShapeWidth: case ShapeHeight: break;
                default: shape.UnknownBlocks[b.Id] = b.Data; break;
            }
        }
    }

    private static void ReadTable(ContentsReader r, ChunkRef c, List<ChunkRef> chunks, PubShape shape, List<string> warnings)
    {
        uint? cellsSeq = null, rows = null, cols = null, textId = null;
        int? rowColAt = null;
        foreach (var b in r.ChunkBlocks(c.Offset))
        {
            switch (b.Id)
            {
                case 0x6B: cellsSeq = b.Data; break;
                case 0x66: rows = b.Data; break;
                case 0x67: cols = b.Data; break;
                case 0x6D: rowColAt = b.DataOffset; break;
                case ShapeTextId: textId = b.Data; break;
            }
        }
        shape.TextId = textId;
        if (cellsSeq is null || rows is null || cols is null || rowColAt is null)
        {
            warnings.Add($"Table {c.SeqNum}: incomplete definition.");
            return;
        }
        var widths = new List<long>();
        var heights = new List<long>();
        var arrayLen = r.U32(rowColAt.Value);
        foreach (var b in r.Blocks(rowColAt.Value + 4, (int)Math.Min(r.Bytes.Length, rowColAt.Value + (long)arrayLen)))
        {
            if (b.Id != 0 || !b.IsVariable) continue;
            foreach (var s in r.Children(b).Where(s => s.Id == 0x02))
            {
                if (widths.Count < cols) widths.Add(s.Data);
                else if (heights.Count < rows) heights.Add(s.Data);
            }
        }
        if (widths.Count != cols || heights.Count != rows)
        {
            warnings.Add($"Table {c.SeqNum}: expected {cols}×{rows} sizes, found {widths.Count}×{heights.Count}.");
            return;
        }
        var cells = new List<TableCell>();
        var cellsChunk = chunks.FirstOrDefault(x => x.Type == ChunkType.Cells && x.SeqNum == cellsSeq);
        if (cellsChunk is not null)
        {
            foreach (var b in r.ChunkBlocks(cellsChunk.Offset).Where(b => b.Id == 0x02 && b.IsVariable))
                foreach (var item in r.Children(b).Where(i => i.Id == 0 && i.IsVariable))
                {
                    int sr = 0, er = 0, sc = 0, ec = 0;
                    foreach (var s in r.Children(item))
                    {
                        switch (s.Id)
                        {
                            case 0x01: sr = (int)s.Data; break;
                            case 0x02: er = (int)s.Data; break;
                            case 0x03: sc = (int)s.Data; break;
                            case 0x04: ec = (int)s.Data; break;
                        }
                    }
                    cells.Add(new TableCell(sr, er, sc, ec));
                }
        }
        else warnings.Add($"Table {c.SeqNum}: cells chunk {cellsSeq} not found.");
        shape.Table = new TableGeometry(widths, heights, cells);
    }

    private static void ApplyEscher(EscherShape e, PubShape s, ColorResolver colors, List<int> delay, bool isBackground,
        long pageWidth, long pageHeight, List<string> warnings)
    {
        s.ShapeType = e.ShapeType;
        foreach (var (k, v) in e.Fopt) s.RawProperties[k] = v;
        if (e.Tertiary is { } tp) foreach (var (k, v) in tp) s.RawTertiaryProperties[k] = v;
        s.FlipH = e.FlipH;
        s.FlipV = e.FlipV;
        if (e.Anchor is { } a)
        {
            long xs = Math.Min(a.Xs, a.Xe), xe = Math.Max(a.Xs, a.Xe), ys = Math.Min(a.Ys, a.Ye), ye = Math.Max(a.Ys, a.Ye);
            s.Bounds = new RectEmu(pageWidth / 2 + xs, pageHeight / 2 + ys, xe - xs, ye - ys);
        }
        var f = e.Fopt;
        uint? P(ushort id) => f.TryGetValue(id, out var v) ? v : null;

        if (P(0x0004) is { } rot) s.RotationDegrees = EscherReader.Mod360(EscherReader.FixedPoint((int)rot));

        if (P(0x4104) is { } pxId && pxId > 0 && pxId <= delay.Count && delay[(int)pxId - 1] >= 0)
            s.ImageIndex = delay[(int)pxId - 1];
        if (P(0x0109) is { } br) s.Brightness = (int)br;
        if (P(0x0108) is { } ct) s.Contrast = (int)ct;

        s.Fill = MakeFill(f, e.FoptComplex, colors, delay, isBackground);

        // Outline: one stroke, or four box borders from the tertiary property table.
        var lineFlags = P(0x01FF);
        var geomFlags = P(0x017F);
        long lineWidth = 0;
        if (LineExists(lineFlags, geomFlags))
        {
            if (P(0x01C0) is { } lc)
            {
                lineWidth = P(0x01CB) ?? 9525;
                s.Strokes = [new Stroke(colors.Resolve(lc), lineWidth, DashOf(P(0x01CE)))];
            }
            else if (e.Tertiary is { } t && LineExists(t.TryGetValue(0x01FF, out var tlf) ? tlf : null, null))
            {
                Stroke? Side(ushort color, ushort widthId, ushort flags)
                {
                    if (!t.TryGetValue(color, out var c)) return null;
                    if (!LineExists(t.TryGetValue(flags, out var fl) ? fl : null, null)) return null;
                    return new Stroke(colors.Resolve(c), t.TryGetValue(widthId, out var w) ? w : 9525);
                }
                s.Strokes = [Side(0x0580, 0x058B, 0x05BF), Side(0x05C0, 0x05CB, 0x05FF), Side(0x0600, 0x060B, 0x063F), Side(0x0540, 0x054B, 0x057F)];
            }
        }

        if (P(0x023F) is { } sh && (sh & (1u << 17)) != 0 && (sh & (1u << 1)) != 0)
        {
            var ox = P(0x0205) is { } x ? (int)x : 0x6338;
            var oy = P(0x0206) is { } y ? (int)y : 0x6338;
            var color = colors.Resolve(P(0x0201) ?? 0x00808080);
            var opacity = P(0x0204) is { } op ? EscherReader.FixedPoint((int)op) : 1.0;
            s.Shadow = new Shadow(ox, oy, color.WithAlpha(opacity));
        }

        s.MarginLeft = P(0x0081) ?? 36576;
        s.MarginTop = P(0x0082) ?? 36576;
        s.MarginRight = P(0x0083) ?? 36576;
        s.MarginBottom = P(0x0084) ?? 36576;
        if (e.Tertiary is { } tt)
        {
            if (tt.TryGetValue(0x008C, out var cols) && cols is > 0 and < 64) s.Columns = (int)cols;
            if (tt.TryGetValue(0x008D, out var gap)) s.ColumnSpacing = gap;
        }
        var adjust = new List<int>();
        foreach (var id in new ushort[] { 0x0147, 0x0148, 0x0149 })
            if (P(id) is { } v) adjust.Add((int)v); else break;
        s.AdjustValues = adjust;

        if (e.FoptComplex.TryGetValue(0xC145, out var verts))
        {
            e.FoptComplex.TryGetValue(0xC146, out var segs);
            s.Path = new CustomPath(ParsePoints(verts), ParseSegments(segs), P(0x0142) ?? 21600, P(0x0143) ?? 21600);
        }
    }

    private static bool LineExists(uint? flags, uint? geom) =>
        flags is { } f
        && !(((f & (1u << 19)) != 0) && (f & (1u << 3)) == 0)
        && (geom is not { } g || (g & (1u << 12)) == 0 || (g & (1u << 28)) != 0);

    private static DashKind DashOf(uint? v) => v switch
    {
        null or 0 => DashKind.Solid,
        1 or 6 => DashKind.Dash,
        2 or 5 => DashKind.Dot,
        3 or 4 or 8 or 9 or 10 => DashKind.DashDot,
        7 => DashKind.LongDash,
        _ => DashKind.Other,
    };

    private static Fill? MakeFill(Dictionary<ushort, uint> f, Dictionary<ushort, byte[]> complex, ColorResolver colors,
        List<int> delay, bool isBackground)
    {
        uint? P(ushort id) => f.TryGetValue(id, out var v) ? v : null;
        var type = P(0x0180) ?? 0;
        double Opacity(ushort id) => P(id) is { } o ? o / 65535.0 : 1.0;
        int? Picture() => P(0x4186) is { } px && px > 0 && px <= delay.Count && delay[(int)px - 1] >= 0 ? delay[(int)px - 1] : null;
        switch (type)
        {
            case 0: // solid
            {
                var style = P(0x01BF);
                var notFilled = style is { } st && (st & 0xF0) == 0;
                if (notFilled && !isBackground) return null;
                return P(0x0181) is { } c ? new SolidFill(colors.Resolve(c).WithAlpha(Opacity(0x0182))) : null;
            }
            case 4: case 5: case 6: case 7: // gradients
            {
                var fore = P(0x0181) ?? 0x00FFFFFF;
                var back = P(0x0183) ?? 0x00FFFFFF;
                var c1 = colors.Resolve(fore).WithAlpha(Opacity(0x0182));
                var c2 = colors.Resolve(back, fore).WithAlpha(Opacity(0x0184));
                var angle = (int)(P(0x018B) ?? 0) >> 16;
                angle = angle switch { -135 => -45, -45 => 225, _ => angle };
                var focus = (short)(P(0x018C) ?? 0);
                List<GradientStop> stops;
                if (complex.TryGetValue(0xC197, out var shade) && shade.Length > 6)
                {
                    stops = [];
                    var n = Math.Min(shade[0] | (shade[1] << 8), (shade.Length - 6) / 8);
                    for (var i = 0; i < n; i++)
                    {
                        var o = 6 + i * 8;
                        var col = BitConverter.ToUInt32(shade, o);
                        var pos = EscherReader.FixedPoint(BitConverter.ToInt32(shade, o + 4));
                        stops.Add(new GradientStop(Math.Clamp(pos, 0, 1), colors.Resolve(col).WithAlpha(Opacity(0x0182))));
                    }
                }
                else if (focus == 0) stops = [new(0, c1), new(1, c2)];
                else if (focus == 100) stops = [new(0, c2), new(1, c1)];
                else if (focus > 0) stops = [new(0, c2), new(focus / 100.0, c1), new(1, c2)];
                else stops = [new(0, c1), new(1 + focus / 100.0, c2), new(1, c1)];
                return new GradientFill(angle, stops, type is 5 or 6);
            }
            case 2: case 3: // texture / picture
                return Picture() is { } img ? new ImageFill(img, type == 2) : null;
            case 1: // pattern
                return Picture() is { } pat
                    ? new PatternFill(pat, colors.Resolve(P(0x0181) ?? 0x00FFFFFF), colors.Resolve(P(0x0183) ?? 0x00FFFFFF))
                    : null;
            default:
                return null;
        }
    }

    private static List<PathPoint> ParsePoints(byte[] a)
    {
        var pts = new List<PathPoint>();
        if (a.Length < 6) return pts;
        var n = a[0] | (a[1] << 8);
        var size = a[4] | (a[5] << 8);
        if (size == 0xFFF0) size = 4;
        for (var i = 0; i < n && 6 + (i + 1) * size <= a.Length; i++)
        {
            var o = 6 + i * size;
            if (size == 4) pts.Add(new PathPoint(BitConverter.ToInt16(a, o), BitConverter.ToInt16(a, o + 2)));
            else if (size == 8) pts.Add(new PathPoint(BitConverter.ToInt32(a, o), BitConverter.ToInt32(a, o + 4)));
            else break;
        }
        return pts;
    }

    private static List<ushort> ParseSegments(byte[]? a)
    {
        var segs = new List<ushort>();
        if (a is null || a.Length < 6) return segs;
        var n = a[0] | (a[1] << 8);
        var size = a[4] | (a[5] << 8);
        if (size == 0xFFF0) size = 4;
        if (size < 2) return segs;
        for (var i = 0; i < n && 6 + (i + 1) * size <= a.Length; i++)
            segs.Add(BitConverter.ToUInt16(a, 6 + i * size));
        return segs;
    }

    private static void AddStories(PubDocument doc, QuillData q, List<Rgba?> palette, List<string> warnings, Func<uint, Rgba>? rawColor = null)
    {
        var colors = new ColorResolver(palette);
        foreach (var raw in q.Stories)
        {
            var paras = new List<Model.Paragraph>();
            foreach (var p in raw.Paragraphs)
            {
                var defIndex = p.Style.DefaultCharStyleIndex ?? 0;
                var defChar = defIndex < q.DefaultCharStyles.Count ? q.DefaultCharStyles[(int)defIndex] : new RawCharStyle();
                var defPara = p.Style.DefaultCharStyleIndex is { } di && di < q.DefaultParaStyles.Count ? q.DefaultParaStyles[(int)di] : new RawParaStyle();
                var runs = p.Spans.Select(sp => new TextRun(sp.Text, ResolveChar(sp.Style, defChar, q, colors, rawColor))).ToList();
                paras.Add(new Model.Paragraph(runs, ResolvePara(p.Style, defPara)));
            }
            doc.Stories[raw.Id] = new Story(raw.Id, paras) { CellEnds = raw.CellEnds };
        }
    }

    private static CharFormat ResolveChar(RawCharStyle s, RawCharStyle d, QuillData q, ColorResolver colors, Func<uint, Rgba>? rawColor)
    {
        // Bold, italic and the other effects are toggles: the run flips what the paragraph's default style says.
        var colorIndex = s.ColorIndex >= 0 && s.ColorIndex < q.TextColors.Count ? s.ColorIndex
            : d.ColorIndex >= 0 && d.ColorIndex < q.TextColors.Count ? d.ColorIndex : -1;
        var fontIndex = s.FontIndex is { } fi && fi < q.Fonts.Count ? (int)fi
            : d.FontIndex is { } dfi && dfi < q.Fonts.Count ? (int)dfi : (q.Fonts.Count > 0 ? 0 : -1);
        return new CharFormat
        {
            Bold = s.Bold ^ d.Bold,
            Italic = s.Italic ^ d.Italic,
            Outline = s.Outline ^ d.Outline,
            Shadow = s.Shadow ^ d.Shadow,
            SmallCaps = s.SmallCaps ^ d.SmallCaps,
            AllCaps = !(s.SmallCaps ^ d.SmallCaps) && (s.AllCaps ^ d.AllCaps),
            Underline = s.Underline ?? d.Underline ?? UnderlineKind.None,
            SizePt = s.SizePt ?? d.SizePt ?? 10,
            SizeSpecified = s.SizePt is not null || d.SizePt is not null,
            Color = rawColor is not null
                ? (s.ColorIndex != -1 ? rawColor((uint)s.ColorIndex) : d.ColorIndex != -1 ? rawColor((uint)d.ColorIndex) : Rgba.Black)
                : colorIndex >= 0 ? colors.Resolve(q.TextColors[colorIndex]) : Rgba.Black,
            FontName = fontIndex >= 0 ? q.Fonts[fontIndex] : "Times New Roman",
            SuperSub = s.SuperSub,
            ScalePercent = s.ScalePercent ?? d.ScalePercent ?? 100,
            Field = s.FieldCode == PageNumberField ? TextField.PageNumber : null,
        };
    }

    private static ParaFormat ResolvePara(RawParaStyle s, RawParaStyle d)
    {
        var ls = s.LineSpacing ?? d.LineSpacing ?? (LineSpacingKind.Multiple, 1.0);
        var list = s.IsList || d.IsList;
        var bullet = s.BulletChar != 0 ? s.BulletChar : d.BulletChar;
        return new ParaFormat
        {
            Align = s.Align ?? d.Align ?? HAlign.Left,
            LineSpacingKind = ls.Kind,
            LineSpacing = ls.Amount,
            SpaceBefore = s.SpaceBefore ?? d.SpaceBefore ?? 0,
            SpaceAfter = s.SpaceAfter ?? d.SpaceAfter ?? 0,
            FirstLineIndent = s.FirstLineIndent ?? d.FirstLineIndent ?? 0,
            LeftIndent = s.LeftIndent ?? d.LeftIndent ?? 0,
            RightIndent = s.RightIndent ?? d.RightIndent ?? 0,
            TabStops = s.Tabs.Count > 0 ? s.Tabs : d.Tabs,
            DropCapLines = s.DropCapLines ?? d.DropCapLines ?? 0,
            DropCapLetters = s.DropCapLetters ?? d.DropCapLetters ?? 0,
            Bullet = list && bullet is > 0 and < 0xFFFF ? (char)bullet : null,
            Numbered = list && bullet == 0,
        };
    }

    /// <summary>Validates linked-frame chains: every link must point back, and each chain must share one story.</summary>
    private static void CheckChains(PubDocument doc, List<string> warnings)
    {
        foreach (var s in doc.Shapes.Values)
        {
            if (s.NextLinkedShape is { } n)
            {
                if (!doc.Shapes.TryGetValue(n, out var next))
                    warnings.Add($"Shape {s.SeqNum} links to missing shape {n}.");
                else if (next.PreviousLinkedShape != s.SeqNum)
                    warnings.Add($"Shape {s.SeqNum} → {n} has no matching back link.");
                else if (next.TextId != s.TextId)
                    warnings.Add($"Linked shapes {s.SeqNum} and {n} have different stories.");
            }
        }
    }
}

/// <summary>Resolves Office colour references against the Publisher document palette.</summary>
internal sealed class ColorResolver(List<Rgba?> palette)
{
    public Rgba Resolve(uint modified, uint? baseColor = null)
    {
        var type = (modified >> 24) & 0xFF;
        if (type == 0x10)
        {
            // Tint or shade of a base colour: byte 1 = base kind (1 black, 2 white), byte 2 = intensity.
            var c = Real(baseColor ?? modified);
            var kind = (modified >> 8) & 0xFF;
            var k = ((modified >> 16) & 0xFF) / 255.0;
            return kind switch
            {
                1 => new Rgba((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k)),
                2 => new Rgba((byte)(c.R + (255 - c.R) * (1 - k)), (byte)(c.G + (255 - c.G) * (1 - k)), (byte)(c.B + (255 - c.B) * (1 - k))),
                _ => Rgba.Black,
            };
        }
        return Real(modified);
    }

    private Rgba Real(uint c)
    {
        if (((c >> 24) & 0xFF) == 0x08)
        {
            var i = (int)(c & 0xFFFFFF);
            return i < palette.Count && palette[i] is { } p ? p : Rgba.Black;
        }
        return new Rgba((byte)(c & 0xFF), (byte)((c >> 8) & 0xFF), (byte)((c >> 16) & 0xFF));
    }
}
