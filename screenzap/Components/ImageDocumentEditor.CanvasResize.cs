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
                ResizeCanvas(bounds, keepContentPosition: true, smart: IsCtrlModifierDown());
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

        private bool ExecuteExpandCanvas(bool smart)
        {
            var bounds = GetImageBounds();
            bounds.Inflate(ExpandCanvasPaddingPixels, ExpandCanvasPaddingPixels);
            return ResizeCanvas(bounds, keepContentPosition: false, smart: smart);
        }

        internal Action<Func<CancellationToken, Task>>? RunCanvasFill { get; set; }

        private bool ResizeCanvas(Rectangle bounds, bool keepContentPosition, bool smart)
        {
            var oldBounds = GetImageBounds();
            var retained = Rectangle.Intersect(oldBounds, bounds);
            if (!HasEditableImage || viewport.Image is not Bitmap source || bounds == oldBounds ||
                retained.Width <= 0 || retained.Height <= 0)
                return false;

            var offset = new Point(-bounds.Left, -bounds.Top);
            var pattern = Rectangle.Intersect(oldBounds, Selection);
            bool expanding = !oldBounds.Contains(bounds);
            Bitmap? canvas = null;
            try
            {
                canvas = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
                CopyImageResolution(source, canvas);
                var dest = new Rectangle(retained.Location.Add(offset), retained.Size);
                using (var graphics = Graphics.FromImage(canvas))
                {
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                    graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    if (expanding && !smart)
                        DrawEdgePadding(graphics, source, canvas.Size, retained, dest);
                    else if (expanding && pattern.Width > 0 && pattern.Height > 0)
                    {
                        using var tile = CanvasPattern.CreateTile(source, pattern, bounds, out var origin);
                        using var brush = new TextureBrush(tile, WrapMode.Tile);
                        brush.TranslateTransform(origin.X + offset.X, origin.Y + offset.Y);
                        graphics.ExcludeClip(dest);
                        graphics.FillRectangle(brush, 0, 0, canvas.Width, canvas.Height);
                        graphics.ResetClip();
                    }
                    graphics.DrawImage(source, dest, retained, GraphicsUnit.Pixel);
                }

                if (smart && expanding && (pattern.Width <= 0 || pattern.Height <= 0))
                {
                    if (RunCanvasFill == null) return false;
                    long revision = SurfaceRevision;
                    var selection = Selection;
                    var input = canvas;
                    RunCanvasFill(async token =>
                    {
                        using (input)
                        {
                            var filled = await ObjectRemovalFilter.OutpaintAsync(input, dest, token);
                            if (token.IsCancellationRequested || IsDisposed || viewport.Image != source ||
                                revision != SurfaceRevision || Selection != selection)
                            {
                                filled.Dispose();
                                token.ThrowIfCancellationRequested();
                                throw new InvalidOperationException("The image or selection changed. Please try again.");
                            }
                            CopyImageResolution(input, filled);
                            CommitCanvas(filled, source, bounds, offset, keepContentPosition);
                        }
                    });
                    canvas = null;
                }
                else
                {
                    CommitCanvas(canvas, source, bounds, offset, keepContentPosition);
                    canvas = null;
                }
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or ExternalException or OutOfMemoryException)
            {
                NotifySurface("Unable to create the requested canvas size.", "Resize Canvas");
                return false;
            }
            finally { canvas?.Dispose(); }
        }

        private static void DrawEdgePadding(Graphics graphics, Bitmap source, Size result, Rectangle retained, Rectangle dest)
        {
            int rightPadding = result.Width - dest.Right;
            int bottomPadding = result.Height - dest.Bottom;
            int lastX = retained.Right - 1;
            int lastY = retained.Bottom - 1;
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

        private void CommitCanvas(Bitmap resized, Bitmap source, Rectangle bounds, Point offset, bool keepContentPosition)
        {
            var oldBounds = GetImageBounds();
            var afterImage = (Bitmap)resized.Clone();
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
        }
    }
}
