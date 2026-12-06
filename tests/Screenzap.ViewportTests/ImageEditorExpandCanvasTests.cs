using System;
using System.Drawing;
using System.Windows.Forms;
using screenzap.Components.Shared;
using Xunit;

namespace Screenzap.ViewportTests
{
    public class ImageEditorExpandCanvasTests
    {
        // Mirrors ImageDocumentEditor.ExpandCanvasPaddingPixels.
        private const int Padding = 8;

        [Fact]
        public void FitImageToCanvas_LeavesRoomForGripsOnEverySide()
        {
            StaTest.Run(() =>
            {
                var viewportSize = new Size(200, 160);
                using var editor = EditorFixture.WithCanvas(400, 320, viewportSize: viewportSize);

                editor.FitImageToCanvas();

                var bounds = editor.ViewportDiagnostics.ImageClientRectangle;
                Assert.True(bounds.Left > 5 && bounds.Top > 5);
                Assert.True(bounds.Right < viewportSize.Width - 5 && bounds.Bottom < viewportSize.Height - 5);
            });
        }

        [Theory]
        [InlineData(-1, -1, "SizeNorthwestSoutheast")]
        [InlineData(0, -1, "SizeNorthSouth")]
        [InlineData(1, -1, "SizeNortheastSouthwest")]
        [InlineData(-1, 0, "SizeWestEast")]
        [InlineData(1, 0, "SizeWestEast")]
        [InlineData(-1, 1, "SizeNortheastSouthwest")]
        [InlineData(0, 1, "SizeNorthSouth")]
        [InlineData(1, 1, "SizeNorthwestSoutheast")]
        public void DragCanvasGrip_ExtendsNearestEdgePixels_AndKeepsContentInPlace(int horizontal, int vertical, string cursor)
        {
            StaTest.Run(() =>
            {
                using var editor = EditorFixture.WithCanvas(24, 20, graphics =>
                {
                    graphics.FillRectangle(Brushes.Red, 0, 0, 12, 10);
                    graphics.FillRectangle(Brushes.Green, 12, 0, 12, 10);
                    graphics.FillRectangle(Brushes.Blue, 0, 10, 12, 10);
                }, viewportSize: new Size(200, 160));
                editor.SurfaceSetZoom(2m);
                editor.SetSelectionForDiagnostics(new Rectangle(7, 7, 10, 6));
                var selectionBefore = editor.SelectionDiagnostics.Selection;
                var contentPosition = editor.TestImagePixelToClient(Point.Empty);
                using var before = editor.CloneBaseBitmapForTests()!;
                var edge = editor.TestImagePixelToClient(new Point((horizontal + 1) * 12, (vertical + 1) * 10));
                var grab = new Point(edge.X + horizontal * 2, edge.Y + vertical * 2);
                var drop = new Point(grab.X + horizontal * 16, grab.Y + vertical * 12);

                editor.SurfacePointer(1, grab, MouseButtons.None);
                Assert.Equal(cursor, editor.SurfaceCursor);
                editor.SurfacePointer(0, grab, MouseButtons.Left);
                editor.SurfacePointer(1, drop, MouseButtons.Left);
                Assert.Equal(before.Size, editor.SurfaceImageSize);
                editor.SurfacePointer(2, drop, MouseButtons.Left);

                int left = horizontal < 0 ? 8 : 0;
                int top = vertical < 0 ? 6 : 0;
                var expectedSize = new Size(24 + Math.Abs(horizontal) * 8, 20 + Math.Abs(vertical) * 6);
                Assert.Equal(expectedSize, editor.SurfaceImageSize);
                Assert.Equal(contentPosition, editor.TestImagePixelToClient(new Point(left, top)));
                selectionBefore.Offset(left, top);
                Assert.Equal(selectionBefore, editor.SelectionDiagnostics.Selection);
                using var after = editor.CloneBaseBitmapForTests()!;
                for (int y = 0; y < after.Height; y++)
                {
                    for (int x = 0; x < after.Width; x++)
                    {
                        var expected = before.GetPixel(Math.Clamp(x - left, 0, before.Width - 1), Math.Clamp(y - top, 0, before.Height - 1));
                        Assert.Equal(expected.ToArgb(), after.GetPixel(x, y).ToArgb());
                    }
                }

                var presenter = (IClipboardDocumentPresenter)editor;
                Assert.True(presenter.TryExecute(EditorCommandId.Undo));
                Assert.Equal(before.Size, editor.SurfaceImageSize);
                Assert.True(presenter.TryExecute(EditorCommandId.Redo));
                Assert.Equal(expectedSize, editor.SurfaceImageSize);
            });
        }

        [Theory]
        [InlineData(8, 6, false, false, 8, 6, 32, 14)]
        [InlineData(8, -6, false, false, 8, -6, 32, 26)]
        [InlineData(8, 2, true, false, 8, 4, 32, 16)]
        [InlineData(8, 3, false, true, 8, 3, 24, 14)]
        [InlineData(8, 2, true, true, 8, 4, 24, 12)]
        [InlineData(100, 100, false, false, 39, 19, 1, 1)]
        public void DragCornerInward_CropsPixelsAndSupportsMixedDirectionsAndModifiers(
            int dx, int dy, bool shift, bool alt, int left, int top, int width, int height)
        {
            StaTest.Run(() =>
            {
                using var editor = EditorFixture.WithCanvas(40, 20, graphics =>
                {
                    graphics.FillRectangle(Brushes.Red, 0, 0, 14, 8);
                    graphics.FillRectangle(Brushes.Green, 14, 0, 26, 8);
                    graphics.FillRectangle(Brushes.Blue, 0, 8, 14, 12);
                }, viewportSize: new Size(200, 160));
                using var before = editor.CloneBaseBitmapForTests()!;
                var grab = editor.TestImagePixelToClient(Point.Empty);
                var drop = new Point(grab.X + dx, grab.Y + dy);
                editor.TestSetShiftHeld(shift);
                editor.TestSetAltHeld(alt);
                editor.SurfacePointer(0, grab, MouseButtons.Left);
                editor.SurfacePointer(1, drop, MouseButtons.Left);
                Assert.Equal(before.Size, editor.SurfaceImageSize);
                editor.SurfacePointer(2, drop, MouseButtons.Left);

                Assert.Equal(new Size(width, height), editor.SurfaceImageSize);
                Assert.Equal(new Point(grab.X + left, grab.Y + top), editor.TestImagePixelToClient(Point.Empty));
                using var after = editor.CloneBaseBitmapForTests()!;
                for (int y = 0; y < after.Height; y++)
                {
                    for (int x = 0; x < after.Width; x++)
                    {
                        var expected = before.GetPixel(Math.Clamp(x + left, 0, before.Width - 1), Math.Clamp(y + top, 0, before.Height - 1));
                        Assert.Equal(expected.ToArgb(), after.GetPixel(x, y).ToArgb());
                    }
                }

                var presenter = (IClipboardDocumentPresenter)editor;
                Assert.True(presenter.TryExecute(EditorCommandId.Undo));
                Assert.Equal(before.Size, editor.SurfaceImageSize);
                Assert.True(presenter.TryExecute(EditorCommandId.Redo));
                Assert.Equal(new Size(width, height), editor.SurfaceImageSize);
            });
        }

        [Fact]
        public void ShrinkCanvas_ClipsTheSelectionAndKeepsEditableOverlaysAtTheirOriginalPosition()
        {
            StaTest.Run(() =>
            {
                using var editor = EditorFixture.WithCanvas(100, 80);
                using var pasted = new Bitmap(10, 10);
                using (var graphics = Graphics.FromImage(pasted))
                    graphics.Clear(Color.Red);
                Assert.True(editor.SurfaceDropImage(pasted, editor.TestImagePixelToClient(new Point(20, 60))));
                var layerBefore = editor.GetImageLayerFrameForTests(0);
                var selectionBefore = new Rectangle(15, 10, 30, 20);
                editor.SetSelectionForDiagnostics(selectionBefore);
                editor.TestAddTextAnnotation(new Point(15, 45), "note");
                var grab = editor.TestImagePixelToClient(new Point(0, 25));
                var drop = new Point(grab.X + 25, grab.Y);

                editor.SurfacePointer(0, grab, MouseButtons.Left);
                editor.SurfacePointer(1, drop, MouseButtons.Left);
                editor.SurfacePointer(2, drop, MouseButtons.Left);

                Assert.Equal(new Size(75, 80), editor.SurfaceImageSize);
                Assert.Equal(new Rectangle(0, 10, 20, 20), editor.SelectionDiagnostics.Selection);
                Assert.Contains("pos={X=-10,Y=45}", editor.TestDescribeTextAnnotations());
                var expectedFrame = layerBefore;
                expectedFrame.Offset(-25, 0);
                Assert.Equal(expectedFrame, editor.GetImageLayerFrameForTests(0));
                using var composite = editor.BuildCompositeImageForTests();
                Assert.Equal(new Size(75, 80), composite.Size);

                Assert.True(((IClipboardDocumentPresenter)editor).TryExecute(EditorCommandId.Undo));
                Assert.Equal(layerBefore, editor.GetImageLayerFrameForTests(0));
                Assert.Equal(selectionBefore, editor.SelectionDiagnostics.Selection);
                Assert.Contains("pos={X=15,Y=45}", editor.TestDescribeTextAnnotations());
            });
        }

        [Fact]
        public void DragOverlappingGrip_ResizesSelectionBeforeCanvas()
        {
            StaTest.Run(() =>
            {
                using var editor = EditorFixture.WithCanvas(100, 60);
                editor.SetSelectionForDiagnostics(new Rectangle(0, 10, 40, 30));
                var edge = editor.TestImagePixelToClient(new Point(0, 25));
                var grab = new Point(edge.X - 2, edge.Y);
                var drop = new Point(edge.X + 12, edge.Y);

                editor.SurfacePointer(0, grab, MouseButtons.Left);
                editor.SurfacePointer(1, drop, MouseButtons.Left);
                editor.SurfacePointer(2, drop, MouseButtons.Left);

                Assert.Equal(new Size(100, 60), editor.SurfaceImageSize);
                Assert.Equal(new Rectangle(14, 10, 26, 30), editor.SelectionDiagnostics.Selection);
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CanceledDrag_LeavesTheCanvasAndHistoryUntouched(bool lostCapture)
        {
            StaTest.Run(() =>
            {
                using var editor = EditorFixture.WithCanvas(100, 60);
                var grab = editor.TestImagePixelToClient(new Point(100, 30));
                var drop = new Point(grab.X + 40, grab.Y);
                editor.SurfacePointer(0, grab, MouseButtons.Left);
                editor.SurfacePointer(1, drop, MouseButtons.Left);

                if (lostCapture)
                {
                    editor.SurfacePointerCaptureLost(drop, MouseButtons.Left);
                }
                else
                {
                    Assert.True(editor.SurfaceKey(Keys.Escape));
                    editor.SurfacePointer(2, drop, MouseButtons.Left);
                }

                Assert.Equal(new Size(100, 60), editor.SurfaceImageSize);
                Assert.False(((IClipboardDocumentPresenter)editor).TryExecute(EditorCommandId.Undo));
            });
        }

        [Fact]
        public void ExpandCanvas_RepositionsFloatingLayersAndText_ToMatchNewOrigin_AndUndoRestores()
        {
            StaTest.Run(() =>
            {
                using var editor = new screenzap.ImageDocumentEditor();
                using var source = new Bitmap(100, 60);
                editor.LoadImage(source);

                editor.TestAddTextAnnotation(new Point(50, 40), "hello");

                using var pasted = new Bitmap(10, 10);
                editor.SetInternalClipboardImageForDiagnostics(pasted);
                Assert.True(editor.PasteFromClipboardForDiagnostics());
                var originalLayerFrame = editor.GetImageLayerFrameForTests(0);

                var presenter = (IClipboardDocumentPresenter)editor;
                Assert.True(presenter.TryExecute(EditorCommandId.ExpandCanvas));

                // Canvas grew by Padding on every side; content shifts by (+Padding, +Padding) so it
                // stays pinned to the same pixels rather than jumping toward the old origin.
                Assert.Equal(new Size(100 + Padding * 2, 60 + Padding * 2), editor.ViewportDiagnostics.ImagePixelSize);
                Assert.Contains($"pos={{X={50 + Padding},Y={40 + Padding}}}", editor.TestDescribeTextAnnotations());

                var expandedLayerFrame = editor.GetImageLayerFrameForTests(0);
                Assert.Equal(originalLayerFrame.X + Padding, expandedLayerFrame.X);
                Assert.Equal(originalLayerFrame.Y + Padding, expandedLayerFrame.Y);

                Assert.True(presenter.TryExecute(EditorCommandId.Undo));
                Assert.Equal(new Size(100, 60), editor.ViewportDiagnostics.ImagePixelSize);
                Assert.Equal(originalLayerFrame, editor.GetImageLayerFrameForTests(0));
                Assert.Contains("pos={X=50,Y=40}", editor.TestDescribeTextAnnotations());

                Assert.True(presenter.TryExecute(EditorCommandId.Redo));
                var redoLayerFrame = editor.GetImageLayerFrameForTests(0);
                Assert.Equal(originalLayerFrame.X + Padding, redoLayerFrame.X);
                Assert.Equal(originalLayerFrame.Y + Padding, redoLayerFrame.Y);
            });
        }
    }
}
