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

using QuickLook.Common.Helpers;
using QuickLook.Common.Plugin;
using QuickLook.Common.Plugin.MoreMenu;
using QuickLook.Plugin.ImageViewer.AnimatedImage.Providers;
using QuickLook.Plugin.ImageViewer.Helpers;
using QuickLook.Plugin.ImageViewer.Webview;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace QuickLook.Plugin.ImageViewer;

public sealed partial class Plugin : IViewer, IMoreMenu
{
    private static readonly HashSet<string> WellKnownExtensions = new(
    [
        ".apng", ".ari", ".arw", ".avif", ".ani",
        ".bay", ".bmp",
        ".cap", ".cr2", ".cr3", ".crw", ".cur", ".clip",
        ".dcr", ".dcs", ".dds", ".dng", ".drf", ".dcm", ".dicom",
        ".eip", ".emf", ".erf", ".exr", ".excalidraw",
        ".fff",
        ".gfie", ".gfi", ".gif",
        ".hdr", ".heic", ".heif",
        ".ico", ".icon", ".icns", ".iiq",
        ".jfif", ".jp2", ".jpeg", ".jpg", ".jxl", ".j2k", ".jpf", ".jpx", ".jpm", ".jxr",
        ".k25", ".kdc",
        ".mdc", ".mef", ".mos", ".mrw", ".mj2", ".miff",
        ".nef", ".nrw",
        ".obm", ".orf",
        ".pbm", ".pcx", ".pef", ".pgm", ".png", ".pnm", ".ppm", ".psb", ".psd", ".ptx", ".pxn",
        ".qoi",
        ".r3d", ".raf", ".raw", ".rw2", ".rwl", ".rwz",
        ".sr2", ".srf", ".srw", ".svg", ".svgz",
        ".tga", ".tif", ".tiff",
        ".wdp", ".webp", ".wmf",
        ".x3f", ".xcf", ".xbm", ".xpm",
    ]);

    private enum CapFileType
    {
        Image,
        FirmwareCapsule,
        Other
    }

    private ImagePanel _ip;
    private string _currentPath;
    private MetaProvider _meta;

    private IWebImagePanel _ipWeb;
    private IWebMetaProvider _metaWeb;
    private CapFileType _capType;

    public int Priority => 0;

    public IEnumerable<IMenuItem> MenuItems => GetMenuItems();

    public void Init()
    {
        var useColorProfile = SettingHelper.Get("UseColorProfile", false, "QuickLook.Plugin.ImageViewer");
        var useNativeProvider = SettingHelper.Get("UseNativeProvider", true, "QuickLook.Plugin.ImageViewer");

        AnimatedImage.AnimatedImage.Providers.Add(
            new KeyValuePair<string[], Type>(
                useColorProfile ? [".apng"] : [".apng", ".png"],
                typeof(APngProvider)));
        AnimatedImage.AnimatedImage.Providers.Add(
            new KeyValuePair<string[], Type>([".gif"],
                typeof(GifProvider)));
        AnimatedImage.AnimatedImage.Providers.Add(
            new KeyValuePair<string[], Type>(
                useColorProfile ? [] : (useNativeProvider ? [".bmp", ".jpg", ".jpeg", ".jfif", ".tif", ".tiff"] : []),
                typeof(NativeProvider)));
        AnimatedImage.AnimatedImage.Providers.Add(
            new KeyValuePair<string[], Type>([".jxr"],
                typeof(WmpProvider)));
        AnimatedImage.AnimatedImage.Providers.Add(
            new KeyValuePair<string[], Type>([".icns"],
                typeof(IcnsProvider)));
        AnimatedImage.AnimatedImage.Providers.Add(
            new KeyValuePair<string[], Type>([".gfie", ".gfi"],
                typeof(GfieProvider)));
        AnimatedImage.AnimatedImage.Providers.Add(
            new KeyValuePair<string[], Type>([".webp"],
                typeof(WebPProvider)));
        AnimatedImage.AnimatedImage.Providers.Add(
            new KeyValuePair<string[], Type>([".clip"],
                typeof(ClipProvider)));
        AnimatedImage.AnimatedImage.Providers.Add(
            new KeyValuePair<string[], Type>([".cur", ".ani"],
                typeof(CursorProvider)));
#if USESVGSKIA
        AnimatedImage.AnimatedImage.Providers.Add(
            new KeyValuePair<string[], Type>([".svg"],
                typeof(SvgProvider)));
#endif
        AnimatedImage.AnimatedImage.Providers.Add(
            new KeyValuePair<string[], Type>([".dcm", ".dicom"],
                typeof(DicomProvider)));
        AnimatedImage.AnimatedImage.Providers.Add(
            new KeyValuePair<string[], Type>(["*"],
                typeof(ImageMagickProvider)));
    }

    public bool CanHandle(string path)
    {
        if (WebHandler.TryCanHandle(path))
            return true;

        if (Directory.Exists(path))
            return false;

        if (AmbiguousExtensionHelper.IsAmbiguousExtension(path))
            return AmbiguousExtensionHelper.GetRoute(path) == AmbiguousExtensionHelper.Route.Image;

        if (WellKnownExtensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
            return true;

        if (!Path.HasExtension(path))
        {
            return IsImageByMagicNumber(path);
        }

        return false;
    }

    private static CapFileType DetectCapFileType(string path)
    {
        if (IsImageByMagicNumber(path))
            return CapFileType.Image;

        try
        {
            if (!File.Exists(path))
                return CapFileType.Other;

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 16)
                return CapFileType.Other;

            var buffer = new byte[32];
            var bytesRead = fs.Read(buffer, 0, buffer.Length);
            if (bytesRead < 16)
                return CapFileType.Other;

            // 1. Ventura / GEM IMG header
            if ((buffer[0] == 0x00 && (buffer[1] == 0x01 || buffer[1] == 0x02)) &&
                (buffer[2] == 0x00 && (buffer[3] >= 0x08 && buffer[3] <= 0x18)))
            {
                return CapFileType.Image;
            }

            // 2. EFI / UEFI Capsule GUIDs (little-endian first 16 bytes)
            // EFI_CAPSULE_GUID: {3B6686BD-0D76-4030-B70E-B5519E2FC5A0} -> BD 86 66 3B 76 0D 30 40
            // EFI_FIRMWARE_MANAGEMENT_CAPSULE_ID_GUID: {6DCBD5ED-E82D-4C44-BDA1-7194199AD92A} -> ED D5 CB 6D 2D E8 44 4C
            // APTIO_CAPSULE_GUID (AMI / ASUS): {4A3CA68B-7723-48FB-803D-578CC1FEC44D} -> 8B A6 3C 4A 23 77 FB 48
            ReadOnlySpan<byte> efiCap1 = [0xBD, 0x86, 0x66, 0x3B, 0x76, 0x0D, 0x30, 0x40];
            ReadOnlySpan<byte> efiCap2 = [0xED, 0xD5, 0xCB, 0x6D, 0x2D, 0xE8, 0x44, 0x4C];
            ReadOnlySpan<byte> amiAptioCap = [0x8B, 0xA6, 0x3C, 0x4A, 0x23, 0x77, 0xFB, 0x48];

            var header8 = buffer.AsSpan(0, 8);
            if (header8.SequenceEqual(efiCap1) ||
                header8.SequenceEqual(efiCap2) ||
                header8.SequenceEqual(amiAptioCap))
            {
                return CapFileType.FirmwareCapsule;
            }

            // 3. Intel Flash Descriptor signature at offset 0x10 (5A A5 F0 0F)
            if (bytesRead >= 20 &&
                buffer[16] == 0x5A && buffer[17] == 0xA5 && buffer[18] == 0xF0 && buffer[19] == 0x0F)
            {
                return CapFileType.FirmwareCapsule;
            }

            return CapFileType.Other;
        }
        catch
        {
            return CapFileType.Other;
        }
    }

    private static bool IsImageByMagicNumber(string path)
    {
        try
        {
            if (!File.Exists(path))
                return false;

            ReadOnlySpan<byte> pngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
            ReadOnlySpan<byte> jpegSignature = [0xFF, 0xD8, 0xFF];
            ReadOnlySpan<byte> gif87Signature = [0x47, 0x49, 0x46, 0x38, 0x37, 0x61];
            ReadOnlySpan<byte> gif89Signature = [0x47, 0x49, 0x46, 0x38, 0x39, 0x61];
            ReadOnlySpan<byte> bmpSignature = [0x42, 0x4D];
            ReadOnlySpan<byte> webpRiffSignature = [0x52, 0x49, 0x46, 0x46];
            ReadOnlySpan<byte> webpWebpSignature = [0x57, 0x45, 0x42, 0x50];

            const int maxSignatureLength = 12;

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < bmpSignature.Length)
                return false;

            var buffer = new byte[maxSignatureLength];
            var bytesRead = fs.Read(buffer, 0, buffer.Length);
            if (bytesRead < bmpSignature.Length)
                return false;

            if (bytesRead >= pngSignature.Length &&
                 buffer.AsSpan(0, pngSignature.Length).SequenceEqual(pngSignature))
                return true;

            if (bytesRead >= jpegSignature.Length &&
                buffer.AsSpan(0, jpegSignature.Length).SequenceEqual(jpegSignature))
                return true;

            if (bytesRead >= gif87Signature.Length &&
                (buffer.AsSpan(0, gif87Signature.Length).SequenceEqual(gif87Signature) ||
                 buffer.AsSpan(0, gif89Signature.Length).SequenceEqual(gif89Signature)))
                return true;

            if (bytesRead >= bmpSignature.Length &&
                buffer.AsSpan(0, bmpSignature.Length).SequenceEqual(bmpSignature))
                return true;

            if (bytesRead >= 12 &&
                buffer.AsSpan(0, webpRiffSignature.Length).SequenceEqual(webpRiffSignature) &&
                buffer.AsSpan(8, webpWebpSignature.Length).SequenceEqual(webpWebpSignature))
                return true;

            return false;
        }
        catch
        {
            return false;
        }
    }

    public void Prepare(string path, ContextObject context)
    {
        _capType = path.EndsWith(".cap", StringComparison.OrdinalIgnoreCase)
            ? DetectCapFileType(path)
            : CapFileType.Image;

        if (_capType != CapFileType.Image)
        {
            context.PreferredSize = new Size(460, 220);
            context.Theme = (Themes)SettingHelper.Get("LastTheme", 1, "QuickLook.Plugin.ImageViewer");
            return;
        }

        if (WebHandler.TryPrepare(path, context, out _metaWeb))
            return;

        _meta = new MetaProvider(path);

        var size = _meta.GetSize();

        if (!size.IsEmpty)
            context.SetPreferredSizeFit(size, 0.8d);
        else
            context.PreferredSize = new Size(800, 600);

        context.Theme = (Themes)SettingHelper.Get("LastTheme", 1, "QuickLook.Plugin.ImageViewer");
    }

    public void View(string path, ContextObject context)
    {
        _currentPath = path;

        if (_capType != CapFileType.Image)
        {
            var fi = new FileInfo(path);
            var sizeMb = fi.Exists ? $"{fi.Length / (1024.0 * 1024.0):F2} MB ({fi.Length:N0} bytes)" : "Unknown size";
            var modified = fi.Exists ? fi.LastWriteTime.ToString("g") : "";
            var subtitle = _capType == CapFileType.FirmwareCapsule
                ? "BIOS / Firmware Capsule (.CAP)"
                : "Файл (.CAP) — не является изображением";

            var panel = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(24)
            };

            panel.Children.Add(new TextBlock
            {
                Text = Path.GetFileName(path),
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            panel.Children.Add(new TextBlock
            {
                Text = $"{subtitle}
Размер: {sizeMb}
Изменен: {modified}",
                FontSize = 13,
                Opacity = 0.8,
                TextAlignment = TextAlignment.Center,
                LineHeight = 20
            });

            context.ViewerContent = panel;
            context.Title = Path.GetFileName(path);
            context.IsBusy = false;
            return;
        }

        if (WebHandler.TryView(path, context, _metaWeb, out _ipWeb))
            return;

        _ip = new ImagePanel(context, _meta);
        var size = _meta.GetSize();

        context.ViewerContent = _ip;
        context.Title = size.IsEmpty
            ? $"{Path.GetFileName(path)}"
            : $"{size.Width}×{size.Height}: {Path.GetFileName(path)}";

        _ip.ImageUriSource = ImageHelper.FilePathToFileUrl(path);

        if (new[] { ".cur", ".ani" }.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
        {
            _ip.Cursor = CursorProvider.GetCursor(path) ?? Cursors.Arrow;
        }
    }

    public void Cleanup()
    {
        GC.SuppressFinalize(this);

        _ip?.Dispose();
        _ip = null;

        _ipWeb?.Dispose();
        _ipWeb = null;
    }
}
