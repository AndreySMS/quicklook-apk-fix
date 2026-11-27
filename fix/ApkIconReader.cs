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

using ICSharpCode.SharpZipLib.Zip;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace QuickLook.Plugin.AppViewer.PackageParsers.Apk;

internal static class ApkIconReader
{
    // Raster formats in order of preference. Adaptive/vector icons (.xml) cannot be shown by BitmapImage.
    // .webp is the default launcher icon format of current Android Studio templates; if WPF has no
    // decoder for it, ApkInfoPanel already falls back to the built-in android.png placeholder.
    private static readonly string[] Extensions = [".png", ".webp", ".jpg", ".jpeg"];

    /// <summary>
    /// Returns the bytes of the best available launcher icon, or null if there is none.
    /// Never throws: a missing icon must not make the whole APK/AAB preview empty.
    /// </summary>
    public static byte[] TryRead(ZipFile zip, IEnumerable<string> iconPaths)
    {
        if (zip == null || iconPaths == null)
            return null;

        var paths = iconPaths.Where(p => !string.IsNullOrEmpty(p)).ToList();

        foreach (var extension in Extensions)
        {
            // The last match is the highest density, as before
            var path = paths.LastOrDefault(p => p.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
            if (path == null)
                continue;

            try
            {
                var entry = zip.GetEntry(path);
                if (entry == null)
                    continue;

                using var stream = zip.GetInputStream(entry);
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                return memory.ToArray();
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
            }
        }

        return null;
    }
}
