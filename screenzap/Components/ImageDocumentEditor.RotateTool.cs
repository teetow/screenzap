using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace screenzap
{
    public partial class ImageDocumentEditor
    {
        // isFreeRotateToolActive lives on ImageDocumentEditor.Tool.cs as a computed accessor.
        private float freeRotateAngleDeg;
        private bool isFreeRotateDragging;
        private Point freeRotateDragOriginClient;
        private float freeRotateDragStartAngleDeg;
        private Rectangle freeRotateTargetBounds;
        // Screen-space dimensions of the drag handle, constant regardless of zoom — mirrors
        // the image layer rotate handle's LayerHandleScreenSize/LayerRotationHandleScreenOffset.
        private const float FreeRotateHandleScreenOffset = 32f;
        internal bool ActivateFreeRotateTool()
        {
            if (!HasEditableImage)
            {
                return false;
            }

            if (isFreeRotateToolActive)
            {
                // Already engaged: a second toolbar click must not discard the in-progress angle.
                return true;
            }

            isFreeRotateToolActive = true;
            freeRotateAngleDeg = 0f;
            isFreeRotateDragging = false;
            freeRotateTargetBounds = Selection.IsEmpty ? GetImageBounds() : ClampToImage(Selection);
            Cursor = EditorCursor.Cross;
            viewport.Invalidate();
            return true;
        }

        internal void DeactivateFreeRotateTool(bool apply)
        {
            if (!isFreeRotateToolActive)
            {
                return;
            }

            if (apply)
            {
                ApplyFreeRotate();
            }

            isFreeRotateToolActive = false;
            isFreeRotateDragging = false;
            freeRotateAngleDeg = 0f;
            Cursor = EditorCursor.Default;
            viewport.Invalidate();
        }

        private void ApplyFreeRotate()
        {
            if (Math.Abs(freeRotateAngleDeg) < 0.01 || viewport.Image == null || freeRotateTargetBounds.IsEmpty)
                return;

            if (Selection.IsEmpty)
            {
                var before = new Bitmap(viewport.Image);
                // OpenCV's rotation angle is counter-clockwise. The editor uses clockwise.
                var rotated = lib.ImageStraightener.RotateImage(before, -freeRotateAngleDeg);
                CopyImageResolution(viewport.Image, rotated);
                viewport.Image = rotated;
                PushUndoStep(Rectangle.Empty, before, new Bitmap(rotated), Selection, Rectangle.Empty, true);
                RecenterViewportAfterImageChange(resizeWindow: true);
                return;
            }

            var bounds = freeRotateTargetBounds;
            var source = CaptureRegion(bounds);
            if (source == null)
                return;

            // Rotate directly into the marquee. Its original pixels show through wherever
            // the turned rectangle no longer covers it, just as they do while dragging.
            var after = (Bitmap)source.Clone();
            using (var g = Graphics.FromImage(after))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.TranslateTransform(bounds.Width / 2f, bounds.Height / 2f);
                g.RotateTransform(freeRotateAngleDeg);
                var dest = new RectangleF(-bounds.Width / 2f, -bounds.Height / 2f, bounds.Width, bounds.Height);
                g.DrawImage(source, dest, new Rectangle(Point.Empty, bounds.Size), GraphicsUnit.Pixel);
            }
            using (var g = Graphics.FromImage(viewport.Image))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImageUnscaled(after, bounds.Location);
            }
            PushUndoStep(bounds, source, after, Selection, Selection);
        }

        /// <summary>
        /// The handle's current image-pixel position: it sits above the target's top-center at
        /// rest and spins with the target, just like the image layer rotation handle.
        /// </summary>
        private Point GetFreeRotateHandleImagePoint()
        {
            float zoom = viewport != null ? (float)viewport.ZoomLevel : 1f;
            if (zoom <= 0f)
                zoom = 1f;
            var bounds = freeRotateTargetBounds;
            var restPoint = new PointF(bounds.Left + bounds.Width / 2f, bounds.Top - FreeRotateHandleScreenOffset / zoom);
            return Point.Round(RotatePointAroundCenter(restPoint, bounds, freeRotateAngleDeg));
        }

        private void BeginFreeRotateDrag(Point clientPoint)
        {
            isFreeRotateDragging = true;
            freeRotateDragOriginClient = clientPoint;
            freeRotateDragStartAngleDeg = freeRotateAngleDeg;
            Cursor = EditorCursor.Cross;
        }

        private void UpdateFreeRotateDrag(Point clientPoint)
        {
            var bounds = viewport.PixelToClientF(freeRotateTargetBounds);
            var center = new PointF(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
            if (clientPoint == Point.Round(center))
                return;
            if (freeRotateDragOriginClient == Point.Round(center))
                freeRotateDragOriginClient = clientPoint;
            double startAngle = Math.Atan2(freeRotateDragOriginClient.Y - center.Y, freeRotateDragOriginClient.X - center.X) * 180.0 / Math.PI;
            double currentAngle = Math.Atan2(clientPoint.Y - center.Y, clientPoint.X - center.X) * 180.0 / Math.PI;
            float newAngle = NormalizeLayerAngle(freeRotateDragStartAngleDeg + (float)(currentAngle - startAngle));
            if (IsShiftModifierDown())
            {
                newAngle = (float)(Math.Round(newAngle / 15.0) * 15.0);
            }

            if (newAngle != freeRotateAngleDeg)
            {
                freeRotateAngleDeg = newAngle;
                viewport?.Invalidate();
            }
        }

        private void EndFreeRotateDrag()
        {
            isFreeRotateDragging = false;
            Cursor = EditorCursor.Cross;
        }

        /// <summary>
        /// Draws the interactive rotate handle + wireframe bounds, plus a live raster preview of
        /// the rotated content, when the free-rotate tool is engaged. Call from ViewportPaint.
        /// </summary>
        internal void DrawFreeRotateOverlay(Graphics g)
        {
            if (!isFreeRotateToolActive || freeRotateTargetBounds.IsEmpty || viewport?.Image == null)
            {
                return;
            }

            float zoom = (float)viewport.ZoomLevel;
            if (zoom <= 0f)
                zoom = 1f;
            PointF pan = viewport.Metrics.PanOffset;
            var bounds = freeRotateTargetBounds;
            float cx = pan.X + (bounds.X + bounds.Width / 2f) * zoom;
            float cy = pan.Y + (bounds.Y + bounds.Height / 2f) * zoom;
            float hw = bounds.Width * zoom / 2f;
            float hh = bounds.Height * zoom / 2f;
            DrawFreeRotatePreviewContent(g, cx, cy, hw, hh);
            var state = g.Save();
            g.TranslateTransform(cx, cy);
            g.RotateTransform(freeRotateAngleDeg);
            using (var pen = new Pen(Color.DodgerBlue, 1.25f)
            {
                DashStyle = DashStyle.Dash
            }

            )
            {
                g.DrawRectangle(pen, -hw, -hh, hw * 2f, hh * 2f);
            }

            float stemEndY = -hh - FreeRotateHandleScreenOffset;
            using (var stemPen = new Pen(Color.DodgerBlue, 1f))
            {
                g.DrawLine(stemPen, 0f, -hh, 0f, stemEndY);
            }

            DrawRotationHandle(g, 0f, stemEndY);
            g.Restore(state);
        }

        /// <summary>
        /// Fast GDI+ preview of the rotated pixels (not the final quality bake — that happens on
        /// Apply via <see cref = "lib.ImageStraightener.RotateImage"/>). Whole-image rotate erases
        /// the pre-rotation footprint so the corners the rotated image no longer covers show the
        /// canvas backdrop; in-place selection rotate clips to the original marquee footprint so
        /// the untouched image shows through the corners instead — exactly what Apply bakes.
        /// </summary>
        private void DrawFreeRotatePreviewContent(Graphics g, float cx, float cy, float hw, float hh)
        {
            var footprint = RectangleF.FromLTRB(cx - hw, cy - hh, cx + hw, cy + hh);
            var state = g.Save();
            if (Selection.IsEmpty)
            {
                using var backdrop = new SolidBrush(viewport!.BackColor);
                g.FillRectangle(backdrop, footprint);
            }
            else
            {
                g.SetClip(footprint, CombineMode.Intersect);
            }

            g.TranslateTransform(cx, cy);
            g.RotateTransform(freeRotateAngleDeg);
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(viewport!.Image!, new RectangleF(-hw, -hh, hw * 2f, hh * 2f), freeRotateTargetBounds, GraphicsUnit.Pixel);
            g.Restore(state);
        }

        private void rotateApplyButton_Click(object sender, EventArgs e)
        {
            DeactivateFreeRotateTool(true);
            RequestCanvasFocus();
        }

        private void rotateCancelButton_Click(object sender, EventArgs e)
        {
            DeactivateFreeRotateTool(false);
            RequestCanvasFocus();
        }

        internal bool TestIsFreeRotateToolActive => isFreeRotateToolActive;
        internal float TestFreeRotateAngleDeg => freeRotateAngleDeg;
        internal bool TestFreeRotateButtonChecked => isFreeRotateToolActive;
        internal Point TestFreeRotateHandleImagePoint => GetFreeRotateHandleImagePoint();

        internal void TestClickFreeRotateToolButton() => ActivateFreeRotateTool();
    }
}
