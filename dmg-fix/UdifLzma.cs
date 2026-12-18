// Copyright © 2017-2026 QL-Win Contributors
//
// This file is part of QuickLook program.
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

using System;
using System.IO;
using PureSharpCompress.Compressors.LZMA;

namespace QuickLook.Plugin.AppViewer.PackageParsers.Dmg;

/// <summary>
/// Decodes a UDIF LZMA (ULMO, chunk type 0x80000008) run using the managed LZMA decoder that ships
/// with PureSharpCompress (already a dependency of AppViewer), so no native library is required.
/// A run is a 5 byte header (1 byte properties + 4 byte little endian dictionary size) followed by a
/// raw LZMA1 stream; the uncompressed size is known from the block table.
/// </summary>
internal static class UdifLzma
{
    public static int Decode(byte[] src, int offset, int count, byte[] dst, int dstOffset, int dstCount)
    {
        if (count < 5)
            throw new InvalidDataException("LZMA chunk is too short.");

        var properties = new byte[5];
        Buffer.BlockCopy(src, offset, properties, 0, 5);

        var decoder = new LzmaDecoder();
        decoder.SetDecoderProperties(properties);

        using var input = new MemoryStream(src, offset + 5, count - 5);
        using var output = new MemoryStream(dst, dstOffset, dstCount, true);
        decoder.Decode(input, output, dstCount);
        return (int)output.Position;
    }
}
