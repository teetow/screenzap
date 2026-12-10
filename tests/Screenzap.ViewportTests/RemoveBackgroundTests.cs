using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using screenzap;
using screenzap.Components.Shared;
using screenzap.lib;
using Xunit;

namespace Screenzap.ViewportTests;

public class RemoveBackgroundTests
{
    [Theory]
    [InlineData(0, 1, false)]
    [InlineData(1, 0, true)]
    [InlineData(1, 1, false)]
    [InlineData(3, 1, true)]
    [InlineData(3, 2, false)]
    public void GapProtectionControlsWhetherTheBorderSuggestionCanCrossAnOpening(int gap, int radius, bool leaks)
    {
        using var image = EditorFixture.Canvas(32, 24);
        using (var graphics = Graphics.FromImage(image)) graphics.DrawRectangle(Pens.Black, 8, 5, 15, 13);
        for (int x = 14; x < 14 + gap; x++) image.SetPixel(x, 5, Color.White);

        var regions = BackgroundRegions.Analyze(image, 24, radius, CancellationToken.None);
        int outer = regions.At(2, 2);
        int inner = regions.At(15, 10);
        Assert.Equal(leaks, outer == inner);
        Assert.True(regions.Removes(outer, BackgroundMark.Automatic, useSuggestions: true));
        Assert.Equal(leaks, regions.Removes(inner, BackgroundMark.Automatic, useSuggestions: true));

        var marks = new BackgroundMark[regions.Count];
        regions.Apply(image, marks, useSuggestions: true);
        Assert.Equal(Color.FromArgb(0, 255, 255, 255).ToArgb(), image.GetPixel(2, 2).ToArgb());
        Assert.Equal(Color.FromArgb(leaks ? 0 : 255, Color.White).ToArgb(), image.GetPixel(15, 10).ToArgb());
        Assert.Equal(Color.Black.ToArgb(), image.GetPixel(8, 10).ToArgb());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void TaperedDiagonalChannelBetweenOutlinedShapesStaysWithTheExterior(int radius)
    {
        using var image = EditorFixture.Canvas(54, 54);
        for (int y = 8; y <= 44; y++)
        {
            int left = 32 - (y - 8) * 2 / 3;
            int width = y < 15 ? 5 : y < 20 ? 4 : y < 29 ? 2 : 1;
            if (y is >= 22 and <= 24) width = 4;
            for (int x = left - 6; x < left; x++) image.SetPixel(x, y, Color.Black);
            for (int x = left + width; x < left + width + 6; x++) image.SetPixel(x, y, Color.Black);
            image.SetPixel(left, y, Color.FromArgb(245, 245, 245));
        }

        var regions = BackgroundRegions.Analyze(image, 24, radius, CancellationToken.None);
        int outside = regions.At(0, 0);
        Assert.True(regions.Removes(outside, BackgroundMark.Automatic, useSuggestions: true));
        for (int y = 8; y <= 44; y++)
        {
            int x = 32 - (y - 8) * 2 / 3;
            Assert.Equal(outside, regions.At(x, y));
            Assert.NotEqual(outside, regions.At(x - 1, y));
        }

        var marks = new BackgroundMark[regions.Count];
        marks[outside] = BackgroundMark.Remove;
        regions.Apply(image, marks, useSuggestions: false, preserveAntialiasing: false);
        Assert.Equal(0, image.GetPixel(8, 44).A);
        Assert.Equal(Color.Black.ToArgb(), image.GetPixel(7, 44).ToArgb());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AThreePixelWideEnclosedCounterStillSurvivesPinholeLeaks(bool secondPinhole)
    {
        using var image = EditorFixture.Canvas(32, 24);
        using (var graphics = Graphics.FromImage(image)) graphics.DrawRectangle(Pens.Black, 8, 5, 4, 4);
        image.SetPixel(10, 5, Color.White);
        if (secondPinhole) image.SetPixel(10, 9, Color.White);

        var regions = BackgroundRegions.Analyze(image, 24, 1, CancellationToken.None);
        Assert.NotEqual(regions.At(2, 2), regions.At(10, 7));
        Assert.False(regions.Removes(regions.At(10, 7), BackgroundMark.Automatic, useSuggestions: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecoversSourceCoverageAndDespillsBothSidesOfTheCut(bool diagonal)
    {
        var foreground = Color.FromArgb(22, 76, 138);
        var background = Color.FromArgb(246, 219, 171);
        int[] coverage = [16, 105, 211];
        using var source = EditorFixture.Canvas(36, 24, background);
        for (int y = 4; y < 20; y++)
        for (int x = 4; x < 20; x++)
        {
            int distance = diagonal ? x + y - 17 : x - 8;
            if (distance < 0) continue;
            int alpha = distance < coverage.Length ? coverage[distance] : 255;
            source.SetPixel(x, y, Composite(foreground, background, alpha));
        }

        var regions = BackgroundRegions.Analyze(source, 24, 1, CancellationToken.None);
        var marks = new BackgroundMark[regions.Count];
        Assert.True(regions.Removes(regions.At(8, 9), BackgroundMark.Automatic, useSuggestions: true));
        Assert.False(regions.Removes(regions.At(9, 9), BackgroundMark.Automatic, useSuggestions: true));

        using var refined = BitmapPixels.Copy(source);
        regions.Apply(refined, marks, useSuggestions: true);
        Assert.Equal(0, refined.GetPixel(5, 9).A);
        Assert.Equal(foreground.ToArgb(), refined.GetPixel(11, 9).ToArgb());
        for (int i = 0; i < coverage.Length; i++)
        {
            var actual = refined.GetPixel(8 + i, 9);
            Assert.InRange((int)actual.A, coverage[i] - 1, coverage[i] + 1);
            AssertColorNear(foreground, actual, 3);
            AssertColorNear(source.GetPixel(8 + i, 9), Composite(actual, background, actual.A), 1);
        }

        using var hard = BitmapPixels.Copy(source);
        regions.Apply(hard, marks, useSuggestions: true, preserveAntialiasing: false);
        Assert.Equal(0, hard.GetPixel(8, 9).A);
        Assert.Equal(source.GetPixel(9, 9).ToArgb(), hard.GetPixel(9, 9).ToArgb());

        using var kept = BitmapPixels.Copy(source);
        marks[regions.At(9, 9)] = BackgroundMark.Keep;
        regions.Apply(kept, marks, useSuggestions: true);
        Assert.Equal(source.GetPixel(9, 9).ToArgb(), kept.GetPixel(9, 9).ToArgb());
    }

    [Fact]
    public void PreservesNativePartialAlphaOnTheKeptSideOfTheCut()
    {
        using var image = EditorFixture.Canvas(30, 20);
        using (var graphics = Graphics.FromImage(image)) graphics.FillRectangle(Brushes.Blue, 10, 5, 10, 10);
        var partial = Color.FromArgb(37, 10, 15, 235);
        image.SetPixel(10, 10, partial);
        var regions = BackgroundRegions.Analyze(image, 24, 1, CancellationToken.None);

        regions.Apply(image, new BackgroundMark[regions.Count], useSuggestions: true);

        Assert.Equal(0, image.GetPixel(9, 10).A);
        Assert.Equal(partial.ToArgb(), image.GetPixel(10, 10).ToArgb());
        Assert.Equal(Color.Blue.ToArgb(), image.GetPixel(11, 10).ToArgb());
    }

    [Fact]
    public void RecoversTheFringeOnBothSidesOfAOnePixelStroke()
    {
        using var image = EditorFixture.Canvas(30, 20);
        for (int y = 4; y < 16; y++)
        {
            image.SetPixel(14, y, Composite(Color.Black, Color.White, 88));
            image.SetPixel(15, y, Color.Black);
            image.SetPixel(16, y, Composite(Color.Black, Color.White, 88));
        }
        var regions = BackgroundRegions.Analyze(image, 24, 1, CancellationToken.None);

        regions.Apply(image, new BackgroundMark[regions.Count], useSuggestions: true);

        Assert.Equal(Color.FromArgb(88, Color.Black).ToArgb(), image.GetPixel(14, 10).ToArgb());
        Assert.Equal(Color.Black.ToArgb(), image.GetPixel(15, 10).ToArgb());
        Assert.Equal(Color.FromArgb(88, Color.Black).ToArgb(), image.GetPixel(16, 10).ToArgb());
    }

    [Fact]
    public void HoverAndMarksPreviewConnectedRegionsAndApplyAnUndoableMask()
    {
        StaTest.Run(() =>
        {
            using var image = EditorFixture.Canvas(32, 24);
            using (var graphics = Graphics.FromImage(image)) graphics.FillRectangle(Brushes.Blue, 10, 7, 12, 10);
            var translucent = Color.FromArgb(27, 35, 40, 211);
            image.SetPixel(15, 10, translucent);
            using var editor = new ImageDocumentEditor(image);
            var commands = (IClipboardDocumentPresenter)editor;
            editor.ResizeSurface(new Size(128, 96));
            editor.SurfaceSetZoom(3);

            Assert.True(commands.TryExecute(EditorCommandId.RemoveBackground));
            WaitForRegions(editor);
            var view = editor.TestViewportMetrics;
            var origin = Point.Round(view.ImageClientRectangle.Location);
            Point CanvasPixel(int x, int y) => new(origin.X + x * 3 + 1, origin.Y + y * 3 + 1);
            void Click(Point point)
            {
                editor.SurfacePointer(0, point, MouseButtons.Left);
                editor.SurfacePointer(2, point, MouseButtons.Left);
            }
            Color Preview(Point point)
            {
                using var frame = new Bitmap(128, 96);
                using (var graphics = Graphics.FromImage(frame)) editor.RenderSurface(graphics);
                return frame.GetPixel(point.X, point.Y);
            }

            editor.SurfaceSetBackgroundMode(BackgroundMark.Keep);
            editor.SurfacePointer(1, CanvasPixel(3, 3), MouseButtons.None);
            var hovered = Preview(CanvasPixel(5, 4));
            Assert.True(hovered.G > hovered.R);
            Click(CanvasPixel(3, 3));
            editor.SurfacePointerExit();
            var marked = Preview(CanvasPixel(5, 4));
            Assert.True(marked.G > marked.R);
            Assert.False(editor.SurfaceCanApply);

            editor.SurfaceSetBackgroundTolerance(45);
            WaitForRegions(editor);
            Assert.False(editor.SurfaceCanApply);
            editor.SurfaceSetBackgroundMode(BackgroundMark.Remove);
            Click(CanvasPixel(12, 9));
            editor.SurfacePointerExit();
            Assert.True(Preview(CanvasPixel(16, 11)).R > 75);
            Assert.True(editor.SurfaceCanApply);
            Assert.False(commands.CanExecute(EditorCommandId.Undo));

            Assert.True(editor.SurfaceKey(Keys.Enter));
            Assert.Equal(ActiveTool.None, editor.CurrentTool);
            Assert.Equal(view, editor.TestViewportMetrics);
            using (var output = (Bitmap)commands.GetCurrentContent()!)
            {
                Assert.Equal(Color.White.ToArgb(), output.GetPixel(3, 3).ToArgb());
                Assert.Equal(Color.FromArgb(0, translucent).ToArgb(), output.GetPixel(15, 10).ToArgb());
            }
            Assert.True(commands.TryExecute(EditorCommandId.Undo));
            using (var original = (Bitmap)commands.GetCurrentContent()!)
                Assert.Equal(translucent.ToArgb(), original.GetPixel(15, 10).ToArgb());
            Assert.True(commands.TryExecute(EditorCommandId.Redo));
            using var redone = (Bitmap)commands.GetCurrentContent()!;
            Assert.Equal(Color.FromArgb(0, translucent).ToArgb(), redone.GetPixel(15, 10).ToArgb());
        });
    }

    [Fact]
    public void EscapeCancelsThePreviewWithoutEditingPixels()
    {
        StaTest.Run(() =>
        {
            using var editor = EditorFixture.WithCanvas(32, 24);
            var commands = (IClipboardDocumentPresenter)editor;
            Assert.True(commands.TryExecute(EditorCommandId.RemoveBackground));
            WaitForRegions(editor);
            Assert.True(editor.SurfaceCanApply);
            Assert.True(editor.SurfaceKey(Keys.Escape));
            Assert.Equal(ActiveTool.None, editor.CurrentTool);
            Assert.False(commands.CanExecute(EditorCommandId.Undo));
            using var unchanged = (Bitmap)commands.GetCurrentContent()!;
            Assert.Equal(Color.White.ToArgb(), unchanged.GetPixel(2, 2).ToArgb());
        });
    }

    private static void WaitForRegions(ImageDocumentEditor editor) =>
        Assert.True(SpinWait.SpinUntil(() => editor.SurfaceBackgroundStatus.StartsWith("Hover", StringComparison.Ordinal), 5000));

    private static Color Composite(Color foreground, Color background, int alpha)
    {
        int Mix(int f, int b) => (f * alpha + b * (255 - alpha) + 127) / 255;
        return Color.FromArgb(Mix(foreground.R, background.R), Mix(foreground.G, background.G), Mix(foreground.B, background.B));
    }

    private static void AssertColorNear(Color expected, Color actual, int tolerance)
    {
        Assert.InRange(Math.Abs(expected.R - actual.R), 0, tolerance);
        Assert.InRange(Math.Abs(expected.G - actual.G), 0, tolerance);
        Assert.InRange(Math.Abs(expected.B - actual.B), 0, tolerance);
    }
}
