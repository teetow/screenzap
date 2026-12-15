using System;
using System.Drawing;
using System.Windows.Forms;

namespace screenzap
{
    public partial class ImageDocumentEditor
    {
        // isStraightenToolActive lives on ImageDocumentEditor.Tool.cs as a computed accessor.
        // Clockwise in image coordinates: top-left, top-right, bottom-right, bottom-left.
        private Point[]? straightenCorners;
        private Point straightenDragOrigin;
        internal bool CropPerspective { get; set; }
        private int straightenDragCorner = -1;
        private bool isStraightenDragging;
        internal bool ActivateStraightenTool()
        {
            if (!HasEditableImage)
            {
                return false;
            }

            if (isStraightenToolActive)
            {
                // Already engaged: a second toolbar click / Ctrl+L must not discard the
                // corners the user has positioned.
                return true;
            }

            isStraightenToolActive = true;
            CropPerspective = false;
            straightenCorners = null;
            straightenDragCorner = -1;
            isStraightenDragging = false;
            var selection = ClampToImage(Selection);
            if (selection.Width > 1 && selection.Height > 1)
            {
                SetStraightenRectangle(selection.Location, new Point(selection.Right - 1, selection.Bottom - 1));
            }

            Cursor = EditorCursor.Cross;
            viewport.Invalidate();
            return true;
        }

        internal void DeactivateStraightenTool(bool apply)
        {
            if (!isStraightenToolActive)
            {
                return;
            }

            if (apply)
            {
                // Invalid/crossed corners must not close the tool or mutate the image.
                if (isStraightenDragging || !lib.ImageStraightener.IsValidPerspectiveQuad(straightenCorners))
                {
                    return;
                }

                try { ApplyStraightenPerspective(); }
                catch (InvalidOperationException ex)
                {
                    NotifySurface(ex.Message, "Perspective");
                    return;
                }
            }

            isStraightenToolActive = false;
            isStraightenDragging = false;
            straightenDragCorner = -1;
            straightenCorners = null;
            Cursor = EditorCursor.Default;
            viewport.Invalidate();
        }

        private void ApplyStraightenPerspective()
        {
            if (!HasEditableImage || viewport.Image == null || straightenCorners == null)
            {
                return;
            }

            // Perspective changes cannot be represented by the affine layer/annotation frames.
            // Warp the visible composite, keeping the editable originals in the same undo step.
            using var composite = BuildCompositeImage();
            using var corrected = lib.ImageStraightener.CorrectPerspective(composite, straightenCorners, CropPerspective);
            CopyImageResolution(viewport.Image, corrected);
            var before = new Bitmap(viewport.Image);
            var after = new Bitmap(corrected);
            var selectionBefore = Selection;
            var shapesBefore = CloneAnnotations();
            var textsBefore = CloneTextAnnotations();
            var layersBefore = CloneLayers();
            viewport.Image = new Bitmap(corrected);
            ClearSelection();
            ApplyAnnotationState(new());
            ApplyTextAnnotationState(new());
            ApplyLayerState(new());
            PushUndoStep(Rectangle.Empty, before, after, selectionBefore, Rectangle.Empty, replacesImage: true, shapesBefore: shapesBefore, shapesAfter: CloneAnnotations(), textsBefore: textsBefore, textsAfter: CloneTextAnnotations(), layersBefore: layersBefore, layersAfter: CloneLayers());
            RecenterViewportAfterImageChange(resizeWindow: true);
        }

        private void SetStraightenRectangle(Point start, Point end)
        {
            int left = Math.Min(start.X, end.X);
            int top = Math.Min(start.Y, end.Y);
            int right = Math.Max(start.X, end.X);
            int bottom = Math.Max(start.Y, end.Y);
            straightenCorners = new[]
            {
                new Point(left, top),
                new Point(right, top),
                new Point(right, bottom),
                new Point(left, bottom)
            };
        }

        private Point ClampStraightenPoint(Point clientPoint)
        {
            var pixel = ViewportToImage(clientPoint);
            var size = viewport.Image!.Size;
            return new Point(Math.Clamp(pixel.X, 0, size.Width - 1), Math.Clamp(pixel.Y, 0, size.Height - 1));
        }

        private int HitTestStraightenCorner(Point clientPoint)
        {
            if (straightenCorners == null)
                return -1;
            // Client-space tolerance keeps the handles usable at every zoom level.
            int closest = -1;
            double bestDistance = 10 * 10;
            for (int i = 0; i < 4; i++)
            {
                var corner = ImageToViewport(straightenCorners[i]);
                double dx = corner.X - clientPoint.X;
                double dy = corner.Y - clientPoint.Y;
                double distance = dx * dx + dy * dy;
                if (distance <= bestDistance)
                {
                    closest = i;
                    bestDistance = distance;
                }
            }

            return closest;
        }

        private void BeginStraightenDrag(Point clientPoint)
        {
            straightenDragCorner = HitTestStraightenCorner(clientPoint);
            straightenDragOrigin = clientPoint;
            isStraightenDragging = true;
        }

        private void UpdateStraightenDrag(Point clientPoint)
        {
            var point = ClampStraightenPoint(clientPoint);
            if (straightenDragCorner >= 0)
            {
                if (clientPoint == straightenDragOrigin) return;
                straightenCorners![straightenDragCorner] = point;
                // Keep tracking the same handle when it crosses another edge.
                OrderStraightenCorners();
                straightenDragCorner = Array.IndexOf(straightenCorners, point);
            }
            else
            {
                var start = ClampStraightenPoint(straightenDragOrigin);
                if (Math.Abs(clientPoint.X - straightenDragOrigin.X) < 4 ||
                    Math.Abs(clientPoint.Y - straightenDragOrigin.Y) < 4 ||
                    start.X == point.X || start.Y == point.Y) return;
                SetStraightenRectangle(start, point);
            }
            viewport.Invalidate();
        }

        private void OrderStraightenCorners()
        {
            var points = straightenCorners!;
            double x = points.Average(p => p.X), y = points.Average(p => p.Y);
            var ring = points.OrderBy(p => Math.Atan2(p.Y - y, p.X - x)).ToArray();
            // Of the four clockwise assignments, choose the one whose top and
            // bottom edges run most to the right and whose sides run most down.
            int first = 0, best = int.MinValue;
            for (int i = 0; i < 4; i++)
            {
                var a = ring[i];
                var b = ring[(i + 1) % 4];
                var c = ring[(i + 2) % 4];
                var d = ring[(i + 3) % 4];
                int score = b.X - a.X + c.X - d.X + d.Y - a.Y + c.Y - b.Y;
                if (score > best)
                {
                    first = i;
                    best = score;
                }
            }
            for (int i = 0; i < 4; i++)
                points[i] = ring[(first + i) % 4];
        }

        private void EndStraightenDrag(Point clientPoint)
        {
            UpdateStraightenDrag(clientPoint);
            isStraightenDragging = false;
            straightenDragCorner = -1;
        }

        internal void DrawStraightenOverlay(Graphics g)
        {
            if (!isStraightenToolActive || straightenCorners == null)
                return;
            var points = Array.ConvertAll(straightenCorners, ImageToViewport);
            var color = lib.ImageStraightener.IsValidPerspectiveQuad(straightenCorners) ? Color.Yellow : Color.OrangeRed;
            using var shadowPen = new Pen(Color.FromArgb(160, Color.Black), 4f);
            using var linePen = new Pen(color, 2f);
            using var gridPen = new Pen(Color.FromArgb(140, color), 1f);
            using var dotBrush = new SolidBrush(color);
            using var shadowBrush = new SolidBrush(Color.FromArgb(160, Color.Black));
            g.DrawPolygon(shadowPen, points);
            g.DrawPolygon(linePen, points);
            for (int i = 1; i < 3; i++)
            {
                float t = i / 3f;
                g.DrawLine(gridPen, Interpolate(points[0], points[3], t), Interpolate(points[1], points[2], t));
                g.DrawLine(gridPen, Interpolate(points[0], points[1], t), Interpolate(points[3], points[2], t));
            }

            const int r = 5;
            foreach (var point in points)
            {
                g.FillEllipse(shadowBrush, point.X - r - 1, point.Y - r - 1, (r + 1) * 2, (r + 1) * 2);
                g.FillEllipse(dotBrush, point.X - r, point.Y - r, r * 2, r * 2);
            }

            static PointF Interpolate(Point a, Point b, float t) => new PointF(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        }

        private void straightenApplyButton_Click(object sender, EventArgs e)
        {
            DeactivateStraightenTool(true);
            RequestCanvasFocus();
        }

        private void straightenCancelButton_Click(object sender, EventArgs e)
        {
            DeactivateStraightenTool(false);
            RequestCanvasFocus();
        }
    }
}
