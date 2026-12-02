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
using OpenMcdf;

namespace FoliTY.PubFormat;

/// <summary>The on-disk format family of a .pub file, identified by the header of the "Contents" stream.</summary>
public enum PubFormatFamily
{
    /// <summary>Not an OLE compound file, or the header is not recognised.</summary>
    Unknown,
    /// <summary>Header byte 0x22 (libmspub "MSPUB_2K"; seen in files labelled Publisher 98 and 2000).</summary>
    Pub2000,
    /// <summary>Header byte 0x2C (libmspub "MSPUB_2K2"; seen in files labelled 2002–2010).</summary>
    Pub2002Plus,
}

/// <summary>One text story (a run of text that may flow through one or more linked text frames).</summary>
public sealed record TextStory(uint Id, string Text);

/// <summary>Read-only view of a Publisher file. The first slice exposes the format family and the text stories.</summary>
public sealed class PubFile
{
    public required PubFormatFamily Family { get; init; }
    public required IReadOnlyList<TextStory> Stories { get; init; }
    public required IReadOnlyList<string> Warnings { get; init; }

    public static PubFile Open(string path)
    {
        using var fs = File.OpenRead(path);
        return Open(fs);
    }

    public static PubFile Open(Stream stream)
    {
        var warnings = new List<string>();
        RootStorage root;
        try
        {
            root = RootStorage.Open(stream, StorageModeFlags.LeaveOpen);
        }
        catch (Exception ex) when (ex is FileFormatException or IOException or InvalidDataException)
        {
            return new PubFile { Family = PubFormatFamily.Unknown, Stories = [], Warnings = ["Not an OLE compound file: " + ex.Message] };
        }

        using (root)
        {
            var family = DetectFamily(root);
            var stories = new List<TextStory>();
            if (family == PubFormatFamily.Unknown)
            {
                warnings.Add("Unrecognised Contents header.");
            }
            else if (TryReadAll(root, ["Quill", "QuillSub"], "CONTENTS", out var quill))
            {
                stories.AddRange(Quill.QuillReader.Read(quill, warnings).Stories.Select(st => new TextStory(st.Id, st.Text)));
            }
            else
            {
                warnings.Add("No Quill text stream (Quill/QuillSub/CONTENTS); text extraction for this layout is not implemented yet.");
            }
            return new PubFile { Family = family, Stories = stories, Warnings = warnings };
        }
    }

    internal static PubFormatFamily DetectFamily(RootStorage root)
    {
        if (!TryReadAll(root, [], "Contents", out var contents) || contents.Length < 4)
            return PubFormatFamily.Unknown;
        if (contents[0] != 0xE8 || contents[1] != 0xAC || contents[3] != 0x00)
            return PubFormatFamily.Unknown;
        return contents[2] switch
        {
            0x22 => PubFormatFamily.Pub2000,
            0x2C => PubFormatFamily.Pub2002Plus,
            _ => PubFormatFamily.Unknown,
        };
    }

    public static bool TryReadAll(Storage root, string[] storagePath, string streamName, out byte[] data)
    {
        data = [];
        Storage current = root;
        foreach (var name in storagePath)
        {
            if (!current.TryOpenStorage(name, out var next) || next is null)
                return false;
            current = next;
        }
        if (!current.TryOpenStream(streamName, out var s) || s is null)
            return false;
        using (s)
        {
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            data = ms.ToArray();
            return true;
        }
    }
}
