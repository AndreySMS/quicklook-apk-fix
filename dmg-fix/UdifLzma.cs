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
using System.Linq;
using System.Reflection;

namespace QuickLook.Plugin.AppViewer.PackageParsers.Dmg;

/// <summary>
/// Decodes a UDIF "LZMA" (ULMO, chunk type 0x80000008) run.
/// hdiutil stores a complete XZ container (LZMA2) per run: magic FD 37 7A 58 5A 00.
/// The XZ decoder is located by reflection inside PureSharpCompress (the same assembly ArchiveViewer
/// uses for .tar.xz), so we do not depend on its exact compile-time name/visibility (avoids CS0246).
/// Older raw LZMA1 streams fall back to the self-contained <see cref="LzmaRawDecoder"/>.
/// </summary>
internal static class UdifLzma
{
    private static ConstructorInfo _xzCtor;
    private static bool _xzResolved;

    private static bool IsXz(byte[] b, int o, int count)
    {
        return count >= 6
            && b[o] == 0xFD && b[o + 1] == 0x37 && b[o + 2] == 0x7A
            && b[o + 3] == 0x58 && b[o + 4] == 0x5A && b[o + 5] == 0x00;
    }

    private static Stream OpenXz(Stream input)
    {
        if (!_xzResolved)
        {
            _xzResolved = true;
            var asm = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == "PureSharpCompress");
            if (asm == null)
            {
                try { asm = Assembly.Load("PureSharpCompress"); } catch { asm = null; }
            }

            if (asm != null)
            {
                Type t = null;
                foreach (var cand in new[] { "XZStream", "XzStream" })
                {
                    t = asm.GetTypes().FirstOrDefault(x => x.Name == cand && typeof(Stream).IsAssignableFrom(x));
                    if (t != null) break;
                }
                if (t != null)
                {
                    _xzCtor = t.GetConstructor(
                        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                        null, new[] { typeof(Stream) }, null);
                }
            }
        }

        if (_xzCtor == null)
            throw new InvalidDataException("XZ decoder (XZStream) not found in PureSharpCompress.");

        return (Stream)_xzCtor.Invoke(new object[] { input });
    }

    public static int Decode(byte[] src, int offset, int count, byte[] dst, int dstOffset, int dstCount)
    {
        if (count <= 0)
            throw new InvalidDataException("LZMA chunk is empty.");

        if (IsXz(src, offset, count))
        {
            using var input = new MemoryStream(src, offset, count);
            using var xz = OpenXz(input);
            int total = 0;
            while (total < dstCount)
            {
                int n = xz.Read(dst, dstOffset + total, dstCount - total);
                if (n <= 0)
                    break;
                total += n;
            }
            return total;
        }

        // Raw LZMA1: 5 byte header (1 properties + 4 LE dictionary size), then leading 0x00 + code + payload.
        if (count < 5)
            throw new InvalidDataException("LZMA chunk is too short.");

        int props = src[offset];
        int lc = props % 9;
        int rem = props / 9;
        int lp = rem % 5;
        int pb = rem / 5;
        if (lc > 8 || lp > 4 || pb > 4)
            throw new InvalidDataException("LZMA chunk has invalid properties.");

        var decoder = new LzmaRawDecoder(lc, lp, pb);
        using var raw = new MemoryStream(src, offset + 5, count - 5);
        return decoder.Decode(raw, dst, dstOffset, dstCount);
    }
}
