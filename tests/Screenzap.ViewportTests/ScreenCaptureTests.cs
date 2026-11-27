using System.Drawing;
using System.Runtime.InteropServices;
using screenzap.Native;
using Xunit;

namespace Screenzap.ViewportTests;

public class ScreenCaptureTests
{
    [Theory]
    [InlineData(CopyPixelOperation.SourceCopy)]
    [InlineData(CopyPixelOperation.SourceCopy | CopyPixelOperation.CaptureBlt)]
    [Trait("Suite", "Core")]
    public void CapturePreservesOpaqueShadowColors(CopyPixelOperation operation)
    {
        Color[] colors = { Color.Black, Color.FromArgb(12, 11, 12), Color.FromArgb(13, 11, 12),
            Color.FromArgb(14, 11, 12), Color.White };
        var bounds = new Rectangle(2, 1, colors.Length, 1);
        using var surface = new Bitmap(bounds.Right, bounds.Bottom);
        using var graphics = Graphics.FromImage(surface);
        nint source = graphics.GetHdc();
        try
        {
            for (int x = 0; x < colors.Length; x++)
                Assert.True(SetPixelV(source, bounds.X + x, bounds.Y, ColorTranslator.ToWin32(colors[x])));

            using var capture = ScreenCapture.CopyFrom(source, bounds, operation);
            Assert.Equal(bounds.Size, capture.Size);
            for (int x = 0; x < colors.Length; x++)
                Assert.Equal(colors[x].ToArgb(), capture.GetPixel(x, 0).ToArgb());
        }
        finally { graphics.ReleaseHdc(source); }
    }

    [DllImport("gdi32.dll")] private static extern bool SetPixelV(nint dc, int x, int y, int color);
}
