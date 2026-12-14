using System.Drawing;
using System.Threading;
using screenzap;
using screenzap.Components.Shared;
using screenzap.lib;
using Xunit;

namespace Screenzap.ViewportTests;

public class ObjectRemovalTests
{
    [Fact]
    public void SeamCorrectionFadesInwardWithoutReintroducingTheObject()
    {
        using var crop = new Bitmap(100, 100);
        var selection = new Rectangle(20, 20, 80, 80);
        using (var g = Graphics.FromImage(crop))
        {
            g.Clear(Color.FromArgb(100, 100, 100));
            g.FillRectangle(Brushes.Red, selection);
        }
        using var patch = new Bitmap(80, 80);
        using (var g = Graphics.FromImage(patch)) g.Clear(Color.FromArgb(160, 160, 160));
        ObjectRemovalFilter.BlendEdges(crop, selection, patch);
        Assert.InRange(patch.GetPixel(0, 40).R, 100, 105);
        Assert.InRange(patch.GetPixel(40, 4).G, 125, 145);
        Assert.Equal(160, patch.GetPixel(40, 40).B);
        Assert.Equal(160, patch.GetPixel(79, 79).R);
    }

    [Fact]
    public void RemovesCornerLogoWithLocalModelAndUndoesOnlyTheSelection()
    {
        StaTest.Run(() =>
        {
            using var source = new Bitmap(720, 180);
            var selection = new Rectangle(650, 144, 70, 36);
            using (var g = Graphics.FromImage(source))
            {
                g.Clear(Color.SteelBlue);
                g.FillRectangle(Brushes.Red, selection);
            }
            using var editor = new ImageDocumentEditor(source);
            var presenter = (IClipboardDocumentPresenter)editor;
            Assert.False(presenter.CanExecute(EditorCommandId.RemoveObject));
            editor.SetSelectionForDiagnostics(new Rectangle(Point.Empty, source.Size));
            Assert.False(presenter.CanExecute(EditorCommandId.RemoveObject));
            editor.SetSelectionForDiagnostics(selection);
            Assert.True(presenter.CanExecute(EditorCommandId.RemoveObject));
            long revision = editor.SurfaceRevision;
            using var crop = editor.CaptureRemovalContext(out var mask);
            Assert.NotNull(crop);
            Assert.Equal(new Rectangle(186, 144, 70, 36), mask);
            using var patch = ObjectRemovalFilter.RemoveAsync(crop, mask, CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(patch.GetPixel(0, 18).B > patch.GetPixel(0, 18).R);
            var center = patch.GetPixel(35, 18);
            Assert.True(center.B > center.R && center.B > 100, center.ToString());
            Assert.True(editor.ApplyObjectRemoval(patch, selection, revision));
            Assert.True(editor.SurfaceSelection.IsEmpty);
            using var edited = editor.SurfaceCopyBase();
            Assert.Equal(center.ToArgb(), edited!.GetPixel(685, 162).ToArgb());
            Assert.Equal(Color.SteelBlue.ToArgb(), edited.GetPixel(649, 162).ToArgb());
            Assert.True(presenter.TryExecute(EditorCommandId.Undo));
            Assert.Equal(selection, editor.SurfaceSelection);
            using var restored = editor.SurfaceCopyBase();
            Assert.Equal(Color.Red.ToArgb(), restored!.GetPixel(685, 162).ToArgb());
            Assert.False(editor.ApplyObjectRemoval(patch, selection, revision));
            Assert.True(presenter.TryExecute(EditorCommandId.Redo));
            using var redone = editor.SurfaceCopyBase();
            Assert.Equal(center.ToArgb(), redone!.GetPixel(685, 162).ToArgb());
        });
    }
}
