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

namespace QuickLook.Plugin.AppViewer.PackageParsers.Dmg;

/// <summary>An entry of a directory of a file system read by one of the managed readers.</summary>
public sealed class DmgFsEntry
{
    public string Name { get; set; }

    public ulong Id { get; set; }

    public bool IsDirectory { get; set; }

    public bool IsFile { get; set; }

    /// <summary>Reader specific data needed to read the contents.</summary>
    internal object Tag { get; set; }
}

/// <summary>A minimal read-only view of a file system: list directories and read (small) files.</summary>
public interface IDmgFileSystem
{
    string Name { get; }

    ulong RootId { get; }

    List<DmgFsEntry> ListDirectory(ulong directoryId);

    /// <summary>Reads a whole file. Returns null if it cannot be read (too big, compressed, encrypted...).</summary>
    byte[] ReadFile(DmgFsEntry entry, long maxSize);
}

public static class DmgFileSystemExtensions
{
    /// <summary>Finds a child of a directory by name (case-insensitive); null if there is none.</summary>
    public static DmgFsEntry FindChild(this IDmgFileSystem fileSystem, ulong directoryId, string name)
    {
        foreach (var entry in fileSystem.ListDirectory(directoryId))
        {
            if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                return entry;
        }

        return null;
    }
}
