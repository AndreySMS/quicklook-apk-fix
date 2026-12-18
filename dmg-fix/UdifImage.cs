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
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace QuickLook.Plugin.AppViewer.PackageParsers.Dmg;

/// <summary>
/// Minimal reader of Apple UDIF disk images (.dmg). It supports the zero-fill, raw, zlib, bzip2, LZFSE and LZMA
/// chunk types, which covers the images created by hdiutil (UDRW, UDZO, UDBZ, ULFO, ULMO). Unsupported chunk
/// types (ADC) are reported with a <see cref="NotSupportedException" />, so the caller can fall back to another reader.
/// </summary>
public sealed class UdifImage : IDisposable
{
    private const int SectorSize = 512;
    private const long MaxRunLength = 32L * 1024 * 1024;

    private readonly FileStream _file;
    private readonly List<Run> _runs = [];
    private readonly Dictionary<Run, byte[]> _cache = [];
    private readonly List<Run> _cacheOrder = [];

    private UdifImage(FileStream file)
    {
        _file = file;
    }

    /// <summary>Length of the virtual disk in bytes.</summary>
    public long Length { get; private set; }

    public static UdifImage Open(string path)
    {
        var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            var image = new UdifImage(fs);
            image.Parse();
            return image;
        }
        catch
        {
            fs.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        _file.Dispose();
        _cache.Clear();
        _cacheOrder.Clear();
    }

    /// <summary>Opens the virtual (decompressed) disk as a read-only seekable stream.</summary>
    public Stream OpenDisk()
    {
        return new DiskStream(this);
    }

    /// <summary>Finds the partitions of the disk (GPT, Apple partition map or a bare volume).</summary>
    public static List<PartitionInfo> FindPartitions(Stream disk)
    {
        var result = new List<PartitionInfo>();
        long length = disk.Length;

        if (length >= 2 * SectorSize)
        {
            byte[] lba1 = ReadAt(disk, SectorSize, SectorSize);

            if (lba1[0] == 'E' && lba1[1] == 'F' && lba1[2] == 'I' && lba1[3] == ' ' && lba1[4] == 'P' &&
                lba1[5] == 'A' && lba1[6] == 'R' && lba1[7] == 'T')
            {
                long entriesLba = (long)LittleEndian64(lba1, 72);
                uint count = LittleEndian32(lba1, 80);
                uint entrySize = LittleEndian32(lba1, 84);

                if (entrySize >= 128 && entrySize <= 4096 && count <= 4096)
                {
                    byte[] entries = ReadAt(disk, entriesLba * SectorSize, (int)(count * entrySize));
                    for (int i = 0; i < count; i++)
                    {
                        int o = (int)(i * entrySize);
                        bool empty = true;
                        for (int j = 0; j < 16; j++)
                            if (entries[o + j] != 0)
                                empty = false;
                        if (empty)
                            continue;

                        long first = (long)LittleEndian64(entries, o + 32);
                        long last = (long)LittleEndian64(entries, o + 40);
                        if (last < first)
                            continue;

                        result.Add(new PartitionInfo
                        {
                            Offset = first * SectorSize,
                            Length = (last - first + 1) * SectorSize,
                            Name = Encoding.Unicode.GetString(entries, o + 56, 72).TrimEnd('\0'),
                        });
                    }

                    return result;
                }
            }
        }

        if (length >= 2 * SectorSize)
        {
            // Apple partition map: block 0 "ER", block 1.. "PM"
            byte[] block1 = ReadAt(disk, SectorSize, SectorSize);
            if (block1[0] == 'P' && block1[1] == 'M')
            {
                uint mapEntries = BigEndian32(block1, 4);
                for (uint i = 0; i < mapEntries && i < 256; i++)
                {
                    byte[] e = ReadAt(disk, (1 + i) * SectorSize, SectorSize);
                    if (e[0] != 'P' || e[1] != 'M')
                        break;
                    string type = Encoding.ASCII.GetString(e, 48, 32).TrimEnd('\0');
                    if (!type.StartsWith("Apple_") || type == "Apple_partition_map" || type == "Apple_Free")
                        continue;
                    result.Add(new PartitionInfo
                    {
                        Offset = (long)BigEndian32(e, 8) * SectorSize,
                        Length = (long)BigEndian32(e, 12) * SectorSize,
                        Name = Encoding.ASCII.GetString(e, 16, 32).TrimEnd('\0'),
                    });
                }

                if (result.Count > 0)
                    return result;
            }
        }

        // A bare volume without a partition table
        result.Add(new PartitionInfo { Offset = 0, Length = length, Name = string.Empty });
        return result;
    }

    public sealed class PartitionInfo
    {
        public long Offset { get; set; }

        public long Length { get; set; }

        public string Name { get; set; }
    }

    private sealed class Run
    {
        public long DiskOffset;
        public long DiskLength;
        public uint Type;
        public long DataOffset;
        public long DataLength;
    }

    private void Parse()
    {
        long fileLength = _file.Length;
        if (fileLength < 512 + 512)
            throw new InvalidDataException("Not a UDIF image.");

        byte[] koly = ReadAt(_file, fileLength - 512, 512);
        if (koly[0] != 'k' || koly[1] != 'o' || koly[2] != 'l' || koly[3] != 'y')
            throw new InvalidDataException("Not a UDIF image.");

        long dataFork = (long)BigEndian64(koly, 24);
        long xmlOffset = (long)BigEndian64(koly, 216);
        long xmlLength = (long)BigEndian64(koly, 224);
        if (xmlLength <= 0 || xmlLength > 256L * 1024 * 1024 || xmlOffset < 0 || xmlOffset + xmlLength > fileLength)
            throw new NotSupportedException("UDIF image without an XML block table.");

        byte[] xml = ReadAt(_file, xmlOffset, (int)xmlLength);

        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        XDocument doc;
        using (var reader = XmlReader.Create(new MemoryStream(xml), settings))
        {
            doc = XDocument.Load(reader);
        }

        XElement blkx = FindBlkx(doc);
        if (blkx == null)
            throw new InvalidDataException("UDIF image without block tables.");

        foreach (XElement item in blkx.Elements("dict"))
        {
            byte[] mish = null;
            foreach (var pair in Pairs(item))
            {
                if (pair.Key == "Data")
                    mish = Convert.FromBase64String(pair.Value.Value.Trim());
            }

            if (mish == null || mish.Length < 204 || BigEndian32(mish, 0) != 0x6d697368)
                continue;

            long firstSector = (long)BigEndian64(mish, 8);
            long dataStart = (long)BigEndian64(mish, 24);
            uint count = BigEndian32(mish, 200);

            for (uint i = 0; i < count; i++)
            {
                int o = 204 + 40 * (int)i;
                if (o + 40 > mish.Length)
                    break;

                uint type = BigEndian32(mish, o);
                if (type == 0xffffffff)
                    break;
                if (type == 0x7ffffffe)
                    continue; // comment

                var run = new Run
                {
                    Type = type,
                    DiskOffset = (firstSector + (long)BigEndian64(mish, o + 8)) * SectorSize,
                    DiskLength = (long)BigEndian64(mish, o + 16) * SectorSize,
                    DataOffset = dataFork + dataStart + (long)BigEndian64(mish, o + 24),
                    DataLength = (long)BigEndian64(mish, o + 32),
                };

                if (run.DiskLength == 0)
                    continue;
                if (type != 0 && type != 1 && type != 2 && type != 0x80000005 && type != 0x80000006 && type != 0x80000007 && type != 0x80000008)
                    throw new NotSupportedException("Unsupported UDIF chunk type 0x" + type.ToString("x"));

                // Zero-fill runs describe empty space and are never materialised into a buffer,
                // so they may be arbitrarily large (hdiutil emits >100 MiB zero runs). Only runs that
                // are actually decompressed into memory are limited.
                if (type != 0 && type != 2 && run.DiskLength > MaxRunLength)
                    throw new NotSupportedException("UDIF chunk is too large.");

                _runs.Add(run);
            }
        }

        _runs.Sort((a, b) => a.DiskOffset.CompareTo(b.DiskOffset));
        if (_runs.Count == 0)
            throw new InvalidDataException("UDIF image without chunks.");

        Run lastRun = _runs[_runs.Count - 1];
        Length = lastRun.DiskOffset + lastRun.DiskLength;
    }

    private static XElement FindBlkx(XDocument doc)
    {
        XElement root = doc.Root == null ? null : doc.Root.Element("dict");
        if (root == null)
            return null;

        foreach (var pair in Pairs(root))
        {
            if (pair.Key != "resource-fork" || pair.Value.Name != "dict")
                continue;
            foreach (var inner in Pairs(pair.Value))
            {
                if (inner.Key == "blkx" && inner.Value.Name == "array")
                    return inner.Value;
            }
        }

        return null;
    }

    private static List<KeyValuePair<string, XElement>> Pairs(XElement dict)
    {
        var list = new List<KeyValuePair<string, XElement>>();
        string key = null;
        foreach (XElement e in dict.Elements())
        {
            if (e.Name == "key")
                key = e.Value;
            else if (key != null)
            {
                list.Add(new KeyValuePair<string, XElement>(key, e));
                key = null;
            }
        }

        return list;
    }

    private Run FindRun(long position)
    {
        int lo = 0;
        int hi = _runs.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            Run r = _runs[mid];
            if (position < r.DiskOffset)
                hi = mid - 1;
            else if (position >= r.DiskOffset + r.DiskLength)
                lo = mid + 1;
            else
                return r;
        }

        return null;
    }

    // Only called for runs that store data; zero-fill runs are handled directly in ReadDisk.
    private byte[] LoadRun(Run run)
    {
        byte[] data;
        if (_cache.TryGetValue(run, out data))
            return data;

        data = new byte[run.DiskLength];
        byte[] comp = ReadAt(_file, run.DataOffset, (int)run.DataLength);
        if (run.Type == 1)
        {
            Buffer.BlockCopy(comp, 0, data, 0, (int)Math.Min(comp.Length, data.Length));
        }
        else if (run.Type == 0x80000005)
        {
            // zlib: skip the two byte header, the adler32 trailer is not needed
            using var input = new MemoryStream(comp, 2, comp.Length - 2);
            using var inflate = new DeflateStream(input, CompressionMode.Decompress);
            int total = 0;
            while (total < data.Length)
            {
                int n = inflate.Read(data, total, data.Length - total);
                if (n <= 0)
                    break;
                total += n;
            }
        }
        else if (run.Type == 0x80000006)
        {
            int n = Bzip2Decoder.Decode(comp, 0, comp.Length, data, 0, data.Length);
            if (n != data.Length)
                throw new InvalidDataException("bzip2 chunk has an unexpected size.");
        }
        else if (run.Type == 0x80000007)
        {
            int n = LzfseDecoder.Decode(comp, 0, comp.Length, data, 0, data.Length);
            if (n != data.Length)
                throw new InvalidDataException("LZFSE chunk has an unexpected size.");
        }
        else if (run.Type == 0x80000008)
        {
            int n = UdifLzma.Decode(comp, 0, comp.Length, data, 0, data.Length);
            if (n != data.Length)
                throw new InvalidDataException("LZMA chunk has an unexpected size.");
        }

        if (_cacheOrder.Count >= 6)
        {
            _cache.Remove(_cacheOrder[0]);
            _cacheOrder.RemoveAt(0);
        }

        _cache[run] = data;
        _cacheOrder.Add(run);
        return data;
    }

    private int ReadDisk(long position, byte[] buffer, int offset, int count)
    {
        int total = 0;
        while (count > 0 && position < Length)
        {
            Run run = FindRun(position);
            if (run == null)
            {
                // a gap between chunks reads as zeros
                int zeros = (int)Math.Min(count, Math.Min(Length - position, SectorSize));
                Array.Clear(buffer, offset, zeros);
                position += zeros;
                offset += zeros;
                count -= zeros;
                total += zeros;
                continue;
            }

            // Zero-fill runs are served without allocating a buffer for the whole run
            // (a run can be hundreds of MiB of empty space).
            if (run.Type == 0 || run.Type == 2)
            {
                int inRunZero = (int)(position - run.DiskOffset);
                int nZero = (int)Math.Min(count, run.DiskLength - inRunZero);
                Array.Clear(buffer, offset, nZero);
                position += nZero;
                offset += nZero;
                count -= nZero;
                total += nZero;
                continue;
            }

            byte[] data = LoadRun(run);
            int inRun = (int)(position - run.DiskOffset);
            int n = Math.Min(count, data.Length - inRun);
            Buffer.BlockCopy(data, inRun, buffer, offset, n);
            position += n;
            offset += n;
            count -= n;
            total += n;
        }

        return total;
    }

    private sealed class DiskStream : Stream
    {
        private readonly UdifImage _image;
        private long _position;

        public DiskStream(UdifImage image)
        {
            _image = image;
        }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => false;

        public override long Length => _image.Length;

        public override long Position
        {
            get => _position;
            set => _position = value;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = _image.ReadDisk(_position, buffer, offset, count);
            _position += n;
            return n;
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            switch (origin)
            {
                case SeekOrigin.Begin:
                    _position = offset;
                    break;
                case SeekOrigin.Current:
                    _position += offset;
                    break;
                default:
                    _position = Length + offset;
                    break;
            }

            return _position;
        }

        public override void Flush()
        {
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }

    internal static byte[] ReadAt(Stream stream, long position, int count)
    {
        var buffer = new byte[count];
        stream.Seek(position, SeekOrigin.Begin);
        int total = 0;
        while (total < count)
        {
            int n = stream.Read(buffer, total, count - total);
            if (n <= 0)
                break;
            total += n;
        }

        return buffer;
    }

    internal static uint BigEndian32(byte[] b, int o)
    {
        return ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3];
    }

    internal static ulong BigEndian64(byte[] b, int o)
    {
        return ((ulong)BigEndian32(b, o) << 32) | BigEndian32(b, o + 4);
    }

    internal static uint LittleEndian32(byte[] b, int o)
    {
        return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
    }

    internal static ulong LittleEndian64(byte[] b, int o)
    {
        return LittleEndian32(b, o) | ((ulong)LittleEndian32(b, o + 4) << 32);
    }
}

/// <summary>A read-only view of a part of another stream.</summary>
public sealed class PartialStream : Stream
{
    private readonly Stream _base;
    private readonly long _offset;
    private readonly long _length;
    private long _position;

    public PartialStream(Stream baseStream, long offset, long length)
    {
        _base = baseStream;
        _offset = offset;
        _length = length;
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => _position = value;
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        if (_position >= _length)
            return 0;
        if (count > _length - _position)
            count = (int)(_length - _position);
        _base.Seek(_offset + _position, SeekOrigin.Begin);
        int n = _base.Read(buffer, offset, count);
        _position += n;
        return n;
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        switch (origin)
        {
            case SeekOrigin.Begin:
                _position = offset;
                break;
            case SeekOrigin.Current:
                _position += offset;
                break;
            default:
                _position = _length + offset;
                break;
        }

        return _position;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        throw new NotSupportedException();
    }
}
