using System.Buffers;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace screenzap.lib;

internal static class BitmapPixels
{
    internal static Bitmap Copy(Image source)
    {
        if (source is not Bitmap bitmap || bitmap.PixelFormat != PixelFormat.Format32bppArgb)
            return new Bitmap(source);

        // Drawing into a new Bitmap premultiplies the source, losing color precision at
        // low alpha. Copy the straight pixels into a bitmap that owns its storage.
        var bounds = new Rectangle(Point.Empty, bitmap.Size);
        int rowBytes = checked(bounds.Width * 4);
        byte[] row = ArrayPool<byte>.Shared.Rent(rowBytes);
        try
        {
            var copy = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
            try
            {
                var input = bitmap.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    var output = copy.LockBits(bounds, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    try
                    {
                        for (int y = 0; y < bounds.Height; y++)
                        {
                            Marshal.Copy(IntPtr.Add(input.Scan0, y * input.Stride), row, 0, rowBytes);
                            Marshal.Copy(row, 0, IntPtr.Add(output.Scan0, y * output.Stride), rowBytes);
                        }
                    }
                    finally { copy.UnlockBits(output); }
                }
                finally { bitmap.UnlockBits(input); }
                return copy;
            }
            catch
            {
                copy.Dispose();
                throw;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(row); }
    }
}
