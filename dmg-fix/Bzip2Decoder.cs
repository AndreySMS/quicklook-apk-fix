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
/// Managed decoder for bzip2 streams (used by DMG images compressed with "UDBZ"). The bzip2 decoder of DiscUtils
/// reports false "block CRC mismatch" errors for some valid images, so the images are decoded here instead.
/// </summary>
public static class Bzip2Decoder
{
    private const int MaxCodeLength = 20;
    private const int MaxAlphaSize = 258;
    private const int MaxGroups = 6;
    private const int GroupSize = 50;
    private const int MaxSelectors = 18002;

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i << 24;
            for (int j = 0; j < 8; j++)
                c = (c & 0x80000000u) != 0 ? (c << 1) ^ 0x04c11db7u : c << 1;
            table[i] = c;
        }

        return table;
    }

    private sealed class BitReader
    {
        private readonly byte[] _data;
        private readonly int _end;
        private int _pos;
        private ulong _buffer;
        private int _count;

        public BitReader(byte[] data, int offset, int length)
        {
            _data = data;
            _pos = offset;
            _end = offset + length;
        }

        public uint ReadBits(int n)
        {
            while (_count < n)
            {
                if (_pos >= _end)
                    throw new InvalidDataException("bzip2: unexpected end of data.");
                _buffer = (_buffer << 8) | _data[_pos++];
                _count += 8;
            }

            _count -= n;
            return (uint)((_buffer >> _count) & ((1UL << n) - 1));
        }

        public int ReadBit()
        {
            return (int)ReadBits(1);
        }
    }

    /// <summary>
    /// Decodes a complete bzip2 stream.
    /// </summary>
    /// <returns>The number of bytes written to <paramref name="dst" />.</returns>
    public static int Decode(byte[] src, int srcOffset, int srcLength, byte[] dst, int dstOffset, int dstLength)
    {
        var br = new BitReader(src, srcOffset, srcLength);

        if (br.ReadBits(8) != 'B' || br.ReadBits(8) != 'Z' || br.ReadBits(8) != 'h')
            throw new InvalidDataException("bzip2: bad stream header.");
        int level = (int)br.ReadBits(8) - '0';
        if (level < 1 || level > 9)
            throw new InvalidDataException("bzip2: bad block size.");
        int maxBlockSize = level * 100000;

        var tt = new uint[maxBlockSize];
        var selectors = new byte[MaxSelectors];
        var lengths = new byte[MaxGroups, MaxAlphaSize];
        var limit = new int[MaxGroups, MaxCodeLength + 2];
        var baseTable = new int[MaxGroups, MaxCodeLength + 2];
        var perm = new int[MaxGroups, MaxAlphaSize];
        var minLens = new int[MaxGroups];
        var seqToUnseq = new byte[256];
        var mtf = new byte[256];
        var counts = new int[256];

        int written = 0;
        int dstEnd = dstOffset + dstLength;
        int d = dstOffset;

        while (true)
        {
            uint magicHigh = br.ReadBits(24);
            uint magicLow = br.ReadBits(24);

            if (magicHigh == 0x177245 && magicLow == 0x385090)
            {
                br.ReadBits(16);
                br.ReadBits(16); // combined CRC
                break;
            }

            if (magicHigh != 0x314159 || magicLow != 0x265359)
                throw new InvalidDataException("bzip2: bad block header.");

            uint expectedCrc = br.ReadBits(16) << 16;
            expectedCrc |= br.ReadBits(16);

            if (br.ReadBit() != 0)
                throw new NotSupportedException("bzip2: randomised blocks are not supported.");

            int origPtr = (int)br.ReadBits(24);

            // symbol map
            int inUse16 = (int)br.ReadBits(16);
            int nInUse = 0;
            for (int i = 0; i < 16; i++)
            {
                if ((inUse16 & (0x8000 >> i)) == 0)
                    continue;
                int bits = (int)br.ReadBits(16);
                for (int j = 0; j < 16; j++)
                {
                    if ((bits & (0x8000 >> j)) != 0)
                        seqToUnseq[nInUse++] = (byte)(i * 16 + j);
                }
            }

            if (nInUse == 0)
                throw new InvalidDataException("bzip2: empty symbol map.");
            int alphaSize = nInUse + 2;

            // selectors
            int nGroups = (int)br.ReadBits(3);
            if (nGroups < 2 || nGroups > MaxGroups)
                throw new InvalidDataException("bzip2: bad number of Huffman tables.");
            int nSelectors = (int)br.ReadBits(15);
            if (nSelectors < 1)
                throw new InvalidDataException("bzip2: bad number of selectors.");

            var groupMtf = new byte[MaxGroups];
            for (int i = 0; i < nGroups; i++)
                groupMtf[i] = (byte)i;
            for (int i = 0; i < nSelectors; i++)
            {
                int j = 0;
                while (br.ReadBit() == 1)
                {
                    j++;
                    if (j >= nGroups)
                        throw new InvalidDataException("bzip2: bad selector.");
                }

                byte v = groupMtf[j];
                for (; j > 0; j--)
                    groupMtf[j] = groupMtf[j - 1];
                groupMtf[0] = v;
                if (i < MaxSelectors)
                    selectors[i] = v;
            }

            if (nSelectors > MaxSelectors)
                nSelectors = MaxSelectors;

            // coding tables
            for (int t = 0; t < nGroups; t++)
            {
                int curr = (int)br.ReadBits(5);
                for (int i = 0; i < alphaSize; i++)
                {
                    while (true)
                    {
                        if (curr < 1 || curr > MaxCodeLength)
                            throw new InvalidDataException("bzip2: bad code length.");
                        if (br.ReadBit() == 0)
                            break;
                        curr += br.ReadBit() == 0 ? 1 : -1;
                    }

                    lengths[t, i] = (byte)curr;
                }

                int minLen = 32;
                int maxLen = 0;
                for (int i = 0; i < alphaSize; i++)
                {
                    if (lengths[t, i] > maxLen)
                        maxLen = lengths[t, i];
                    if (lengths[t, i] < minLen)
                        minLen = lengths[t, i];
                }

                BuildDecodeTable(t, lengths, limit, baseTable, perm, minLen, maxLen, alphaSize);
                minLens[t] = minLen;
            }

            // MTF / RLE2 decoding of the block
            for (int i = 0; i < 256; i++)
            {
                mtf[i] = (byte)i;
                counts[i] = 0;
            }

            int eob = nInUse + 1;
            int nblock = 0;
            int groupNo = -1;
            int groupPos = 0;
            int table = 0;
            int runLength = 0;
            int runWeight = 1;

            while (true)
            {
                if (groupPos == 0)
                {
                    groupNo++;
                    if (groupNo >= nSelectors)
                        throw new InvalidDataException("bzip2: ran out of selectors.");
                    groupPos = GroupSize;
                    table = selectors[groupNo];
                }

                groupPos--;

                int zn = minLens[table];
                int zvec = (int)br.ReadBits(zn);
                while (zvec > limit[table, zn])
                {
                    zn++;
                    if (zn > MaxCodeLength)
                        throw new InvalidDataException("bzip2: bad Huffman code.");
                    zvec = (zvec << 1) | br.ReadBit();
                }

                int index = zvec - baseTable[table, zn];
                if (index < 0 || index >= alphaSize)
                    throw new InvalidDataException("bzip2: bad Huffman code.");
                int sym = perm[table, index];

                if (sym <= 1)
                {
                    // RUNA / RUNB
                    runLength += runWeight << sym;
                    runWeight <<= 1;
                    if (runLength > maxBlockSize)
                        throw new InvalidDataException("bzip2: bad run length.");
                    continue;
                }

                if (runLength > 0)
                {
                    byte b = seqToUnseq[mtf[0]];
                    if (nblock + runLength > maxBlockSize)
                        throw new InvalidDataException("bzip2: block is too large.");
                    counts[b] += runLength;
                    for (int i = 0; i < runLength; i++)
                        tt[nblock++] = b;
                    runLength = 0;
                    runWeight = 1;
                }

                if (sym == eob)
                    break;

                // move to front
                int nn = sym - 1;
                byte uc = mtf[nn];
                Buffer.BlockCopy(mtf, 0, mtf, 1, nn);
                mtf[0] = uc;
                byte value = seqToUnseq[uc];
                if (nblock >= maxBlockSize)
                    throw new InvalidDataException("bzip2: block is too large.");
                counts[value]++;
                tt[nblock++] = value;
            }

            if (origPtr < 0 || origPtr >= nblock)
                throw new InvalidDataException("bzip2: bad origin pointer.");

            // inverse BWT
            var cftab = new int[257];
            for (int i = 0; i < 256; i++)
                cftab[i + 1] = cftab[i] + counts[i];
            for (int i = 0; i < nblock; i++)
            {
                byte uc = (byte)(tt[i] & 0xff);
                tt[cftab[uc]++] |= (uint)i << 8;
            }

            uint tPos = tt[origPtr] >> 8;
            uint crc = 0xffffffffu;
            int run = 0;
            int previous = -1;

            for (int i = 0; i < nblock; i++)
            {
                tPos = tt[tPos];
                byte ch = (byte)(tPos & 0xff);
                tPos >>= 8;

                if (run == 4)
                {
                    // ch is a repeat count for the previous byte
                    for (int k = 0; k < ch; k++)
                    {
                        crc = (crc << 8) ^ CrcTable[(crc >> 24) ^ (uint)previous];
                        if (d < dstEnd)
                            dst[d++] = (byte)previous;
                        written++;
                    }

                    run = 0;
                    previous = -1;
                    continue;
                }

                if (ch == previous)
                    run++;
                else
                {
                    run = 1;
                    previous = ch;
                }

                crc = (crc << 8) ^ CrcTable[(crc >> 24) ^ ch];
                if (d < dstEnd)
                    dst[d++] = ch;
                written++;
            }

            if (~crc != expectedCrc)
                throw new InvalidDataException("bzip2: block CRC mismatch.");
        }

        if (written > dstLength)
            throw new InvalidDataException("bzip2: the data does not fit into the destination buffer.");
        return written;
    }

    private static void BuildDecodeTable(int t, byte[,] lengths, int[,] limit, int[,] baseTable, int[,] perm,
        int minLen, int maxLen, int alphaSize)
    {
        int pp = 0;
        for (int i = minLen; i <= maxLen; i++)
        {
            for (int j = 0; j < alphaSize; j++)
            {
                if (lengths[t, j] == i)
                    perm[t, pp++] = j;
            }
        }

        var count = new int[MaxCodeLength + 2];
        for (int i = 0; i < alphaSize; i++)
            count[lengths[t, i]]++;

        var cumulative = new int[MaxCodeLength + 2];
        for (int i = 1; i <= MaxCodeLength + 1; i++)
            cumulative[i] = cumulative[i - 1] + count[i - 1];

        for (int i = 0; i < MaxCodeLength + 2; i++)
        {
            limit[t, i] = 0;
            baseTable[t, i] = 0;
        }

        int vec = 0;
        for (int i = minLen; i <= maxLen; i++)
        {
            vec += count[i];
            limit[t, i] = vec - 1;
            vec <<= 1;
        }

        for (int i = minLen + 1; i <= maxLen; i++)
            baseTable[t, i] = ((limit[t, i - 1] + 1) << 1) - cumulative[i];
        baseTable[t, minLen] = 0 - cumulative[minLen];
        // symbols longer than maxLen never match: make sure the search stops
        for (int i = maxLen + 1; i <= MaxCodeLength + 1; i++)
            limit[t, i] = int.MaxValue;
    }
}
