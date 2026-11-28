using System.Drawing;
using System.Windows.Forms;
using Xunit;

namespace Screenzap.ViewportTests
{
    /// <summary>
    /// Cross-cutting tool/selection state: whatever sequence of tool changes, focus moves,
    /// edits and document loads the user goes through, selection must stay deselectable,
    /// the canvas must stay clickable, and nothing may be "selected" that is not on the canvas.
    /// </summary>
    public class ToolStateConsistencyTests
    {
        private static readonly Point TextPosition = new Point(20, 90);
        private static readonly Point TextClickPoint = new Point(24, 94);
        private static readonly Point EmptyPoint = new Point(140, 20);

        private static screenzap.ImageDocumentEditor PrepareEditor() => EditorFixture.WithCanvas(160, 120);

        private static void Click(screenzap.ImageDocumentEditor editor, Point p)
        {
            editor.TestFireMouseDownAtImagePixel(p, MouseButtons.Left);
            editor.TestFireMouseUpAtImagePixel(p, MouseButtons.Left);
        }

        private static void Drag(screenzap.ImageDocumentEditor editor, Point from, Point to)
        {
            editor.TestFireMouseDownAtImagePixel(from, MouseButtons.Left);
            editor.TestFireMouseMoveAtImagePixel(to, MouseButtons.Left);
            editor.TestFireMouseUpAtImagePixel(to, MouseButtons.Left);
        }

        private static void TypeNewText(screenzap.ImageDocumentEditor editor, Point at, string text)
        {
            editor.TestToggleTextTool();
            Click(editor, at);
            foreach (var ch in text)
            {
                editor.TestFireKeyPress(ch);
            }
        }

        // Selected in Move mode, then focus visits any other control (inspector, rail, history).
        [Fact]
        public void SelectedText_AfterCanvasLosesFocus_EmptyClickStillDeselects()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                editor.TestAddTextAnnotation(TextPosition, "Note");
                Click(editor, TextClickPoint);
                Assert.Equal(1, editor.TestSelectedTextCount);

                editor.SurfaceSuspendText();

                Click(editor, EmptyPoint);
                Assert.Equal(0, editor.TestSelectedTextCount);
            });
        }

        [Fact]
        public void SelectedText_AfterCanvasLosesFocus_MarqueeStillWorks()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                editor.TestAddTextAnnotation(TextPosition, "Note");
                Click(editor, TextClickPoint);
                editor.SurfaceSuspendText();

                Drag(editor, new Point(100, 10), new Point(150, 50));
                Assert.Equal(new Rectangle(100, 10, 50, 40), editor.SurfaceSelection);
            });
        }

        // The likely real-world path: type text, click the Move button on the rail (the rail
        // takes focus first, then the command runs), then try to click the text away.
        [Fact]
        public void TypedText_ThenMoveButton_EmptyClickDeselects()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                TypeNewText(editor, new Point(30, 30), "Hi");

                editor.SurfaceSuspendText();
                ((screenzap.Components.Shared.IClipboardDocumentPresenter)editor).TryExecute(screenzap.Components.Shared.EditorCommandId.SelectMoveTool);
                Assert.Equal(1, editor.TestSelectedTextCount);

                Click(editor, EmptyPoint);
                Assert.Equal(0, editor.TestSelectedTextCount);
                Assert.Equal(1, editor.TestTextAnnotationCount);
            });
        }

        // An empty text box is discarded when its edit session ends; it must leave the
        // selection with it instead of lingering as an invisible "selected" object.
        [Fact]
        public void EmptyText_Escaped_LeavesNoGhostSelection()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                editor.TestToggleTextTool();
                Click(editor, new Point(30, 30));
                Assert.Equal(1, editor.TestTextAnnotationCount);

                editor.TestFireKeyDown(Keys.Escape);
                Assert.Equal(0, editor.TestTextAnnotationCount);
                Assert.Equal(0, editor.TestSelectedTextCount);
            });
        }

        [Fact]
        public void EmptyText_ThenMoveButton_LeavesNoGhostSelection()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                editor.TestToggleTextTool();
                Click(editor, new Point(30, 30));

                editor.TestClickMoveToolButton();
                Assert.Equal(0, editor.TestTextAnnotationCount);
                Assert.Equal(0, editor.TestSelectedTextCount);
                Assert.Equal("None", editor.SurfaceInspectorKind);
            });
        }

        [Fact]
        public void EmptyText_ThenFocusLeaves_LeavesNoGhostSelection()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                editor.TestToggleTextTool();
                Click(editor, new Point(30, 30));

                editor.SurfaceSuspendText();
                editor.TestFireKeyDown(Keys.Escape); // leave the text tool
                Assert.Equal(0, editor.TestTextAnnotationCount);
                Assert.Equal(0, editor.TestSelectedTextCount);
            });
        }

        // Loading another image (history switch, clipboard reload) starts a new document: no
        // selection or tool from the old one may carry over.
        [Fact]
        public void LoadImage_DropsShapeSelection()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                editor.TestToggleRectTool();
                Drag(editor, new Point(15, 15), new Point(55, 45));
                Assert.Equal(1, editor.TestSelectedShapeCount);

                editor.LoadImage(new Bitmap(160, 120));
                Assert.Equal(0, editor.TestAnnotationShapeCount);
                Assert.Equal(0, editor.TestSelectedShapeCount);
            });
        }

        [Fact]
        public void LoadImage_DropsFreeRotateTool()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                Assert.True(editor.ActivateFreeRotateTool());

                editor.LoadImage(new Bitmap(160, 120));
                Assert.False(editor.TestIsFreeRotateToolActive);
            });
        }

        // ── pixel marquee ────────────────────────────────────────────────────

        [Fact]
        public void Escape_ClearsMarquee_AfterObjectSelection()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                editor.TestAddTextAnnotation(TextPosition, "Note");
                editor.TestFireKeyDown(Keys.Control | Keys.A);
                Assert.False(editor.SurfaceSelection.IsEmpty);
                editor.TestShiftClickAtImagePixel(TextClickPoint);
                Assert.Equal(1, editor.TestSelectedTextCount);

                // Objects first, then pixels: one level per press.
                editor.TestFireKeyDown(Keys.Escape);
                Assert.Equal(0, editor.TestSelectedTextCount);
                Assert.False(editor.SurfaceSelection.IsEmpty);

                editor.TestFireKeyDown(Keys.Escape);
                Assert.True(editor.SurfaceSelection.IsEmpty);
            });
        }

        [Fact]
        public void ClickInsideMarquee_Dismisses_DragInsideStillMoves()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                Drag(editor, new Point(20, 20), new Point(80, 70));
                var marquee = editor.SurfaceSelection;
                Assert.False(marquee.IsEmpty);

                Drag(editor, new Point(50, 45), new Point(70, 55));
                Assert.Equal(marquee.Size, editor.SurfaceSelection.Size);
                Assert.NotEqual(marquee.Location, editor.SurfaceSelection.Location);

                Click(editor, new Point(60, 55));
                Assert.True(editor.SurfaceSelection.IsEmpty);
            });
        }

        [Fact]
        public void FullCanvasMarquee_CanBeDismissedByClick()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                editor.TestFireKeyDown(Keys.Control | Keys.A);
                Assert.Equal(new Rectangle(0, 0, 160, 120), editor.SurfaceSelection);
                Click(editor, new Point(80, 60));
                Assert.True(editor.SurfaceSelection.IsEmpty);
            });
        }

        [Fact]
        public void LoadImage_DropsSuspendedTextSession()
        {
            StaTest.Run(() =>
            {
                using var editor = PrepareEditor();
                TypeNewText(editor, new Point(30, 30), "Hi");
                editor.SurfaceSuspendText();

                using var replacement = new Bitmap(160, 120);
                editor.LoadImage(replacement);
                editor.TestAddTextAnnotation(TextPosition, "Note");
                Click(editor, TextClickPoint);
                Assert.Equal("Note", Assert.Single(editor.TestTextAnnotations).Text);
                Assert.False(editor.SurfaceEditingText);
                Click(editor, EmptyPoint);
                Assert.Equal("Note", Assert.Single(editor.TestTextAnnotations).Text);
                Assert.False(editor.SurfaceEditingText);
                Assert.Equal(0, editor.TestSelectedTextCount);
            });
        }
    }
}
