using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tactus.Core;

namespace Tactus.UI.Services;

public sealed partial class IconCacheService
{
    private const uint SHGFI_SYSICONINDEX = 0x00004000;
    private const int SHIL_EXTRALARGE = 0x2;
    private const int SHIL_JUMBO = 0x4;
    private const uint ILD_TRANSPARENT = 0x00000001;
    private const uint COINIT_APARTMENTTHREADED = 0x2;
    private const int MaxIconDimension = 256;
    private const int MaxCustomIconDimension = 128;
    private const int SmallCornerThreshold = 64;

    private static readonly Guid IidIImageList = new("46EB5926-582E-4017-9FDF-E8998DAA0950");

    private readonly string _iconsDirectory;

    public IconCacheService(string iconsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(iconsDirectory);
        _iconsDirectory = Path.GetFullPath(iconsDirectory);
    }

    public string IconsDirectory => _iconsDirectory;

    public Task<string?> ExtractAndCacheIconAsync(string exePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return Task.FromResult<string?>(null);

        return RunOnStaThreadAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ExtractAndCacheIconCore(exePath);
        }, cancellationToken);
    }

    public Task<IReadOnlyDictionary<long, string>> ExtractAndCacheBatchAsync(
        IReadOnlyList<(long GameId, string ExePath)> items,
        CancellationToken cancellationToken = default)
    {
        if (items.Count == 0)
            return Task.FromResult<IReadOnlyDictionary<long, string>>(new Dictionary<long, string>());

        return RunOnStaThreadAsync<IReadOnlyDictionary<long, string>>(() =>
        {
            var results = new Dictionary<long, string>();
            foreach (var (gameId, exePath) in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fileName = ExtractAndCacheIconCore(exePath);
                if (fileName is not null)
                    results[gameId] = fileName;
            }

            return results;
        }, cancellationToken);
    }

    public Task<string?> ImportCustomIconAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return Task.FromResult<string?>(null);

        var ext = Path.GetExtension(sourcePath);
        if (string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase))
            return ExtractAndCacheIconAsync(sourcePath, cancellationToken);

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ImportImageFileCore(sourcePath);
        }, cancellationToken);
    }

    public string GetCustomGameIconPath(long gameId) =>
        Path.Combine(_iconsDirectory, DataPaths.GetCustomIconFileName(gameId));

    public bool HasCustomGameIcon(long gameId) =>
        File.Exists(GetCustomGameIconPath(gameId));

    public BitmapSource? LoadGameIcon(long gameId, string? iconCachePath)
    {
        var customPath = GetCustomGameIconPath(gameId);
        if (File.Exists(customPath))
        {
            var custom = LoadBitmapFromFullPath(customPath);
            if (custom is not null)
                return custom;
        }

        return LoadCachedIcon(iconCachePath);
    }

    public BitmapSource? ResolveGameIconForDisplay(long gameId, string? iconCachePath, string? fallbackExePath = null)
    {
        var cachedOrCustom = LoadGameIcon(gameId, iconCachePath);
        if (cachedOrCustom is not null)
            return cachedOrCustom;

        if (!string.IsNullOrWhiteSpace(fallbackExePath) && File.Exists(fallbackExePath))
        {
            try
            {
                return TryExtractBestBitmap(fallbackExePath);
            }
            catch
            {
                return null;
            }
        }

        return null;
    }

    public static BitmapSource? TryLoadAppEmblem()
    {
        try
        {
            if (Application.Current is not null)
            {
                var uri = new Uri("pack://application:,,,/Assets/tactus-icon.png", UriKind.Absolute);
                var resourceInfo = Application.GetResourceStream(uri);
                if (resourceInfo?.Stream is not null)
                {
                    using var stream = resourceInfo.Stream;
                    using var ms = new MemoryStream();
                    stream.CopyTo(ms);
                    ms.Position = 0;

                    var bitmap = new BitmapImage();
                    bitmap.BeginInit();
                    bitmap.CacheOption = BitmapCacheOption.OnLoad;
                    bitmap.StreamSource = ms;
                    bitmap.EndInit();
                    bitmap.Freeze();
                    return bitmap;
                }
            }
        }
        catch
        {
        }

        try
        {
            var processPath = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(processPath) &&
                string.Equals(Path.GetFileName(processPath), "Tactus.UI.exe", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(processPath))
            {
                return TryExtractBestBitmap(processPath);
            }
        }
        catch
        {
        }

        return null;
    }

    public Task<bool> SaveCustomGameIconAsync(long gameId, string sourceImagePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceImagePath) || !File.Exists(sourceImagePath))
            return Task.FromResult(false);

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return SaveCustomGameIconCore(gameId, sourceImagePath);
        }, cancellationToken);
    }

    public bool DeleteCustomGameIcon(long gameId)
    {
        try
        {
            var customPath = GetCustomGameIconPath(gameId);
            if (!File.Exists(customPath))
                return false;

            File.Delete(customPath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void TransferCustomGameIconOnMerge(long sourceGameId, long targetGameId)
    {
        try
        {
            var sourcePath = GetCustomGameIconPath(sourceGameId);
            if (!File.Exists(sourcePath))
                return;

            var targetPath = GetCustomGameIconPath(targetGameId);
            if (!File.Exists(targetPath))
            {
                Directory.CreateDirectory(_iconsDirectory);
                File.Move(sourcePath, targetPath);
            }
            else
            {
                File.Delete(sourcePath);
            }
        }
        catch
        {
        }
    }

    public BitmapSource? LoadCachedIcon(string? iconCachePath)
    {
        if (string.IsNullOrWhiteSpace(iconCachePath))
            return null;

        try
        {
            var validated = PathNormalizer.ValidateIconCachePath(iconCachePath);
            if (validated is null)
                return null;

            return LoadBitmapFromFullPath(Path.Combine(_iconsDirectory, validated));
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? LoadBitmapFromFullPath(string fullPath)
    {
        if (!File.Exists(fullPath))
            return null;

        try
        {
            var bytes = File.ReadAllBytes(fullPath);
            using var ms = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    public void TryDeleteIcon(string? iconCachePath)
    {
        if (string.IsNullOrWhiteSpace(iconCachePath))
            return;

        try
        {
            var validated = PathNormalizer.ValidateIconCachePath(iconCachePath);
            if (validated is null)
                return;

            var fullPath = Path.Combine(_iconsDirectory, validated);
            if (File.Exists(fullPath))
                File.Delete(fullPath);
        }
        catch
        {
        }
    }

    private string? ExtractAndCacheIconCore(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            return null;

        try
        {
            var bitmap = TryExtractBestBitmap(exePath);
            if (bitmap is null)
                return null;

            return SaveBitmapAsPng(bitmap);
        }
        catch
        {
            return null;
        }
    }

    private static unsafe BitmapSource? TryExtractBestBitmap(string exePath)
    {
        SHFILEINFOW shfi = default;
        var hasSysIconIndex = false;
        try
        {
            var infoResult = SHGetFileInfoW(exePath, 0, &shfi, (uint)sizeof(SHFILEINFOW), SHGFI_SYSICONINDEX);
            hasSysIconIndex = infoResult != 0;
        }
        finally
        {
            if (shfi.hIcon != 0)
                DestroyIcon(shfi.hIcon);
        }

        if (hasSysIconIndex)
        {
            var jumbo = TryExtractShellBitmap(shfi.iIcon, SHIL_JUMBO);
            if (jumbo is not null && !IsMiniatureCornerIcon(jumbo))
                return jumbo;

            var extraLarge = TryExtractShellBitmap(shfi.iIcon, SHIL_EXTRALARGE);
            if (extraLarge is not null)
                return extraLarge;

            if (jumbo is not null)
                return jumbo;
        }

        return TryExtractFromExtractIconEx(exePath);
    }

    private static BitmapSource? TryExtractShellBitmap(int iconIndex, int shilFlag)
    {
        nint hIcon = 0;
        try
        {
            hIcon = TryGetIconFromShellImageList(iconIndex, shilFlag);
            if (hIcon == 0)
                return null;

            var bitmap = Imaging.CreateBitmapSourceFromHIcon(
                hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hIcon != 0)
                DestroyIcon(hIcon);
        }
    }

    private static unsafe BitmapSource? TryExtractFromExtractIconEx(string exePath)
    {
        nint largeIcon = 0;
        nint smallIcon = 0;
        try
        {
            var count = ExtractIconExW(exePath, 0, &largeIcon, &smallIcon, 1);
            if (count == 0)
                return null;

            var chosen = largeIcon != 0 ? largeIcon : smallIcon;
            if (chosen == 0)
                return null;

            var bitmap = Imaging.CreateBitmapSourceFromHIcon(
                chosen,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (largeIcon != 0)
                DestroyIcon(largeIcon);
            if (smallIcon != 0)
                DestroyIcon(smallIcon);
        }
    }

    internal static bool IsMiniatureCornerIcon(BitmapSource bitmap)
    {
        var width = bitmap.PixelWidth;
        var height = bitmap.PixelHeight;
        if (width <= SmallCornerThreshold && height <= SmallCornerThreshold)
            return false;

        BitmapSource bgra = bitmap.Format == PixelFormats.Bgra32
            ? bitmap
            : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);

        var stride = width * 4;
        var pixels = new byte[stride * height];
        bgra.CopyPixels(pixels, stride, 0);

        for (int y = 0; y < height; y++)
        {
            int startX = y < SmallCornerThreshold ? SmallCornerThreshold : 0;
            int rowOffset = y * stride;
            for (int x = startX; x < width; x++)
            {
                if (pixels[rowOffset + (x * 4) + 3] != 0)
                    return false;
            }
        }

        return true;
    }

    private bool SaveCustomGameIconCore(long gameId, string sourcePath)
    {
        try
        {
            var output = DecodeAndResizeImage(sourcePath, MaxCustomIconDimension);
            if (output is null)
                return false;

            Directory.CreateDirectory(_iconsDirectory);
            var targetPath = GetCustomGameIconPath(gameId);
            var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";

            try
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(output));

                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    encoder.Save(fs);
                    fs.Flush(flushToDisk: true);
                }

                File.Move(tempPath, targetPath, overwrite: true);
                return true;
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch
                {
                }

                throw;
            }
        }
        catch
        {
            return false;
        }
    }

    private string? ImportImageFileCore(string sourcePath)
    {
        try
        {
            var output = DecodeAndResizeImage(sourcePath, MaxIconDimension);
            return output is null ? null : SaveBitmapAsPng(output);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? DecodeAndResizeImage(string sourcePath, int maxDimension)
    {
        var bytes = File.ReadAllBytes(sourcePath);
        using var ms = new MemoryStream(bytes);
        var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (decoder.Frames.Count == 0)
            return null;

        BitmapSource bestFrame = decoder.Frames[0];
        foreach (var frame in decoder.Frames)
        {
            if (frame.PixelWidth * frame.PixelHeight > bestFrame.PixelWidth * bestFrame.PixelHeight)
                bestFrame = frame;
        }

        if (bestFrame.PixelWidth <= maxDimension && bestFrame.PixelHeight <= maxDimension)
        {
            if (bestFrame.CanFreeze && !bestFrame.IsFrozen)
                bestFrame.Freeze();
            return bestFrame;
        }

        double scale = Math.Min(
            (double)maxDimension / bestFrame.PixelWidth,
            (double)maxDimension / bestFrame.PixelHeight);
        int targetW = Math.Max(1, (int)Math.Round(bestFrame.PixelWidth * scale));
        int targetH = Math.Max(1, (int)Math.Round(bestFrame.PixelHeight * scale));

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        using (var dc = visual.RenderOpen())
            dc.DrawImage(bestFrame, new Rect(0, 0, targetW, targetH));

        var resized = new RenderTargetBitmap(targetW, targetH, 96, 96, PixelFormats.Pbgra32);
        resized.Render(visual);
        resized.Freeze();
        return resized;
    }

    private string SaveBitmapAsPng(BitmapSource bitmap)
    {
        Directory.CreateDirectory(_iconsDirectory);
        var fileName = $"{Guid.NewGuid():N}.png";
        var targetPath = Path.Combine(_iconsDirectory, fileName);
        var tempPath = $"{targetPath}.tmp";

        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));

            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                encoder.Save(fs);
                fs.Flush(flushToDisk: true);
            }

            File.Move(tempPath, targetPath);
            return fileName;
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
            }

            throw;
        }
    }

    private static unsafe nint TryGetIconFromShellImageList(int iconIndex, int shilFlag)
    {
        nint imageListPtr = 0;
        try
        {
            var iid = IidIImageList;
            var hr = SHGetImageList(shilFlag, &iid, &imageListPtr);
            if (hr != 0 || imageListPtr == 0)
                return 0;

            var vtable = *(nint**)imageListPtr;
            var getIconFn = (delegate* unmanaged[Stdcall]<nint, int, uint, nint*, int>)vtable[10];

            nint hIcon = 0;
            var iconHr = getIconFn(imageListPtr, iconIndex, ILD_TRANSPARENT, &hIcon);
            if (iconHr == 0 && hIcon != 0)
                return hIcon;

            if (hIcon != 0)
                DestroyIcon(hIcon);

            return 0;
        }
        finally
        {
            if (imageListPtr != 0)
                Marshal.Release(imageListPtr);
        }
    }

    private static Task<T> RunOnStaThreadAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var comHr = CoInitializeEx(0, COINIT_APARTMENTTHREADED);
            var comInitialized = comHr is 0 or 1;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                tcs.TrySetResult(work());
            }
            catch (OperationCanceledException)
            {
                tcs.TrySetCanceled(cancellationToken);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
            finally
            {
                if (comInitialized)
                    CoUninitialize();
            }
        })
        {
            IsBackground = true,
            Name = "Tactus.IconExtract.STA"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct SHFILEINFOW
    {
        public nint hIcon;
        public int iIcon;
        public uint dwAttributes;
        public fixed char szDisplayName[260];
        public fixed char szTypeName[80];
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial nint SHGetFileInfoW(
        string pszPath,
        uint dwFileAttributes,
        SHFILEINFOW* psfi,
        uint cbFileInfo,
        uint uFlags);

    [LibraryImport("shell32.dll")]
    private static unsafe partial int SHGetImageList(int iImageList, Guid* riid, nint* ppv);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint ExtractIconExW(
        string lpszFile,
        int nIconIndex,
        nint* phiconLarge,
        nint* phiconSmall,
        uint nIcons);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint hIcon);

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();
}
