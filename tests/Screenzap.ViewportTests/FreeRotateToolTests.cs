using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using screenzap.Components.Shared;
using Xunit;

namespace Screenzap.ViewportTests
{
    /// <summary>
    /// Covers rotation gestures, selection clipping and the pixels produced by Apply.
    /// </summary>
    public class FreeRotateToolTests
    {
        private static screenzap.ImageDocumentEditor PrepareEditor(int width = 160, int height = 120)
            => EditorFixture.WithCanvas(width, height);

        [Fact]
        [Trait("Suite", "Core")]
        public void DraggingOffAxis_RotatesFreelyAndShiftSnapsTheSameGesture()
        {
            StaTest.Run(() =>
            {
                using var editor = new screenzap.ImageDocumentEditor();
                using var image = EditorFixture.Canvas(160, 120);
                editor.LoadImage(image);
                var presenter = (IClipboardDocumentPresenter)editor;
                Assert.True(presenter.TryExecute(EditorCommandId.FreeRotateTool));
                var center = editor.TestImagePixelToClient(new Point(80, 60));
                var start = new Point(center.X, center.Y - 60);
                var end = new Point(center.X + 30, center.Y - 60);
                editor.SurfacePointer(0, start, MouseButtons.Left);
                editor.SurfacePointer(1, end, MouseButtons.Left);
                Assert.InRange(editor.SurfaceAngleValue, 26.5f, 26.6f);

                editor.SurfaceModifiers(Keys.Shift);
                editor.SurfacePointer(1, end, MouseButtons.Left);
                Assert.Equal(30f, editor.SurfaceAngleValue);
                editor.SurfaceModifiers(Keys.None);
                editor.SurfacePointer(1, end, MouseButtons.Left);
                editor.SurfacePointer(2, end, MouseButtons.Left);
                Assert.InRange(editor.SurfaceAngleValue, 26.5f, 26.6f);
            });
        }

        [Fact]
        public void Escape_CancelsWithoutModifyingImage()
        {
            StaTest.Run(() =>
            {
                using var editor = EditorFixture.WithCanvas(80, 40, g => g.FillRectangle(Brushes.Red, 5, 5, 10, 10));
                using var before = editor.CloneBaseBitmapForTests()!;
                Assert.True(editor.ActivateFreeRotateTool());
                var center = editor.TestImagePixelToClient(new Point(40, 20));
                editor.SurfacePointer(0, new Point(center.X, center.Y - 30), MouseButtons.Left);
                editor.SurfacePointer(1, new Point(center.X + 30, center.Y - 30), MouseButtons.Left);
                Assert.Equal(45f, editor.SurfaceAngleValue);
                Assert.True(editor.SurfaceKey(Keys.Escape));

                Assert.False(editor.TestIsFreeRotateToolActive);
                using var after = editor.CloneBaseBitmapForTests()!;
                AssertPixelsEqual(before, after);
                Assert.False(((IClipboardDocumentPresenter)editor).CanExecute(EditorCommandId.Undo));
            });
        }

        [Fact]
        public void DragInsideViewport_RotatesWhenHandleIsOffscreen()
        {
            StaTest.Run(() =>
            {
                using var editor = EditorFixture.WithCanvas(320, 240, viewportSize: new Size(320, 240));
                editor.SurfaceSetZoom(2m);
                editor.ActivateFreeRotateTool();
                var handle = editor.TestImagePixelToClient(editor.TestFreeRotateHandleImagePoint);
                Assert.False(new Rectangle(Point.Empty, editor.SurfaceViewportSize).Contains(handle));
                var center = editor.TestImagePixelToClient(new Point(160, 120));
                editor.SurfacePointer(0, new Point(center.X, center.Y - 60), MouseButtons.Left);
                var end = new Point(center.X + 60, center.Y - 60);
                editor.SurfacePointer(1, end, MouseButtons.Left);
                editor.SurfacePointer(2, end, MouseButtons.Left);
                Assert.Equal(45f, editor.SurfaceAngleValue, 2);
            });
        }

        [Theory]
        [InlineData(120)]
        [InlineData(-120)]
        public void Apply_ObtuseAngle_MatchesPreviewAndPreservesCornerColorsAndAlpha(int angle)
        {
            StaTest.Run(() =>
            {
                var translucent = Color.FromArgb(128, 0, 0, 255);
                using var editor = EditorFixture.WithCanvas(80, 40, g =>
                {
                    g.FillRectangle(Brushes.Red, 5, 5, 10, 10);
                    g.FillRectangle(Brushes.Lime, 65, 5, 10, 10);
                    g.FillRectangle(Brushes.Orange, 5, 25, 10, 10);
                    g.CompositingMode = CompositingMode.SourceCopy;
                    using var brush = new SolidBrush(translucent);
                    g.FillRectangle(brush, 65, 25, 10, 10);
                });
                using var before = editor.CloneBaseBitmapForTests()!;
                Assert.True(editor.ActivateFreeRotateTool());
                editor.SurfaceAngle(angle);
                using var preview = Render(editor);
                var center = editor.TestImagePixelToClient(new Point(40, 20));

                // These offsets are the centers of the four marks after a clockwise or
                // counterclockwise 120° turn. They sit away from interpolation at the edges.
                var marks = angle > 0
                    ? new[] { new Point(24, -21), new Point(-6, 31), new Point(6, -31), new Point(-24, 21) }
                    : new[] { new Point(6, 31), new Point(-24, -21), new Point(24, 21), new Point(-6, -31) };
                Color[] colors = { Color.Red, Color.Lime, Color.Orange, translucent };
                for (int i = 0; i < 3; i++)
                    Assert.Equal(colors[i].ToArgb(), preview.GetPixel(center.X + marks[i].X, center.Y + marks[i].Y).ToArgb());

                Assert.True(editor.SurfaceKey(Keys.Enter));
                Assert.False(editor.TestIsFreeRotateToolActive);
                using var rotated = editor.CloneBaseBitmapForTests()!;
                Assert.Equal(new Size(75, 90), rotated.Size);
                for (int i = 0; i < marks.Length; i++)
                    Assert.Equal(colors[i].ToArgb(), rotated.GetPixel(37 + marks[i].X, 45 + marks[i].Y).ToArgb());

                Assert.True(editor.SurfaceKey(Keys.Control | Keys.Z));
                using var undone = editor.CloneBaseBitmapForTests()!;
                AssertPixelsEqual(before, undone);
                Assert.True(editor.SurfaceKey(Keys.Control | Keys.Shift | Keys.Z));
                using var redone = editor.CloneBaseBitmapForTests()!;
                AssertPixelsEqual(rotated, redone);
            });
        }

        [Fact]
        public void Apply_SelectionMovesMarkedPixelsAndMatchesPreviewInsideMarquee()
        {
            StaTest.Run(() =>
            {
                var selection = new Rectangle(12, 12, 40, 40);
                using var editor = EditorFixture.WithCanvas(64, 64, g =>
                {
                    g.FillRectangle(Brushes.Red, selection);
                    g.FillRectangle(Brushes.Lime, 28, 16, 8, 8);
                    g.FillRectangle(Brushes.Gold, 54, 30, 5, 5);
                });
                using var original = editor.CloneBaseBitmapForTests()!;
                editor.SetSelectionForDiagnostics(selection);
                editor.ActivateFreeRotateTool();
                editor.SurfaceAngle(45);
                using var preview = Render(editor);
                var samples = new[] { (new Point(15, 15), Color.Red), (new Point(40, 23), Color.Lime), (new Point(31, 20), Color.Red), (new Point(56, 32), Color.Gold) };
                foreach (var (pixel, expected) in samples)
                {
                    var client = editor.TestImagePixelToClient(pixel);
                    Assert.Equal(expected.ToArgb(), preview.GetPixel(client.X, client.Y).ToArgb());
                }
                editor.SurfaceApplyTool(true);
                using var result = editor.CloneBaseBitmapForTests()!;
                Assert.Equal(original.Size, result.Size);
                foreach (var (pixel, expected) in samples)
                    Assert.Equal(expected.ToArgb(), result.GetPixel(pixel.X, pixel.Y).ToArgb());
                for (int y = 0; y < original.Height; y++)
                    for (int x = 0; x < original.Width; x++)
                        if (!selection.Contains(x, y))
                            Assert.Equal(original.GetPixel(x, y), result.GetPixel(x, y));
                Assert.True(editor.SurfaceKey(Keys.Control | Keys.Z));
                using var undone = editor.CloneBaseBitmapForTests()!;
                AssertPixelsEqual(original, undone);
            });
        }

        private static Bitmap Render(screenzap.ImageDocumentEditor editor)
        {
            var size = editor.SurfaceViewportSize;
            var bitmap = new Bitmap(size.Width, size.Height);
            using var graphics = Graphics.FromImage(bitmap);
            editor.RenderSurface(graphics);
            return bitmap;
        }

        private static void AssertPixelsEqual(Bitmap expected, Bitmap actual)
        {
            Assert.Equal(expected.Size, actual.Size);
            for (int y = 0; y < expected.Height; y++)
                for (int x = 0; x < expected.Width; x++)
                    Assert.Equal(expected.GetPixel(x, y), actual.GetPixel(x, y));
        }

        [Theory]
        [InlineData(90, RotateFlipType.Rotate90FlipNone)]
        [InlineData(-90, RotateFlipType.Rotate270FlipNone)]
        [InlineData(180, RotateFlipType.Rotate180FlipNone)]
        public void Apply_RightAngle_PreservesEveryEdgePixel(int angle, RotateFlipType expectedRotation)
        {
            StaTest.Run(() =>
            {
                using var editor = EditorFixture.WithCanvas(8, 5, g => g.FillRectangle(Brushes.Red, 0, 0, 1, 3));
                using var expected = editor.CloneBaseBitmapForTests()!;
                expected.RotateFlip(expectedRotation);
                editor.TestApplyFreeRotateAngle(angle);
                using var actual = editor.CloneBaseBitmapForTests()!;
                Assert.Equal(expected.Size, actual.Size);
                for (int y = 0; y < expected.Height; y++)
                    for (int x = 0; x < expected.Width; x++)
                        Assert.Equal(expected.GetPixel(x, y), actual.GetPixel(x, y));
            });
        }

        [Fact]
        public void ActivateFreeRotateTool_DeactivatesOtherActiveTool()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                editor.TestToggleArrowTool();
                Assert.Equal(screenzap.DrawingTool.Arrow, editor.TestActiveDrawingTool);

                Assert.True(((IClipboardDocumentPresenter)editor).TryExecute(EditorCommandId.FreeRotateTool));

                Assert.True(editor.TestIsFreeRotateToolActive);
                Assert.Equal(screenzap.DrawingTool.None, editor.TestActiveDrawingTool);
            });
        }
    }
}
