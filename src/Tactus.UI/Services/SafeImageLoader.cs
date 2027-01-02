using System.IO;
using System.Windows.Media.Imaging;

namespace Tactus.UI.Services;

public static class SafeImageLoader
{
    public static BitmapImage? LoadBitmapFrozen(string? filePath, int? decodePixelWidth = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        try
        {
            byte[] bytes;
            using (var fs = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length <= 0 || fs.Length > 80 * 1024 * 1024)
                    return null;

                bytes = new byte[fs.Length];
                var readTotal = 0;
                while (readTotal < bytes.Length)
                {
                    var read = fs.Read(bytes, readTotal, bytes.Length - readTotal);
                    if (read <= 0)
                        break;
                    readTotal += read;
                }

                if (readTotal == 0)
                    return null;
            }

            using var ms = new MemoryStream(bytes, writable: false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodePixelWidth.HasValue && decodePixelWidth.Value > 0)
                bmp.DecodePixelWidth = decodePixelWidth.Value;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
