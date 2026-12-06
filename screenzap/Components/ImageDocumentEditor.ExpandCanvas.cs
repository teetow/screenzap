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
        private const int CanvasGripSize = 5;
        private ResizeMode canvasResizeMode;
        private Point canvasResizeStart;
        private Rectangle canvasResizeBounds;
        private Image? canvasResizeSource;

        private bool CanDragCanvasEdge => HasEditableImage && CurrentTool == ActiveTool.None;
        internal bool IsExpandingCanvas => canvasResizeMode != ResizeMode.None;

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

        private void BeginCanvasExpansion(ResizeMode mode, Point point)
        {
            canvasResizeMode = mode;
            canvasResizeStart = point;
            canvasResizeBounds = GetImageBounds();
            canvasResizeSource = viewport.Image;
            Cursor = ResizeCursors[mode];
        }

        private void UpdateCanvasExpansion(Point point)
        {
            var bounds = GetImageBounds();
            var zoom = (double)viewport.ZoomLevel;
            int dx = (int)Math.Round((point.X - canvasResizeStart.X) / zoom);
            int dy = (int)Math.Round((point.Y - canvasResizeStart.Y) / zoom);
            int left = canvasResizeMode is ResizeMode.ResizeL or ResizeMode.ResizeTL or ResizeMode.ResizeBL ? Math.Min(0, dx) : 0;
            int top = canvasResizeMode is ResizeMode.ResizeT or ResizeMode.ResizeTL or ResizeMode.ResizeTR ? Math.Min(0, dy) : 0;
            int right = canvasResizeMode is ResizeMode.ResizeR or ResizeMode.ResizeTR or ResizeMode.ResizeBR ? Math.Max(0, dx) : 0;
            int bottom = canvasResizeMode is ResizeMode.ResizeB or ResizeMode.ResizeBL or ResizeMode.ResizeBR ? Math.Max(0, dy) : 0;
            canvasResizeBounds = Rectangle.FromLTRB(left, top, bounds.Right + right, bounds.Bottom + bottom);
        }

        private void EndCanvasExpansion(Point point)
        {
            bool canCommit = CanDragCanvasEdge && viewport.Image == canvasResizeSource;
            if (canCommit)
                UpdateCanvasExpansion(point);
            var bounds = canvasResizeBounds;
            CancelCanvasExpansion();
            if (!canCommit)
                return;

            if (point == canvasResizeStart)
            {
                DeselectContentOnEmptyCanvas();
                ClearSelection();
            }
            else
            {
                ExpandCanvas(bounds, keepContentPosition: true);
            }
        }

        private bool CancelCanvasExpansion()
        {
            if (!IsExpandingCanvas)
                return false;

            canvasResizeMode = ResizeMode.None;
            canvasResizeSource = null;
            Cursor = EditorCursor.Default;
            viewport.Invalidate();
            return true;
        }

        private void DrawCanvasResizeOverlay(Graphics graphics)
        {
            if (IsExpandingCanvas && viewport.Image == canvasResizeSource)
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
            return ExpandCanvas(bounds, keepContentPosition: false);
        }

        private bool ExpandCanvas(Rectangle bounds, bool keepContentPosition)
        {
            if (!HasEditableImage || viewport.Image is not Bitmap source || bounds == GetImageBounds())
                return false;

            var offset = new Point(-bounds.Left, -bounds.Top);
            Bitmap? expanded = null;
            Bitmap afterImage;
            try
            {
                expanded = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
                FillExpandedCanvas(source, expanded, offset);
                afterImage = (Bitmap)expanded.Clone();
            }
            catch (Exception ex) when (ex is ArgumentException or ExternalException or OutOfMemoryException)
            {
                expanded?.Dispose();
                NotifySurface("Unable to create the requested canvas size.", "Expand Canvas");
                return false;
            }
            var selectionBefore = Selection;
            var shapesBefore = CloneAnnotations();
            var textsBefore = CloneTextAnnotations();
            var layersBefore = CloneLayers();

            var view = viewport.Metrics;
            bool showAlpha = viewport.AlphaViewEnabled;
            viewport.Image = expanded;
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

            if (!Selection.IsEmpty)
                Selection = new Rectangle(Selection.Location.Add(offset), Selection.Size);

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

        private static void FillExpandedCanvas(Bitmap source, Bitmap result, Point offset)
        {
            CopyImageResolution(source, result);
            using var graphics = Graphics.FromImage(result);
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.CompositingMode = CompositingMode.SourceCopy;

            int right = offset.X + source.Width;
            int bottom = offset.Y + source.Height;
            int rightPadding = result.Width - right;
            int bottomPadding = result.Height - bottom;
            graphics.DrawImage(source, new Rectangle(offset, source.Size), new Rectangle(Point.Empty, source.Size), GraphicsUnit.Pixel);
            DrawPadding(new Rectangle(0, offset.Y, offset.X, source.Height), new Rectangle(0, 0, 1, source.Height));
            DrawPadding(new Rectangle(right, offset.Y, rightPadding, source.Height), new Rectangle(source.Width - 1, 0, 1, source.Height));
            DrawPadding(new Rectangle(offset.X, 0, source.Width, offset.Y), new Rectangle(0, 0, source.Width, 1));
            DrawPadding(new Rectangle(offset.X, bottom, source.Width, bottomPadding), new Rectangle(0, source.Height - 1, source.Width, 1));
            DrawPadding(new Rectangle(0, 0, offset.X, offset.Y), new Rectangle(0, 0, 1, 1));
            DrawPadding(new Rectangle(right, 0, rightPadding, offset.Y), new Rectangle(source.Width - 1, 0, 1, 1));
            DrawPadding(new Rectangle(0, bottom, offset.X, bottomPadding), new Rectangle(0, source.Height - 1, 1, 1));
            DrawPadding(new Rectangle(right, bottom, rightPadding, bottomPadding), new Rectangle(source.Width - 1, source.Height - 1, 1, 1));
            void DrawPadding(Rectangle destination, Rectangle edge)
            {
                if (destination.Width > 0 && destination.Height > 0)
                    graphics.DrawImage(source, destination, edge, GraphicsUnit.Pixel);
            }
        }
    }
}
