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
/// Minimal read-only reader of an HFS+ / HFSX volume: it can list directories and read file contents,
/// including files compressed with AppleFSCompression (decmpfs). It is used when the DiscUtils based
/// reader fails (for example because of its bzip2 decoder or the missing native lzfse library).
/// </summary>
public sealed class HfsPlusVolume : IDmgFileSystem
{
    private const uint RootFolderId = 2;
    private const uint RootParentId = 1;
    private const uint AttributesFileId = 5;

    private readonly Stream _stream;
    private readonly int _blockSize;
    private readonly ForkData _extentsFork;
    private readonly BTree _catalog;
    private readonly BTree _attributes;
    private BTree _extentsTree;

    private HfsPlusVolume(Stream stream, byte[] header)
    {
        _stream = stream;
        _blockSize = (int)UdifImage.BigEndian32(header, 40);
        if (_blockSize < 512 || _blockSize > 1 << 24 || (_blockSize & (_blockSize - 1)) != 0)
            throw new InvalidDataException("Invalid HFS+ block size.");

        _extentsFork = ForkData.Read(header, 192);
        ForkData catalogFork = ForkData.Read(header, 272);
        ForkData attributesFork = ForkData.Read(header, 352);

        // The extents overflow file is needed to find all extents of the catalog file (if it is fragmented).
        _extentsTree = new BTree(this, ResolveInline(_extentsFork));
        _catalog = new BTree(this, ResolveExtents(catalogFork, 4, 0));
        _attributes = new BTree(this, ResolveExtents(attributesFork, AttributesFileId, 0));

        try
        {
            foreach (var entry in ListDirectory(RootParentId))
            {
                if (entry.IsDirectory)
                {
                    Name = entry.Name;
                    break;
                }
            }
        }
        catch (Exception)
        {
            // the name is optional
        }
    }

    public string Name { get; private set; } = string.Empty;

    public ulong RootId => RootFolderId;

    /// <summary>Opens the HFS+ volume of a partition, or returns null if the partition does not contain one.</summary>
    public static HfsPlusVolume TryOpen(Stream partition)
    {
        if (partition.Length < 2048)
            return null;

        byte[] header = UdifImage.ReadAt(partition, 1024, 512);
        ushort signature = (ushort)((header[0] << 8) | header[1]);

        if (signature == 0x4244)
        {
            // HFS wrapper around an embedded HFS+ volume
            ushort embedSignature = (ushort)((header[124] << 8) | header[125]);
            if (embedSignature != 0x482B && embedSignature != 0x4858)
                return null;

            long allocationBlockSize = UdifImage.BigEndian32(header, 20);
            long firstAllocationBlock = (header[28] << 8) | header[29];
            long embedStart = (header[126] << 8) | header[127];
            long embedCount = (header[128] << 8) | header[129];
            long offset = firstAllocationBlock * 512 + embedStart * allocationBlockSize;
            long length = embedCount * allocationBlockSize;
            if (offset <= 0 || offset + length > partition.Length)
                return null;

            return TryOpen(new PartialStream(partition, offset, length));
        }

        if (signature != 0x482B && signature != 0x4858)
            return null;

        return new HfsPlusVolume(partition, header);
    }

    public List<DmgFsEntry> ListDirectory(ulong directoryId)
    {
        var list = new List<DmgFsEntry>();
        uint parent = (uint)directoryId;

        // Descend the index nodes to the first leaf that can contain the directory.
        uint node = _catalog.RootNode;
        byte[] data = _catalog.ReadNode(node);
        int guard = 0;
        while (data[8] == 0) // index node
        {
            if (guard++ > 32)
                throw new InvalidDataException("HFS+ catalog is too deep.");

            int records = (data[10] << 8) | data[11];
            uint child = 0;
            bool found = false;
            for (int i = 0; i < records; i++)
            {
                int offset = _catalog.RecordOffset(data, i);
                uint keyParent = UdifImage.BigEndian32(data, offset + 2);
                int keyLength = (data[offset] << 8) | data[offset + 1];
                int pointer = offset + 2 + keyLength;
                if ((pointer & 1) != 0)
                    pointer++;
                uint candidate = UdifImage.BigEndian32(data, pointer);

                if (!found || keyParent < parent)
                {
                    child = candidate;
                    found = true;
                }

                if (keyParent >= parent)
                    break;
            }

            if (!found)
                return list;
            node = child;
            data = _catalog.ReadNode(node);
        }

        // Scan the leaves.
        int nodesRead = 0;
        while (true)
        {
            int records = (data[10] << 8) | data[11];
            for (int i = 0; i < records; i++)
            {
                int offset = _catalog.RecordOffset(data, i);
                uint keyParent = UdifImage.BigEndian32(data, offset + 2);
                if (keyParent < parent)
                    continue;
                if (keyParent > parent)
                    return list;

                int keyLength = (data[offset] << 8) | data[offset + 1];
                int nameLength = (data[offset + 6] << 8) | data[offset + 7];
                int record = offset + 2 + keyLength;
                if ((record & 1) != 0)
                    record++;

                int type = (short)((data[record] << 8) | data[record + 1]);
                if (type != 1 && type != 2)
                    continue; // thread records

                string name = Encoding.BigEndianUnicode.GetString(data, offset + 8, nameLength * 2);
                var entry = new DmgFsEntry { Name = name };
                if (type == 1)
                {
                    entry.IsDirectory = true;
                    entry.Id = UdifImage.BigEndian32(data, record + 8);
                }
                else
                {
                    entry.IsFile = true;
                    entry.Id = UdifImage.BigEndian32(data, record + 8);
                    int mode = (data[record + 42] << 8) | data[record + 43];
                    int ownerFlags = data[record + 41];
                    entry.Tag = new FileInfo
                    {
                        FileId = (uint)entry.Id,
                        Mode = mode,
                        Compressed = (ownerFlags & 0x20) != 0,
                        DataFork = ForkData.Read(data, record + 88),
                        ResourceFork = ForkData.Read(data, record + 168),
                    };
                }

                list.Add(entry);
            }

            uint next = UdifImage.BigEndian32(data, 0);
            if (next == 0 || nodesRead++ > 100000)
                break;
            data = _catalog.ReadNode(next);
        }

        return list;
    }

    public byte[] ReadFile(DmgFsEntry entry, long maxSize)
    {
        var info = entry.Tag as FileInfo;
        if (info == null)
            return null;

        // Files of hdiutil-created HFS+ images are usually compressed with decmpfs.
        if (info.Compressed)
            return ReadDecmpfs(info, maxSize);

        long size = info.DataFork.LogicalSize;
        if (size < 0 || size > maxSize)
            return null;
        if (size == 0)
            return new byte[0];

        var extents = ResolveExtents(info.DataFork, info.FileId, 0);
        return ReadExtents(extents, 0, (int)size);
    }

    // Reads a file compressed with AppleFSCompression: the decmpfs header names the compression type
    // (1 = inline in the xattr, 2 = plain resource fork, 3 = zlib in the resource fork, 4 = LZVN in the data fork).
    private byte[] ReadDecmpfs(FileInfo info, long maxSize)
    {
        byte[] xattr = FindAttribute(info.FileId, "com.apple.decmpfs");
        byte[] dataHead = info.DataFork.LogicalSize >= 16
            ? ReadExtents(ResolveExtents(info.DataFork, info.FileId, 0), 0, 16)
            : null;
        byte[] rsrcHead = info.ResourceFork.LogicalSize >= 16
            ? ReadExtents(ResolveExtents(info.ResourceFork, info.FileId, 0xFF), 0, 16)
            : null;

        uint type;
        long size;
        if (xattr != null && xattr.Length >= 16 && IsCmpf(xattr, 0))
        {
            type = UdifImage.LittleEndian32(xattr, 4);
            size = (long)UdifImage.LittleEndian64(xattr, 8);
        }
        else if (dataHead != null && IsCmpf(dataHead, 0))
        {
            type = UdifImage.LittleEndian32(dataHead, 4);
            size = (long)UdifImage.LittleEndian64(dataHead, 8);
        }
        else if (rsrcHead != null && IsCmpf(rsrcHead, 0))
        {
            type = UdifImage.LittleEndian32(rsrcHead, 4);
            size = (long)UdifImage.LittleEndian64(rsrcHead, 8);
        }
        else
        {
            return null;
        }

        if (size <= 0 || size > maxSize)
            return null;

        var result = new byte[size];

        if (type == 1)
        {
            if (xattr == null || xattr.Length < 16 + size)
                return null;
            Buffer.BlockCopy(xattr, 16, result, 0, (int)size);
            return result;
        }

        if (type == 2 || type == 3)
        {
            if (info.ResourceFork.LogicalSize <= 0 || info.ResourceFork.LogicalSize > 64L * 1024 * 1024)
                return null;
            byte[] raw = ReadExtents(ResolveExtents(info.ResourceFork, info.FileId, 0xFF), 0, (int)info.ResourceFork.LogicalSize);
            int start = raw.Length >= 16 && IsCmpf(raw, 0) ? 16 : 0;

            if (type == 2)
            {
                if (raw.Length - start < size)
                    return null;
                Buffer.BlockCopy(raw, start, result, 0, (int)size);
                return result;
            }

            // zlib: skip the two byte header, the adler32 trailer is not needed
            if (raw.Length - start >= 2 && raw[start] == 0x78)
                start += 2;
            using var input = new MemoryStream(raw, start, raw.Length - start);
            using var inflate = new DeflateStream(input, CompressionMode.Decompress);
            int total = 0;
            while (total < result.Length)
            {
                int n = inflate.Read(result, total, result.Length - total);
                if (n <= 0)
                    break;
                total += n;
            }

            return total == result.Length ? result : null;
        }

        if (type == 4)
        {
            if (info.DataFork.LogicalSize <= 16 || info.DataFork.LogicalSize > 64L * 1024 * 1024)
                return null;
            byte[] raw = ReadExtents(ResolveExtents(info.DataFork, info.FileId, 0), 0, (int)info.DataFork.LogicalSize);
            int start = IsCmpf(raw, 0) ? 16 : 0;
            int n = LzvnDecoder.Decode(raw, start, raw.Length - start, result, 0, result.Length);
            return n == result.Length ? result : null;
        }

        return null;
    }

    private static bool IsCmpf(byte[] b, int o)
    {
        return b[o] == (byte)'c' && b[o + 1] == (byte)'m' && b[o + 2] == (byte)'p' && b[o + 3] == (byte)'f';
    }

    // Looks up an inline/fork extended attribute in the attributes B-tree.
    private byte[] FindAttribute(uint fileId, string name)
    {
        if (_attributes == null || _attributes.NodeSize == 0)
            return null;

        byte[] nameBytes = Encoding.BigEndianUnicode.GetBytes(name);
        uint node = _attributes.RootNode;
        byte[] data = _attributes.ReadNode(node);
        int guard = 0;
        while (data[8] == 0) // index node
        {
            if (guard++ > 32)
                return null;

            int records = (data[10] << 8) | data[11];
            uint child = 0;
            bool found = false;
            for (int i = 0; i < records; i++)
            {
                int offset = _attributes.RecordOffset(data, i);
                if (CompareAttrKey(data, offset, fileId, nameBytes) > 0)
                    break;
                int keyLength = (data[offset] << 8) | data[offset + 1];
                int pointer = offset + 2 + keyLength;
                if ((pointer & 1) != 0)
                    pointer++;
                child = UdifImage.BigEndian32(data, pointer);
                found = true;
            }

            if (!found)
                return null;
            node = child;
            data = _attributes.ReadNode(node);
        }

        int leafRecords = (data[10] << 8) | data[11];
        for (int i = 0; i < leafRecords; i++)
        {
            int offset = _attributes.RecordOffset(data, i);
            if (CompareAttrKey(data, offset, fileId, nameBytes) != 0)
                continue;

            int keyLength = (data[offset] << 8) | data[offset + 1];
            int record = offset + 2 + keyLength;
            if ((record & 1) != 0)
                record++;

            int recordType = (data[record] << 8) | data[record + 1];
            int size = (int)UdifImage.BigEndian32(data, record + 4);
            if (size < 0 || size > 16 * 1024 * 1024)
                return null;

            if (recordType == 0x10) // inline
            {
                var value = new byte[size];
                Buffer.BlockCopy(data, record + 8, value, 0, size);
                return value;
            }

            if (recordType == 0x20) // fork
            {
                ForkData fork = ForkData.Read(data, record + 8);
                if (fork.LogicalSize < size)
                    return null;
                return ReadExtents(ResolveExtents(fork, fileId, 0), 0, size);
            }

            return null;
        }

        return null;
    }

    // key: length(2) reserved(2) fileId(4) startBlock(4) nameLength(2) name(UTF16BE)
    private static int CompareAttrKey(byte[] data, int offset, uint fileId, byte[] name)
    {
        uint keyFileId = UdifImage.BigEndian32(data, offset + 4);
        if (keyFileId != fileId)
            return keyFileId < fileId ? -1 : 1;
        uint keyStart = UdifImage.BigEndian32(data, offset + 8);
        if (keyStart != 0)
            return 1;
        int keyNameLength = ((data[offset + 12] << 8) | data[offset + 13]) * 2;
        int n = Math.Min(keyNameLength, name.Length);
        for (int i = 0; i < n; i++)
        {
            if (data[offset + 14 + i] != name[i])
                return data[offset + 14 + i] < name[i] ? -1 : 1;
        }

        return keyNameLength.CompareTo(name.Length);
    }

    private sealed class FileInfo
    {
        public uint FileId;
        public int Mode;
        public bool Compressed;
        public ForkData DataFork;
        public ForkData ResourceFork;
    }

    private struct Extent
    {
        public uint StartBlock;
        public uint BlockCount;
    }

    private sealed class ForkData
    {
        public long LogicalSize;
        public uint TotalBlocks;
        public Extent[] Extents = new Extent[8];

        public static ForkData Read(byte[] b, int offset)
        {
            var fork = new ForkData
            {
                LogicalSize = (long)UdifImage.BigEndian64(b, offset),
                TotalBlocks = UdifImage.BigEndian32(b, offset + 12),
            };
            for (int i = 0; i < 8; i++)
            {
                fork.Extents[i].StartBlock = UdifImage.BigEndian32(b, offset + 16 + 8 * i);
                fork.Extents[i].BlockCount = UdifImage.BigEndian32(b, offset + 20 + 8 * i);
            }

            return fork;
        }
    }

    private static List<Extent> ResolveInline(ForkData fork)
    {
        var list = new List<Extent>();
        foreach (var extent in fork.Extents)
        {
            if (extent.BlockCount != 0)
                list.Add(extent);
        }

        return list;
    }

    // All extents of a fork: the eight in the volume header / catalog record plus the ones in the overflow file.
    private List<Extent> ResolveExtents(ForkData fork, uint fileId, byte forkType)
    {
        List<Extent> list = ResolveInline(fork);
        long covered = 0;
        foreach (var extent in list)
            covered += extent.BlockCount;

        int guard = 0;
        while (covered < fork.TotalBlocks && guard++ < 100000)
        {
            Extent[] more = FindOverflowExtents(fileId, forkType, (uint)covered);
            if (more == null)
                break;

            bool any = false;
            foreach (var extent in more)
            {
                if (extent.BlockCount == 0)
                    continue;
                list.Add(extent);
                covered += extent.BlockCount;
                any = true;
            }

            if (!any)
                break;
        }

        return list;
    }

    private Extent[] FindOverflowExtents(uint fileId, byte forkType, uint startBlock)
    {
        if (_extentsTree == null || _extentsTree.NodeSize == 0)
            return null;

        // key: length(2) forkType(1) pad(1) fileId(4) startBlock(4); record: eight extents
        uint node = _extentsTree.RootNode;
        byte[] data = _extentsTree.ReadNode(node);
        int guard = 0;
        while (data[8] == 0)
        {
            if (guard++ > 32)
                return null;

            int records = (data[10] << 8) | data[11];
            uint child = 0;
            bool found = false;
            for (int i = 0; i < records; i++)
            {
                int offset = _extentsTree.RecordOffset(data, i);
                if (CompareOverflowKey(data, offset, fileId, forkType, startBlock) > 0)
                    break;
                int keyLength = (data[offset] << 8) | data[offset + 1];
                int pointer = offset + 2 + keyLength;
                if ((pointer & 1) != 0)
                    pointer++;
                child = UdifImage.BigEndian32(data, pointer);
                found = true;
            }

            if (!found)
                return null;
            node = child;
            data = _extentsTree.ReadNode(node);
        }

        int leafRecords = (data[10] << 8) | data[11];
        for (int i = 0; i < leafRecords; i++)
        {
            int offset = _extentsTree.RecordOffset(data, i);
            if (CompareOverflowKey(data, offset, fileId, forkType, startBlock) != 0)
                continue;

            int keyLength = (data[offset] << 8) | data[offset + 1];
            int record = offset + 2 + keyLength;
            if ((record & 1) != 0)
                record++;
            var extents = new Extent[8];
            for (int k = 0; k < 8; k++)
            {
                extents[k].StartBlock = UdifImage.BigEndian32(data, record + 8 * k);
                extents[k].BlockCount = UdifImage.BigEndian32(data, record + 4 + 8 * k);
            }

            return extents;
        }

        return null;
    }

    private static int CompareOverflowKey(byte[] data, int offset, uint fileId, byte forkType, uint startBlock)
    {
        uint keyFileId = UdifImage.BigEndian32(data, offset + 4);
        if (keyFileId != fileId)
            return keyFileId < fileId ? -1 : 1;
        byte keyForkType = data[offset + 2];
        if (keyForkType != forkType)
            return keyForkType < forkType ? -1 : 1;
        uint keyStart = UdifImage.BigEndian32(data, offset + 8);
        if (keyStart != startBlock)
            return keyStart < startBlock ? -1 : 1;
        return 0;
    }

    private byte[] ReadExtents(List<Extent> extents, long offset, int count)
    {
        var result = new byte[count];
        long position = 0; // start of the current extent within the fork
        int done = 0;
        foreach (var extent in extents)
        {
            long extentBytes = (long)extent.BlockCount * _blockSize;
            long extentEnd = position + extentBytes;
            long want = offset + done;
            if (want < extentEnd && done < count)
            {
                long inExtent = want - position;
                int n = (int)Math.Min(count - done, extentBytes - inExtent);
                byte[] chunk = UdifImage.ReadAt(_stream, (long)extent.StartBlock * _blockSize + inExtent, n);
                Buffer.BlockCopy(chunk, 0, result, done, n);
                done += n;
            }

            position = extentEnd;
            if (done >= count)
                break;
        }

        if (done < count)
            throw new InvalidDataException("HFS+ fork is shorter than its size.");
        return result;
    }

    private sealed class BTree
    {
        private readonly HfsPlusVolume _volume;
        private readonly List<Extent> _extents;
        private readonly Dictionary<uint, byte[]> _cache = new Dictionary<uint, byte[]>();

        public BTree(HfsPlusVolume volume, List<Extent> extents)
        {
            _volume = volume;
            _extents = extents;

            if (extents.Count == 0)
                return;

            // header node: descriptor (14 bytes) followed by the header record
            byte[] header = volume.ReadExtents(extents, 0, 512);
            RootNode = UdifImage.BigEndian32(header, 16);
            NodeSize = (header[32] << 8) | header[33];
            if (NodeSize < 512 || NodeSize > 65536 || (NodeSize & (NodeSize - 1)) != 0)
                throw new InvalidDataException("Invalid HFS+ B-tree node size.");
        }

        public uint RootNode { get; }

        public int NodeSize { get; }

        public byte[] ReadNode(uint number)
        {
            byte[] node;
            if (_cache.TryGetValue(number, out node))
                return node;

            if (_cache.Count > 2048)
                _cache.Clear();

            node = _volume.ReadExtents(_extents, (long)number * NodeSize, NodeSize);
            _cache[number] = node;
            return node;
        }

        public int RecordOffset(byte[] node, int index)
        {
            int p = NodeSize - 2 * (index + 1);
            return (node[p] << 8) | node[p + 1];
        }
    }
}
