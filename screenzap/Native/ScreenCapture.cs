using System.ComponentModel;
using System.Runtime.InteropServices;

namespace screenzap.Native;

internal static class ScreenCapture
{
    internal static Bitmap Capture(Rectangle bounds, CopyPixelOperation operation)
    {
        using var desktop = Graphics.FromHwnd(0);
        nint source = desktop.GetHdc();
        try { return CopyFrom(source, bounds, operation); }
        finally { desktop.ReleaseHdc(source); }
    }

    internal static Bitmap CopyFrom(nint source, Rectangle bounds, CopyPixelOperation operation)
    {
        // Graphics.FromImage(...).GetHdc() uses a near-black color as an unwritten-pixel
        // marker. Blit into a native bitmap so that color survives the copy verbatim.
        nint target = CreateCompatibleDC(source);
        if (target == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        nint pixels = 0;
        try
        {
            pixels = CreateCompatibleBitmap(source, bounds.Width, bounds.Height);
            if (pixels == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            nint previous = SelectObject(target, pixels);
            if (previous == 0 || previous == -1) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                if (!BitBlt(target, 0, 0, bounds.Width, bounds.Height, source, bounds.X, bounds.Y, operation))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            finally { SelectObject(target, previous); }
            return Image.FromHbitmap(pixels);
        }
        finally
        {
            DeleteDC(target);
            if (pixels != 0) DeleteObject(pixels);
        }
    }

    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint SelectObject(nint dc, nint value);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sx, int sy, CopyPixelOperation operation);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint value);
}
