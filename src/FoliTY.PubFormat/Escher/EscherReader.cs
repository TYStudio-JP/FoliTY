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
using System.IO.Compression;
using FoliTY.PubFormat.Model;

namespace FoliTY.PubFormat.Escher;

/// <summary>Header of an Office Art (Escher) record.</summary>
internal readonly record struct Rec(ushort Initial, ushort Type, int ContentsOffset, int ContentsLength)
{
    public int Instance => Initial >> 4;
    public int End => ContentsOffset + ContentsLength;
}

/// <summary>Raw Escher properties of one shape, before colours are resolved.</summary>
internal sealed class EscherShape
{
    public uint SeqNum;
    public int ShapeType;
    public uint Flags;
    public bool IsGroupLeader => (Flags & 0x1) != 0;
    public bool FlipH => (Flags & (1 << 6)) != 0;
    public bool FlipV => (Flags & (1 << 7)) != 0;
    public (int Xs, int Ys, int Xe, int Ye)? Anchor; // page-centred EMU
    public Dictionary<ushort, uint> Fopt = [];
    public Dictionary<ushort, byte[]> FoptComplex = [];
    public Dictionary<ushort, uint>? Tertiary;
    public int Order;
}

/// <summary>Reads Escher/EscherStm (shape geometry and properties) and Escher/EscherDelayStm (pictures).</summary>
internal sealed class EscherReader
{
    public const ushort DggContainer = 0xF000, BStoreContainer = 0xF001, DgContainer = 0xF002, SpgrContainer = 0xF003,
        SpContainer = 0xF004, Fspgr = 0xF009, Fsp = 0xF00A, Fopt = 0xF00B, ChildAnchor = 0xF00F, ClientAnchor = 0xF010,
        ClientData = 0xF011, TertiaryFopt = 0xF122;
    private const int MaxGroupDepth = 255;

    private readonly byte[] _b;
    private readonly List<string> _warnings;
    /// <summary>For each BStore entry (1-based pxId), the 1-based index of the picture in EscherDelayStm, or -1.</summary>
    public List<int> DelayIndices { get; } = [];
    public List<EscherShape> Shapes { get; } = [];

    public EscherReader(byte[] escher, List<string> warnings)
    {
        _b = escher;
        _warnings = warnings;
    }

    private bool TryRec(int pos, int limit, out Rec r)
    {
        r = default;
        if (pos < 0 || pos + 8 > Math.Min(limit, _b.Length)) return false;
        var initial = BinaryPrimitives.ReadUInt16LittleEndian(_b.AsSpan(pos));
        var type = BinaryPrimitives.ReadUInt16LittleEndian(_b.AsSpan(pos + 2));
        var len = BinaryPrimitives.ReadUInt32LittleEndian(_b.AsSpan(pos + 4));
        var contents = pos + 8;
        // Clamp to the stream; corrupt lengths must not throw.
        var clamped = (int)Math.Min(len, (uint)Math.Max(0, _b.Length - contents));
        r = new Rec(initial, type, contents, clamped);
        return true;
    }

    private static int TailLength(ushort type) => type is DggContainer or DgContainer ? 4 : 0;
    private static int ExtraHeaderLength(ushort type) => type is ClientAnchor or ClientData ? 4 : 0;

    /// <summary>Iterates sibling records in [start, end), honouring Publisher's 4-byte tail after DGG/DG containers.</summary>
    private IEnumerable<Rec> Siblings(int start, int end)
    {
        var pos = start;
        var guard = 0;
        while (TryRec(pos, end, out var r))
        {
            yield return r;
            var next = r.End + TailLength(r.Type);
            if (next <= pos) yield break;
            pos = next;
            if (++guard > 2_000_000) { _warnings.Add("Escher: too many records."); yield break; }
        }
    }

    private Dictionary<ushort, uint> Values(Rec r)
    {
        var d = new Dictionary<ushort, uint>();
        var p = r.ContentsOffset + ExtraHeaderLength(r.Type);
        while (p + 6 <= r.End)
        {
            var id = BinaryPrimitives.ReadUInt16LittleEndian(_b.AsSpan(p));
            d[id] = BinaryPrimitives.ReadUInt32LittleEndian(_b.AsSpan(p + 2));
            p += 6;
        }
        return d;
    }

    private (Dictionary<ushort, uint> Scalars, Dictionary<ushort, byte[]> Complex) FoptValues(Rec r)
    {
        var scalars = new Dictionary<ushort, uint>();
        var complex = new Dictionary<ushort, byte[]>();
        var complexIds = new List<ushort>();
        var p = r.ContentsOffset;
        for (var i = 0; i < r.Instance && p + 6 <= r.End; i++, p += 6)
        {
            var id = BinaryPrimitives.ReadUInt16LittleEndian(_b.AsSpan(p));
            scalars[id] = BinaryPrimitives.ReadUInt32LittleEndian(_b.AsSpan(p + 2));
            if ((id & 0x8000) != 0) complexIds.Add(id);
        }
        foreach (var id in complexIds)
        {
            if (p + 6 > r.End) break;
            if (scalars[id] == 0) continue;
            // Arrays: numEntries, numEntriesAlloc, entrySize (0xFFF0 means 4), then data.
            var n = BinaryPrimitives.ReadUInt16LittleEndian(_b.AsSpan(p));
            var entry = BinaryPrimitives.ReadUInt16LittleEndian(_b.AsSpan(p + 4));
            if (entry == 0xFFF0) entry = 4;
            var len = (long)entry * n + 6;
            if (len > r.End - p) break;
            complex[id] = _b.AsSpan(p, (int)len).ToArray();
            p += (int)len;
        }
        // Mask the property id's high bits (fBid/fComplex) off for lookups of scalar values.
        return (scalars, complex);
    }

    public void Read()
    {
        var order = 0;
        var top = Siblings(0, _b.Length).ToList();
        var dgg = top.FirstOrDefault(r => r.Type == DggContainer);
        if (dgg.Type == DggContainer)
        {
            foreach (var bsc in Siblings(dgg.ContentsOffset, dgg.End).Where(r => r.Type == BStoreContainer))
            {
                // Each FBSE entry is 44 bytes; a zero UID (bytes 10..25) marks an empty slot.
                var delay = 1;
                for (var p = bsc.ContentsOffset; p + 44 <= bsc.End; p += 44)
                {
                    var uid = _b.AsSpan(p + 10, 16);
                    DelayIndices.Add(uid.IndexOfAnyExcept((byte)0) >= 0 ? delay++ : -1);
                }
                break;
            }
        }
        foreach (var dg in top.Where(r => r.Type == DgContainer))
            foreach (var spgr in Siblings(dg.ContentsOffset, dg.End).Where(r => r.Type == SpgrContainer))
                ReadGroup(spgr, default, default, 0, ref order);
    }

    private void ReadGroup(Rec spgr, (int Xs, int Ys, int Xe, int Ye) parentCoordSystem,
        (int Xs, int Ys, int Xe, int Ye) parentGroupAbsolute, int depth, ref int order)
    {
        if (depth > MaxGroupDepth) { _warnings.Add("Escher: groups nested too deeply."); return; }
        foreach (var child in Siblings(spgr.ContentsOffset, spgr.End))
        {
            if (child.Type == SpgrContainer)
                ReadGroup(child, parentCoordSystem, parentGroupAbsolute, depth + 1, ref order);
            else if (child.Type == SpContainer)
                ReadShape(child, ref parentCoordSystem, ref parentGroupAbsolute, ref order);
        }
    }

    private void ReadShape(Rec sp, ref (int Xs, int Ys, int Xe, int Ye) parentCoordSystem,
        ref (int Xs, int Ys, int Xe, int Ye) parentGroupAbsolute, ref int order)
    {
        var thisParentCoordSystem = parentCoordSystem;
        var children = Siblings(sp.ContentsOffset, sp.End).ToList();
        var definesRelative = false;
        foreach (var r in children.Where(r => r.Type == Fspgr).Take(1))
        {
            if (r.ContentsLength < 16) break;
            var s = _b.AsSpan(r.ContentsOffset);
            var xs = BinaryPrimitives.ReadInt32LittleEndian(s);
            var ys = BinaryPrimitives.ReadInt32LittleEndian(s[4..]);
            var xe = BinaryPrimitives.ReadInt32LittleEndian(s[8..]);
            var ye = BinaryPrimitives.ReadInt32LittleEndian(s[12..]);
            parentCoordSystem = (Math.Min(xs, xe), Math.Min(ys, ye), Math.Max(xs, xe), Math.Max(ys, ye));
            definesRelative = true;
        }

        var shape = new EscherShape { ShapeType = 1 };
        var fsp = children.FirstOrDefault(r => r.Type == Fsp);
        if (fsp.Type == Fsp)
        {
            shape.ShapeType = fsp.Instance;
            if (fsp.ContentsLength >= 8)
                shape.Flags = BinaryPrimitives.ReadUInt32LittleEndian(_b.AsSpan(fsp.ContentsOffset + 4));
        }

        var data = children.FirstOrDefault(r => r.Type == ClientData);
        if (data.Type != ClientData) return;
        if (!Values(data).TryGetValue(0x6801, out var seq)) return;
        shape.SeqNum = seq;
        if (!shape.IsGroupLeader) shape.Order = order++;
        else shape.Order = -1;

        var anchor = children.FirstOrDefault(r => r.Type is ClientAnchor or ChildAnchor);
        var foundAnchor = anchor.Type is ClientAnchor or ChildAnchor;
        if (!foundAnchor && !shape.IsGroupLeader) { Shapes.Add(shape); return; }

        var tertiary = children.FirstOrDefault(r => r.Type == TertiaryFopt);
        if (tertiary.Type == TertiaryFopt) shape.Tertiary = Values(tertiary);
        var fopt = children.FirstOrDefault(r => r.Type == Fopt);
        if (fopt.Type == Fopt) (shape.Fopt, shape.FoptComplex) = FoptValues(fopt);

        if (foundAnchor)
        {
            (int Xs, int Ys, int Xe, int Ye) abs;
            if (anchor.Type == ClientAnchor)
            {
                var v = Values(anchor);
                abs = ((int)v.GetValueOrDefault((ushort)0x2001), (int)v.GetValueOrDefault((ushort)0x2002),
                       (int)v.GetValueOrDefault((ushort)0x2003), (int)v.GetValueOrDefault((ushort)0x2004));
            }
            else
            {
                var csw = (long)thisParentCoordSystem.Xe - thisParentCoordSystem.Xs; if (csw == 0) csw = 1;
                var csh = (long)thisParentCoordSystem.Ye - thisParentCoordSystem.Ys; if (csh == 0) csh = 1;
                var gw = (long)parentGroupAbsolute.Xe - parentGroupAbsolute.Xs;
                var gh = (long)parentGroupAbsolute.Ye - parentGroupAbsolute.Ys;
                double sx = (double)gw / csw, sy = (double)gh / csh;
                var raw = _b.AsSpan(anchor.ContentsOffset, Math.Min(16, anchor.ContentsLength)).ToArray();
                int R(int i) => raw.Length >= i + 4 ? BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(i)) : 0;
                abs = ((int)((R(0) - thisParentCoordSystem.Xs) * sx + parentGroupAbsolute.Xs),
                       (int)((R(4) - thisParentCoordSystem.Ys) * sy + parentGroupAbsolute.Ys),
                       (int)((R(8) - thisParentCoordSystem.Xs) * sx + parentGroupAbsolute.Xs),
                       (int)((R(12) - thisParentCoordSystem.Ys) * sy + parentGroupAbsolute.Ys));
            }
            // For rotations near 90/270 degrees Office stores the bounding box of the rotated shape; undo the swap.
            if (shape.Fopt.TryGetValue(0x0004, out var rotRaw))
            {
                var rot = Mod360(FixedPoint((int)rotRaw));
                if ((rot >= 45 && rot < 135) || (rot >= 225 && rot < 315))
                {
                    long w = (long)abs.Xe - abs.Xs, h = (long)abs.Ye - abs.Ys;
                    long cx = abs.Xs + w / 2, cy = abs.Ys + h / 2;
                    long xs = cx - h / 2, ys = cy - w / 2;
                    abs = ((int)xs, (int)ys, (int)(xs + h), (int)(ys + w));
                }
            }
            shape.Anchor = abs;
            if (definesRelative) parentGroupAbsolute = abs;
        }
        Shapes.Add(shape);
    }

    public static double FixedPoint(int fp) => (short)(fp >> 16) + (ushort)(fp & 0xFFFF) / 65536.0;

    public static double Mod360(double x)
    {
        x %= 360;
        return x < 0 ? x + 360 : x;
    }

    /// <summary>Reads the pictures in EscherDelayStm. The returned list is indexed by 1-based picture index.</summary>
    public static Dictionary<int, PubImage> ReadDelay(byte[] d, List<string> warnings)
    {
        var images = new Dictionary<int, PubImage>();
        var pos = 0;
        var index = 0;
        while (pos + 8 <= d.Length)
        {
            var initial = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pos));
            var type = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(pos + 2));
            var len = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(pos + 4)), (uint)(d.Length - pos - 8));
            var contents = pos + 8;
            index++;
            var fmt = type switch
            {
                0xF01E => ImageFormat.Png,
                0xF01D => ImageFormat.Jpeg,
                0xF02A => ImageFormat.JpegCmyk,
                0xF01F => ImageFormat.Dib,
                0xF01A => ImageFormat.Emf,
                0xF01B => ImageFormat.Wmf,
                0xF01C => ImageFormat.Pict,
                0xF029 => ImageFormat.Tiff,
                _ => ImageFormat.Unknown,
            };
            if (fmt is ImageFormat.Wmf or ImageFormat.Emf or ImageFormat.Pict)
            {
                // OfficeArtMetafileHeader (MS-ODRAW 2.2.31): after the UID(s): cbSize, rcBounds, ptSize, cbSave,
                // compression (0 = DEFLATE in a zlib wrapper, 0xFE = none), filter; then cbSave bytes of data.
                var oneUid = StartOffset(fmt, initial >> 4) == 0x34;
                var h = contents + (oneUid ? 16 : 32);
                var end = Math.Min(d.Length, contents + len);
                if (h + 34 <= end)
                {
                    var cbSize = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(h));
                    var cbSave = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(h + 28)), (uint)(end - h - 34));
                    var compression = d[h + 32];
                    var payload = d.AsSpan(h + 34, cbSave).ToArray();
                    try
                    {
                        if (compression == 0x00) payload = Inflate(payload);
                        if (payload.Length != cbSize)
                            warnings.Add($"Picture {index}: {fmt} is {payload.Length} bytes, header says {cbSize}.");
                        images[index] = new PubImage(index, fmt, payload);
                    }
                    catch (InvalidDataException ex)
                    {
                        warnings.Add($"Picture {index}: cannot decompress {fmt} ({ex.Message}).");
                    }
                }
            }
            else if (fmt != ImageFormat.Unknown)
            {
                var start = contents + StartOffset(fmt, initial >> 4);
                var end = Math.Min(d.Length, contents + len);
                if (start < end)
                {
                    var payload = d.AsSpan(start, end - start).ToArray();
                    if (fmt == ImageFormat.Dib) payload = DibToBmp(payload) ?? payload;
                    images[index] = new PubImage(index, fmt, payload);
                }
            }
            else
            {
                warnings.Add($"Picture {index}: unsupported record type 0x{type:x4}.");
            }
            var next = contents + len;
            if (next <= pos) break;
            pos = next;
        }
        return images;
    }

    private static int StartOffset(ImageFormat fmt, int instance)
    {
        bool oneUid;
        int offset;
        switch (fmt)
        {
            case ImageFormat.Wmf: oneUid = instance == 0x216; offset = 0x34; break;
            case ImageFormat.Emf: oneUid = instance == 0x3D4; offset = 0x34; break;
            case ImageFormat.Png: oneUid = instance == 0x6E0; offset = 0x11; break;
            case ImageFormat.Jpeg: oneUid = instance is 0x46A or 0x6E2; offset = 0x11; break;
            case ImageFormat.JpegCmyk: oneUid = instance is 0x46B or 0x6E3; offset = 33; break;
            case ImageFormat.Dib: oneUid = instance == 0x7A8; offset = 0x11; break;
            case ImageFormat.Tiff: oneUid = instance == 0x6E4; offset = 0x11; break;
            default: oneUid = true; offset = 0x11; break;
        }
        return offset + (oneUid ? 0 : 0x10);
    }

    private static byte[] Inflate(byte[] z)
    {
        using var input = new MemoryStream(z);
        using var zs = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zs.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>Prepends a BITMAPFILEHEADER to a packed DIB so ordinary decoders can read it.</summary>
    private static byte[]? DibToBmp(byte[] dib)
    {
        if (dib.Length < 0x2E + 4) return null;
        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(dib);
        var bpp = BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(0x0E));
        var colors = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(0x20));
        if (colors == 0 && bpp <= 8) colors = 1u << bpp;
        // BITMAPINFOHEADER with BI_BITFIELDS (3) is followed by three colour masks before the pixels.
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(0x10));
        var masks = headerSize == 40 && compression == 3 ? 12u : 0u;
        var bmp = new byte[dib.Length + 14];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(2), (uint)bmp.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(10), 14 + headerSize + masks + 4 * colors);
        dib.CopyTo(bmp, 14);
        return bmp;
    }
}
