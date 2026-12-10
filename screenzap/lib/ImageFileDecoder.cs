using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Windows.Graphics.Imaging;
using Windows.Storage;

namespace screenzap.lib;

internal static class ImageFileDecoder
{
    internal static IEnumerable<string> FileExtensions => BitmapDecoder.GetDecoderInformationEnumerator()
        .SelectMany(codec => codec.FileExtensions)
        .Select(extension => extension.TrimStart('*'))
        .Where(extension => extension.StartsWith('.'))
        .Distinct(StringComparer.OrdinalIgnoreCase);

    internal static async Task<Bitmap> ReadAsync(StorageFile file)
    {
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
            new BitmapTransform(), ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        var bytes = pixels.DetachPixelData();
        int width = checked((int)decoder.OrientedPixelWidth);
        int height = checked((int)decoder.OrientedPixelHeight);
        int rowBytes = checked(width * 4);

        // Copy straight BGRA directly. Drawing via GDI+ would premultiply the colors and round
        // low-alpha pixels, including discarding RGB entirely for fully transparent pixels.
        var image = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        try
        {
            var data = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < height; y++)
                    Marshal.Copy(bytes, y * rowBytes, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
            }
            finally { image.UnlockBits(data); }
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }
}
