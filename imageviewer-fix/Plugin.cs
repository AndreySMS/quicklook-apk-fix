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

    private ImagePanel _ip;
    private string _currentPath;
    private MetaProvider _meta;

    private IWebImagePanel _ipWeb;
    private IWebMetaProvider _metaWeb;
    private bool _isNonImageCap;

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

    private static bool IsValidCapImage(string path)
    {
        if (IsImageByMagicNumber(path))
            return true;

        try
        {
            if (!File.Exists(path))
                return false;

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 16)
                return false;

            var buffer = new byte[16];
            var bytesRead = fs.Read(buffer, 0, buffer.Length);
            if (bytesRead < 16)
                return false;

            // Ventura / GEM IMG header
            if ((buffer[0] == 0x00 && (buffer[1] == 0x01 || buffer[1] == 0x02)) &&
                (buffer[2] == 0x00 && (buffer[3] >= 0x08 && buffer[3] <= 0x18)))
            {
                return true;
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsBiosCapsule(string path)
    {
        try
        {
            if (!File.Exists(path))
                return false;

            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 32)
                return false;

            var buffer = new byte[32];
            var bytesRead = fs.Read(buffer, 0, buffer.Length);
            if (bytesRead < 32)
                return false;

            // EFI_CAPSULE_GUID: BD86663B-760D-406E-827B-4851D75A021C (3B 66 86 BD 0D 76 6E 40)
            ReadOnlySpan<byte> efiCapsule = [0x3B, 0x66, 0x86, 0xBD, 0x0D, 0x76, 0x6E, 0x40];
            // EFI_FIRMWARE_MANAGEMENT_CAPSULE_ID_GUID: 6DCBD5ED-E82D-4C44-BDA1-7194199AD92A (ED D5 CB 6D 2D E8 44 4C)
            ReadOnlySpan<byte> fmpCapsule = [0xED, 0xD5, 0xCB, 0x6D, 0x2D, 0xE8, 0x44, 0x4C];
            // AMI / ASUS APTIO_CAPSULE_GUID: 4A3CA68B-7723-48FB-803D-578CC1FEC44D (8B A6 3C 4A 23 77 FB 48)
            ReadOnlySpan<byte> aptioCapsule = [0x8B, 0xA6, 0x3C, 0x4A, 0x23, 0x77, 0xFB, 0x48];
            // Intel Flash Descriptor signature at offset 16: 5A A5 F0 0F
            ReadOnlySpan<byte> intelFd = [0x5A, 0xA5, 0xF0, 0x0F];

            var span = buffer.AsSpan(0, 8);
            if (span.SequenceEqual(efiCapsule) || span.SequenceEqual(fmpCapsule) || span.SequenceEqual(aptioCapsule))
                return true;

            if (buffer.AsSpan(16, 4).SequenceEqual(intelFd))
                return true;

            return false;
        }
        catch
        {
            return false;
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
        _isNonImageCap = path.EndsWith(".cap", StringComparison.OrdinalIgnoreCase) && !IsValidCapImage(path);
        if (_isNonImageCap)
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

        if (_isNonImageCap)
        {
            var fi = new FileInfo(path);
            var sizeMb = fi.Exists ? $"{fi.Length / (1024.0 * 1024.0):F2} MB ({fi.Length:N0} bytes)" : "Unknown size";
            var modified = fi.Exists ? fi.LastWriteTime.ToString("g") : "";
            var typeLabel = IsBiosCapsule(path)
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
                Text = $"{typeLabel}\nРазмер: {sizeMb}\nИзменен: {modified}",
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
