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

namespace FoliTY.PubFormat.Contents;

/// <summary>
/// One record in the "Contents" stream: a one-byte id, a one-byte type and a payload whose size depends on the type.
/// Variable-length payloads start with a UInt32 length that counts itself.
/// </summary>
public readonly record struct Block(byte Id, byte Type, int DataOffset, int DataLength, uint Data, bool IsVariable)
{
    public int End => DataOffset + DataLength;
}

/// <summary>Kinds of content chunks listed in the trailer directory (values from libmspub's MSPUBContentChunkType).</summary>
public enum ChunkType : uint
{
    Unknown = 0,
    Shape = 0x01,
    Table = 0x10,
    AltShape = 0x20,
    Group = 0x30,
    Logo = 0x31,
    Page = 0x43,
    Document = 0x44,
    BorderArt = 0x46,
    Palette = 0x5C,
    Cells = 0x63,
    Font = 0x6C,
}

/// <summary>A chunk listed in the trailer directory. <see cref="SeqNum"/> is its 0-based position in that directory.</summary>
public sealed record ChunkRef(ChunkType Type, uint TypeRaw, int Offset, uint SeqNum, uint ParentSeqNum)
{
    public int End { get; internal set; }
}

/// <summary>Low-level reader for the Contents stream: block decoding and the chunk directory.</summary>
public sealed class ContentsReader
{
    public const byte TrailerDirectory = 0x90;
    public const byte GeneralContainer = 0x88;
    public const byte StringContainer = 0xC0;
    public const byte ShapeSeqNum = 0x70;

    private readonly byte[] _b;
    private readonly List<string> _warnings;

    public ContentsReader(byte[] contents, List<string> warnings)
    {
        _b = contents;
        _warnings = warnings;
    }

    public ReadOnlySpan<byte> Bytes => _b;

    /// <summary>Payload size for fixed-length block types; -1 when the payload starts with its own UInt32 length.</summary>
    public static int FixedLength(byte type) => type switch
    {
        0x78 or 0x05 or 0x08 or 0x0A => 0,
        0x10 or 0x12 or 0x18 or 0x1A or 0x07 => 2,
        0x20 or 0x22 or 0x58 or 0x68 or 0x70 or 0xB8 => 4,
        0x28 => 8,
        0x38 => 16,
        0x48 => 24,
        0xC0 or 0x80 or 0x82 or 0x88 or 0x8A or 0x90 or 0x98 or 0xA0 => -1,
        _ => 0, // libmspub treats unknown types as empty as well
    };

    public bool TryReadBlock(int pos, out Block block)
    {
        block = default;
        if (pos < 0 || pos + 2 > _b.Length) return false;
        var id = _b[pos];
        var type = _b[pos + 1];
        var dataOffset = pos + 2;
        var len = FixedLength(type);
        if (len < 0)
        {
            if (dataOffset + 4 > _b.Length) return false;
            var vlen = BinaryPrimitives.ReadUInt32LittleEndian(_b.AsSpan(dataOffset));
            // The length counts its own 4 bytes; a smaller value or one running past the stream is corrupt.
            if (vlen < 4 || dataOffset + (long)vlen > _b.Length) return false;
            block = new Block(id, type, dataOffset, (int)vlen, 0, true);
            return true;
        }
        if (dataOffset + len > _b.Length) return false;
        uint data = len switch
        {
            2 => BinaryPrimitives.ReadUInt16LittleEndian(_b.AsSpan(dataOffset)),
            4 => BinaryPrimitives.ReadUInt32LittleEndian(_b.AsSpan(dataOffset)),
            _ => 0,
        };
        block = new Block(id, type, dataOffset, len, data, false);
        return true;
    }

    /// <summary>Enumerates the blocks laid out back-to-back in [start, end).</summary>
    public IEnumerable<Block> Blocks(int start, int end)
    {
        end = Math.Min(end, _b.Length);
        var pos = start;
        var guard = 0;
        while (pos < end)
        {
            if (!TryReadBlock(pos, out var b))
            {
                _warnings.Add($"Contents: unreadable block at 0x{pos:x}.");
                yield break;
            }
            yield return b;
            if (b.End <= pos) yield break; // never loop on a zero-size advance
            pos = b.End;
            if (++guard > 1_000_000) { _warnings.Add("Contents: too many blocks."); yield break; }
        }
    }

    /// <summary>Children of a variable-length block (skipping its own length field).</summary>
    public IEnumerable<Block> Children(Block parent) =>
        parent.IsVariable ? Blocks(parent.DataOffset + 4, parent.End) : [];

    /// <summary>Children of a list-like block, which carry one more UInt32 (a count) before the first child.</summary>
    public IEnumerable<Block> ListItems(Block parent) =>
        parent.IsVariable ? Blocks(parent.DataOffset + 8, parent.End) : [];

    /// <summary>Blocks of a chunk: the chunk starts with a UInt32 length that counts itself.</summary>
    public IEnumerable<Block> ChunkBlocks(int chunkOffset)
    {
        if (chunkOffset < 0 || chunkOffset + 4 > _b.Length) return [];
        var len = BinaryPrimitives.ReadUInt32LittleEndian(_b.AsSpan(chunkOffset));
        return Blocks(chunkOffset + 4, (int)Math.Min(_b.Length, chunkOffset + (long)len));
    }

    public string StringOf(Block b)
    {
        if (!b.IsVariable || b.DataLength < 4) return "";
        var raw = _b.AsSpan(b.DataOffset + 4, b.DataLength - 4);
        var s = System.Text.Encoding.Unicode.GetString(raw);
        return s.TrimEnd('\0');
    }

    public uint U32(int pos) => pos + 4 <= _b.Length ? BinaryPrimitives.ReadUInt32LittleEndian(_b.AsSpan(pos)) : 0;

    /// <summary>Reads the trailer directory: the list of chunks with their types, offsets and sequence numbers.</summary>
    public List<ChunkRef> ReadDirectory()
    {
        var chunks = new List<ChunkRef>();
        if (_b.Length < 0x1E) { _warnings.Add("Contents: stream too short."); return chunks; }
        var trailerOffset = (int)U32(0x1A);
        if (trailerOffset <= 0 || trailerOffset + 4 > _b.Length) { _warnings.Add("Contents: trailer offset out of range."); return chunks; }

        var pos = trailerOffset + 4;
        for (var part = 0; part < 3; part++)
        {
            if (!TryReadBlock(pos, out var trailerPart)) break;
            if (trailerPart.Type == TrailerDirectory)
            {
                // libmspub starts its counter at -1 and increments before use, so the first entry is seq 0.
                uint seq = uint.MaxValue;
                foreach (var b in Blocks(trailerPart.DataOffset + 4, trailerPart.End))
                {
                    seq++;
                    if (b.Type != GeneralContainer) continue;
                    uint? type = null, offset = null, parent = null;
                    foreach (var sub in Children(b))
                    {
                        switch (sub.Id)
                        {
                            case 0x02: type = sub.Data; break;
                            case 0x04: offset = sub.Data; break;
                            case 0x05: parent = sub.Data; break;
                        }
                    }
                    if (type is null || offset is null) continue;
                    var ct = Enum.IsDefined(typeof(ChunkType), type.Value) ? (ChunkType)type.Value : ChunkType.Unknown;
                    chunks.Add(new ChunkRef(ct, type.Value, (int)offset.Value, seq, parent ?? 0));
                }
                // A chunk ends where the next one starts (libmspub's convention); the last ends at the directory.
                for (var i = 0; i < chunks.Count; i++)
                    chunks[i].End = i + 1 < chunks.Count ? chunks[i + 1].Offset : trailerPart.End;
            }
            pos = trailerPart.End;
        }
        if (chunks.Count == 0) _warnings.Add("Contents: no chunks in the trailer directory.");
        return chunks;
    }
}
