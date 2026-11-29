using System.Drawing;

namespace screenzap;

public partial class ImageDocumentEditor
{
    internal bool ApplyPhotoUpscale(Bitmap result, long expectedRevision)
    {
        if (IsDisposed || viewport.Image == null || deJpegRevision != expectedRevision ||
            result.Width != viewport.Image.Width * 2 || result.Height != viewport.Image.Height * 2)
            return false;
        FinalizeActiveTextAnnotation();
        var before = new Bitmap(viewport.Image);
        var after = new Bitmap(result);
        CopyImageResolution(viewport.Image, after);
        var selectionBefore = Selection;
        var shapesBefore = CloneAnnotations();
        var textsBefore = CloneTextAnnotations();
        var layersBefore = CloneLayers();
        ReplaceImageKeepingView(after);
        ScaleEditableContent(2, 2, 2, after.Size);
        var selectionAfter = Selection;
        var shapesAfter = CloneAnnotations();
        var textsAfter = CloneTextAnnotations();
        var layersAfter = CloneLayers();
        PushUndoStep(Rectangle.Empty, before, new Bitmap(after), selectionBefore, selectionAfter,
            replacesImage: true, shapesBefore: shapesBefore, shapesAfter: shapesAfter,
            textsBefore: textsBefore, textsAfter: textsAfter, layersBefore: layersBefore, layersAfter: layersAfter);
        RecenterViewportAfterImageChange(resizeWindow: true);
        viewport.Invalidate();
        return true;
    }
}
