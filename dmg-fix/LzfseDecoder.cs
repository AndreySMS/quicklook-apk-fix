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

// The decoder below is a C# port of the decoder of Apple's reference implementation of LZFSE/LZVN
// (https://github.com/lzfse/lzfse), which is distributed under the following license:
//
// Copyright (c) 2015-2016, Apple Inc. All rights reserved.
//
// Redistribution and use in source and binary forms, with or without modification, are permitted provided that the
// following conditions are met:
//
// 1.  Redistributions of source code must retain the above copyright notice, this list of conditions and the following
//     disclaimer.
// 2.  Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the
//     following disclaimer in the documentation and/or other materials provided with the distribution.
// 3.  Neither the name of the copyright holder(s) nor the names of any contributors may be used to endorse or promote
//     products derived from this software without specific prior written permission.
//
// THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES,
// INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
// DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
// SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
// SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY,
// WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
// OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

using System;
using System.IO;

namespace QuickLook.Plugin.AppViewer.PackageParsers.Dmg;

/// <summary>
/// Managed (decode-only) implementation of Apple's LZFSE and LZVN compression, used for DMG images that are
/// compressed with LZFSE ("ULFO"). It avoids the dependency on the native lzfse.dll.
/// </summary>
public static class LzfseDecoder
{
    private const uint MagicEndOfStream = 0x24787662; // bvx$
    private const uint MagicUncompressed = 0x2d787662; // bvx-
    private const uint MagicCompressedV1 = 0x31787662; // bvx1
    private const uint MagicCompressedV2 = 0x32787662; // bvx2
    private const uint MagicCompressedLzvn = 0x6e787662; // bvxn

    private const int LStates = 64;
    private const int MStates = 64;
    private const int DStates = 256;
    private const int LiteralStates = 1024;
    private const int LSymbols = 20;
    private const int MSymbols = 20;
    private const int DSymbols = 64;
    private const int LiteralSymbols = 256;
    private const int MatchesPerBlock = 10000;
    private const int LiteralsPerBlock = 4 * MatchesPerBlock;

    private static readonly byte[] LExtraBits = { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 3, 5, 8 };

    private static readonly int[] LBaseValue = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 20, 28, 60 };

    private static readonly byte[] MExtraBits = { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 5, 8, 11 };

    private static readonly int[] MBaseValue = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 24, 56, 312 };

    private static readonly byte[] DExtraBits =
    {
        0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3,
        4, 4, 4, 4, 5, 5, 5, 5, 6, 6, 6, 6, 7, 7, 7, 7,
        8, 8, 8, 8, 9, 9, 9, 9, 10, 10, 10, 10, 11, 11, 11, 11,
        12, 12, 12, 12, 13, 13, 13, 13, 14, 14, 14, 14, 15, 15, 15, 15
    };

    private static readonly int[] DBaseValue =
    {
        0, 1, 2, 3, 4, 6, 8, 10, 12, 16,
        20, 24, 28, 36, 44, 52, 60, 76, 92, 108,
        124, 156, 188, 220, 252, 316, 380, 444, 508, 636,
        764, 892, 1020, 1276, 1532, 1788, 2044, 2556, 3068, 3580,
        4092, 5116, 6140, 7164, 8188, 10236, 12284, 14332, 16380, 20476,
        24572, 28668, 32764, 40956, 49148, 57340, 65532, 81916, 98300, 114684,
        131068, 163836, 196604, 229372
    };

    private static readonly sbyte[] FreqNBitsTable =
    {
        2, 3, 2, 5, 2, 3, 2, 8, 2, 3, 2, 5, 2, 3, 2, 14,
        2, 3, 2, 5, 2, 3, 2, 8, 2, 3, 2, 5, 2, 3, 2, 14
    };

    private static readonly sbyte[] FreqValueTable =
    {
        0, 2, 1, 4, 0, 3, 1, -1, 0, 2, 1, 5, 0, 3, 1, -1,
        0, 2, 1, 6, 0, 3, 1, -1, 0, 2, 1, 7, 0, 3, 1, -1
    };

    // LZVN opcode classes: 0 sml_d, 1 med_d, 2 lrg_d, 3 pre_d, 4 sml_l, 5 lrg_l, 6 sml_m, 7 lrg_m, 8 nop, 9 eos, 10 undefined
    private static readonly byte[] LzvnClass =
    {
            0, 0, 0, 0, 0, 0, 9, 2, 0, 0, 0, 0, 0, 0, 8, 2, 0, 0, 0, 0, 0, 0, 8, 2, 0, 0, 0, 0, 0, 0, 10, 2,
            0, 0, 0, 0, 0, 0, 10, 2, 0, 0, 0, 0, 0, 0, 10, 2, 0, 0, 0, 0, 0, 0, 10, 2, 0, 0, 0, 0, 0, 0, 10, 2,
            0, 0, 0, 0, 0, 0, 3, 2, 0, 0, 0, 0, 0, 0, 3, 2, 0, 0, 0, 0, 0, 0, 3, 2, 0, 0, 0, 0, 0, 0, 3, 2,
            0, 0, 0, 0, 0, 0, 3, 2, 0, 0, 0, 0, 0, 0, 3, 2, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10,
            0, 0, 0, 0, 0, 0, 3, 2, 0, 0, 0, 0, 0, 0, 3, 2, 0, 0, 0, 0, 0, 0, 3, 2, 0, 0, 0, 0, 0, 0, 3, 2,
            1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
            0, 0, 0, 0, 0, 0, 3, 2, 0, 0, 0, 0, 0, 0, 3, 2, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10,
            5, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 7, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6
    };

    private struct ValueEntry
    {
        public byte TotalBits;
        public byte ValueBits;
        public short Delta;
        public int VBase;
    }

    private struct FseIn
    {
        public ulong Accum;
        public int NBits;

        public bool Init(int n, byte[] buf, ref int pos, int bufStart)
        {
            if (n != 0)
            {
                if (pos < bufStart + 8)
                    return false;
                pos -= 8;
                Accum = Load8(buf, pos);
                NBits = n + 64;
            }
            else
            {
                if (pos < bufStart + 7)
                    return false;
                pos -= 7;
                Accum = Load8(buf, pos) & 0xffffffffffffffUL;
                NBits = n + 56;
            }

            if (NBits < 56 || NBits >= 64 || (Accum >> NBits) != 0)
                return false;
            return true;
        }

        public bool Flush(byte[] buf, ref int pos, int bufStart)
        {
            int nbits = (63 - NBits) & -8;
            int p = pos - (nbits >> 3);
            if (p < bufStart)
                return false;
            pos = p;
            ulong incoming = Load8(buf, p);
            Accum = (Accum << nbits) | MaskLsb(incoming, nbits);
            NBits += nbits;
            return true;
        }

        public ulong Pull(int n)
        {
            NBits -= n;
            ulong result = Accum >> NBits;
            Accum = MaskLsb(Accum, NBits);
            return result;
        }
    }

    private static ulong MaskLsb(ulong x, int nbits)
    {
        return nbits >= 64 ? x : x & ((1UL << nbits) - 1UL);
    }

    private static ulong Load8(byte[] b, int o)
    {
        // Bytes beyond the end of the array only matter in bits that are masked off by the callers.
        ulong v = 0;
        for (int i = 7; i >= 0; i--)
        {
            v <<= 8;
            if (o + i < b.Length)
                v |= b[o + i];
        }

        return v;
    }

    private static uint U32(byte[] b, int o)
    {
        return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
    }

    private static int Clz32(uint v)
    {
        if (v == 0)
            return 32;
        int n = 0;
        while ((v & 0x80000000u) == 0)
        {
            v <<= 1;
            n++;
        }

        return n;
    }

    private static uint GetField(ulong v, int offset, int nbits)
    {
        if (nbits == 32)
            return (uint)(v >> offset);
        return (uint)((v >> offset) & ((1UL << nbits) - 1));
    }

    private sealed class BlockState
    {
        public readonly ushort[] LFreq = new ushort[LSymbols];
        public readonly ushort[] MFreq = new ushort[MSymbols];
        public readonly ushort[] DFreq = new ushort[DSymbols];
        public readonly ushort[] LiteralFreq = new ushort[LiteralSymbols];
        public readonly ushort[] LiteralState = new ushort[4];
        public readonly ValueEntry[] LDecoder = new ValueEntry[LStates];
        public readonly ValueEntry[] MDecoder = new ValueEntry[MStates];
        public readonly ValueEntry[] DDecoder = new ValueEntry[DStates];
        public readonly int[] LiteralDecoder = new int[LiteralStates];
        public readonly byte[] Literals = new byte[LiteralsPerBlock + 64];
        public uint NRaw;
        public uint NLiterals;
        public uint NMatches;
        public uint NLiteralPayloadBytes;
        public uint NLmdPayloadBytes;
        public int LiteralBits;
        public int LmdBits;
        public ushort LState;
        public ushort MState;
        public ushort DState;
    }

    /// <summary>
    /// Decodes a complete LZFSE stream (as written by lzfse_encode_buffer or found in DMG images).
    /// </summary>
    /// <returns>The number of bytes written to <paramref name="dst" />.</returns>
    public static int Decode(byte[] src, int srcOffset, int srcLength, byte[] dst, int dstOffset, int dstLength)
    {
        if (src == null)
            throw new ArgumentNullException(nameof(src));
        if (dst == null)
            throw new ArgumentNullException(nameof(dst));

        int s = srcOffset;
        int sEnd = srcOffset + srcLength;
        int d = dstOffset;
        int dEnd = dstOffset + dstLength;
        int srcBegin = srcOffset;
        int dstBegin = dstOffset;
        BlockState bs = null;

        while (true)
        {
            if (s + 4 > sEnd)
                throw new InvalidDataException("LZFSE: unexpected end of the compressed data.");

            uint magic = U32(src, s);

            if (magic == MagicEndOfStream)
                return d - dstOffset;

            if (magic == MagicUncompressed)
            {
                if (s + 8 > sEnd)
                    throw new InvalidDataException("LZFSE: truncated block header.");
                uint n = U32(src, s + 4);
                s += 8;
                if (n > (uint)(sEnd - s))
                    throw new InvalidDataException("LZFSE: truncated raw block.");
                int copy = (int)Math.Min(n, (uint)(dEnd - d));
                Buffer.BlockCopy(src, s, dst, d, copy);
                d += copy;
                s += copy;
                if (copy < n)
                    return d - dstOffset; // destination is full
                continue;
            }

            if (magic == MagicCompressedLzvn)
            {
                if (s + 12 > sEnd)
                    throw new InvalidDataException("LZFSE: truncated block header.");
                uint nRaw = U32(src, s + 4);
                uint nPayload = U32(src, s + 8);
                s += 12;
                int payloadEnd = (int)Math.Min((long)sEnd, (long)s + nPayload);
                int blockDstEnd = (int)Math.Min((long)dEnd, (long)d + nRaw);
                int blockSrcStart = s;
                int blockDstStart = d;
                LzvnDecode(src, s, payloadEnd, dst, d, blockDstEnd, dstBegin, out int newS, out int newD, out bool eos);
                s = newS;
                d = newD;
                if (d == dEnd && !(eos && d - blockDstStart == nRaw))
                    return d - dstOffset; // destination is full
                if (!eos || (uint)(s - blockSrcStart) != nPayload || (uint)(d - blockDstStart) != nRaw)
                    throw new InvalidDataException("LZFSE: invalid LZVN block.");
                continue;
            }

            if (magic == MagicCompressedV1 || magic == MagicCompressedV2)
            {
                if (bs == null)
                    bs = new BlockState();

                int headerSize;
                if (magic == MagicCompressedV2)
                {
                    if (s + 32 > sEnd)
                        throw new InvalidDataException("LZFSE: truncated block header.");
                    headerSize = (int)GetField(U64(src, s + 24), 0, 32);
                    if (headerSize < 32 || s + headerSize > sEnd)
                        throw new InvalidDataException("LZFSE: truncated block header.");
                    DecodeHeaderV2(src, s, headerSize, bs);
                }
                else
                {
                    headerSize = 772;
                    if (s + headerSize > sEnd)
                        throw new InvalidDataException("LZFSE: truncated block header.");
                    ReadHeaderV1(src, s, bs);
                }

                if ((long)s + headerSize + bs.NLiteralPayloadBytes + bs.NLmdPayloadBytes > sEnd)
                    throw new InvalidDataException("LZFSE: truncated block.");
                CheckHeader(bs);

                s += headerSize;

                if (!InitDecoderTable(LiteralStates, LiteralSymbols, bs.LiteralFreq, bs.LiteralDecoder))
                    throw new InvalidDataException("LZFSE: invalid literal table.");
                InitValueDecoderTable(LStates, LSymbols, bs.LFreq, LExtraBits, LBaseValue, bs.LDecoder);
                InitValueDecoderTable(MStates, MSymbols, bs.MFreq, MExtraBits, MBaseValue, bs.MDecoder);
                InitValueDecoderTable(DStates, DSymbols, bs.DFreq, DExtraBits, DBaseValue, bs.DDecoder);

                // Literals: four interleaved FSE streams, read backwards from the end of the literal payload.
                s += (int)bs.NLiteralPayloadBytes;
                {
                    var inLit = new FseIn();
                    int buf = s;
                    if (!inLit.Init(bs.LiteralBits, src, ref buf, srcBegin))
                        throw new InvalidDataException("LZFSE: invalid literal stream.");
                    int state0 = bs.LiteralState[0];
                    int state1 = bs.LiteralState[1];
                    int state2 = bs.LiteralState[2];
                    int state3 = bs.LiteralState[3];
                    for (uint i = 0; i < bs.NLiterals; i += 4)
                    {
                        if (!inLit.Flush(src, ref buf, srcBegin))
                            throw new InvalidDataException("LZFSE: invalid literal stream.");
                        bs.Literals[i + 0] = FseDecode(ref state0, bs.LiteralDecoder, ref inLit);
                        bs.Literals[i + 1] = FseDecode(ref state1, bs.LiteralDecoder, ref inLit);
                        bs.Literals[i + 2] = FseDecode(ref state2, bs.LiteralDecoder, ref inLit);
                        bs.Literals[i + 3] = FseDecode(ref state3, bs.LiteralDecoder, ref inLit);
                    }
                }

                // L, M, D triplets: one FSE stream read backwards from the end of the LMD payload.
                var inLmd = new FseIn();
                int lmdPos = s + (int)bs.NLmdPayloadBytes;
                if (!inLmd.Init(bs.LmdBits, src, ref lmdPos, s))
                    throw new InvalidDataException("LZFSE: invalid LMD stream.");

                int lState = bs.LState;
                int mState = bs.MState;
                int dState = bs.DState;
                int litPos = 0;
                long distance = -1;
                uint symbols = bs.NMatches;

                while (symbols > 0)
                {
                    if (!inLmd.Flush(src, ref lmdPos, srcBegin))
                        throw new InvalidDataException("LZFSE: invalid LMD stream.");
                    int l = ValueDecode(ref lState, bs.LDecoder, ref inLmd);
                    if (litPos + l >= bs.Literals.Length)
                        throw new InvalidDataException("LZFSE: invalid literal length.");
                    int m = ValueDecode(ref mState, bs.MDecoder, ref inLmd);
                    int newDistance = ValueDecode(ref dState, bs.DDecoder, ref inLmd);
                    if (newDistance != 0)
                        distance = (uint)newDistance;
                    symbols--;

                    if (distance < 0 || distance > (long)d + l - dstBegin)
                        throw new InvalidDataException("LZFSE: invalid match distance.");

                    // literals
                    if (d + l > dEnd)
                    {
                        int part = dEnd - d;
                        Buffer.BlockCopy(bs.Literals, litPos, dst, d, part);
                        return dEnd - dstOffset; // destination is full
                    }

                    Buffer.BlockCopy(bs.Literals, litPos, dst, d, l);
                    d += l;
                    litPos += l;

                    // match
                    int dist = (int)distance;
                    int mCount = m;
                    if (d + mCount > dEnd)
                        mCount = dEnd - d;
                    for (int i = 0; i < mCount; i++)
                        dst[d + i] = dst[d + i - dist];
                    d += mCount;
                    if (mCount < m)
                        return d - dstOffset; // destination is full
                }

                s += (int)bs.NLmdPayloadBytes;
                continue;
            }

            throw new InvalidDataException("LZFSE: unknown block type.");
        }
    }

    /// <summary>
    /// Decodes a raw LZVN stream (no LZFSE block header), as used by HFS+/APFS transparent file compression.
    /// </summary>
    public static int DecodeLzvn(byte[] src, int srcOffset, int srcLength, byte[] dst, int dstOffset, int dstLength)
    {
        LzvnDecode(src, srcOffset, srcOffset + srcLength, dst, dstOffset, dstOffset + dstLength, dstOffset, out _, out int newD, out _);
        return newD - dstOffset;
    }

    private static ulong U64(byte[] b, int o)
    {
        return U32(b, o) | ((ulong)U32(b, o + 4) << 32);
    }

    private static int FreqValue(uint bits, out int nbits)
    {
        uint b = bits & 31;
        int n = FreqNBitsTable[b];
        nbits = n;
        if (n == 8)
            return 8 + (int)((bits >> 4) & 0xf);
        if (n == 14)
            return 24 + (int)((bits >> 4) & 0x3ff);
        return FreqValueTable[b];
    }

    private static void DecodeHeaderV2(byte[] src, int s, int headerSize, BlockState bs)
    {
        ulong v0 = U64(src, s + 8);
        ulong v1 = U64(src, s + 16);
        ulong v2 = U64(src, s + 24);

        bs.NRaw = U32(src, s + 4);
        bs.NLiterals = GetField(v0, 0, 20);
        bs.NLiteralPayloadBytes = GetField(v0, 20, 20);
        bs.LiteralBits = (int)GetField(v0, 60, 3) - 7;
        bs.LiteralState[0] = (ushort)GetField(v1, 0, 10);
        bs.LiteralState[1] = (ushort)GetField(v1, 10, 10);
        bs.LiteralState[2] = (ushort)GetField(v1, 20, 10);
        bs.LiteralState[3] = (ushort)GetField(v1, 30, 10);
        bs.NMatches = GetField(v0, 40, 20);
        bs.NLmdPayloadBytes = GetField(v1, 40, 20);
        bs.LmdBits = (int)GetField(v1, 60, 3) - 7;
        bs.LState = (ushort)GetField(v2, 32, 10);
        bs.MState = (ushort)GetField(v2, 42, 10);
        bs.DState = (ushort)GetField(v2, 52, 10);

        Array.Clear(bs.LFreq, 0, bs.LFreq.Length);
        Array.Clear(bs.MFreq, 0, bs.MFreq.Length);
        Array.Clear(bs.DFreq, 0, bs.DFreq.Length);
        Array.Clear(bs.LiteralFreq, 0, bs.LiteralFreq.Length);

        int p = s + 32;
        int pEnd = s + headerSize;
        if (pEnd == p)
            return; // all frequencies are zero

        uint accum = 0;
        int accumNBits = 0;
        for (int i = 0; i < LSymbols + MSymbols + DSymbols + LiteralSymbols; i++)
        {
            while (p < pEnd && accumNBits + 8 <= 32)
            {
                accum |= (uint)src[p] << accumNBits;
                accumNBits += 8;
                p++;
            }

            int value = FreqValue(accum, out int nbits);
            if (nbits > accumNBits)
                throw new InvalidDataException("LZFSE: invalid frequency table.");
            accum >>= nbits;
            accumNBits -= nbits;

            ushort v = (ushort)value;
            if (i < LSymbols)
                bs.LFreq[i] = v;
            else if (i < LSymbols + MSymbols)
                bs.MFreq[i - LSymbols] = v;
            else if (i < LSymbols + MSymbols + DSymbols)
                bs.DFreq[i - LSymbols - MSymbols] = v;
            else
                bs.LiteralFreq[i - LSymbols - MSymbols - DSymbols] = v;
        }

        if (accumNBits >= 8 || p != pEnd)
            throw new InvalidDataException("LZFSE: invalid frequency table.");
    }

    private static void ReadHeaderV1(byte[] src, int s, BlockState bs)
    {
        bs.NRaw = U32(src, s + 4);
        bs.NLiterals = U32(src, s + 12);
        bs.NMatches = U32(src, s + 16);
        bs.NLiteralPayloadBytes = U32(src, s + 20);
        bs.NLmdPayloadBytes = U32(src, s + 24);
        bs.LiteralBits = (int)U32(src, s + 28);
        for (int i = 0; i < 4; i++)
            bs.LiteralState[i] = (ushort)(src[s + 32 + 2 * i] | (src[s + 33 + 2 * i] << 8));
        bs.LmdBits = (int)U32(src, s + 40);
        bs.LState = (ushort)(src[s + 44] | (src[s + 45] << 8));
        bs.MState = (ushort)(src[s + 46] | (src[s + 47] << 8));
        bs.DState = (ushort)(src[s + 48] | (src[s + 49] << 8));
        ReadFreq(src, s + 50, bs.LFreq);
        ReadFreq(src, s + 90, bs.MFreq);
        ReadFreq(src, s + 130, bs.DFreq);
        ReadFreq(src, s + 258, bs.LiteralFreq);
    }

    private static void ReadFreq(byte[] src, int offset, ushort[] freq)
    {
        for (int i = 0; i < freq.Length; i++)
            freq[i] = (ushort)(src[offset + 2 * i] | (src[offset + 2 * i + 1] << 8));
    }

    private static int Sum(ushort[] freq)
    {
        int sum = 0;
        foreach (ushort f in freq)
            sum += f;
        return sum;
    }

    private static void CheckHeader(BlockState bs)
    {
        bool ok = bs.NLiterals <= LiteralsPerBlock
                  && bs.NMatches <= MatchesPerBlock
                  && bs.LiteralState[0] < LiteralStates
                  && bs.LiteralState[1] < LiteralStates
                  && bs.LiteralState[2] < LiteralStates
                  && bs.LiteralState[3] < LiteralStates
                  && bs.LState < LStates
                  && bs.MState < MStates
                  && bs.DState < DStates
                  && Sum(bs.LFreq) <= LStates
                  && Sum(bs.MFreq) <= MStates
                  && Sum(bs.DFreq) <= DStates
                  && Sum(bs.LiteralFreq) <= LiteralStates;
        if (!ok)
            throw new InvalidDataException("LZFSE: invalid block header.");
    }

    private static bool InitDecoderTable(int nstates, int nsymbols, ushort[] freq, int[] t)
    {
        int nClz = Clz32((uint)nstates);
        int sumOfFreq = 0;
        int pos = 0;
        for (int i = 0; i < nsymbols; i++)
        {
            int f = freq[i];
            if (f == 0)
                continue;
            sumOfFreq += f;
            if (sumOfFreq > nstates)
                return false;
            int k = Clz32((uint)f) - nClz;
            int j0 = ((2 * nstates) >> k) - f;
            for (int j = 0; j < f; j++)
            {
                int ek;
                short delta;
                if (j < j0)
                {
                    ek = k;
                    delta = unchecked((short)(((f + j) << k) - nstates));
                }
                else
                {
                    ek = k - 1;
                    delta = unchecked((short)((j - j0) << (k - 1)));
                }

                t[pos++] = (ek & 0xff) | (i << 8) | (delta << 16);
            }
        }

        return true;
    }

    private static void InitValueDecoderTable(int nstates, int nsymbols, ushort[] freq, byte[] symbolVBits,
        int[] symbolVBase, ValueEntry[] t)
    {
        int nClz = Clz32((uint)nstates);
        int pos = 0;
        for (int i = 0; i < nsymbols; i++)
        {
            int f = freq[i];
            if (f == 0)
                continue;
            int k = Clz32((uint)f) - nClz;
            int j0 = ((2 * nstates) >> k) - f;
            for (int j = 0; j < f; j++)
            {
                var e = new ValueEntry { ValueBits = symbolVBits[i], VBase = symbolVBase[i] };
                if (j < j0)
                {
                    e.TotalBits = (byte)(k + e.ValueBits);
                    e.Delta = unchecked((short)(((f + j) << k) - nstates));
                }
                else
                {
                    e.TotalBits = (byte)(k - 1 + e.ValueBits);
                    e.Delta = unchecked((short)((j - j0) << (k - 1)));
                }

                t[pos++] = e;
            }
        }
    }

    private static byte FseDecode(ref int state, int[] decoderTable, ref FseIn input)
    {
        int e = decoderTable[state];
        state = unchecked((ushort)((ushort)(e >> 16) + (int)input.Pull(e & 0xff)));
        return (byte)((e >> 8) & 0xff);
    }

    private static int ValueDecode(ref int state, ValueEntry[] table, ref FseIn input)
    {
        ValueEntry entry = table[state];
        uint stateAndValueBits = (uint)input.Pull(entry.TotalBits);
        state = unchecked((ushort)(entry.Delta + (int)(stateAndValueBits >> entry.ValueBits)));
        return entry.VBase + (int)(stateAndValueBits & ((1u << entry.ValueBits) - 1));
    }

    private static void LzvnDecode(byte[] src, int s, int sEnd, byte[] dst, int d, int dEnd, int dstBegin,
        out int sOut, out int dOut, out bool endOfStream)
    {
        endOfStream = false;
        int sp = s;
        int dp = d;
        int srcLen = sEnd - s;
        int dstLen = dEnd - d;
        uint dist = 0;

        while (srcLen > 0 && dstLen > 0)
        {
            byte opc = src[sp];
            int l = 0;
            int m = 0;
            int opcLen;
            bool literal = false;
            bool match = false;

            switch (LzvnClass[opc])
            {
                case 0: // small distance
                    opcLen = 2;
                    l = (opc >> 6) & 3;
                    m = ((opc >> 3) & 7) + 3;
                    if (srcLen <= opcLen + l)
                        goto finish;
                    dist = (uint)(((opc & 7) << 8) | src[sp + 1]);
                    literal = match = true;
                    break;
                case 1: // medium distance
                {
                    opcLen = 3;
                    l = (opc >> 3) & 3;
                    if (srcLen <= opcLen + l)
                        goto finish;
                    int opc23 = src[sp + 1] | (src[sp + 2] << 8);
                    m = (((opc & 7) << 2) | (opc23 & 3)) + 3;
                    dist = (uint)((opc23 >> 2) & 0x3fff);
                    literal = match = true;
                    break;
                }
                case 2: // large distance
                    opcLen = 3;
                    l = (opc >> 6) & 3;
                    m = ((opc >> 3) & 7) + 3;
                    if (srcLen <= opcLen + l)
                        goto finish;
                    dist = (uint)(src[sp + 1] | (src[sp + 2] << 8));
                    literal = match = true;
                    break;
                case 3: // previous distance
                    opcLen = 1;
                    l = (opc >> 6) & 3;
                    m = ((opc >> 3) & 7) + 3;
                    if (srcLen <= opcLen + l)
                        goto finish;
                    literal = match = true;
                    break;
                case 4: // small literal
                    opcLen = 1;
                    l = opc & 15;
                    if (srcLen <= opcLen + l)
                        goto finish;
                    literal = true;
                    break;
                case 5: // large literal
                    opcLen = 2;
                    if (srcLen <= 2)
                        goto finish;
                    l = src[sp + 1] + 16;
                    if (srcLen <= opcLen + l)
                        goto finish;
                    literal = true;
                    break;
                case 6: // small match
                    opcLen = 1;
                    if (srcLen <= opcLen)
                        goto finish;
                    m = opc & 15;
                    match = true;
                    break;
                case 7: // large match
                    opcLen = 2;
                    if (srcLen <= opcLen)
                        goto finish;
                    m = src[sp + 1] + 16;
                    match = true;
                    break;
                case 8: // no-op
                    if (srcLen <= 1)
                        goto finish;
                    sp += 1;
                    srcLen -= 1;
                    continue;
                case 9: // end of stream
                    if (srcLen < 8)
                        goto finish;
                    sp += 8;
                    srcLen -= 8;
                    endOfStream = true;
                    goto finish;
                default: // undefined opcode
                    goto finish;
            }

            sp += opcLen;
            srcLen -= opcLen;

            if (literal)
            {
                if (l > dstLen)
                {
                    Buffer.BlockCopy(src, sp, dst, dp, dstLen);
                    sp += dstLen;
                    dp += dstLen;
                    dstLen = 0;
                    goto finish;
                }

                Buffer.BlockCopy(src, sp, dst, dp, l);
                sp += l;
                srcLen -= l;
                dp += l;
                dstLen -= l;
            }

            if (match)
            {
                if (dist > (uint)(dp - dstBegin) || dist == 0)
                    goto finish; // invalid match distance

                int distance = (int)dist;
                int count = m;
                if (count > dstLen)
                    count = dstLen;
                for (int i = 0; i < count; i++)
                    dst[dp + i] = dst[dp + i - distance];
                dp += count;
                dstLen -= count;
                if (count < m)
                    goto finish;
            }
        }

    finish:
        sOut = sp;
        dOut = dp;
    }
}
