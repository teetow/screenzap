using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Windows.Forms;

namespace screenzap
{
    public partial class ImageDocumentEditor
    {
        private static RectangleF ResizeBounds(RectangleF start, ResizeMode grip, PointF delta,
            bool proportional, bool symmetric, RectangleF? limit = null, bool allowFlip = false)
        {
            int horizontal = grip switch
            {
                ResizeMode.ResizeL or ResizeMode.ResizeTL or ResizeMode.ResizeBL => -1,
                ResizeMode.ResizeR or ResizeMode.ResizeTR or ResizeMode.ResizeBR => 1,
                _ => 0
            };
            int vertical = grip switch
            {
                ResizeMode.ResizeT or ResizeMode.ResizeTL or ResizeMode.ResizeTR => -1,
                ResizeMode.ResizeB or ResizeMode.ResizeBL or ResizeMode.ResizeBR => 1,
                _ => 0
            };
            int anchorX = symmetric ? 0 : horizontal;
            int anchorY = symmetric ? 0 : vertical;
            // An edge holds the opposite edge fixed and centers any proportional change
            // on the other axis. Alt anchors both axes at the original center.
            float fixedX = start.Left + (1 - anchorX) * start.Width / 2f;
            float fixedY = start.Top + (1 - anchorY) * start.Height / 2f;
            float multiplier = symmetric ? 2f : 1f;
            float width = start.Width + horizontal * delta.X * multiplier;
            float height = start.Height + vertical * delta.Y * multiplier;
            if (allowFlip && !symmetric && !proportional)
            {
                if (width < 0f)
                    anchorX = -anchorX;
                if (height < 0f)
                    anchorY = -anchorY;
                width = Math.Abs(width);
                height = Math.Abs(height);
            }

            float minWidth = Math.Min(1f, start.Width);
            float minHeight = Math.Min(1f, start.Height);
            float maxWidth = limit is { } outer ? AvailableExtent(fixedX, anchorX, outer.Left, outer.Right) : float.PositiveInfinity;
            float maxHeight = limit is { } bounds ? AvailableExtent(fixedY, anchorY, bounds.Top, bounds.Bottom) : float.PositiveInfinity;
            if (proportional)
            {
                float widthChange = (width - start.Width) / start.Width;
                float heightChange = (height - start.Height) / start.Height;
                float change = Math.Abs(widthChange) >= Math.Abs(heightChange) ? widthChange : heightChange;
                float minScale = Math.Max(minWidth / start.Width, minHeight / start.Height);
                float maxScale = Math.Min(maxWidth / start.Width, maxHeight / start.Height);
                float scale = Math.Clamp(1f + change, minScale, Math.Max(minScale, maxScale));
                width = start.Width * scale;
                height = start.Height * scale;
            }
            else
            {
                width = Math.Clamp(width, minWidth, Math.Max(minWidth, maxWidth));
                height = Math.Clamp(height, minHeight, Math.Max(minHeight, maxHeight));
            }

            return new RectangleF(fixedX - (1 - anchorX) * width / 2f,
                fixedY - (1 - anchorY) * height / 2f, width, height);

            static float AvailableExtent(float anchor, int direction, float min, float max) => direction switch
            {
                -1 => anchor - min,
                1 => max - anchor,
                _ => 2f * Math.Min(anchor - min, max - anchor)
            };
        }

        private PointF GetImageDragDelta(Point start, Point end)
        {
            float zoom = (float)viewport.ZoomLevel;
            return new PointF(MathF.Round((end.X - start.X) / zoom), MathF.Round((end.Y - start.Y) / zoom));
        }

        private static Rectangle RoundResizeBounds(RectangleF bounds)
        {
            // Round ties in the same direction so a one-pixel extent stays one pixel.
            static int RoundEdge(float edge) => (int)MathF.Floor(edge + 0.5f);
            return Rectangle.FromLTRB(RoundEdge(bounds.Left), RoundEdge(bounds.Top),
                RoundEdge(bounds.Right), RoundEdge(bounds.Bottom));
        }

        internal bool ExecuteResizeImageForDiagnostics(Size targetSize, InterpolationMode interpolationMode = InterpolationMode.HighQualityBicubic)
        {
            return ExecuteResizeImage(targetSize, interpolationMode);
        }

        private bool ExecuteResizeImage(Size targetSize, InterpolationMode interpolationMode)
        {
            if (!HasEditableImage || viewport.Image == null || targetSize.Width < 1 || targetSize.Height < 1 || targetSize == viewport.Image.Size)
            {
                return false;
            }

            FinalizeActiveTextAnnotation();
            var sourceImage = viewport.Image;
            var sourceSize = sourceImage.Size;
            float scaleX = (float)targetSize.Width / sourceSize.Width;
            float scaleY = (float)targetSize.Height / sourceSize.Height;
            float contentScale = (float)Math.Sqrt(scaleX * scaleY);
            var beforeImage = new Bitmap(sourceImage);
            var selectionBefore = Selection;
            var shapesBefore = CloneAnnotations();
            var textsBefore = CloneTextAnnotations();
            var layersBefore = CloneLayers();
            var afterImage = new Bitmap(targetSize.Width, targetSize.Height, PixelFormat.Format32bppArgb);
            CopyImageResolution(sourceImage, afterImage);
            using (var graphics = Graphics.FromImage(afterImage))
            using (var attributes = new ImageAttributes())
            {
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.CompositingQuality = CompositingQuality.HighQuality;
                graphics.InterpolationMode = interpolationMode;
                graphics.PixelOffsetMode = interpolationMode == InterpolationMode.NearestNeighbor ? PixelOffsetMode.Half : PixelOffsetMode.HighQuality;
                graphics.SmoothingMode = SmoothingMode.HighQuality;
                graphics.DrawImage(sourceImage, new Rectangle(Point.Empty, targetSize), 0, 0, sourceSize.Width, sourceSize.Height, GraphicsUnit.Pixel, attributes);
            }

            viewport.Image = new Bitmap(afterImage);
            ScaleEditableContent(scaleX, scaleY, contentScale, targetSize);
            isPlaceholderImage = false;
            var selectionAfter = Selection;
            var shapesAfter = CloneAnnotations();
            var textsAfter = CloneTextAnnotations();
            var layersAfter = CloneLayers();
            PushUndoStep(Rectangle.Empty, beforeImage, afterImage, selectionBefore, selectionAfter, replacesImage: true, shapesBefore: shapesBefore, shapesAfter: shapesAfter, textsBefore: textsBefore, textsAfter: textsAfter, layersBefore: layersBefore, layersAfter: layersAfter);
            RecenterViewportAfterImageChange(resizeWindow: true);
            if (selectedTextAnnotation != null)
            {
            }

            viewport.Invalidate();
            return true;
        }

        private void ScaleEditableContent(float scaleX, float scaleY, float contentScale, Size targetSize)
        {
            Selection = ScaleRectangle(Selection, scaleX, scaleY);
            Selection = Rectangle.Intersect(new Rectangle(Point.Empty, targetSize), Selection);
            foreach (var shape in annotationShapes)
            {
                shape.Start = ScalePoint(shape.Start, scaleX, scaleY);
                shape.End = ScalePoint(shape.End, scaleX, scaleY);
                shape.LineThickness = Math.Max(0.1f, shape.LineThickness * contentScale);
                if (shape.Points != null)
                {
                    for (int index = 0; index < shape.Points.Count; index++)
                    {
                        shape.Points[index] = ScalePoint(shape.Points[index], scaleX, scaleY);
                    }

                    if (shape.Points.Count > 0)
                    {
                        shape.Start = shape.Points[0];
                        shape.End = shape.Points[shape.Points.Count - 1];
                    }
                }
            }

            foreach (var annotation in textAnnotations)
            {
                annotation.Position = ScalePoint(annotation.Position, scaleX, scaleY);
                annotation.FontSize = Math.Max(0.1f, annotation.FontSize * contentScale);
                annotation.OutlineThickness = Math.Max(0f, annotation.OutlineThickness * contentScale);
            }

            foreach (var layer in imageLayers)
            {
                var frame = layer.Frame;
                layer.Frame = new RectangleF(frame.X * scaleX, frame.Y * scaleY, frame.Width * scaleX, frame.Height * scaleY);
            }
        }

        private static Point ScalePoint(Point point, float scaleX, float scaleY)
        {
            return new Point((int)Math.Round(point.X * scaleX, MidpointRounding.AwayFromZero), (int)Math.Round(point.Y * scaleY, MidpointRounding.AwayFromZero));
        }

        private static Rectangle ScaleRectangle(Rectangle rectangle, float scaleX, float scaleY)
        {
            if (rectangle.IsEmpty)
            {
                return Rectangle.Empty;
            }

            int left = (int)Math.Round(rectangle.Left * scaleX, MidpointRounding.AwayFromZero);
            int top = (int)Math.Round(rectangle.Top * scaleY, MidpointRounding.AwayFromZero);
            int right = (int)Math.Round(rectangle.Right * scaleX, MidpointRounding.AwayFromZero);
            int bottom = (int)Math.Round(rectangle.Bottom * scaleY, MidpointRounding.AwayFromZero);
            return Rectangle.FromLTRB(left, top, right, bottom);
        }

        private static void CopyImageResolution(Image source, Bitmap target)
        {
            if (source.HorizontalResolution <= 0f || source.VerticalResolution <= 0f)
            {
                return;
            }

            try
            {
                target.SetResolution(source.HorizontalResolution, source.VerticalResolution);
            }
            catch (ArgumentException)
            {
            // Some clipboard providers publish invalid DPI metadata. Pixel dimensions
            // are authoritative for this operation, so keep the bitmap default DPI.
            }
        }
    }
}
