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

namespace QuickLook.Plugin.AppViewer.PackageParsers.Dmg;

/// <summary>
/// Minimal read-only reader of an APFS container (Apple File System): it can list directories and read file contents
/// of unencrypted volumes. Only what is needed to find the application bundle of a disk image is implemented.
/// </summary>
public sealed class ApfsContainer
{
    private const int MaxCachedBlocks = 1024;

    private readonly Stream _stream;
    private readonly Dictionary<ulong, byte[]> _blocks = [];

    public ApfsContainer(Stream stream)
    {
        _stream = stream;

        byte[] first = UdifImage.ReadAt(stream, 0, 4096);
        if (!HasMagic(first))
            throw new InvalidDataException("Not an APFS container.");

        BlockSize = (int)UdifImage.LittleEndian32(first, 36);
        if (BlockSize < 4096 || BlockSize > 65536 || (BlockSize & (BlockSize - 1)) != 0)
            throw new InvalidDataException("Invalid APFS block size.");

        // The block 0 superblock may be stale: look for the newest one in the checkpoint descriptor area.
        byte[] best = ReadBlock(0);
        ulong bestXid = UdifImage.LittleEndian64(best, 16);
        uint descBlocks = UdifImage.LittleEndian32(best, 104) & 0x7fffffff;
        ulong descBase = UdifImage.LittleEndian64(best, 112);
        for (uint i = 0; i < descBlocks && i < 4096; i++)
        {
            byte[] b = ReadBlock(descBase + i);
            if (HasMagic(b) && (UdifImage.LittleEndian32(b, 24) & 0xffff) == 1)
            {
                ulong xid = UdifImage.LittleEndian64(b, 16);
                if (xid > bestXid)
                {
                    best = b;
                    bestXid = xid;
                }
            }
        }

        ulong omapOid = UdifImage.LittleEndian64(best, 160);
        uint maxFileSystems = UdifImage.LittleEndian32(best, 180);
        if (maxFileSystems > 100)
            maxFileSystems = 100;

        Dictionary<ulong, OmapEntry> containerOmap = LoadOmap(omapOid);

        for (int i = 0; i < maxFileSystems; i++)
        {
            ulong oid = UdifImage.LittleEndian64(best, 184 + 8 * i);
            if (oid == 0)
                continue;

            OmapEntry entry;
            if (!containerOmap.TryGetValue(oid, out entry))
                continue;

            byte[] sb = ReadBlock(entry.Paddr);
            if (sb[32] != 'A' || sb[33] != 'P' || sb[34] != 'S' || sb[35] != 'B')
                continue;

            Volumes.Add(new ApfsVolume(this, sb));
        }
    }

    public List<ApfsVolume> Volumes { get; } = [];

    internal int BlockSize { get; }

    public static bool IsApfs(Stream stream)
    {
        if (stream.Length < 4096)
            return false;
        return HasMagic(UdifImage.ReadAt(stream, 0, 40));
    }

    internal struct OmapEntry
    {
        public ulong Xid;
        public ulong Paddr;
    }

    internal byte[] ReadBlock(ulong number)
    {
        byte[] block;
        if (_blocks.TryGetValue(number, out block))
            return block;

        if (_blocks.Count >= MaxCachedBlocks)
            _blocks.Clear();

        block = UdifImage.ReadAt(_stream, (long)number * BlockSize, BlockSize);
        _blocks[number] = block;
        return block;
    }

    internal byte[] ReadBytes(long position, long count)
    {
        return UdifImage.ReadAt(_stream, position, (int)count);
    }

    internal Dictionary<ulong, OmapEntry> LoadOmap(ulong omapPhysicalBlock)
    {
        byte[] omap = ReadBlock(omapPhysicalBlock);
        ulong treeOid = UdifImage.LittleEndian64(omap, 48);

        var result = new Dictionary<ulong, OmapEntry>();
        var deleted = new HashSet<ulong>();
        WalkOmap(treeOid, result, deleted, 0);
        return result;
    }

    private void WalkOmap(ulong paddr, Dictionary<ulong, OmapEntry> result, HashSet<ulong> deleted, int depth)
    {
        if (depth > 16)
            throw new InvalidDataException("APFS object map is too deep.");

        var node = new BTreeNode(ReadBlock(paddr), BlockSize);
        for (int i = 0; i < node.Count; i++)
        {
            if (node.Level > 0)
            {
                WalkOmap(UdifImage.LittleEndian64(node.Block, node.ValueOffset(i)), result, deleted, depth + 1);
                continue;
            }

            ulong oid = UdifImage.LittleEndian64(node.Block, node.KeyOffset(i));
            ulong xid = UdifImage.LittleEndian64(node.Block, node.KeyOffset(i) + 8);
            int v = node.ValueOffset(i);
            uint flags = UdifImage.LittleEndian32(node.Block, v);
            ulong paddrValue = UdifImage.LittleEndian64(node.Block, v + 8);

            OmapEntry existing;
            if (result.TryGetValue(oid, out existing) && existing.Xid > xid)
                continue;

            if ((flags & 1) != 0)
            {
                // deleted mapping
                result.Remove(oid);
                deleted.Add(oid);
                continue;
            }

            result[oid] = new OmapEntry { Xid = xid, Paddr = paddrValue };
        }
    }

    private static bool HasMagic(byte[] block)
    {
        return block.Length >= 36 && block[32] == 'N' && block[33] == 'X' && block[34] == 'S' && block[35] == 'B';
    }

    /// <summary>A node of an APFS B-tree.</summary>
    internal sealed class BTreeNode
    {
        private readonly int _keysStart;
        private readonly int _valueEnd;
        private readonly int _tocStart;
        private readonly bool _fixed;

        public BTreeNode(byte[] block, int blockSize)
        {
            Block = block;
            int flags = block[32] | (block[33] << 8);
            Level = block[34] | (block[35] << 8);
            Count = (int)UdifImage.LittleEndian32(block, 36);
            int tocOffset = block[40] | (block[41] << 8);
            int tocLength = block[42] | (block[43] << 8);
            _tocStart = 56 + tocOffset;
            _keysStart = _tocStart + tocLength;
            _valueEnd = (flags & 1) != 0 ? blockSize - 40 : blockSize;
            _fixed = (flags & 4) != 0;

            if (Count < 0 || _tocStart + Count * (_fixed ? 4 : 8) > blockSize)
                throw new InvalidDataException("Invalid APFS B-tree node.");
        }

        public byte[] Block { get; }

        public int Level { get; }

        public int Count { get; }

        public int KeyOffset(int i)
        {
            int off = _fixed
                ? Block[_tocStart + 4 * i] | (Block[_tocStart + 4 * i + 1] << 8)
                : Block[_tocStart + 8 * i] | (Block[_tocStart + 8 * i + 1] << 8);
            return _keysStart + off;
        }

        public int KeyLength(int i)
        {
            return _fixed ? 16 : Block[_tocStart + 8 * i + 2] | (Block[_tocStart + 8 * i + 3] << 8);
        }

        public int ValueOffset(int i)
        {
            int off = _fixed
                ? Block[_tocStart + 4 * i + 2] | (Block[_tocStart + 4 * i + 3] << 8)
                : Block[_tocStart + 8 * i + 4] | (Block[_tocStart + 8 * i + 5] << 8);
            return _valueEnd - off;
        }

        public int ValueLength(int i)
        {
            if (_fixed)
                return Level == 0 ? 16 : 8;
            return Block[_tocStart + 8 * i + 6] | (Block[_tocStart + 8 * i + 7] << 8);
        }
    }
}

public sealed class ApfsDirectoryEntry
{
    public string Name { get; set; }

    public ulong Id { get; set; }

    public bool IsDirectory { get; set; }

    public bool IsFile { get; set; }
}

/// <summary>A volume of an APFS container.</summary>
public sealed class ApfsVolume
{
    public const ulong RootDirectoryId = 2;

    private const int ModeTypeMask = 0xf000;
    private readonly ApfsContainer _container;
    private readonly Dictionary<ulong, ApfsContainer.OmapEntry> _omap;
    private readonly ulong _rootTreePaddr;

    internal ApfsVolume(ApfsContainer container, byte[] superblock)
    {
        _container = container;

        ulong fsFlags = UdifImage.LittleEndian64(superblock, 264);
        IsEncrypted = (fsFlags & 1) == 0;

        int nameEnd = 704;
        while (nameEnd < 704 + 256 && superblock[nameEnd] != 0)
            nameEnd++;
        Name = Encoding.UTF8.GetString(superblock, 704, nameEnd - 704);

        ulong volumeOmapBlock = UdifImage.LittleEndian64(superblock, 128);
        ulong rootTreeOid = UdifImage.LittleEndian64(superblock, 136);
        _omap = container.LoadOmap(volumeOmapBlock);

        ApfsContainer.OmapEntry root;
        if (!_omap.TryGetValue(rootTreeOid, out root))
            throw new InvalidDataException("APFS volume without a file system tree.");
        _rootTreePaddr = root.Paddr;
    }

    public string Name { get; }

    /// <summary>True if the volume is encrypted (its contents cannot be read).</summary>
    public bool IsEncrypted { get; }

    /// <summary>Lists the children of a directory.</summary>
    public List<ApfsDirectoryEntry> ListDirectory(ulong directoryId)
    {
        var records = new List<KeyValuePair<byte[], byte[]>>();
        Search(_rootTreePaddr, directoryId, 9, records, 0);

        var list = new List<ApfsDirectoryEntry>();
        foreach (var record in records)
        {
            byte[] key = record.Key;
            byte[] value = record.Value;
            if (key.Length < 10 || value.Length < 18)
                continue;

            string name = null;
            if (key.Length >= 12)
            {
                int hashedLength = (int)(UdifImage.LittleEndian32(key, 8) & 0x3ff);
                if (12 + hashedLength == key.Length)
                    name = DecodeName(key, 12, hashedLength);
            }

            if (name == null)
            {
                int plainLength = key[8] | (key[9] << 8);
                if (10 + plainLength > key.Length)
                    continue;
                name = DecodeName(key, 10, plainLength);
            }

            int type = (value[16] | (value[17] << 8)) & 0xf;
            list.Add(new ApfsDirectoryEntry
            {
                Name = name,
                Id = UdifImage.LittleEndian64(value, 0),
                IsDirectory = type == 4,
                IsFile = type == 8,
            });
        }

        list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    /// <summary>Finds a child of a directory by name (case-insensitive); null if there is none.</summary>
    public ApfsDirectoryEntry FindChild(ulong directoryId, string name)
    {
        foreach (var entry in ListDirectory(directoryId))
        {
            if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                return entry;
        }

        return null;
    }

    /// <summary>Reads a whole (small) file. Returns null if it cannot be read.</summary>
    public byte[] ReadFile(ulong id, long maxSize)
    {
        var records = new List<KeyValuePair<byte[], byte[]>>();
        Search(_rootTreePaddr, id, 3, records, 0);
        if (records.Count == 0)
            return null;

        byte[] ino = records[0].Value;
        if (ino.Length < 92)
            return null;

        ulong privateId = UdifImage.LittleEndian64(ino, 8);
        uint bsdFlags = UdifImage.LittleEndian32(ino, 68);
        int mode = ino[80] | (ino[81] << 8);
        if ((mode & ModeTypeMask) == 0x4000)
            return null; // a directory

        if ((bsdFlags & 0x20) != 0)
            return ReadCompressed(id, privateId, maxSize);

        long size = GetDataStreamSize(ino);
        if (size < 0 || size > maxSize)
            return null;
        return ReadData(privateId, size);
    }

    private static string DecodeName(byte[] key, int offset, int length)
    {
        int end = offset;
        while (end < offset + length && key[end] != 0)
            end++;
        return Encoding.UTF8.GetString(key, offset, end - offset);
    }

    private static long GetDataStreamSize(byte[] ino)
    {
        // extended fields: count, used size, then (type, flags, size) headers followed by the 8-byte aligned data
        if (ino.Length < 96)
            return -1;
        int count = ino[92] | (ino[93] << 8);
        int dataOffset = 92 + 4 + 4 * count;
        for (int i = 0; i < count; i++)
        {
            int h = 92 + 4 + 4 * i;
            int type = ino[h];
            int size = ino[h + 2] | (ino[h + 3] << 8);
            if (type == 8 && dataOffset + 8 <= ino.Length)
                return (long)UdifImage.LittleEndian64(ino, dataOffset);
            dataOffset += (size + 7) & ~7;
        }

        return -1;
    }

    private byte[] ReadData(ulong privateId, long size)
    {
        var records = new List<KeyValuePair<byte[], byte[]>>();
        Search(_rootTreePaddr, privateId, 8, records, 0);

        var result = new byte[size];
        int blockSize = _container.BlockSize;
        foreach (var record in records)
        {
            byte[] key = record.Key;
            byte[] value = record.Value;
            if (key.Length < 16 || value.Length < 24)
                continue;

            long logical = (long)UdifImage.LittleEndian64(key, 8);
            long length = (long)(UdifImage.LittleEndian64(value, 0) & 0x00ffffffffffffffUL);
            ulong physical = UdifImage.LittleEndian64(value, 8);
            ulong cryptoId = UdifImage.LittleEndian64(value, 16);

            if (cryptoId != 0)
                throw new NotSupportedException("Encrypted APFS file.");
            if (physical == 0 || logical >= size)
                continue; // a hole reads as zeros

            long count = Math.Min(length, size - logical);
            byte[] data = _container.ReadBytes((long)physical * blockSize, count);
            Buffer.BlockCopy(data, 0, result, (int)logical, (int)count);
        }

        return result;
    }

    // Transparent file compression (decmpfs). Only the variants stored inside the attribute are supported:
    // zlib (type 3), LZVN (type 7) and LZFSE (type 11). The variants that keep the data in the resource fork
    // are not supported. NOTE: this part has not been verified against real files yet.
    private byte[] ReadCompressed(ulong id, ulong privateId, long maxSize)
    {
        byte[] attribute = GetEmbeddedAttribute(id, "com.apple.decmpfs");
        if (attribute == null || attribute.Length < 16)
            return null;

        uint type = UdifImage.LittleEndian32(attribute, 4);
        long size = (long)UdifImage.LittleEndian64(attribute, 8);
        if (size < 0 || size > maxSize)
            return null;

        int payloadLength = attribute.Length - 16;
        if (payloadLength <= 0 && size > 0)
            return null;

        var result = new byte[size];
        switch (type)
        {
            case 3:
                if (attribute[16] == 0xff)
                {
                    Buffer.BlockCopy(attribute, 17, result, 0, (int)Math.Min(size, payloadLength - 1));
                }
                else
                {
                    using var input = new MemoryStream(attribute, 18, payloadLength - 2);
                    using var inflate = new DeflateStream(input, CompressionMode.Decompress);
                    int total = 0;
                    while (total < result.Length)
                    {
                        int n = inflate.Read(result, total, result.Length - total);
                        if (n <= 0)
                            break;
                        total += n;
                    }
                }

                return result;
            case 7:
                if (attribute[16] == 0x06)
                    Buffer.BlockCopy(attribute, 17, result, 0, (int)Math.Min(size, payloadLength - 1));
                else
                    LzfseDecoder.DecodeLzvn(attribute, 16, payloadLength, result, 0, result.Length);
                return result;
            case 11:
                if (attribute[16] == 0x06)
                    Buffer.BlockCopy(attribute, 17, result, 0, (int)Math.Min(size, payloadLength - 1));
                else
                    LzfseDecoder.Decode(attribute, 16, payloadLength, result, 0, result.Length);
                return result;
            default:
                return null;
        }
    }

    private byte[] GetEmbeddedAttribute(ulong id, string name)
    {
        var records = new List<KeyValuePair<byte[], byte[]>>();
        Search(_rootTreePaddr, id, 4, records, 0);
        foreach (var record in records)
        {
            byte[] key = record.Key;
            byte[] value = record.Value;
            if (key.Length < 10 || value.Length < 4)
                continue;

            int nameLength = key[8] | (key[9] << 8);
            if (10 + nameLength > key.Length)
                continue;
            if (DecodeName(key, 10, nameLength) != name)
                continue;

            int flags = value[0] | (value[1] << 8);
            int dataLength = value[2] | (value[3] << 8);
            if ((flags & 2) == 0 || 4 + dataLength > value.Length)
                return null; // not embedded

            var data = new byte[dataLength];
            Buffer.BlockCopy(value, 4, data, 0, dataLength);
            return data;
        }

        return null;
    }

    private static int CompareHeader(ApfsContainer.BTreeNode node, int index, ulong id, int type)
    {
        ulong header = UdifImage.LittleEndian64(node.Block, node.KeyOffset(index));
        ulong keyId = header & 0x0fffffffffffffffUL;
        int keyType = (int)(header >> 60);
        if (keyId != id)
            return keyId < id ? -1 : 1;
        if (keyType != type)
            return keyType < type ? -1 : 1;
        return 0;
    }

    // Collects all records of the file system tree whose key has the given object id and record type.
    private void Search(ulong paddr, ulong id, int type, List<KeyValuePair<byte[], byte[]>> results, int depth)
    {
        if (depth > 32)
            throw new InvalidDataException("APFS file system tree is too deep.");

        var node = new ApfsContainer.BTreeNode(_container.ReadBlock(paddr), _container.BlockSize);
        int count = node.Count;

        if (node.Level > 0)
        {
            for (int i = 0; i < count; i++)
            {
                if (CompareHeader(node, i, id, type) > 0)
                    break;
                if (i + 1 < count && CompareHeader(node, i + 1, id, type) < 0)
                    continue;

                ulong childOid = UdifImage.LittleEndian64(node.Block, node.ValueOffset(i));
                ApfsContainer.OmapEntry child;
                if (!_omap.TryGetValue(childOid, out child))
                    throw new InvalidDataException("APFS tree node without a mapping.");
                Search(child.Paddr, id, type, results, depth + 1);
            }

            return;
        }

        for (int i = 0; i < count; i++)
        {
            if (CompareHeader(node, i, id, type) != 0)
                continue;

            var key = new byte[node.KeyLength(i)];
            Buffer.BlockCopy(node.Block, node.KeyOffset(i), key, 0, key.Length);
            var value = new byte[node.ValueLength(i)];
            Buffer.BlockCopy(node.Block, node.ValueOffset(i), value, 0, value.Length);
            results.Add(new KeyValuePair<byte[], byte[]>(key, value));
        }
    }
}
