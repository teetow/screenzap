using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using TextDetection;
using Xunit;

namespace Screenzap.ViewportTests
{
    /// <summary>
    /// Tool-mode hardening: object-click vs tool-icon activation must leave the editor in a
    /// consistent mode, plain click must replace the WHOLE selection (shapes + texts), and
    /// modal tools (straighten, censor) must own the keyboard while engaged. Each test drives
    /// the real input pipeline (TestFireMouse*/TestFireKeyDown).
    /// </summary>
    public class ToolModeRegressionTests
    {
        /// <summary>160×120 white canvas, no annotations.</summary>
        private static screenzap.ImageDocumentEditor PrepareEditor() => EditorFixture.WithCanvas(160, 120);

        /// <summary>Draw a rect (15,15)-(55,45) through the pipeline, then exit the tool.</summary>
        private static void DrawRectInMoveMode(screenzap.ImageDocumentEditor editor)
        {
            editor.TestToggleRectTool();
            editor.TestFireMouseDownAtImagePixel(new Point(15, 15), MouseButtons.Left);
            editor.TestFireMouseMoveAtImagePixel(new Point(55, 45), MouseButtons.Left);
            editor.TestFireMouseUpAtImagePixel(new Point(55, 45), MouseButtons.Left);
            editor.TestDeactivateDrawingTool();
        }

        private static void ClickAtImagePixel(screenzap.ImageDocumentEditor editor, Point p)
        {
            editor.TestFireMouseDownAtImagePixel(p, MouseButtons.Left);
            editor.TestFireMouseUpAtImagePixel(p, MouseButtons.Left);
        }

        // Text sits well away from the rect; the click target is a few px inside its origin.
        private static readonly Point TextPosition = new Point(20, 90);
        private static readonly Point TextClickPoint = new Point(24, 94);

        [Fact]
        public void ClickText_WithDrawingToolActive_DropsToolAndSelectsText()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                editor.TestAddTextAnnotation(TextPosition, "Note");

                editor.TestToggleArrowTool();
                Assert.Equal(screenzap.DrawingTool.Arrow, editor.TestActiveDrawingTool);

                ClickAtImagePixel(editor, TextClickPoint);

                // Same rule as clicking a shape: object selection wins, the tool drops.
                Assert.Equal(1, editor.TestSelectedTextCount);
                Assert.Equal(screenzap.DrawingTool.None, editor.TestActiveDrawingTool);

                // A follow-up canvas click must NOT draw an arrow.
                ClickAtImagePixel(editor, new Point(140, 20));
                Assert.Equal(0, editor.TestAnnotationShapeCount);
            });
        }

        [Fact]
        public void PlainClickShape_ClearsTextSelection()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                DrawRectInMoveMode(editor);
                editor.TestAddTextAnnotation(TextPosition, "Note");

                ClickAtImagePixel(editor, TextClickPoint);
                Assert.Equal(1, editor.TestSelectedTextCount);

                // Plain click on the rect replaces the whole selection.
                ClickAtImagePixel(editor, new Point(35, 30));
                Assert.Equal(1, editor.TestSelectedShapeCount);
                Assert.Equal(0, editor.TestSelectedTextCount);
            });
        }

        [Fact]
        public void PlainClickText_ClearsShapeSelection()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                DrawRectInMoveMode(editor);
                editor.TestAddTextAnnotation(TextPosition, "Note");

                ClickAtImagePixel(editor, new Point(35, 30));
                Assert.Equal(1, editor.TestSelectedShapeCount);

                ClickAtImagePixel(editor, TextClickPoint);
                Assert.Equal(1, editor.TestSelectedTextCount);
                Assert.Equal(0, editor.TestSelectedShapeCount);
            });
        }

        [Fact]
        public void ShiftClick_AcrossTypes_StillBuildsMixedSelection()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                DrawRectInMoveMode(editor);
                editor.TestAddTextAnnotation(TextPosition, "Note");

                ClickAtImagePixel(editor, new Point(35, 30));
                editor.TestShiftClickAtImagePixel(TextClickPoint);

                Assert.Equal(1, editor.TestSelectedShapeCount);
                Assert.Equal(1, editor.TestSelectedTextCount);
            });
        }

        [Fact]
        public void DragShape_AfterPlainClick_DoesNotMoveStaleSelectedText()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                DrawRectInMoveMode(editor);
                editor.TestAddTextAnnotation(TextPosition, "Note");

                // Select the text, then plain-click + drag the rect by (+8, +5).
                ClickAtImagePixel(editor, TextClickPoint);
                editor.TestFireMouseDownAtImagePixel(new Point(35, 30), MouseButtons.Left);
                editor.TestFireMouseMoveAtImagePixel(new Point(43, 35), MouseButtons.Left);
                editor.TestFireMouseUpAtImagePixel(new Point(43, 35), MouseButtons.Left);

                // The text must not have ridden along with the drag.
                Assert.Equal(1, editor.TestTextAnnotationCount);
                Assert.Contains($"pos={TextPosition}", editor.TestDescribeTextAnnotations());
            });
        }

        [Fact]
        public void ActivateStraightenTool_WhenAlreadyActive_PreservesCorners()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();

                editor.TestFireKeyDown(Keys.Control | Keys.L);
                Assert.True(editor.TestIsStraightenToolActive);

                // Draw a rectangle.
                editor.TestFireMouseDownAtImagePixel(new Point(10, 10), MouseButtons.Left);
                editor.TestFireMouseMoveAtImagePixel(new Point(100, 80), MouseButtons.Left);
                editor.TestFireMouseUpAtImagePixel(new Point(100, 80), MouseButtons.Left);
                Assert.Equal(new[] { new Point(10, 10), new Point(100, 10), new Point(100, 80), new Point(10, 80) }, editor.TestStraightenCorners);

                // Programmatic re-activation must be idempotent — no corner reset.
                Assert.True(editor.ActivateStraightenTool());
                Assert.True(editor.TestIsStraightenToolActive);
                Assert.Equal(new[] { new Point(10, 10), new Point(100, 10), new Point(100, 80), new Point(10, 80) }, editor.TestStraightenCorners);

                // Escape exits the mode and unchecks the rail button.
                editor.TestFireKeyDown(Keys.Escape);
                Assert.False(editor.TestIsStraightenToolActive);
                Assert.False(editor.TestStraightenButtonChecked);
            });
        }

        [Fact]
        public void TextDetection_CoversInkOnSeparateLinesAndLeavesBlankSpaceAlone()
        {
            using var fixture = EditorFixture.Canvas(640, 240);
            var upperLine = new Rectangle(24, 24, 240, 60);
            var lowerLine = new Rectangle(244, 140, 300, 60);
            using (var g = Graphics.FromImage(fixture))
            using (var font = new Font("Segoe UI", 32, FontStyle.Regular, GraphicsUnit.Pixel))
            {
                g.DrawString("ORDER TOTAL", font, Brushes.Black, upperLine.Location);
                g.DrawString("ACCOUNT NUMBER", font, Brushes.Black, lowerLine.Location);
            }

            var regions = TextRegionDetector.FindTextRegions(fixture);
            Assert.All(regions, region => Assert.True(new Rectangle(Point.Empty, fixture.Size).Contains(region)));
            Assert.DoesNotContain(regions, region => region.IntersectsWith(new Rectangle(0, 96, fixture.Width, 30)));
            foreach (var line in new[] { upperLine, lowerLine })
            {
                int ink = 0;
                int detectedInk = 0;
                for (int y = line.Top; y < line.Bottom; y++)
                    for (int x = line.Left; x < line.Right; x++)
                    {
                        if (fixture.GetPixel(x, y).R >= 64)
                            continue;
                        ink++;
                        if (regions.Any(region => region.Contains(x, y)))
                            detectedInk++;
                    }
                Assert.True(ink > 500, $"Fixture needs visible text on the line at y={line.Y}.");
                Assert.True(detectedInk >= ink * 0.95,
                    $"Detected {detectedInk}/{ink} ink pixels on the line at y={line.Y}. Regions: {string.Join(", ", regions)}");
            }
        }

        [Fact]
        [Trait("Suite", "Core")]
        public void CensorSelectedRegion_ExportsOnlyItsChangedPixelsAndUndoRestoresOriginal()
        {
            StaTest.Run(() =>
            {
                var selected = new Rectangle(2, 3, 8, 6);
                var other = new Rectangle(14, 3, 8, 6);
                using var editor = EditorFixture.WithCanvas(24, 12, g =>
                {
                    foreach (var region in new[] { selected, other })
                        for (int x = region.Left; x < region.Right; x += 2)
                            g.FillRectangle(Brushes.Black, x, region.Top, 1, region.Height);
                });
                using var original = editor.CloneBaseBitmapForTests()!;
                editor.TestEnterCensorModeWithRegions(selected, other);
                // Full horizontal smear averages each row of four black and four white pixels.
                editor.SurfaceCensorSettings(direction: 0, iterations: 1, smear: 100);
                var click = editor.TestImagePixelToClient(new Point(4, 5));
                editor.SurfacePointer(0, click, MouseButtons.Left);
                editor.SurfacePointer(2, click, MouseButtons.Left);
                Assert.True(editor.SurfaceKey(Keys.Enter));

                string path = Path.Combine(Path.GetTempPath(), $"screenzap-censor-{Guid.NewGuid():N}.png");
                try
                {
                    Assert.True(editor.SurfaceSaveAs(path));
                    using var exported = new Bitmap(path);
                    Assert.Equal(original.Size, exported.Size);
                    Assert.True(editor.SurfaceKey(Keys.Control | Keys.Z));
                    using var undone = editor.CloneBaseBitmapForTests()!;
                    for (int y = 0; y < original.Height; y++)
                        for (int x = 0; x < original.Width; x++)
                        {
                            var before = original.GetPixel(x, y);
                            var expected = selected.Contains(x, y) ? Color.FromArgb(127, 127, 127) : before;
                            Assert.Equal(expected.ToArgb(), exported.GetPixel(x, y).ToArgb());
                            Assert.Equal(before, undone.GetPixel(x, y));
                        }
                }
                finally
                {
                    File.Delete(path);
                }
            });
        }

        [Fact]
        public void CtrlA_InCensorMode_SelectsAllRegions()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                editor.TestEnterCensorModeWithRegions(
                    new Rectangle(10, 10, 40, 12),
                    new Rectangle(60, 40, 50, 14));
                Assert.Equal(0, editor.TestSelectedCensorRegionCount);

                editor.TestFireKeyDown(Keys.Control | Keys.A);

                Assert.Equal(2, editor.TestSelectedCensorRegionCount);

                // Escape cancels the mode and unchecks the rail button.
                editor.TestFireKeyDown(Keys.Escape);
                Assert.False(editor.TestIsCensorToolActive);
                Assert.False(editor.TestCensorButtonChecked);
            });
        }

        [Fact]
        public void ArmedTool_DragAcrossExistingShape_DrawsNewShape()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                DrawRectInMoveMode(editor);
                Assert.Equal(1, editor.TestAnnotationShapeCount);

                // Gesture rule: with a tool armed, a DRAG starting inside an existing
                // shape's bounds draws a new shape instead of selecting the old one.
                editor.TestToggleArrowTool();
                editor.TestFireMouseDownAtImagePixel(new Point(35, 30), MouseButtons.Left);
                editor.TestFireMouseMoveAtImagePixel(new Point(50, 42), MouseButtons.Left);
                editor.TestFireMouseUpAtImagePixel(new Point(50, 42), MouseButtons.Left);

                Assert.Equal(2, editor.TestAnnotationShapeCount);
                Assert.Equal(screenzap.DrawingTool.Arrow, editor.TestActiveDrawingTool);
            });
        }

        [Fact]
        public void ArrowTool_ClickEmptyCanvas_DropsTool_DrawsNothing()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();

                editor.TestToggleArrowTool();
                ClickAtImagePixel(editor, new Point(100, 10));

                Assert.Equal(0, editor.TestAnnotationShapeCount);
                Assert.Equal(screenzap.DrawingTool.None, editor.TestActiveDrawingTool);
                Assert.Equal(0, editor.TestSelectedShapeCount);
            });
        }

        [Fact]
        public void EscapeLadder_StepsOneLevelPerPress()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();

                // Draw a rect; the tool stays armed and the new shape is selected.
                editor.TestToggleRectTool();
                editor.TestFireMouseDownAtImagePixel(new Point(15, 15), MouseButtons.Left);
                editor.TestFireMouseMoveAtImagePixel(new Point(55, 45), MouseButtons.Left);
                editor.TestFireMouseUpAtImagePixel(new Point(55, 45), MouseButtons.Left);
                Assert.Equal(1, editor.TestSelectedShapeCount);
                Assert.Equal(screenzap.DrawingTool.Rectangle, editor.TestActiveDrawingTool);

                // Esc #1: drop the tool → Move mode. Leaving a MODE outranks dropping a
                // selection, so the shape you just drew survives and is now handle-draggable.
                editor.TestFireKeyDown(Keys.Escape);
                Assert.Equal(screenzap.DrawingTool.None, editor.TestActiveDrawingTool);
                Assert.True(editor.TestMoveButtonChecked);
                Assert.Equal(1, editor.TestSelectedShapeCount);

                // Esc #2: clear the selection.
                editor.TestFireKeyDown(Keys.Escape);
                Assert.Equal(0, editor.TestSelectedShapeCount);
            });
        }

        [Fact]
        public void EscapeLadder_MixedSelection_ClearsBothTypesInOneStep()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                DrawRectInMoveMode(editor);
                editor.TestAddTextAnnotation(TextPosition, "Note");

                ClickAtImagePixel(editor, new Point(35, 30));
                editor.TestShiftClickAtImagePixel(TextClickPoint);
                Assert.Equal(1, editor.TestSelectedShapeCount);
                Assert.Equal(1, editor.TestSelectedTextCount);

                // Selection is ONE ladder level: a single Esc clears both types.
                editor.TestFireKeyDown(Keys.Escape);
                Assert.Equal(0, editor.TestSelectedShapeCount);
                Assert.Equal(0, editor.TestSelectedTextCount);
            });
        }

        [Fact]
        public void BeginDraw_WithTextSelected_ClearsTextSelection()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                editor.TestAddTextAnnotation(TextPosition, "Note");
                ClickAtImagePixel(editor, TextClickPoint);
                Assert.Equal(1, editor.TestSelectedTextCount);

                // Draw a rect with the text still selected; the draft must not adopt the
                // text into its selection (a later drag would move it).
                editor.TestToggleRectTool();
                editor.TestFireMouseDownAtImagePixel(new Point(15, 15), MouseButtons.Left);
                editor.TestFireMouseMoveAtImagePixel(new Point(55, 45), MouseButtons.Left);
                editor.TestFireMouseUpAtImagePixel(new Point(55, 45), MouseButtons.Left);

                Assert.Equal(0, editor.TestSelectedTextCount);
                Assert.Contains($"pos={TextPosition}", editor.TestDescribeTextAnnotations());
            });
        }

        [Fact]
        public void Delete_DuringStraightenMode_DoesNotDeleteSelectedText()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                editor.TestAddTextAnnotation(TextPosition, "Note");
                ClickAtImagePixel(editor, TextClickPoint);
                Assert.Equal(1, editor.TestSelectedTextCount);

                editor.TestFireKeyDown(Keys.Control | Keys.L);
                Assert.True(editor.TestIsStraightenToolActive);

                // The modal tool owns the keyboard: Delete must not reach the text
                // selection sitting underneath the overlay.
                editor.TestFireKeyDown(Keys.Delete);
                Assert.Equal(1, editor.TestTextAnnotationCount);
            });
        }
    }
}
