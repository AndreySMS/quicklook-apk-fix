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
/// Managed decoder of raw LZVN streams (the compression used by HFS+ decmpfs type 4).
/// Opcode semantics follow Apple's lzfse reference decoder (lzvn_decode_base.c).
/// </summary>
internal static class LzvnDecoder
{
    // Opcode ranges that are not valid match/literal opcodes in LZVN.
    private static bool Excluded(byte op)
    {
        int hi = op & 0xF0;
        return hi == 0x70 || hi == 0xA0 || hi == 0xB0 || hi == 0xD0;
    }

    private static bool PreDistance(byte op)
    {
        int hi = op & 0xF0;
        return hi == 0x40 || hi == 0x50 || hi == 0x60 || hi == 0x80 || hi == 0x90 || hi == 0xC0;
    }

    /// <summary>Decodes a raw LZVN stream into dst. Returns the number of bytes written.</summary>
    public static int Decode(byte[] src, int offset, int count, byte[] dst, int dstOffset, int dstCount)
    {
        int s = offset;
        int end = offset + count;
        int d = dstOffset;
        int dend = dstOffset + dstCount;
        int distance = 0;

        while (s < end && d < dend)
        {
            byte op = src[s];
            if (op == 0x06) // end of stream
                break;
            if (op == 14 || op == 22) // nop
            {
                s++;
                continue;
            }

            int literal, match, opcLen;
            bool hasMatch = true;

            if (op >= 0xE1) // small literal: 1110LLLL
            {
                opcLen = 1;
                literal = op & 0x0F;
                match = 0;
                hasMatch = false;
            }
            else if (op == 0xE0) // large literal: 11100000 LLLLLLLL
            {
                if (s + 1 >= end)
                    throw new InvalidDataException("LZVN stream is truncated.");
                opcLen = 2;
                literal = src[s + 1] + 16;
                match = 0;
                hasMatch = false;
            }
            else if (op >= 0xA0 && op <= 0xBF) // medium distance: 101LLMMM DDDDDDMM DDDDDDDD
            {
                if (s + 2 >= end)
                    throw new InvalidDataException("LZVN stream is truncated.");
                opcLen = 3;
                literal = (op >> 3) & 3;
                int o2 = src[s + 1] | (src[s + 2] << 8); // little endian, as in the reference decoder
                match = (((op & 7) << 2) | (o2 & 3)) + 3;
                distance = o2 >> 2;
            }
            else if ((op & 7) == 7 && !Excluded(op)) // large distance: LLMMM111 DDDDDDDD DDDDDDDD
            {
                if (s + 2 >= end)
                    throw new InvalidDataException("LZVN stream is truncated.");
                opcLen = 3;
                literal = (op >> 6) & 3;
                match = ((op >> 3) & 7) + 3;
                distance = src[s + 1] | (src[s + 2] << 8);
            }
            else if ((op & 7) == 6 && PreDistance(op)) // previous distance: LLMMM110
            {
                opcLen = 1;
                literal = (op >> 6) & 3;
                match = ((op >> 3) & 7) + 3;
            }
            else if ((op & 7) <= 5 && !Excluded(op)) // small distance: LLMMMDDD DDDDDDDD
            {
                if (s + 1 >= end)
                    throw new InvalidDataException("LZVN stream is truncated.");
                opcLen = 2;
                literal = (op >> 6) & 3;
                match = ((op >> 3) & 7) + 3;
                distance = ((op & 7) << 8) | src[s + 1];
            }
            else
            {
                throw new InvalidDataException("Invalid LZVN opcode 0x" + op.ToString("x2"));
            }

            s += opcLen;
            if (s + literal > end || d + literal > dend)
                throw new InvalidDataException("LZVN stream is truncated.");
            Buffer.BlockCopy(src, s, dst, d, literal);
            s += literal;
            d += literal;

            if (!hasMatch)
                continue;

            if (distance == 0 || distance > d - dstOffset)
                throw new InvalidDataException("Invalid LZVN match distance.");
            if (d + match > dend)
                throw new InvalidDataException("LZVN stream is truncated.");

            // Overlapping copy must behave byte-by-byte (distance may be smaller than the length).
            for (int i = 0; i < match; i++)
                dst[d + i] = dst[d - distance + i];
            d += match;
        }

        return d - dstOffset;
    }
}
