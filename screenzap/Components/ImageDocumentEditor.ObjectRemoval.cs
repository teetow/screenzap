using System.Drawing;
using System.Drawing.Drawing2D;
using screenzap.lib;

namespace screenzap;

public partial class ImageDocumentEditor
{
    private bool CanRemoveObject => HasEditableImage && SurfaceInspectorKind == nameof(ActiveTool.None) &&
        Selection.Width > 0 && Selection.Height > 0 && GetImageBounds().Contains(Selection) && Selection != GetImageBounds();

    internal Bitmap? CaptureRemovalContext(out Rectangle mask)
    {
        mask = Rectangle.Empty;
        if (!CanRemoveObject) return null;
        var crop = ObjectRemovalFilter.Context(GetImageBounds().Size, Selection);
        mask = Selection;
        mask.Offset(-crop.X, -crop.Y);
        return CaptureRegion(crop);
    }

    internal bool ApplyObjectRemoval(Bitmap patch, Rectangle selection, long revision)
    {
        if (IsDisposed || revision != SurfaceRevision || !CanRemoveObject || viewport.Image == null ||
            selection != Selection || patch.Size != selection.Size) return false;
        var before = CaptureRegion(selection);
        if (before == null) return false;
        using (var graphics = Graphics.FromImage(viewport.Image))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.DrawImageUnscaled(patch, selection.Location);
        }
        Selection = Rectangle.Empty;
        PushUndoStep(selection, before, (Bitmap)patch.Clone(), selection, Selection);
        viewport.Invalidate();
        return true;
    }
}
