using System.Drawing;
using screenzap;
using screenzap.Components.Shared;
using Xunit;

namespace Screenzap.ViewportTests
{
    /// <summary>
    /// The Tools/View menu items route through IClipboardDocumentPresenter.TryExecute/CanExecute
    /// (the same path the host's ExecuteCommand uses), so verify the editor honors the tool commands.
    /// </summary>
    public class ToolMenuCommandTests
    {
        private static ImageDocumentEditor EditorWithImage(int w = 80, int h = 60)
        {
            var editor = EditorFixture.WithCanvas(w, h);
            return editor;
        }

        [Fact]
        public void ToolCommands_AreDisabledWithoutImage_EnabledWithImage()
        {
            StaTest.Run(() =>
            {
                using var empty = new ImageDocumentEditor();
                var emptyPresenter = (IClipboardDocumentPresenter)empty;
                Assert.False(emptyPresenter.CanExecute(EditorCommandId.CropTool));
                Assert.False(emptyPresenter.CanExecute(EditorCommandId.FreeRotateTool));

                using var editor = EditorWithImage();
                var presenter = (IClipboardDocumentPresenter)editor;
                Assert.False(presenter.CanExecute(EditorCommandId.CropTool));
                editor.TestFireMouseDownAtImagePixel(new Point(10, 10), System.Windows.Forms.MouseButtons.Left);
                editor.TestFireMouseUpAtImagePixel(new Point(50, 40), System.Windows.Forms.MouseButtons.Left);
                Assert.True(presenter.CanExecute(EditorCommandId.CropTool));
                Assert.True(presenter.CanExecute(EditorCommandId.CensorTool));
                Assert.True(presenter.CanExecute(EditorCommandId.ColorCorrect));
                Assert.True(presenter.CanExecute(EditorCommandId.ToggleTransparencyGrid));
            });
        }

        [Fact]
        public void ArrowToolCommand_ActivatesArrowDrawingTool()
        {
            StaTest.Run(() =>
            {
                using var editor = EditorWithImage();
                var presenter = (IClipboardDocumentPresenter)editor;

                Assert.True(presenter.TryExecute(EditorCommandId.ArrowTool));
                Assert.Equal(DrawingTool.Arrow, editor.TestActiveDrawingTool);
            });
        }

        [Fact]
        public void FreeRotateToolCommand_ActivatesFreeRotate()
        {
            StaTest.Run(() =>
            {
                using var editor = EditorWithImage();
                var presenter = (IClipboardDocumentPresenter)editor;

                Assert.True(presenter.TryExecute(EditorCommandId.FreeRotateTool));
                Assert.True(editor.TestIsFreeRotateToolActive);
            });
        }

        [Fact]
        public void ToggleTransparencyGridCommand_FlipsAlphaView()
        {
            StaTest.Run(() =>
            {
                using var editor = EditorWithImage();
                var presenter = (IClipboardDocumentPresenter)editor;
                Assert.True(editor.TestAlphaViewEnabled);

                Assert.True(presenter.TryExecute(EditorCommandId.ToggleTransparencyGrid));
                Assert.False(editor.TestAlphaViewEnabled);
            });
        }

        [Fact]
        [Trait("Suite", "Core")]
        public void RotateRightCommand_RotatesImage90()
        {
            StaTest.Run(() =>
            {
                using var editor = EditorFixture.WithCanvas(80, 60, g => g.FillRectangle(Brushes.Red, 0, 0, 11, 7));
                var presenter = (IClipboardDocumentPresenter)editor;

                Assert.True(presenter.TryExecute(EditorCommandId.RotateRight));

                using var after = editor.CloneBaseBitmapForTests()!;
                Assert.Equal(new Size(60, 80), after.Size);
                for (int y = 0; y < after.Height; y++)
                    for (int x = 0; x < after.Width; x++)
                        Assert.Equal((x >= 53 && y < 11 ? Color.Red : Color.White).ToArgb(), after.GetPixel(x, y).ToArgb());
            });
        }
    }
}
