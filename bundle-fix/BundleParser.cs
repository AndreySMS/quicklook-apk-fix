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
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace QuickLook.Plugin.AppViewer.PackageParsers.Apk;

/// <summary>
/// Reads the information of split APK bundles: .xapk (APKPure and others), .apks (bundletool, Split APKs Installer)
/// and .apkm (APKMirror). These are ZIP archives that contain the base APK, the configuration splits and
/// sometimes a manifest.json / info.json and an icon. The information is taken from the base APK, like for a plain .apk.
/// </summary>
public static class BundleParser
{
    private static readonly string[] IconExtensions = [".png", ".webp", ".jpg", ".jpeg"];

    private const long MaxMetadataSize = 4 * 1024 * 1024;
    private const long MaxIconSize = 16 * 1024 * 1024;

    public static ApkInfo Parse(string path)
    {
        ApkInfo info = null;
        Dictionary<string, object> metadata = null;

        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            List<ZipDirectory.Entry> entries = ZipDirectory.Read(file);

            metadata = ReadMetadata(file, entries);

            ZipDirectory.Entry baseApk = FindBaseApk(entries, metadata);
            if (baseApk != null)
            {
                try
                {
                    info = ReadApk(file, baseApk);
                    info.ABIs = MergeAbis(info.ABIs, entries);
                }
                catch (Exception e)
                {
                    Debug.WriteLine(e);
                }
            }

            info ??= new ApkInfo { ABIs = MergeAbis([], entries) };

            // The icon file of the bundle itself (icon.png of .apkm / .xapk) is preferred: it is a ready image, while the
            // launcher icon of the base APK is often a WebP or an XML (which cannot be shown) or has a low resolution.
            // If the bundle has no icon, the icon of the base APK is used.
            byte[] bundleIcon = ReadBundleIcon(file, entries, metadata);
            if (bundleIcon != null && (info.Logo == null || IconRank(bundleIcon) <= IconRank(info.Logo)))
                info.Logo = bundleIcon;
            if (info.Logo != null && !info.HasIcon)
                info.Icon = "icon";
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }

        info ??= new ApkInfo();
        ApplyMetadata(info, metadata);
        return info;
    }

    private static ApkInfo ReadApk(Stream file, ZipDirectory.Entry baseApk)
    {
        // The library closes the stream it reads, so every use gets a fresh one.
        byte[] inflated = null;
        Func<Stream> open = () =>
        {
            if (baseApk.Method == 0)
                return ZipDirectory.Open(file, baseApk);
            inflated ??= ZipDirectory.ReadAll(file, baseApk, 256L * 1024 * 1024); // QuickLook is a 32-bit process
            return new MemoryStream(inflated, false);
        };

        ApkReader.ApkInfo baseInfo = new ApkReader.ApkReader().Read(open());

        ApkInfo info = new()
        {
            VersionName = baseInfo.VersionName,
            VersionCode = baseInfo.VersionCode,
            TargetSdkVersion = ApiLevel.Create(baseInfo.TargetSdkVersion ?? baseInfo.MinSdkVersion).ToString(),
            Permissions = baseInfo.Permissions,
            PackageName = baseInfo.PackageName,
            MinSdkVersion = ApiLevel.Create(baseInfo.MinSdkVersion).ToString(),
            Icon = baseInfo.Icon,
            Icons = baseInfo.Icons,
            Label = baseInfo.Label,
            Labels = baseInfo.Labels,
            Locales = baseInfo.Locales,
            Densities = baseInfo.Densities,
            ABIs = [.. baseInfo.Abis],
            LaunchableActivity = baseInfo.LaunchableActivity,
        };

        if (baseInfo.HasIcon && baseInfo.Icons != null)
        {
            try
            {
                using Stream inner = open();
                List<ZipDirectory.Entry> innerEntries = ZipDirectory.Read(inner);
                info.Logo = ReadIcon(inner, innerEntries, baseInfo.Icons.Values);
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
            }
        }

        return info;
    }

    // Prefers .png, then the other raster formats the image control can show; the last match is the highest density.
    private static byte[] ReadIcon(Stream stream, List<ZipDirectory.Entry> entries, IEnumerable<string> iconPaths)
    {
        var paths = iconPaths.Where(p => !string.IsNullOrEmpty(p)).ToList();
        foreach (string extension in IconExtensions)
        {
            string iconPath = paths.LastOrDefault(p => p.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
            if (iconPath == null)
                continue;

            ZipDirectory.Entry entry = entries.FirstOrDefault(e => string.Equals(e.Name, iconPath, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
                continue;

            try
            {
                return ZipDirectory.ReadAll(stream, entry, MaxIconSize);
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
            }
        }

        return null;
    }

    // 0: formats that every Windows can show (PNG, JPEG, GIF, BMP), 1: WebP (needs a codec), 2: anything else
    private static int IconRank(byte[] image)
    {
        if (image == null || image.Length < 12)
            return 2;

        bool png = image[0] == 0x89 && image[1] == 0x50 && image[2] == 0x4e && image[3] == 0x47;
        bool jpeg = image[0] == 0xff && image[1] == 0xd8;
        bool gif = image[0] == 'G' && image[1] == 'I' && image[2] == 'F';
        bool bmp = image[0] == 'B' && image[1] == 'M';
        if (png || jpeg || gif || bmp)
            return 0;

        bool webp = image[0] == 'R' && image[1] == 'I' && image[2] == 'F' && image[3] == 'F'
                    && image[8] == 'W' && image[9] == 'E' && image[10] == 'B' && image[11] == 'P';
        return webp ? 1 : 2;
    }

    private static byte[] ReadBundleIcon(Stream file, List<ZipDirectory.Entry> entries, Dictionary<string, object> metadata)
    {
        var candidates = new List<string>();
        string named = GetString(metadata, "icon");
        if (!string.IsNullOrEmpty(named))
            candidates.Add(named);
        candidates.AddRange(["icon.png", "icon.jpg", "icon.jpeg", "icon.webp"]);

        foreach (string candidate in candidates)
        {
            ZipDirectory.Entry entry = entries.FirstOrDefault(e => string.Equals(e.Name, candidate, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
                continue;
            try
            {
                return ZipDirectory.ReadAll(file, entry, MaxIconSize);
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
            }
        }

        return null;
    }

    private static Dictionary<string, object> ReadMetadata(Stream file, List<ZipDirectory.Entry> entries)
    {
        foreach (string name in new[] { "manifest.json", "info.json" })
        {
            ZipDirectory.Entry entry = entries.FirstOrDefault(e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
            if (entry == null)
                continue;

            try
            {
                string text = Encoding.UTF8.GetString(ZipDirectory.ReadAll(file, entry, MaxMetadataSize)).TrimStart('\uFEFF');
                if (MiniJson.Parse(text) is Dictionary<string, object> dictionary)
                    return dictionary;
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
            }
        }

        return null;
    }

    private static string FileName(string entryName)
    {
        int slash = entryName.LastIndexOfAny(['/', '\\']);
        return slash < 0 ? entryName : entryName.Substring(slash + 1);
    }

    private static bool IsConfigurationSplit(string fileName)
    {
        string name = fileName.ToLowerInvariant();
        if (name.StartsWith("config.") || name.StartsWith("split_config."))
            return true;

        // bundletool: base-xxhdpi.apk, base-en.apk, base-arm64_v8a.apk (base-master.apk is the base module)
        return name.StartsWith("base-") && name != "base-master.apk";
    }

    private static ZipDirectory.Entry FindBaseApk(List<ZipDirectory.Entry> entries, Dictionary<string, object> metadata)
    {
        var apks = entries.Where(e => e.Name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)).ToList();
        if (apks.Count == 0)
            return null;

        // 1. The file that the manifest of the bundle calls "base"
        if (metadata != null && metadata.TryGetValue("split_apks", out object splitsValue) && splitsValue is List<object> splits)
        {
            foreach (object item in splits)
            {
                if (item is not Dictionary<string, object> split || GetString(split, "id") != "base")
                    continue;
                string file = GetString(split, "file");
                ZipDirectory.Entry match = apks.FirstOrDefault(e => string.Equals(e.Name, file, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                    return match;
            }
        }

        // 2. Well-known names
        foreach (string wanted in new[] { "universal.apk", "base.apk", "base-master.apk" })
        {
            ZipDirectory.Entry match = apks.FirstOrDefault(e => string.Equals(FileName(e.Name), wanted, StringComparison.OrdinalIgnoreCase));
            if (match != null)
                return match;
        }

        // 3. "<package name>.apk"
        string package = GetString(metadata, "package_name", "pname");
        if (!string.IsNullOrEmpty(package))
        {
            ZipDirectory.Entry match = apks.FirstOrDefault(e => string.Equals(FileName(e.Name), package + ".apk", StringComparison.OrdinalIgnoreCase));
            if (match != null)
                return match;
        }

        // 4. The largest APK that is not a configuration split
        var candidates = apks.Where(e => !IsConfigurationSplit(FileName(e.Name))).ToList();
        if (candidates.Count == 0)
            candidates = apks;
        return candidates.OrderByDescending(e => e.Size).First();
    }

    private static string[] MergeAbis(string[] fromBase, List<ZipDirectory.Entry> entries)
    {
        var map = new Dictionary<string, string>
        {
            ["arm64_v8a"] = "arm64-v8a",
            ["armeabi_v7a"] = "armeabi-v7a",
            ["armeabi"] = "armeabi",
            ["x86_64"] = "x86_64",
            ["x86"] = "x86",
            ["mips64"] = "mips64",
            ["mips"] = "mips",
            ["riscv64"] = "riscv64",
        };

        var result = new List<string>(fromBase ?? []);
        foreach (ZipDirectory.Entry entry in entries)
        {
            string name = FileName(entry.Name);
            if (!name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
                continue;

            name = name.Substring(0, name.Length - 4).ToLowerInvariant();
            foreach (string prefix in new[] { "config.", "split_config.", "base-", "base." })
            {
                if (!name.StartsWith(prefix))
                    continue;
                string key = name.Substring(prefix.Length).Replace('-', '_');
                if (map.TryGetValue(key, out string abi) && !result.Contains(abi))
                    result.Add(abi);
            }
        }

        return [.. result];
    }

    // Fills what the base APK did not provide from the manifest.json (xapk) or info.json (apkm) of the bundle.
    private static void ApplyMetadata(ApkInfo info, Dictionary<string, object> metadata)
    {
        if (metadata == null)
            return;

        if (string.IsNullOrEmpty(info.PackageName))
            info.PackageName = GetString(metadata, "package_name", "pname");
        if (string.IsNullOrEmpty(info.Label))
            info.Label = GetString(metadata, "name", "app_name");
        if (string.IsNullOrEmpty(info.VersionName))
            info.VersionName = GetString(metadata, "version_name", "release_version");
        if (string.IsNullOrEmpty(info.VersionCode))
            info.VersionCode = GetString(metadata, "version_code", "versioncode");

        string min = GetString(metadata, "min_sdk_version", "min_api");
        string target = GetString(metadata, "target_sdk_version", "target_api");
        if (string.IsNullOrEmpty(info.MinSdkVersion) && !string.IsNullOrEmpty(min))
            info.MinSdkVersion = ApiLevel.Create(min).ToString();
        if (string.IsNullOrEmpty(info.TargetSdkVersion) && !string.IsNullOrEmpty(target ?? min))
            info.TargetSdkVersion = ApiLevel.Create(target ?? min).ToString();

        if ((info.Permissions == null || info.Permissions.Count == 0)
            && metadata.TryGetValue("permissions", out object permissionsValue)
            && permissionsValue is List<object> permissions)
        {
            info.Permissions = [.. permissions.OfType<string>()];
        }
    }

    private static string GetString(Dictionary<string, object> dictionary, params string[] keys)
    {
        if (dictionary == null)
            return null;

        foreach (string key in keys)
        {
            if (!dictionary.TryGetValue(key, out object value))
                continue;

            if (value is string text && !string.IsNullOrWhiteSpace(text))
                return text;

            // a name given per language: take English, otherwise the first one
            if (value is Dictionary<string, object> localized && localized.Count > 0)
            {
                object preferred = localized.TryGetValue("en", out object english) ? english : localized.Values.First();
                if (preferred is string localizedText && !string.IsNullOrWhiteSpace(localizedText))
                    return localizedText;
            }
        }

        return null;
    }
}

/// <summary>
/// A small ZIP reader based on the central directory. It does not depend on the sizes in the local headers, so it
/// also reads entries that use data descriptors, and it supports ZIP64 archives. Stored entries are exposed as a
/// slice of the underlying stream without copying them.
/// </summary>
internal static class ZipDirectory
{
    public sealed class Entry
    {
        public string Name { get; set; }

        public ushort Flags { get; set; }

        public ushort Method { get; set; }

        public long CompressedSize { get; set; }

        public long Size { get; set; }

        public long LocalHeaderOffset { get; set; }
    }

    public static List<Entry> Read(Stream stream)
    {
        long length = stream.Length;
        if (length < 22)
            throw new InvalidDataException("Not a ZIP archive.");

        int tailLength = (int)Math.Min(length, 22 + 65535);
        byte[] tail = ReadAt(stream, length - tailLength, tailLength);

        int eocd = -1;
        for (int i = tailLength - 22; i >= 0; i--)
        {
            if (tail[i] == 0x50 && tail[i + 1] == 0x4b && tail[i + 2] == 5 && tail[i + 3] == 6)
            {
                int commentLength = tail[i + 20] | (tail[i + 21] << 8);
                if (i + 22 + commentLength == tailLength)
                {
                    eocd = i;
                    break;
                }
            }
        }

        if (eocd < 0)
            throw new InvalidDataException("Not a ZIP archive.");

        long total = tail[eocd + 10] | (tail[eocd + 11] << 8);
        long directorySize = U32(tail, eocd + 12);
        long directoryOffset = U32(tail, eocd + 16);

        if (total == 0xFFFF || directorySize == 0xFFFFFFFFL || directoryOffset == 0xFFFFFFFFL)
        {
            // ZIP64: the locator is right before the end of central directory record
            long eocdPosition = length - tailLength + eocd;
            byte[] locator = ReadAt(stream, eocdPosition - 20, 20);
            if (U32(locator, 0) != 0x07064b50)
                throw new InvalidDataException("Invalid ZIP64 archive.");
            long recordOffset = (long)U64(locator, 8);
            byte[] record = ReadAt(stream, recordOffset, 56);
            if (U32(record, 0) != 0x06064b50)
                throw new InvalidDataException("Invalid ZIP64 archive.");
            total = (long)U64(record, 32);
            directorySize = (long)U64(record, 40);
            directoryOffset = (long)U64(record, 48);
        }

        if (directorySize > 256L * 1024 * 1024 || directoryOffset < 0 || directoryOffset + directorySize > length)
            throw new InvalidDataException("Invalid ZIP central directory.");

        byte[] directory = ReadAt(stream, directoryOffset, (int)directorySize);
        var entries = new List<Entry>();
        int p = 0;
        for (long n = 0; n < total && p + 46 <= directory.Length; n++)
        {
            if (U32(directory, p) != 0x02014b50)
                throw new InvalidDataException("Invalid ZIP central directory.");

            ushort flags = (ushort)(directory[p + 8] | (directory[p + 9] << 8));
            ushort method = (ushort)(directory[p + 10] | (directory[p + 11] << 8));
            long compressedSize = U32(directory, p + 20);
            long size = U32(directory, p + 24);
            int nameLength = directory[p + 28] | (directory[p + 29] << 8);
            int extraLength = directory[p + 30] | (directory[p + 31] << 8);
            int commentLength = directory[p + 32] | (directory[p + 33] << 8);
            long localOffset = U32(directory, p + 42);

            if (p + 46 + nameLength + extraLength + commentLength > directory.Length)
                throw new InvalidDataException("Invalid ZIP central directory.");

            string name = DecodeName(directory, p + 46, nameLength, flags);

            // ZIP64 extended information: only the fields that are set to 0xFFFFFFFF are present
            int e = p + 46 + nameLength;
            int extraEnd = e + extraLength;
            while (e + 4 <= extraEnd)
            {
                int id = directory[e] | (directory[e + 1] << 8);
                int dataSize = directory[e + 2] | (directory[e + 3] << 8);
                if (id == 1)
                {
                    int q = e + 4;
                    if (size == 0xFFFFFFFFL && q + 8 <= extraEnd)
                    {
                        size = (long)U64(directory, q);
                        q += 8;
                    }

                    if (compressedSize == 0xFFFFFFFFL && q + 8 <= extraEnd)
                    {
                        compressedSize = (long)U64(directory, q);
                        q += 8;
                    }

                    if (localOffset == 0xFFFFFFFFL && q + 8 <= extraEnd)
                        localOffset = (long)U64(directory, q);
                }

                e += 4 + dataSize;
            }

            if (!name.EndsWith("/"))
            {
                entries.Add(new Entry
                {
                    Name = name,
                    Flags = flags,
                    Method = method,
                    CompressedSize = compressedSize,
                    Size = size,
                    LocalHeaderOffset = localOffset,
                });
            }

            p += 46 + nameLength + extraLength + commentLength;
        }

        return entries;
    }

    /// <summary>Opens the contents of an entry as a seekable stream (stored entries are not copied).</summary>
    public static Stream Open(Stream stream, Entry entry)
    {
        if ((entry.Flags & 1) != 0)
            throw new NotSupportedException("Encrypted ZIP entry.");
        if (entry.Method != 0)
            throw new NotSupportedException("Only stored entries can be opened as a slice.");

        return new SliceStream(stream, DataStart(stream, entry), entry.CompressedSize);
    }

    public static byte[] ReadAll(Stream stream, Entry entry, long limit)
    {
        if ((entry.Flags & 1) != 0)
            throw new NotSupportedException("Encrypted ZIP entry.");
        if (entry.Size > limit)
            throw new InvalidDataException("ZIP entry is too large.");

        long start = DataStart(stream, entry);

        if (entry.Method == 0)
            return ReadAt(stream, start, (int)entry.Size);

        if (entry.Method != 8)
            throw new NotSupportedException("Unsupported ZIP compression method.");

        using var slice = new SliceStream(stream, start, entry.CompressedSize);
        using var inflate = new DeflateStream(slice, CompressionMode.Decompress);
        var result = new byte[entry.Size];
        int total = 0;
        while (total < result.Length)
        {
            int n = inflate.Read(result, total, result.Length - total);
            if (n <= 0)
                break;
            total += n;
        }

        if (total != result.Length)
            throw new InvalidDataException("ZIP entry is shorter than expected.");
        return result;
    }

    private static long DataStart(Stream stream, Entry entry)
    {
        byte[] header = ReadAt(stream, entry.LocalHeaderOffset, 30);
        if (U32(header, 0) != 0x04034b50)
            throw new InvalidDataException("Invalid ZIP local header.");
        int nameLength = header[26] | (header[27] << 8);
        int extraLength = header[28] | (header[29] << 8);
        return entry.LocalHeaderOffset + 30 + nameLength + extraLength;
    }

    private static string DecodeName(byte[] data, int offset, int length, ushort flags)
    {
        if ((flags & 0x800) != 0)
            return Encoding.UTF8.GetString(data, offset, length);

        try
        {
            return new UTF8Encoding(false, true).GetString(data, offset, length);
        }
        catch (ArgumentException)
        {
            return Encoding.GetEncoding(28591).GetString(data, offset, length);
        }
    }

    private static byte[] ReadAt(Stream stream, long position, int count)
    {
        var buffer = new byte[count];
        stream.Seek(position, SeekOrigin.Begin);
        int total = 0;
        while (total < count)
        {
            int n = stream.Read(buffer, total, count - total);
            if (n <= 0)
                throw new EndOfStreamException();
            total += n;
        }

        return buffer;
    }

    private static uint U32(byte[] b, int o)
    {
        return (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
    }

    private static ulong U64(byte[] b, int o)
    {
        return U32(b, o) | ((ulong)U32(b, o + 4) << 32);
    }

    private sealed class SliceStream : Stream
    {
        private readonly Stream _base;
        private readonly long _start;
        private readonly long _length;
        private long _position;

        public SliceStream(Stream baseStream, long start, long length)
        {
            _base = baseStream;
            _start = start;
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

        protected override void Dispose(bool disposing)
        {
            // the underlying stream belongs to the caller
            base.Dispose(disposing);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_position >= _length)
                return 0;
            if (count > _length - _position)
                count = (int)(_length - _position);
            _base.Seek(_start + _position, SeekOrigin.Begin);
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
}

/// <summary>A tiny JSON reader (objects, arrays, strings, numbers as text, booleans, null).</summary>
internal static class MiniJson
{
    public static object Parse(string json)
    {
        int p = 0;
        object value = ParseValue(json, ref p);
        SkipWhitespace(json, ref p);
        return value;
    }

    private static void SkipWhitespace(string s, ref int p)
    {
        while (p < s.Length && char.IsWhiteSpace(s[p]))
            p++;
    }

    private static object ParseValue(string s, ref int p)
    {
        SkipWhitespace(s, ref p);
        if (p >= s.Length)
            throw new FormatException("Unexpected end of JSON.");

        char c = s[p];
        if (c == '{')
        {
            p++;
            var dictionary = new Dictionary<string, object>();
            SkipWhitespace(s, ref p);
            if (p < s.Length && s[p] == '}')
            {
                p++;
                return dictionary;
            }

            while (true)
            {
                SkipWhitespace(s, ref p);
                string key = ParseString(s, ref p);
                SkipWhitespace(s, ref p);
                if (p >= s.Length || s[p] != ':')
                    throw new FormatException("Expected ':' in JSON.");
                p++;
                dictionary[key] = ParseValue(s, ref p);
                SkipWhitespace(s, ref p);
                if (p < s.Length && s[p] == ',')
                {
                    p++;
                    continue;
                }

                if (p < s.Length && s[p] == '}')
                {
                    p++;
                    return dictionary;
                }

                throw new FormatException("Expected ',' or '}' in JSON.");
            }
        }

        if (c == '[')
        {
            p++;
            var list = new List<object>();
            SkipWhitespace(s, ref p);
            if (p < s.Length && s[p] == ']')
            {
                p++;
                return list;
            }

            while (true)
            {
                list.Add(ParseValue(s, ref p));
                SkipWhitespace(s, ref p);
                if (p < s.Length && s[p] == ',')
                {
                    p++;
                    continue;
                }

                if (p < s.Length && s[p] == ']')
                {
                    p++;
                    return list;
                }

                throw new FormatException("Expected ',' or ']' in JSON.");
            }
        }

        if (c == '"')
            return ParseString(s, ref p);

        // number, true, false, null: read the token
        int start = p;
        while (p < s.Length && s[p] != ',' && s[p] != '}' && s[p] != ']' && !char.IsWhiteSpace(s[p]))
            p++;
        string token = s.Substring(start, p - start);
        if (token == "null")
            return null;
        if (token == "true")
            return true;
        if (token == "false")
            return false;
        return token; // numbers are kept as text
    }

    private static string ParseString(string s, ref int p)
    {
        if (p >= s.Length || s[p] != '"')
            throw new FormatException("Expected a string in JSON.");
        p++;
        var sb = new StringBuilder();
        while (p < s.Length)
        {
            char c = s[p++];
            if (c == '"')
                return sb.ToString();
            if (c != '\\')
            {
                sb.Append(c);
                continue;
            }

            if (p >= s.Length)
                break;
            char escape = s[p++];
            switch (escape)
            {
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'u':
                    if (p + 4 > s.Length)
                        throw new FormatException("Invalid escape in JSON.");
                    sb.Append((char)Convert.ToInt32(s.Substring(p, 4), 16));
                    p += 4;
                    break;
                default: sb.Append(escape); break;
            }
        }

        throw new FormatException("Unterminated string in JSON.");
    }
}
