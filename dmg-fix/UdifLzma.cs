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

namespace QuickLook.Plugin.AppViewer.PackageParsers.Dmg;

/// <summary>
/// Decodes a UDIF LZMA (ULMO, chunk type 0x80000008) run with the self-contained managed decoder
/// (<see cref="LzmaRawDecoder"/>), so no native library and no third-party API is required.
/// A run is a 5 byte header (1 byte properties + 4 byte little endian dictionary size) followed by a
/// raw LZMA1 stream; the uncompressed size is known from the block table.
/// </summary>
internal static class UdifLzma
{
    public static int Decode(byte[] src, int offset, int count, byte[] dst, int dstOffset, int dstCount)
    {
        if (count < 5)
            throw new InvalidDataException("LZMA chunk is too short.");

        // properties byte = (pb * 5 + lp) * 9 + lc
        int props = src[offset];
        int lc = props % 9;
        int rem = props / 9;
        int lp = rem % 5;
        int pb = rem / 5;
        if (lc > 8 || lp > 4 || pb > 4)
            throw new InvalidDataException("LZMA chunk has invalid properties.");

        var decoder = new LzmaRawDecoder(lc, lp, pb);
        using var input = new MemoryStream(src, offset + 5, count - 5);
        return decoder.Decode(input, dst, dstOffset, dstCount);
    }
}
