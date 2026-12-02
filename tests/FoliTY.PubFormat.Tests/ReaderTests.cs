/* SPDX-License-Identifier: MPL-2.0
 * Copyright © 2026 TYStudio
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/.
 */
using System.Text;

namespace FoliTY.PubFormat.Tests;

/// <summary>Checks that need no sample files: the reader must reject or survive anything that is not a valid file.</summary>
public class ReaderTests
{
    private static Model.PubDocument Read(byte[] bytes) => PubDocumentReader.Read(new MemoryStream(bytes));

    [Fact]
    public void ATextFileIsNotAPublisherFile()
    {
        var doc = Read(Encoding.UTF8.GetBytes("This is a text file with a .pub name.\n"));
        Assert.Equal(PubFormatFamily.Unknown, doc.Family);
        Assert.Empty(doc.Pages);
    }

    [Fact]
    public void AnEmptyFileIsNotAPublisherFile() => Assert.Equal(PubFormatFamily.Unknown, Read([]).Family);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RandomBytesNeverCrashTheReader(int seed)
    {
        var random = new Random(seed);
        for (var i = 0; i < 200; i++)
        {
            var bytes = new byte[random.Next(0, 4096)];
            random.NextBytes(bytes);
            if (bytes.Length >= 8 && i % 2 == 0)
                new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(bytes, 0); // OLE signature
            Assert.NotNull(Read(bytes));
        }
    }
}
