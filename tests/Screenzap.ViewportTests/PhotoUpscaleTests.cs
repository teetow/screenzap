using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using screenzap;
using screenzap.Components.Shared;
using screenzap.lib;
using Xunit;

namespace Screenzap.ViewportTests;

public class PhotoUpscaleTests
{
    [Fact]
    public void TilingProducesTwoXOutputAndRejectsInvalidModelOutput()
    {
        using var source = new Bitmap(173, 91, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(source)) graphics.Clear(Color.IndianRed);
        source.SetPixel(8, 8, Color.FromArgb(123, 10, 20, 30));
        using var result = PhotoUpscaleTiles.Upscale(source, IdentityFourX, null, CancellationToken.None);

        Assert.Equal(new Size(346, 182), result.Size);
        Assert.InRange(result.GetPixel(17, 17).A, 120, 255);
        Assert.InRange(result.GetPixel(200, 100).R, 190, 220);
        Assert.Throws<InvalidOperationException>(() =>
            PhotoUpscaleTiles.Upscale(source, _ => Array.Empty<float>(), null, CancellationToken.None));
    }

    [Fact]
    public void CancellationStopsBeforeTheNextTile()
    {
        using var source = new Bitmap(200, 180);
        using var cancellation = new CancellationTokenSource();
        int calls = 0;
        Assert.Throws<OperationCanceledException>(() =>
            PhotoUpscaleTiles.Upscale(source, tile =>
            {
                calls++;
                cancellation.Cancel();
                return IdentityFourX(tile);
            }, null, cancellation.Token));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void ApplyScalesEditableContentAndSupportsUndoRedo()
    {
        StaTest.Run(() =>
        {
            using var editor = new ImageDocumentEditor();
            using var source = new Bitmap(48, 32);
            editor.LoadImage(source);
            using var pasted = new Bitmap(10, 10);
            editor.SetInternalClipboardImageForDiagnostics(pasted);
            Assert.True(editor.PasteFromClipboardForDiagnostics());
            var frame = editor.GetImageLayerFrameForTests(0);
            editor.SetSelectionForDiagnostics(new Rectangle(1, 2, 3, 4));
            var selection = editor.SelectionDiagnostics.Selection;
            long revision = editor.SurfaceRevision;
            using var result = new Bitmap(96, 64);

            Assert.True(editor.ApplyPhotoUpscale(result, revision));
            Assert.Equal(new Size(96, 64), editor.SurfaceImageSize);
            Assert.Equal(Rectangle.FromLTRB(selection.Left * 2, selection.Top * 2, selection.Right * 2, selection.Bottom * 2), editor.SelectionDiagnostics.Selection);
            var scaledFrame = editor.GetImageLayerFrameForTests(0);
            Assert.Equal(frame.X * 2, scaledFrame.X);
            Assert.Equal(frame.Width * 2, scaledFrame.Width);
            Assert.False(editor.ApplyPhotoUpscale(result, revision));

            var presenter = (IClipboardDocumentPresenter)editor;
            Assert.True(presenter.TryExecute(EditorCommandId.Undo));
            Assert.Equal(source.Size, editor.SurfaceImageSize);
            Assert.Equal(frame, editor.GetImageLayerFrameForTests(0));
            Assert.True(presenter.TryExecute(EditorCommandId.Redo));
            Assert.Equal(result.Size, editor.SurfaceImageSize);
        });
    }

    private static float[] IdentityFourX(float[] tile)
    {
        const int scale = PhotoUpscaleTiles.ModelScale;
        int size = PhotoUpscaleTiles.TileSize;
        int inputPlane = size * size;
        int outputPlane = inputPlane * scale * scale;
        var output = new float[3 * outputPlane];
        for (int channel = 0; channel < 3; channel++)
        for (int y = 0; y < size * scale; y++)
        for (int x = 0; x < size * scale; x++)
            output[channel * outputPlane + y * size * scale + x] = tile[channel * inputPlane + (y / scale) * size + x / scale];
        return output;
    }
}
