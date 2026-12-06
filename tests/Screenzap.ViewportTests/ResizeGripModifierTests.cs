using System.Drawing;
using System.Windows.Forms;
using Xunit;

namespace Screenzap.ViewportTests
{
    public class ResizeGripModifierTests
    {
        [Theory]
        [InlineData("selection", 5)]
        [InlineData("layer", 5)]
        [InlineData("canvas", 7)]
        public void EdgeAndCornerGrips_ShareModifiers(string target, int gripOffset)
        {
            StaTest.Run(() =>
            {
                var scenarios = new[]
                {
                    (Corner: true, Shift: false, Alt: false, Bounds: new RectangleF(0, 0, 52, 24)),
                    (Corner: true, Shift: true, Alt: false, Bounds: new RectangleF(0, 0, 52, 26)),
                    (Corner: true, Shift: false, Alt: true, Bounds: new RectangleF(-12, -4, 64, 28)),
                    (Corner: true, Shift: true, Alt: true, Bounds: new RectangleF(-12, -6, 64, 32)),
                    (Corner: false, Shift: true, Alt: false, Bounds: new RectangleF(0, -3, 52, 26)),
                    (Corner: false, Shift: true, Alt: true, Bounds: new RectangleF(-12, -6, 64, 32))
                };
                foreach (var scenario in scenarios)
                {
                    var original = target == "canvas" ? new Rectangle(0, 0, 40, 20) : new Rectangle(50, 40, 40, 20);
                    var imageSize = target == "canvas" ? original.Size : new Size(160, 120);
                    using var editor = EditorFixture.WithCanvas(imageSize, viewportSize: new Size(320, 240));
                    if (target == "selection")
                        editor.SetSelectionForDiagnostics(original);
                    if (target == "layer")
                    {
                        using var pasted = new Bitmap(original.Width, original.Height);
                        editor.SetInternalClipboardImageForDiagnostics(pasted);
                        Assert.True(editor.PasteFromClipboardForDiagnostics());
                        editor.SetSelectedLayerXForTests(original.X);
                        editor.SetSelectedLayerYForTests(original.Y);
                        editor.SetLayerAspectLockForTests(false);
                    }

                    var originalClient = editor.ViewportDiagnostics.ImageClientRectangle.Location;
                    int y = scenario.Corner ? original.Bottom : original.Top + original.Height / 2;
                    var handle = editor.TestImagePixelToClient(new Point(original.Right, y));
                    var grab = new Point(handle.X + gripOffset, handle.Y);
                    var drop = new Point(grab.X + 12, grab.Y + 4);
                    editor.TestSetShiftHeld(scenario.Shift);
                    editor.TestSetAltHeld(scenario.Alt);
                    editor.SurfacePointer(1, grab, MouseButtons.None);
                    Assert.Equal(scenario.Corner ? "SizeNorthwestSoutheast" : "SizeWestEast", editor.SurfaceCursor);
                    editor.SurfacePointer(0, grab, MouseButtons.Left);
                    editor.SurfacePointer(1, drop, MouseButtons.Left);
                    editor.SurfacePointer(2, drop, MouseButtons.Left);

                    var actual = target switch
                    {
                        "selection" => (RectangleF)editor.SelectionDiagnostics.Selection,
                        "layer" => editor.GetImageLayerFrameForTests(0),
                        _ => editor.ViewportDiagnostics.ImageClientRectangle
                    };
                    actual.Offset(target == "canvas" ? -originalClient.X : -original.X,
                        target == "canvas" ? -originalClient.Y : -original.Y);
                    Assert.Equal(scenario.Bounds.X, actual.X, 3);
                    Assert.Equal(scenario.Bounds.Y, actual.Y, 3);
                    Assert.Equal(scenario.Bounds.Width, actual.Width, 3);
                    Assert.Equal(scenario.Bounds.Height, actual.Height, 3);
                }
            });
        }

        [Fact]
        public void ShiftAltSelectionResize_StopsBothSidesAtTheCanvasLimit()
        {
            StaTest.Run(() =>
            {
                using var editor = EditorFixture.WithCanvas(100, 60);
                editor.SetSelectionForDiagnostics(new Rectangle(4, 10, 40, 20));
                editor.TestSetShiftHeld(true);
                editor.TestSetAltHeld(true);
                var grab = editor.TestImagePixelToClient(new Point(44, 20));
                var drop = new Point(grab.X + 12, grab.Y);

                editor.SurfacePointer(0, grab, MouseButtons.Left);
                editor.SurfacePointer(1, drop, MouseButtons.Left);
                editor.SurfacePointer(2, drop, MouseButtons.Left);

                Assert.Equal(new Rectangle(0, 8, 48, 24), editor.SelectionDiagnostics.Selection);
            });
        }
    }
}
