using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using screenzap.lib;

namespace screenzap
{
    public partial class ImageDocumentEditor
    {
        private const int ExpandCanvasPaddingPixels = 8;
        private const int CanvasGripSize = 7;
        private ResizeMode canvasResizeMode;
        private Point canvasResizeStart;
        private Rectangle canvasResizeBounds;
        private Image? canvasResizeSource;

        private bool CanDragCanvasEdge => HasEditableImage && CurrentTool == ActiveTool.None;
        internal bool IsResizingCanvas => canvasResizeMode != ResizeMode.None;

        private ResizeMode GetCanvasResizeMode(Point point)
        {
            if (!CanDragCanvasEdge)
                return ResizeMode.None;

            var bounds = ImageToViewport(GetImageBounds());
            // Put the grip band outside the image so it doesn't cover nearby pixels.
            if (point.X > bounds.Left && point.X < bounds.Right &&
                point.Y > bounds.Top && point.Y < bounds.Bottom)
                return ResizeMode.None;

            return GetRectangleResizeMode(point, bounds, CanvasGripSize + 1);
        }

        private void BeginCanvasResize(ResizeMode mode, Point point)
        {
            canvasResizeMode = mode;
            canvasResizeStart = point;
            canvasResizeBounds = GetImageBounds();
            canvasResizeSource = viewport.Image;
            Cursor = ResizeCursors[mode];
        }

        private void UpdateCanvasResize(Point point)
        {
            canvasResizeBounds = RoundResizeBounds(ResizeBounds(GetImageBounds(), canvasResizeMode,
                GetImageDragDelta(canvasResizeStart, point), IsShiftModifierDown(), IsAltModifierDown()));
        }

        private void EndCanvasResize(Point point)
        {
            bool canCommit = CanDragCanvasEdge && viewport.Image == canvasResizeSource;
            if (canCommit)
                UpdateCanvasResize(point);
            var bounds = canvasResizeBounds;
            CancelCanvasResize();
            if (!canCommit)
                return;

            if (point == canvasResizeStart)
            {
                DeselectContentOnEmptyCanvas();
                ClearSelection();
            }
            else
            {
                ResizeCanvas(bounds, keepContentPosition: true);
            }
        }

        private bool CancelCanvasResize()
        {
            if (!IsResizingCanvas)
                return false;

            canvasResizeMode = ResizeMode.None;
            canvasResizeSource = null;
            Cursor = EditorCursor.Default;
            viewport.Invalidate();
            return true;
        }

        private void DrawCanvasResizeOverlay(Graphics graphics)
        {
            if (IsResizingCanvas && viewport.Image == canvasResizeSource)
            {
                using var pen = new Pen(Color.DeepSkyBlue) { DashStyle = DashStyle.Dash };
                graphics.DrawRectangle(pen, ImageToViewport(canvasResizeBounds));
                return;
            }

            if (!CanDragCanvasEdge)
                return;

            var bounds = ImageToViewport(GetImageBounds());
            int middleX = bounds.Left + bounds.Width / 2;
            int middleY = bounds.Top + bounds.Height / 2;
            int halfGrip = CanvasGripSize / 2;
            DrawGrip(bounds.Left, bounds.Top, -CanvasGripSize, -CanvasGripSize);
            DrawGrip(bounds.Right, bounds.Top, 0, -CanvasGripSize);
            DrawGrip(bounds.Left, bounds.Bottom, -CanvasGripSize, 0);
            DrawGrip(bounds.Right, bounds.Bottom, 0, 0);
            if (bounds.Width >= CanvasGripSize)
            {
                DrawGrip(middleX, bounds.Top, -halfGrip, -CanvasGripSize);
                DrawGrip(middleX, bounds.Bottom, -halfGrip, 0);
            }
            if (bounds.Height >= CanvasGripSize)
            {
                DrawGrip(bounds.Left, middleY, -CanvasGripSize, -halfGrip);
                DrawGrip(bounds.Right, middleY, 0, -halfGrip);
            }

            void DrawGrip(int x, int y, int offsetX, int offsetY)
            {
                if (GetResizeMode(new Point(x, y)) != ResizeMode.None)
                    return;

                int left = x + offsetX;
                int top = y + offsetY;
                graphics.FillRectangle(Brushes.Silver, left, top, CanvasGripSize, CanvasGripSize);
                graphics.DrawRectangle(Pens.Black, left, top, CanvasGripSize - 1, CanvasGripSize - 1);
            }
        }

        private bool ExecuteExpandCanvas()
        {
            var bounds = GetImageBounds();
            bounds.Inflate(ExpandCanvasPaddingPixels, ExpandCanvasPaddingPixels);
            return ResizeCanvas(bounds, keepContentPosition: false);
        }

        private bool ResizeCanvas(Rectangle bounds, bool keepContentPosition)
        {
            var oldBounds = GetImageBounds();
            var retained = Rectangle.Intersect(oldBounds, bounds);
            if (!HasEditableImage || viewport.Image is not Bitmap source || bounds == oldBounds ||
                retained.Width <= 0 || retained.Height <= 0)
                return false;

            var offset = new Point(-bounds.Left, -bounds.Top);
            Bitmap? resized = null;
            Bitmap afterImage;
            try
            {
                resized = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
                DrawResizedCanvas(source, resized, retained, offset);
                afterImage = (Bitmap)resized.Clone();
            }
            catch (Exception ex) when (ex is ArgumentException or ExternalException or OutOfMemoryException)
            {
                resized?.Dispose();
                NotifySurface("Unable to create the requested canvas size.", "Resize Canvas");
                return false;
            }
            var selectionBefore = Selection;
            var shapesBefore = CloneAnnotations();
            var textsBefore = CloneTextAnnotations();
            var layersBefore = CloneLayers();

            var view = viewport.Metrics;
            bool showAlpha = viewport.AlphaViewEnabled;
            viewport.Image = resized;
            if (keepContentPosition)
            {
                float zoom = (float)view.ZoomLevel;
                var pan = new PointF(view.PanOffset.X - offset.X * zoom, view.PanOffset.Y - offset.Y * zoom);
                viewport.RestoreView(view.ZoomLevel, pan, showAlpha);
            }
            else
            {
                ZoomLevel = view.ZoomLevel;
                RecenterViewportAfterImageChange(resizeWindow: true);
            }

            var selection = selectionBefore;
            if (!selection.IsEmpty)
            {
                selection.Offset(offset);
                if (!bounds.Contains(oldBounds))
                {
                    selection = ClampToImage(selection);
                    if (selection.Width <= 0 || selection.Height <= 0)
                        selection = Rectangle.Empty;
                }
            }
            Selection = selection;

            foreach (var shape in annotationShapes)
            {
                shape.Start = shape.Start.Add(offset);
                shape.End = shape.End.Add(offset);
                if (shape.Points != null)
                {
                    for (int i = 0; i < shape.Points.Count; i++)
                        shape.Points[i] = shape.Points[i].Add(offset);
                }
            }

            foreach (var text in textAnnotations)
                text.Position = text.Position.Add(offset);

            foreach (var layer in imageLayers)
            {
                var frame = layer.Frame;
                frame.Offset(offset.X, offset.Y);
                layer.Frame = frame;
            }

            PushUndoStep(Rectangle.Empty, source, afterImage, selectionBefore, Selection, replacesImage: true,
                shapesBefore: shapesBefore, shapesAfter: CloneAnnotations(), textsBefore: textsBefore, textsAfter: CloneTextAnnotations(),
                layersBefore: layersBefore, layersAfter: CloneLayers());
            viewport.Invalidate();
            return true;
        }

        private static void DrawResizedCanvas(Bitmap source, Bitmap result, Rectangle retained, Point offset)
        {
            CopyImageResolution(source, result);
            using var graphics = Graphics.FromImage(result);
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.CompositingMode = CompositingMode.SourceCopy;

            var dest = new Rectangle(retained.Location.Add(offset), retained.Size);
            int rightPadding = result.Width - dest.Right;
            int bottomPadding = result.Height - dest.Bottom;
            int lastX = retained.Right - 1;
            int lastY = retained.Bottom - 1;
            graphics.DrawImage(source, dest, retained, GraphicsUnit.Pixel);
            DrawPadding(new Rectangle(0, dest.Y, dest.X, dest.Height), new Rectangle(retained.Left, retained.Top, 1, retained.Height));
            DrawPadding(new Rectangle(dest.Right, dest.Y, rightPadding, dest.Height), new Rectangle(lastX, retained.Top, 1, retained.Height));
            DrawPadding(new Rectangle(dest.X, 0, dest.Width, dest.Y), new Rectangle(retained.Left, retained.Top, retained.Width, 1));
            DrawPadding(new Rectangle(dest.X, dest.Bottom, dest.Width, bottomPadding), new Rectangle(retained.Left, lastY, retained.Width, 1));
            DrawPadding(new Rectangle(0, 0, dest.X, dest.Y), new Rectangle(retained.Left, retained.Top, 1, 1));
            DrawPadding(new Rectangle(dest.Right, 0, rightPadding, dest.Y), new Rectangle(lastX, retained.Top, 1, 1));
            DrawPadding(new Rectangle(0, dest.Bottom, dest.X, bottomPadding), new Rectangle(retained.Left, lastY, 1, 1));
            DrawPadding(new Rectangle(dest.Right, dest.Bottom, rightPadding, bottomPadding), new Rectangle(lastX, lastY, 1, 1));
            void DrawPadding(Rectangle destination, Rectangle edge)
            {
                if (destination.Width > 0 && destination.Height > 0)
                    graphics.DrawImage(source, destination, edge, GraphicsUnit.Pixel);
            }
        }
    }
}
