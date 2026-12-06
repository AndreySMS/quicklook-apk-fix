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

namespace QuickLook.Plugin.ImageViewer.Helpers;

/// <summary>
/// Routes extensions shared by multiple plugins based on file content.
/// </summary>
public static class AmbiguousExtensionHelper
{
    private static readonly HashSet<string> AmbiguousExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mdc", // Cursor Markdown rules vs Minolta RAW image
        ".cap", // Phase One RAW image vs UEFI/BIOS firmware capsule (ASUS, AMI), packet capture, ...
    };

    public enum Route
    {
        Unknown,
        Image,
        Text,
    }

    public static bool IsAmbiguousExtension(string path)
    {
        if (string.IsNullOrEmpty(path))
            return false;

        string extension = Path.GetExtension(path);
        return !string.IsNullOrEmpty(extension) && AmbiguousExtensions.Contains(extension);
    }

    public static Route GetRoute(string path)
    {
        if (!IsAmbiguousExtension(path))
            return Route.Unknown;

        // Only Phase One RAW images are images; everything else with this extension (e.g. a BIOS update) is not,
        // so the file is left to the other plugins (the generic info panel) instead of failing as a broken image.
        if (string.Equals(Path.GetExtension(path), ".cap", StringComparison.OrdinalIgnoreCase))
            return IsPhaseOneRaw(path) ? Route.Image : Route.Unknown;

        if (IsLikelyText(path))
            return Route.Text;

        return Route.Image;
    }

    /// <summary>
    /// Phase One RAW files (.cap, .iiq) contain the marker "IIII" (little endian) or "MMMM" (big endian) in the first
    /// 32 bytes (this is how dcraw/LibRaw recognize them); some are plain TIFF files.
    /// </summary>
    public static bool IsPhaseOneRaw(string path)
    {
        try
        {
            if (!File.Exists(path))
                return false;

            using FileStream fs = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] buffer = new byte[32];
            int size = fs.Read(buffer, 0, buffer.Length);
            if (size < 8)
                return false;

            // TIFF header: "II*\0" or "MM\0*"
            if ((buffer[0] == 'I' && buffer[1] == 'I' && buffer[2] == 0x2A && buffer[3] == 0)
                || (buffer[0] == 'M' && buffer[1] == 'M' && buffer[2] == 0 && buffer[3] == 0x2A))
                return true;

            for (int i = 0; i + 4 <= size; i++)
            {
                if ((buffer[i] == 'I' && buffer[i + 1] == 'I' && buffer[i + 2] == 'I' && buffer[i + 3] == 'I')
                    || (buffer[i] == 'M' && buffer[i + 1] == 'M' && buffer[i + 2] == 'M' && buffer[i + 3] == 'M'))
                    return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsLikelyText(string path)
    {
        try
        {
            if (!File.Exists(path))
                return false;

            // Read the first 16KB, check if we can get something
            using FileStream fs = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            const int bufferLength = 16 * 1024;
            byte[] buffer = new byte[bufferLength];
            int size = fs.Read(buffer, 0, bufferLength);

            if (size == 0)
                return true;

            for (int i = 1; i < size; i++)
                if (buffer[i - 1] == 0 && buffer[i] == 0)
                    return false;

            return true;
        }
        catch
        {
            return false;
        }
    }
}
