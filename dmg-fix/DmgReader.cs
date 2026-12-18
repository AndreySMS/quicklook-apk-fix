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

using DiscUtils;
using DiscUtils.HfsPlus;
using QuickLook.Common.Helpers;
using QuickLook.Plugin.AppViewer.PackageParsers.Ipa;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;

namespace QuickLook.Plugin.AppViewer.PackageParsers.Dmg;

public class DmgReader : IDisposable
{
    public string VolumeLabel { get; set; }

    public string ContentsEntry { get; set; }

    public Dictionary<string, DmgArchive> Archives { get; } = [];

    public Dictionary<string, object> InfoPlistDict { get; set; } = [];

    public string DisplayName { get; set; }

    public string ShortVersionString { get; set; }

    public string Version { get; set; }

    public string Identifier { get; set; }

    public byte[] Icon { get; set; }

    public string IconName { get; set; }

    public string IconEntry { get; set; }

    public Bitmap Logo { get; set; }

    public string MinimumOSVersion { get; set; }

    public string PlatformVersion { get; set; }

    public string SupportedPlatforms { get; set; }

    static DmgReader()
    {
        DiscUtils.Complete.SetupHelper.SetupComplete();
    }

    public DmgReader(string path)
    {
        Open(path);
    }

    public void Dispose()
    {
        if (Archives is not null)
        {
            foreach (var archive in Archives.Values)
            {
                archive.Dispose();
            }
            Archives.Clear();
        }
    }

    private void Open(string path)
    {
        ProcessHelper.WriteLog($"[dmg] Open: {path}");

        if (TryOpenManaged(path, apfsOnly: true))
        {
            ProcessHelper.WriteLog("[dmg] Managed reader succeeded (apfsOnly=true)");
            ExtractProperties();
            return;
        }

        Exception discUtilsError = null;

        try
        {
            ProcessHelper.WriteLog("[dmg] Trying DiscUtils");
            using var disk = VirtualDisk.OpenDisk(path, FileAccess.Read, useAsync: false);
            if (disk is null)
            {
                ProcessHelper.WriteLog("[dmg] DiscUtils returned null");
            }
            else
            {
                foreach (var volume in VolumeManager.GetPhysicalVolumes(disk))
                {
                    foreach (var fileSystem in FileSystemManager.DetectFileSystems(volume))
                    {
                        if (fileSystem.Name == "HFS+")
                        {
                            using var hfs = (HfsPlusFileSystem)fileSystem.Open(volume);
                            VolumeLabel = hfs.VolumeLabel;
                            ListFiles(hfs, string.Empty);
                        }
                    }
                }

                foreach (var archive in Archives.Values)
                {
                    Match m = Regex.Match(archive.Entry, @".*\.appContentsInfo\.plist$");
                    if (m.Success)
                    {
                        ContentsEntry = Path.GetDirectoryName(archive.Entry);
                        byte[] infoPlistData = archive.GetBytes();
                        if (Plist.ReadPlist(infoPlistData) is Dictionary<string, object> dict)
                        {
                            InfoPlistDict = dict;
                        }
                        break;
                    }
                }
            }
        }
        catch (Exception e)
        {
            discUtilsError = e;
            ProcessHelper.WriteLog($"[dmg] DiscUtils error: {e}");
        }

        ProcessHelper.WriteLog($"[dmg] Trying managed reader (apfsOnly=false), InfoPlistDict.Count={InfoPlistDict.Count}");
        if (InfoPlistDict.Count == 0 && TryOpenManaged(path, apfsOnly: false))
        {
            ProcessHelper.WriteLog("[dmg] Managed reader succeeded (apfsOnly=false)");
            discUtilsError = null;
        }

        if (discUtilsError is not null)
        {
            ProcessHelper.WriteLog($"[dmg] Logging DiscUtils error: {discUtilsError}");
        }

        ExtractProperties();
    }

    private void ExtractProperties()
    {
        {
            if (InfoPlistDict.TryGetValue("CFBundleDisplayName", out object value) && value is string stringValue)
            {
                DisplayName = stringValue;
            }
        }
        {
            if (string.IsNullOrEmpty(DisplayName) && InfoPlistDict.TryGetValue("CFBundleName", out object value) && value is string stringValue)
            {
                DisplayName = stringValue;
            }
        }
        {
            if (InfoPlistDict.TryGetValue("CFBundleShortVersionString", out object value) && value is string stringValue)
            {
                ShortVersionString = stringValue;
            }
        }
        {
            if (InfoPlistDict.TryGetValue("CFBundleVersion", out object value) && value is string stringValue)
            {
                Version = stringValue;
            }
        }
        {
            if (InfoPlistDict.TryGetValue("CFBundleIdentifier", out object value) && value is string stringValue)
            {
                Identifier = stringValue;
            }
        }
        {
            if (InfoPlistDict.TryGetValue("LSMinimumSystemVersion", out object value) && value is string stringValue)
            {
                MinimumOSVersion = $"macOS {stringValue}";
            }
        }
        {
            if (InfoPlistDict.TryGetValue("DTPlatformVersion", out object value) && value is string stringValue)
            {
                PlatformVersion = $"macOS {stringValue}";
            }
        }
        {
            if (InfoPlistDict.TryGetValue("CFBundleSupportedPlatforms", out object familyNode) && familyNode is IEnumerable<object> list)
            {
                SupportedPlatforms = string.Join(", ", list);
            }
        }
        {
            if (InfoPlistDict.TryGetValue("CFBundleIconFile", out object iconFilesNode) && iconFilesNode is object iconFile)
            {
                IconName = iconFile as string;
            }
        }
        {
            if (!string.IsNullOrWhiteSpace(IconName))
            {
                foreach (var archive in Archives.Values)
                {
                    if (archive.Entry.StartsWith($@"{ContentsEntry}\Resources\{IconName}."))
                    {
                        IconEntry = archive.Entry;
                        Icon = archive.GetBytes();

                        if (Path.GetExtension(IconEntry).ToLower() == ".icns")
                        {
                            Logo = IcnsParser.Parse(Icon);
                        }
                        break;
                    }
                }
            }
        }
    }

    private bool TryOpenManaged(string path, bool apfsOnly)
    {
        bool volumeFound = false;

        try
        {
            ProcessHelper.WriteLog($"[managed-dmg] Opening image: {path}");
            using var image = UdifImage.Open(path);
            ProcessHelper.WriteLog($"[managed-dmg] Image opened, length={image.Length}");
            using var disk = image.OpenDisk();

            foreach (var partition in UdifImage.FindPartitions(disk))
            {
                ProcessHelper.WriteLog($"[managed-dmg] Partition: offset={partition.Offset}, length={partition.Length}, name={partition.Name}");
                using var stream = new PartialStream(disk, partition.Offset, partition.Length);

                if (ApfsContainer.IsApfs(stream))
                {
                    ProcessHelper.WriteLog("[managed-dmg] APFS detected");
                    volumeFound = true;
                    var container = new ApfsContainer(stream);
                    foreach (var volume in container.Volumes)
                    {
                        if (!volume.IsEncrypted && ReadApp(volume))
                        {
                            ProcessHelper.WriteLog("[managed-dmg] APFS app found");
                            return true;
                        }
                    }
                }
                else if (!apfsOnly)
                {
                    ProcessHelper.WriteLog("[managed-dmg] Trying HFS+");
                    var hfs = HfsPlusVolume.TryOpen(stream);
                    if (hfs is not null)
                    {
                        volumeFound = true;
                        ProcessHelper.WriteLog($"[managed-dmg] HFS+ opened, name={hfs.Name}");
                        if (ReadApp(hfs))
                        {
                            ProcessHelper.WriteLog("[managed-dmg] HFS+ app found");
                            return true;
                        }
                    }
                    else
                    {
                        ProcessHelper.WriteLog("[managed-dmg] HFS+ TryOpen returned null");
                    }
                }
            }

            ProcessHelper.WriteLog($"[managed-dmg] No app found, volumeFound={volumeFound}");
        }
        catch (Exception e)
        {
            ProcessHelper.WriteLog($"[managed-dmg] EXCEPTION (volumeFound={volumeFound}): {e}");
        }

        return false;
    }

    private sealed class DirectoryItem(ulong id, string path, int depth)
    {
        public ulong Id { get; } = id;
        public string Path { get; } = path;
        public int Depth { get; } = depth;
    }

    private bool ReadApp(IDmgFileSystem fileSystem)
    {
        var queue = new Queue<DirectoryItem>();
        queue.Enqueue(new DirectoryItem(fileSystem.RootId, string.Empty, 0));

        int listings = 0;
        while (queue.Count > 0 && listings++ < 500)
        {
            var directory = queue.Dequeue();

            foreach (var entry in fileSystem.ListDirectory(directory.Id))
            {
                if (!entry.IsDirectory)
                    continue;

                string entryPath = directory.Path.Length == 0 ? entry.Name : $@"{directory.Path}\{entry.Name}";

                if (entry.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                {
                    if (ReadApp(fileSystem, entry, entryPath))
                    {
                        if (string.IsNullOrEmpty(VolumeLabel))
                            VolumeLabel = fileSystem.Name;
                        return true;
                    }
                }
                else if (directory.Depth < 2 && !entry.Name.StartsWith("."))
                {
                    queue.Enqueue(new DirectoryItem(entry.Id, entryPath, directory.Depth + 1));
                }
            }
        }

        return false;
    }

    private bool ReadApp(IDmgFileSystem fileSystem, DmgFsEntry app, string appPath)
    {
        var contents = fileSystem.FindChild(app.Id, "Contents");
        if (contents is null || !contents.IsDirectory)
        {
            ProcessHelper.WriteLog($"[managed-dmg] No Contents folder in {app.Name}");
            return false;
        }

        var plist = fileSystem.FindChild(contents.Id, "Info.plist");
        if (plist is null || !plist.IsFile)
        {
            ProcessHelper.WriteLog($"[managed-dmg] No Info.plist in {app.Name}/Contents");
            return false;
        }

        byte[] data = fileSystem.ReadFile(plist, 16 * 1024 * 1024);
        if (data is null)
        {
            ProcessHelper.WriteLog($"[managed-dmg] ReadFile returned null for Info.plist");
            return false;
        }

        if (Plist.ReadPlist(data) is not Dictionary<string, object> dict)
        {
            ProcessHelper.WriteLog($"[managed-dmg] Plist.ReadPlist failed");
            return false;
        }

        foreach (var archive in Archives.Values)
            archive.Dispose();
        Archives.Clear();

        InfoPlistDict = dict;
        ContentsEntry = $@"{appPath}\Contents";
        Archives[$@"{ContentsEntry}\Info.plist"] = new DmgArchive()
        {
            Entry = $@"{ContentsEntry}\Info.plist",
            Bytes = data,
        };

        if (dict.TryGetValue("CFBundleIconFile", out object iconFileValue)
            && iconFileValue is string iconFile
            && !string.IsNullOrWhiteSpace(iconFile))
        {
            var resources = fileSystem.FindChild(contents.Id, "Resources");
            if (resources is not null && resources.IsDirectory)
            {
                foreach (var file in fileSystem.ListDirectory(resources.Id))
                {
                    if (!file.IsFile || !file.Name.StartsWith($"{iconFile}.", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string entry = $@"{ContentsEntry}\Resources\{iconFile}{file.Name.Substring(iconFile.Length)}";
                    Archives[entry] = new DmgArchive()
                    {
                        Entry = entry,
                        Bytes = fileSystem.ReadFile(file, 64 * 1024 * 1024),
                    };
                    break;
                }
            }
        }

        return true;
    }

    private void ListFiles(HfsPlusFileSystem fs, string path)
    {
        foreach (var entry in fs.GetFileSystemEntries(path))
        {
            Debug.WriteLine(entry);

            if (fs.DirectoryExists(entry))
            {
                ListFiles(fs, entry);
            }
            else if (fs.FileExists(entry))
            {
                Archives.Add(entry, new DmgArchive()
                {
                    Entry = entry,
                    FileSystem = fs,
                });
            }
        }
    }
}
