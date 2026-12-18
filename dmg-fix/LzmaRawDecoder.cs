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
/// Self-contained managed decoder of a raw LZMA1 stream (the compression used by UDIF ULMO chunks).
/// Port of the LZMA SDK range-coder / LZMA algorithm; no native library and no third-party API needed.
/// The caller supplies lc/lp/pb (from the 1 byte properties) and the exact uncompressed size.
/// The raw stream starts with a leading 0x00 byte followed by the 4 byte range-coder code.
/// </summary>
internal sealed class LzmaRawDecoder
{
    private const uint kTopValue = 1u << 24;

    private readonly int _lc, _lp, _pb;
    private readonly uint _posStateMask, _lpMask;

    private Stream _in;
    private uint _range, _code;

    private byte[] _out;
    private long _outPos, _outSize;

    private uint _rep0, _rep1, _rep2, _rep3;
    private uint _state;

    private readonly ushort[] _isMatch = New(192);
    private readonly ushort[] _isRep = New(12);
    private readonly ushort[] _isRepG0 = New(12);
    private readonly ushort[] _isRepG1 = New(12);
    private readonly ushort[] _isRepG2 = New(12);
    private readonly ushort[] _isRep0Long = New(192);
    private readonly ushort[][] _posSlot = { New(64), New(64), New(64), New(64) };
    private readonly ushort[] _posDecoders = New(114);
    private readonly ushort[] _align = New(16);
    private ushort[] _lit;

    private readonly ushort[] _lenChoice = New(2), _lenChoice2 = New(2);
    private readonly ushort[] _lenLow = New(128), _lenMid = New(128), _lenHigh = New(256);
    private readonly ushort[] _repChoice = New(2), _repChoice2 = New(2);
    private readonly ushort[] _repLow = New(128), _repMid = New(128), _repHigh = New(256);

    public LzmaRawDecoder(int lc, int lp, int pb)
    {
        _lc = lc;
        _lp = lp;
        _pb = pb;
        _posStateMask = (1u << pb) - 1;
        _lpMask = (1u << lp) - 1;
        _lit = New((1 << (lc + lp)) * 0x300);
    }

    private static ushort[] New(int n)
    {
        var a = new ushort[n];
        for (int i = 0; i < n; i++)
            a[i] = 1024;
        return a;
    }

    private byte ReadByte()
    {
        int b = _in.ReadByte();
        return b < 0 ? (byte)0 : (byte)b;
    }

    private void Normalize()
    {
        if (_range < kTopValue)
        {
            _range <<= 8;
            _code = (_code << 8) | ReadByte();
        }
    }

    private uint DecodeBit(ushort[] probs, uint index)
    {
        uint prob = probs[index];
        uint bound = (_range >> 11) * prob;
        uint bit;
        if (_code < bound)
        {
            _range = bound;
            probs[index] = (ushort)(prob + ((2048 - prob) >> 5));
            bit = 0;
        }
        else
        {
            _range -= bound;
            _code -= bound;
            probs[index] = (ushort)(prob - (prob >> 5));
            bit = 1;
        }
        Normalize();
        return bit;
    }

    private uint DecodeDirectBits(int count)
    {
        uint result = 0;
        for (int i = 0; i < count; i++)
        {
            _range >>= 1;
            uint t = (_code - _range) >> 31;
            _code -= _range & (t - 1);
            result = (result << 1) | (1 - t);
            Normalize();
        }
        return result;
    }

    private uint BitTreeDecode(ushort[] probs, uint offset, int bits)
    {
        uint m = 1;
        for (int i = bits; i > 0; i--)
            m = (m << 1) | DecodeBit(probs, offset + m);
        return m - (1u << bits);
    }

    private uint ReverseDecode(ushort[] probs, int offset, int bits)
    {
        uint m = 1, symbol = 0;
        for (int i = 0; i < bits; i++)
        {
            uint bit = DecodeBit(probs, (uint)(offset + (int)m));
            m = (m << 1) + bit;
            symbol |= bit << i;
        }
        return symbol;
    }

    private uint LenDecode(ushort[] choice, ushort[] choice2, ushort[] low, ushort[] mid, ushort[] high, uint posState)
    {
        if (DecodeBit(choice, 0) == 0)
            return BitTreeDecode(low, posState * 8, 3);
        if (DecodeBit(choice2, 0) == 0)
            return 8 + BitTreeDecode(mid, posState * 8, 3);
        return 16 + BitTreeDecode(high, 0, 8);
    }

    /// <summary>Decodes exactly dstCount bytes from the raw stream (leading 0x00 + 4 code bytes + payload).</summary>
    public int Decode(Stream input, byte[] dst, int dstOffset, int dstCount)
    {
        _in = input;
        _out = dst;
        _outPos = dstOffset;
        _outSize = dstOffset + dstCount;

        // FIX: the raw LZMA1 stream begins with a leading zero byte, then the 4 byte range-coder code.
        // Skipping only the 5 byte properties header (as before) mis-read the code and produced garbage.
        ReadByte(); // leading 0x00
        _range = 0xFFFFFFFF;
        _code = ((uint)ReadByte() << 24) | ((uint)ReadByte() << 16) | ((uint)ReadByte() << 8) | ReadByte();

        _rep0 = _rep1 = _rep2 = _rep3 = 0;
        _state = 0;

        while (_outPos < _outSize)
        {
            uint posState = (uint)_outPos & _posStateMask;

            if (DecodeBit(_isMatch, (_state << 4) + posState) == 0)
            {
                // literal
                byte prev = _outPos > 0 ? _out[_outPos - 1] : (byte)0;
                uint litState = (((uint)_outPos & _lpMask) << _lc) + (uint)(prev >> (8 - _lc));
                uint litBase = litState * 0x300;
                uint symbol = 1;

                if (_state >= 7)
                {
                    uint matchByte = _out[_outPos - (int)_rep0 - 1];
                    do
                    {
                        uint matchBit = (matchByte >> 7) & 1;
                        matchByte <<= 1;
                        uint bit = DecodeBit(_lit, litBase + ((1 + matchBit) << 8) + symbol);
                        symbol = (symbol << 1) | bit;
                        if (matchBit != bit)
                        {
                            while (symbol < 0x100)
                                symbol = (symbol << 1) | DecodeBit(_lit, litBase + symbol);
                            break;
                        }
                    }
                    while (symbol < 0x100);
                }
                else
                {
                    while (symbol < 0x100)
                        symbol = (symbol << 1) | DecodeBit(_lit, litBase + symbol);
                }

                _out[_outPos++] = (byte)symbol;
                _state = _state < 4 ? 0u : _state < 10 ? _state - 3 : _state - 6;
                continue;
            }

            uint len;
            if (DecodeBit(_isRep, _state) == 1)
            {
                // rep match
                if (DecodeBit(_isRepG0, _state) == 0)
                {
                    if (DecodeBit(_isRep0Long, (_state << 4) + posState) == 0)
                    {
                        // short rep: single byte
                        _state = _state < 7 ? 9u : 11u;
                        _out[_outPos] = _out[_outPos - (int)_rep0 - 1];
                        _outPos++;
                        continue;
                    }
                }
                else
                {
                    uint dist;
                    if (DecodeBit(_isRepG1, _state) == 0)
                        dist = _rep1;
                    else
                    {
                        if (DecodeBit(_isRepG2, _state) == 0)
                            dist = _rep2;
                        else
                        {
                            dist = _rep3;
                            _rep3 = _rep2;
                        }
                        _rep2 = _rep1;
                    }
                    _rep1 = _rep0;
                    _rep0 = dist;
                }
                len = LenDecode(_repChoice, _repChoice2, _repLow, _repMid, _repHigh, posState);
                _state = _state < 7 ? 8u : 11u;
            }
            else
            {
                // normal match
                _rep3 = _rep2;
                _rep2 = _rep1;
                _rep1 = _rep0;
                len = LenDecode(_lenChoice, _lenChoice2, _lenLow, _lenMid, _lenHigh, posState);
                _state = _state < 7 ? 7u : 10u;

                uint posSlot = BitTreeDecode(_posSlot[len < 4 ? len : 3], 0, 6);
                if (posSlot >= 4)
                {
                    int numDirectBits = (int)((posSlot >> 1) - 1);
                    _rep0 = (2 | (posSlot & 1)) << numDirectBits;
                    if (posSlot < 14)
                        _rep0 += ReverseDecode(_posDecoders, (int)_rep0 - (int)posSlot - 1, numDirectBits);
                    else
                    {
                        _rep0 += DecodeDirectBits(numDirectBits - 4) << 4;
                        _rep0 += ReverseDecode(_align, 0, 4);
                    }
                }
                else
                    _rep0 = posSlot;
                _rep0++;
            }

            len += 2;
            if (_rep0 == 0 || _rep0 > (uint)_outPos)
                throw new InvalidDataException("LZMA: invalid match distance.");

            long copy = Math.Min(len, _outSize - _outPos);
            for (long i = 0; i < copy; i++)
                _out[_outPos + i] = _out[_outPos - (int)_rep0 + i];
            _outPos += copy;
        }

        return (int)(_outPos - dstOffset);
    }
}
