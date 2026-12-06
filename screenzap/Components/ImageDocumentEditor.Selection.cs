using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using screenzap.Components.Shared;
using screenzap.lib;

namespace screenzap
{
    public partial class ImageDocumentEditor
    {
        private Point MouseInPixel;
        private Point MouseOutPixel;
        private Point rubberBandStartClient;
        private bool isDrawingRubberBand;
        private bool isMovingSelection;
        private Point MoveInPixel;
        private bool isCtrlStampingSelection;
        private bool isAltCloningSelection;
        private bool selectionStampApplied;
        private Bitmap? selectionStampSource;
        private Bitmap? selectionStampBeforeImage;
        private Point selectionStampLastLocation;
        private Rectangle selectionStampSelectionBefore;
        private Bitmap? selectionCloneSource;
        private Bitmap? selectionCloneBeforeImage;
        private Rectangle selectionCloneSelectionBefore;
        private bool selectionCloneApplied;
        private bool isCtrlResizingSelection;
        private Bitmap? selectionResizeSource;
        private Bitmap? selectionResizeBeforeImage;
        private Rectangle selectionResizeSelectionBefore;
        private Rectangle _selection;
        private SelectionMetrics _selectionMetrics = SelectionMetrics.Empty;
        private Rectangle Selection
        {
            get => _selection;
            set
            {
                _selection = value;
                UpdateSelectionMetrics();
            }
        }

        internal SelectionMetrics SelectionDiagnostics => _selectionMetrics;

        internal void SetSelectionForDiagnostics(Rectangle selection)
        {
            Selection = selection;
        }

        private void UpdateSelectionMetrics()
        {
            var bounds = GetImageBounds();
            _selectionMetrics = SelectionMetrics.From(_selection, bounds);
        }

        private Rectangle SelectionGrabOrigin;
        private ResizeMode rzMode;
        private bool isPanning;
        private void DrawMarchingAntsRectangle(Graphics graphics, Rectangle rect, float lineWidth)
        {
            if (rect.Width <= 0 || rect.Height <= 0)
            {
                return;
            }

            using (var whitePen = new Pen(Color.White, lineWidth))
            using (var blackPen = new Pen(Color.Black, lineWidth))
            {
                whitePen.DashStyle = DashStyle.Custom;
                blackPen.DashStyle = DashStyle.Custom;
                whitePen.DashPattern = new[]
                {
                    2f,
                    2f
                };
                blackPen.DashPattern = new[]
                {
                    2f,
                    2f
                };
                whitePen.DashOffset = 0f;
                blackPen.DashOffset = 2f;
                graphics.DrawRectangle(whitePen, rect);
                graphics.DrawRectangle(blackPen, rect);
            }
        }

        private static readonly Dictionary<ResizeMode, EditorCursor> ResizeCursors = new Dictionary<ResizeMode, EditorCursor>
        {
            {
                ResizeMode.ResizeTL,
                EditorCursor.SizeNWSE
            },
            {
                ResizeMode.ResizeT,
                EditorCursor.SizeNS
            },
            {
                ResizeMode.ResizeTR,
                EditorCursor.SizeNESW
            },
            {
                ResizeMode.ResizeL,
                EditorCursor.SizeWE
            },
            {
                ResizeMode.ResizeR,
                EditorCursor.SizeWE
            },
            {
                ResizeMode.ResizeBL,
                EditorCursor.SizeNESW
            },
            {
                ResizeMode.ResizeB,
                EditorCursor.SizeNS
            },
            {
                ResizeMode.ResizeBR,
                EditorCursor.SizeNWSE
            },
            {
                ResizeMode.Move,
                EditorCursor.SizeAll
            }
        };
        private readonly int rzTolerance = 5;
        private decimal _zoomlevel = 1;
        private decimal ZoomLevel
        {
            get => viewport?.ZoomLevel ?? _zoomlevel;
            set
            {
                _zoomlevel = value;
                if (viewport != null)
                {
                    viewport.ZoomLevel = value;
                    _zoomlevel = viewport.ZoomLevel;
                }
            }
        }

        private readonly decimal[] ZoomLevels =
        {
            0.025m,
            0.05m,
            0.1m,
            0.2m,
            0.3m,
            0.4m,
            0.5m,
            0.75m,
            1m,
            1.25m,
            1.5m,
            2m,
            3m,
            4m,
            5m,
            6m,
            7m,
            8m,
            12m,
            16m,
            24m,
            32m,
            48m,
            64m
        };
        private decimal FindZoomIn(decimal level)
        {
            var levels = ZoomLevels.OrderBy(n => n).Where(n => n > level);
            return levels.Count() > 0 ? levels.ElementAt(0) : level;
        }

        private decimal FindZoomOut(decimal level)
        {
            var levels = ZoomLevels.OrderByDescending(n => n).Where(n => n < level);
            return levels.Count() > 0 ? levels.ElementAt(0) : level;
        }

        private void ClearSelection()
        {
            Selection = new Rectangle(0, 0, 0, 0);
        }

        private void SetSelectionEdge(Point pixel)
        {
            if (rzMode == ResizeMode.ResizeTL)
                Selection = RectangleExt.fromPoints(pixel, new Point(Selection.Right, Selection.Bottom));
            if (rzMode == ResizeMode.ResizeT)
                Selection = RectangleExt.fromPoints(new Point(Selection.Left, pixel.Y), new Point(Selection.Right, Selection.Bottom));
            if (rzMode == ResizeMode.ResizeTR)
                Selection = RectangleExt.fromPoints(new Point(Selection.Left, pixel.Y), new Point(pixel.X, Selection.Bottom));
            if (rzMode == ResizeMode.ResizeL)
                Selection = RectangleExt.fromPoints(new Point(pixel.X, Selection.Y), new Point(Selection.Right, Selection.Bottom));
            if (rzMode == ResizeMode.ResizeR)
                Selection = RectangleExt.fromPoints(new Point(Selection.Left, Selection.Top), new Point(pixel.X, Selection.Bottom));
            if (rzMode == ResizeMode.ResizeBL)
                Selection = RectangleExt.fromPoints(new Point(pixel.X, Selection.Top), new Point(Selection.Right, pixel.Y));
            if (rzMode == ResizeMode.ResizeB)
                Selection = RectangleExt.fromPoints(new Point(Selection.Left, Selection.Top), new Point(Selection.Right, pixel.Y));
            if (rzMode == ResizeMode.ResizeBR)
                Selection = RectangleExt.fromPoints(new Point(Selection.Left, Selection.Top), pixel);
            if (rzMode == ResizeMode.Move)
            {
                var Delta = MouseInPixel.Subtract(pixel);
                // The marquee moves freely, past the canvas edge if taken there — pixel
                // operations (stamp/clone/copy/crop/...) all clip to the image themselves.
                Selection = new Rectangle(new Point(SelectionGrabOrigin.X - Delta.X, SelectionGrabOrigin.Y - Delta.Y), Selection.Size);
                return;
            }

            Selection = ClampToImage(Selection);
        }

        // Tri-state, same contract as isShiftHeld_TestOverride: null reads the keyboard.
        private bool? isCtrlHeld_TestOverride;
        private bool? isAltHeld_TestOverride;
        private bool IsCtrlModifierDown() => isCtrlHeld_TestOverride ?? (ModifierKeys & Keys.Control) == Keys.Control;
        private bool IsAltModifierDown() => isAltHeld_TestOverride ?? (ModifierKeys & Keys.Alt) == Keys.Alt;
        private bool IsShiftModifierDown() => isShiftHeld_TestOverride ?? (ModifierKeys & Keys.Shift) == Keys.Shift;
        /// <summary>
        /// A stamp/clone gesture can only pick up on-canvas pixels. When it starts on a marquee
        /// that rests partially off-canvas (left there by a previous gesture), snap the marquee
        /// to the captured region so the stamped content stays aligned with the ants.
        /// </summary>
        private void ReanchorSelectionToCapturedRegion(Rectangle capturedRegion)
        {
            if (Selection != capturedRegion)
            {
                Selection = capturedRegion;
                SelectionGrabOrigin = capturedRegion;
            }
        }

        private Point ApplyCloneStampAxisLock(Point cursorPixel)
        {
            if (rzMode != ResizeMode.Move || !IsShiftModifierDown() || (!isCtrlStampingSelection && !isAltCloningSelection))
            {
                return cursorPixel;
            }

            var dx = cursorPixel.X - MouseInPixel.X;
            var dy = cursorPixel.Y - MouseInPixel.Y;
            if (dx == 0 && dy == 0)
            {
                return cursorPixel;
            }

            return Math.Abs(dx) >= Math.Abs(dy) ? new Point(cursorPixel.X, MouseInPixel.Y) : new Point(MouseInPixel.X, cursorPixel.Y);
        }

        private void BeginSelectionStampGesture()
        {
            if (isCtrlStampingSelection || !HasEditableImage || Selection.IsEmpty || viewport.Image == null)
            {
                return;
            }

            var sourceRegion = ClampToImage(Selection);
            if (sourceRegion.Width <= 0 || sourceRegion.Height <= 0)
            {
                return;
            }

            selectionStampSource = CaptureRegion(sourceRegion);
            if (selectionStampSource == null)
            {
                return;
            }

            ReanchorSelectionToCapturedRegion(sourceRegion);
            selectionStampBeforeImage = new Bitmap(viewport.Image);
            selectionStampSelectionBefore = Selection;
            selectionStampLastLocation = Selection.Location;
            selectionStampApplied = false;
            isCtrlStampingSelection = true;
        }

        private void EndSelectionStampGesture()
        {
            if (!isCtrlStampingSelection)
            {
                selectionStampSource = null;
                selectionStampBeforeImage = null;
                selectionStampApplied = false;
                return;
            }

            if (selectionStampApplied && selectionStampBeforeImage != null && viewport.Image != null)
            {
                var afterSnapshot = new Bitmap(viewport.Image);
                PushUndoStep(Rectangle.Empty, selectionStampBeforeImage, afterSnapshot, selectionStampSelectionBefore, Selection, true);
                selectionStampBeforeImage = null;
            }
            else
            {
                selectionStampBeforeImage = null;
            }

            selectionStampSource = null;
            selectionStampApplied = false;
            isCtrlStampingSelection = false;
        }

        private void BeginSelectionCloneGesture()
        {
            if (isAltCloningSelection || !HasEditableImage || Selection.IsEmpty || viewport.Image == null)
            {
                return;
            }

            var sourceRegion = ClampToImage(Selection);
            if (sourceRegion.Width <= 0 || sourceRegion.Height <= 0)
            {
                return;
            }

            selectionCloneSource = CaptureRegion(sourceRegion);
            if (selectionCloneSource == null)
            {
                return;
            }

            ReanchorSelectionToCapturedRegion(sourceRegion);
            selectionCloneBeforeImage = new Bitmap(viewport.Image);
            selectionCloneSelectionBefore = Selection;
            selectionCloneApplied = false;
            isAltCloningSelection = true;
        }

        private void EndSelectionCloneGesture()
        {
            if (!isAltCloningSelection)
            {
                selectionCloneSource = null;
                selectionCloneBeforeImage = null;
                selectionCloneApplied = false;
                return;
            }

            if (selectionCloneSource != null && viewport.Image != null && Selection.Location != selectionCloneSelectionBefore.Location)
            {
                using (var g = Graphics.FromImage(viewport.Image))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    StampClonedSelectionAt(g, Selection.Location);
                }
            }

            if (selectionCloneApplied && selectionCloneBeforeImage != null && viewport.Image != null)
            {
                var afterSnapshot = new Bitmap(viewport.Image);
                PushUndoStep(Rectangle.Empty, selectionCloneBeforeImage, afterSnapshot, selectionCloneSelectionBefore, Selection, true);
                selectionCloneBeforeImage = null;
            }
            else
            {
                selectionCloneBeforeImage = null;
            }

            selectionCloneSource = null;
            selectionCloneApplied = false;
            isAltCloningSelection = false;
            viewport.Invalidate();
        }

        private void BeginCtrlResizeGesture()
        {
            if (isCtrlResizingSelection || !HasEditableImage || Selection.IsEmpty || viewport.Image == null)
                return;
            var sourceRegion = ClampToImage(Selection);
            if (sourceRegion.Width <= 0 || sourceRegion.Height <= 0)
                return;
            selectionResizeSource = CaptureRegion(sourceRegion);
            if (selectionResizeSource == null)
                return;
            selectionResizeBeforeImage = new Bitmap(viewport.Image);
            selectionResizeSelectionBefore = Selection;
            isCtrlResizingSelection = true;
        }

        private void EndCtrlResizeGesture()
        {
            if (!isCtrlResizingSelection)
            {
                selectionResizeSource = null;
                selectionResizeBeforeImage = null;
                return;
            }

            if (selectionResizeSource != null && viewport.Image != null && Selection != selectionResizeSelectionBefore)
            {
                var dest = ClampToImage(Selection);
                if (dest.Width > 0 && dest.Height > 0)
                {
                    using (var g = Graphics.FromImage(viewport.Image))
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.DrawImage(selectionResizeSource, dest);
                    }

                    var afterSnapshot = new Bitmap(viewport.Image);
                    PushUndoStep(Rectangle.Empty, selectionResizeBeforeImage, afterSnapshot, selectionResizeSelectionBefore, Selection, true);
                    selectionResizeBeforeImage = null;
                }
                else
                {
                    selectionResizeBeforeImage = null;
                }
            }
            else
            {
                selectionResizeBeforeImage = null;
            }

            selectionResizeSource = null;
            isCtrlResizingSelection = false;
            viewport.Invalidate();
        }

        private void StampClonedSelectionAt(Graphics g, Point location)
        {
            if (selectionCloneSource == null)
            {
                return;
            }

            var destination = new Rectangle(location, selectionCloneSource.Size);
            var clampedDestination = ClampToImage(destination);
            if (clampedDestination.Width <= 0 || clampedDestination.Height <= 0)
            {
                return;
            }

            var sourceRect = new Rectangle(clampedDestination.X - destination.X, clampedDestination.Y - destination.Y, clampedDestination.Width, clampedDestination.Height);
            g.DrawImage(selectionCloneSource, clampedDestination, sourceRect, GraphicsUnit.Pixel);
            selectionCloneApplied = true;
        }

        private void ApplySelectionStampAlongPath(Point from, Point to)
        {
            if (!isCtrlStampingSelection || selectionStampSource == null || viewport.Image == null)
            {
                return;
            }

            var canvas = viewport.Image;
            using (var g = Graphics.FromImage(canvas))
            {
                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                foreach (var point in EnumerateLinePoints(from, to))
                {
                    if (point == from)
                    {
                        continue;
                    }

                    StampSelectionAt(g, point);
                }
            }
        }

        private void StampSelectionAt(Graphics g, Point location)
        {
            if (selectionStampSource == null)
            {
                return;
            }

            var destination = new Rectangle(location, selectionStampSource.Size);
            var clampedDestination = ClampToImage(destination);
            if (clampedDestination.Width <= 0 || clampedDestination.Height <= 0)
            {
                return;
            }

            var sourceRect = new Rectangle(clampedDestination.X - destination.X, clampedDestination.Y - destination.Y, clampedDestination.Width, clampedDestination.Height);
            g.DrawImage(selectionStampSource, clampedDestination, sourceRect, GraphicsUnit.Pixel);
            selectionStampApplied = true;
        }

        private IEnumerable<Point> EnumerateLinePoints(Point from, Point to)
        {
            int x0 = from.X;
            int y0 = from.Y;
            int x1 = to.X;
            int y1 = to.Y;
            int dx = Math.Abs(x1 - x0);
            int dy = Math.Abs(y1 - y0);
            int sx = x0 < x1 ? 1 : -1;
            int sy = y0 < y1 ? 1 : -1;
            int err = dx - dy;
            while (true)
            {
                yield return new Point(x0, y0);
                if (x0 == x1 && y0 == y1)
                {
                    break;
                }

                int e2 = err * 2;
                if (e2 > -dy)
                {
                    err -= dy;
                    x0 += sx;
                }

                if (e2 < dx)
                {
                    err += dx;
                    y0 += sy;
                }
            }
        }

        /// <summary>
        /// Arrow keys act on the active marquee: plain arrows move it without touching pixels,
        /// Ctrl+Arrow stamps (mirrors ctrl-drag) and Alt+Arrow clones (mirrors alt-drag); Shift
        /// accelerates any of them to 10px per press. Each press nudges by image pixels, and a
        /// stamp/clone gesture stays open so repeated presses accumulate into a single undo
        /// step, closed when the modifier key is released (see HandleKeyUp) or when the
        /// mouse takes over.
        /// </summary>
        private bool TryHandleMarqueeArrowKey(Keys keyData)
        {
            var code = keyData & Keys.KeyCode;
            bool ctrl = (keyData & Keys.Control) == Keys.Control;
            bool alt = (keyData & Keys.Alt) == Keys.Alt;
            bool shift = (keyData & Keys.Shift) == Keys.Shift;
            // Ctrl+Alt combinations are left for the system (e.g. display rotation hotkeys).
            if (ctrl && alt)
                return false;
            if (!HasEditableImage || Selection.IsEmpty || viewport?.Image == null)
                return false;
            if (isStraightenToolActive || isCensorToolActive)
                return false;
            if (activeTextAnnotation?.IsEditing == true)
                return false;
            // A drag gesture owns the selection while it is in flight.
            if (IsMouseGestureInFlight)
                return false;
            int step = shift ? 10 : 1;
            var delta = code switch
            {
                Keys.Left => new Size(-step, 0),
                Keys.Right => new Size(step, 0),
                Keys.Up => new Size(0, -step),
                Keys.Down => new Size(0, step),
                _ => Size.Empty,
            };
            if (delta.IsEmpty)
                return false;
            if (ctrl)
            {
                if (isAltCloningSelection)
                    EndSelectionCloneGesture();
                if (!isCtrlStampingSelection)
                    BeginSelectionStampGesture();
                if (!isCtrlStampingSelection)
                    return false;
                Selection = new Rectangle(Point.Add(Selection.Location, delta), Selection.Size);
                ApplySelectionStampAlongPath(selectionStampLastLocation, Selection.Location);
                selectionStampLastLocation = Selection.Location;
            }
            else if (alt)
            {
                if (isCtrlStampingSelection)
                    EndSelectionStampGesture();
                if (!isAltCloningSelection)
                    BeginSelectionCloneGesture();
                if (!isAltCloningSelection)
                    return false;
                Selection = new Rectangle(Point.Add(Selection.Location, delta), Selection.Size);
            }
            else
            {
                Selection = new Rectangle(Point.Add(Selection.Location, delta), Selection.Size);
            }

            viewport.Invalidate();
            return true;
        }

        private void HandleMouseWheel(object? sender, MouseEventArgs e)
        {
            if (viewport?.Image == null)
                return;
            var cursorInViewport = e.Location;
            if (Math.Abs(e.Delta) == 0)
                return;
            var nextZoom = e.Delta > 0 ? FindZoomIn(ZoomLevel) : FindZoomOut(ZoomLevel);
            viewport.ZoomAround(nextZoom, cursorInViewport);
            _zoomlevel = viewport.ZoomLevel;
        }

        private static bool IsClose(int a, int b, int tolerance) => Math.Abs(a - b) < tolerance;
        private static bool IsWithin(int val, int a, int b) => val >= Math.Min(a, b) && val <= Math.Max(a, b);
        /// <summary>
        /// Screen-space width of the marquee's grip band, capped so a small selection keeps a
        /// grabbable core. Uncapped, every point of a 1px marquee sits inside a corner grip, so
        /// the grips answer first and the selection can never be moved, stamped, or cloned —
        /// exactly the case zooming in is supposed to make easy. A third of the shorter on-screen
        /// side leaves the middle third free: a 1px marquee at 32x gets 5px grips around a 22px
        /// core, while at 1x it gets no grips at all (zoom in to resize it).
        /// </summary>
        private int GetResizeGripTolerance(Rectangle clientSelection) => Math.Min(rzTolerance, Math.Min(clientSelection.Width, clientSelection.Height) / 3);
        /// <summary>
        /// Which part of the marquee a cursor position lands on. <paramref name = "clientPt"/> is a
        /// raw viewport client point: the hit test deliberately does NOT route it through image
        /// pixel space first, because ClientToPixel rounds to the nearest image pixel and the trip
        /// back out snaps the point onto the zoom grid. At 8x and above that snapping put every
        /// interior click straight onto an edge or corner, so the grips swallowed the whole
        /// marquee no matter how far it had been zoomed open.
        /// </summary>
        private ResizeMode GetResizeMode(Point clientPt)
        {
            var formSelection = ImageToViewport(Selection);
            var handle = GetRectangleResizeMode(clientPt, formSelection, GetResizeGripTolerance(formSelection));
            if (handle != ResizeMode.None)
                return handle;
            return formSelection.Contains(clientPt) ? ResizeMode.Move : ResizeMode.None;
        }

        private static ResizeMode GetRectangleResizeMode(Point clientPt, Rectangle bounds, int tolerance)
        {
            if (tolerance <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
                return ResizeMode.None;

            // Keep the outside band usable even when the canvas is zoomed out. Cap the
            // inside band to keep adjacent corners from claiming each other's hit areas.
            int horizontal = Math.Min(tolerance, Math.Max(1, bounds.Width / 3));
            int vertical = Math.Min(tolerance, Math.Max(1, bounds.Height / 3));
            bool left = IsClose(clientPt.X, bounds.Left, clientPt.X < bounds.Left ? tolerance : horizontal);
            bool right = IsClose(clientPt.X, bounds.Right, clientPt.X > bounds.Right ? tolerance : horizontal);
            bool top = IsClose(clientPt.Y, bounds.Top, clientPt.Y < bounds.Top ? tolerance : vertical);
            bool bottom = IsClose(clientPt.Y, bounds.Bottom, clientPt.Y > bounds.Bottom ? tolerance : vertical);
            if (top && right)
                return ResizeMode.ResizeTR;
            if (bottom && right)
                return ResizeMode.ResizeBR;
            if (bottom && left)
                return ResizeMode.ResizeBL;
            if (top && left)
                return ResizeMode.ResizeTL;
            if (IsWithin(clientPt.X, bounds.Left, bounds.Right))
            {
                if (top)
                    return ResizeMode.ResizeT;
                if (bottom)
                    return ResizeMode.ResizeB;
            }

            if (IsWithin(clientPt.Y, bounds.Top, bounds.Bottom))
            {
                if (left)
                    return ResizeMode.ResizeL;
                if (right)
                    return ResizeMode.ResizeR;
            }
            return ResizeMode.None;
        }

        private void ViewportMouseDoubleClick(object? sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && !IsExpandingCanvas)
            {
                HandleTextToolDoubleClick(ViewportToImage(e.Location), e.Location);
            }
        }

        private void ViewportMouseDown(object sender, MouseEventArgs e)
        {
            pointerPosition = e.Location;
            pointerButtons = e.Button;
            // The viewport is not a tab stop, so clicking it does not reliably take focus from
            // sibling controls such as the history thumbnails. Make the user's click authoritative
            // so editor shortcuts are routed back to this ImageDocumentEditor.
            RequestCanvasFocus();
            // The mouse takes the selection over from any open keyboard move/resize gesture;
            // close it here so its presses commit as their own undo step rather than folding
            // into whatever the drag about to start does.
            EndAnnotationKeyTransform();
            EndLayerKeyTransform();
            // Every left press decides afresh whether it grabbed a marquee grip.
            if (e.Button == MouseButtons.Left)
                rzMode = ResizeMode.None;
            if (isStraightenToolActive)
            {
                if (e.Button == MouseButtons.Left)
                {
                    BeginStraightenDrag(e.Location);
                }

                return;
            }

            if (isCensorToolActive)
            {
                if (e.Button == MouseButtons.Left)
                {
                    var pixelPoint = ViewportToImage(e.Location);
                    var region = FindRegionAtPixel(pixelPoint);
                    if (region != null)
                    {
                        region.Selected = !region.Selected;
                        viewport.Invalidate();
                    }
                }

                return;
            }

            if (isFreeRotateToolActive)
            {
                if (e.Button == MouseButtons.Left && !freeRotateTargetBounds.IsEmpty)
                {
                    BeginFreeRotateDrag(e.Location);
                }

                return;
            }

            var cursorPixel = ViewportToImage(e.Location);
            if (e.Button == MouseButtons.Left && HitTestAnnotationHandle(e.Location) != AnnotationHandle.None && HandleAnnotationMouseDown(cursorPixel, e.Location))
            {
                viewport.Invalidate();
                return;
            }

            if (e.Button == MouseButtons.Left && HandleTextToolMouseDown(cursorPixel, e.Location))
            {
                viewport.Invalidate();
                return;
            }

            if (e.Button == MouseButtons.Left && HandleAnnotationMouseDown(cursorPixel, e.Location))
            {
                viewport.Invalidate();
                return;
            }

            // Move-mode: in the default mode (no other tool active), clicking on an image layer
            // (or its handle) selects it / starts drag-translate / starts drag-resize.
            // Annotations and text annotations have already had their chance above; layers sit
            // beneath them in the visual stack, so they hit-test last among content types.
            if (e.Button == MouseButtons.Left && TryBeginLayerInteraction(cursorPixel))
            {
                return;
            }

            var selectionGrip = e.Button == MouseButtons.Left ? GetResizeMode(e.Location) : ResizeMode.None;
            if (e.Button == MouseButtons.Left && selectionGrip == ResizeMode.None)
            {
                var canvasGrip = GetCanvasResizeMode(e.Location);
                if (canvasGrip != ResizeMode.None)
                {
                    BeginCanvasExpansion(canvasGrip, e.Location);
                    return;
                }
            }

            // Click landed on empty canvas in Move mode → deselect any selected content
            // (layer, text annotation, shape annotation) and fall through to the existing
            // rubber-band/resize/pan behavior.
            if (e.Button == MouseButtons.Left)
                DeselectContentOnEmptyCanvas();

            MouseInPixel = cursorPixel;
            MouseOutPixel = MouseInPixel;
            if (e.Button == MouseButtons.Left)
            {
                rzMode = selectionGrip;
                // Recorded for grips too: a press inside the marquee that never travels is a
                // click, and a click dismisses the marquee wherever it lands (see mouse-up).
                rubberBandStartClient = e.Location;
                if (rzMode != ResizeMode.None)
                {
                    SelectionGrabOrigin = Selection;
                    Cursor = ResizeCursors[rzMode];
                }
                else
                {
                    isDrawingRubberBand = true;
                }
            }
            else if (e.Button == MouseButtons.Middle)
            {
                isPanning = true;
                MouseInPixel = e.Location;
                Cursor = EditorCursor.SizeAll;
            }
        }

        private void DeselectContentOnEmptyCanvas()
        {
            bool changed = DeselectImageLayerIfAny();
            if (selectedTextAnnotation != null)
            {
                SelectTextAnnotation(null);
                changed = true;
            }

            if (selectedAnnotation != null)
            {
                SelectAnnotation(null);
                changed = true;
            }

            if (changed)
                viewport.Invalidate();
        }

        private void ViewportMouseMove(object sender, MouseEventArgs e)
        {
            pointerPosition = e.Location;
            pointerButtons = e.Button;
            if (IsExpandingCanvas)
            {
                UpdateCanvasExpansion(e.Location);
                return;
            }

            if (isStraightenToolActive)
            {
                Cursor = HitTestStraightenCorner(e.Location) >= 0 ? EditorCursor.SizeAll : EditorCursor.Cross;
                if (isStraightenDragging && e.Button == MouseButtons.Left)
                {
                    UpdateStraightenDrag(e.Location);
                }

                return;
            }

            if (isCensorToolActive)
            {
                if (e.Button != MouseButtons.Left)
                {
                    var pixelPoint = ViewportToImage(e.Location);
                    Cursor = FindRegionAtPixel(pixelPoint) != null ? EditorCursor.Hand : EditorCursor.Default;
                }

                return;
            }

            if (isFreeRotateToolActive)
            {
                if (isFreeRotateDragging && e.Button == MouseButtons.Left)
                {
                    UpdateFreeRotateDrag(e.Location);
                }
                else
                {
                    Cursor = EditorCursor.Cross;
                }

                return;
            }

            var cursorPixel = ViewportToImage(e.Location);
            if (e.Button == MouseButtons.None)
            {
                var handle = HitTestAnnotationHandle(e.Location);
                SetHoveredAnnotationHandle(handle);
                if (handle != AnnotationHandle.None && HandleAnnotationMouseMove(cursorPixel, e.Location, e.Button))
                {
                    return;
                }
            }

            if (HandleTextToolMouseMove(cursorPixel, e.Location, e.Button))
            {
                return;
            }

            if (HandleAnnotationMouseMove(cursorPixel, e.Location, e.Button))
            {
                return;
            }

            // Move-mode: drag-translate or drag-resize a selected layer.
            if (isLayerInteractionActive && e.Button == MouseButtons.Left)
            {
                UpdateLayerInteraction(cursorPixel);
                Cursor = CursorForLayerHandle(activeLayerHandle);
                return;
            }

            // Hover cursor feedback over a selected layer's handles / body. A match owns the
            // cursor and returns: the selection-hover block further down ends in an
            // unconditional reset to EditorCursor.Default, so letting both run set the grip cursor
            // and then immediately stomped it, once per mouse-move — which reads as the cursor
            // flickering the whole time it is over a hit area.
            if (e.Button == MouseButtons.None && HasSelectedLayer)
            {
                var hoverHandle = HitTestSelectedLayerHandle(cursorPixel);
                if (hoverHandle != ImageLayerHandle.None)
                {
                    Cursor = CursorForLayerHandle(hoverHandle);
                    return;
                }

                if (HitTestLayerBody(cursorPixel)is int idx && idx == selectedLayerIndex)
                {
                    Cursor = EditorCursor.SizeAll;
                    return;
                }
            }

            if (e.Button == MouseButtons.Left)
            {
                if (rzMode != ResizeMode.None)
                {
                    if (rzMode == ResizeMode.Move && IsCtrlModifierDown() && !isCtrlStampingSelection && !isAltCloningSelection)
                    {
                        BeginSelectionStampGesture();
                    }

                    if (rzMode == ResizeMode.Move && !IsCtrlModifierDown() && IsAltModifierDown() && !isAltCloningSelection)
                    {
                        BeginSelectionCloneGesture();
                    }

                    if (rzMode != ResizeMode.Move && IsCtrlModifierDown() && !isCtrlResizingSelection)
                    {
                        BeginCtrlResizeGesture();
                    }

                    SetSelectionEdge(ApplyCloneStampAxisLock(cursorPixel));
                    if (rzMode == ResizeMode.Move)
                    {
                        if (IsCtrlModifierDown())
                        {
                            if (isCtrlStampingSelection)
                            {
                                ApplySelectionStampAlongPath(selectionStampLastLocation, Selection.Location);
                                selectionStampLastLocation = Selection.Location;
                            }
                        }
                        else if (isCtrlStampingSelection)
                        {
                            selectionStampLastLocation = Selection.Location;
                        }
                    }

                    viewport.Invalidate();
                }

                if (isDrawingRubberBand)
                {
                    if (isMovingSelection)
                    {
                        var MoveOffset = cursorPixel.Subtract(MoveInPixel);
                        MouseInPixel = MouseInPixel.Add(MoveOffset);
                        MouseOutPixel = MouseOutPixel.Add(MoveOffset);
                        MoveInPixel = cursorPixel;
                    }
                    else if (ModifierKeys.HasFlag(Keys.Shift))
                    {
                        var dx = cursorPixel.X - MouseInPixel.X;
                        var dy = cursorPixel.Y - MouseInPixel.Y;
                        var square = Math.Max(Math.Abs(dx), Math.Abs(dy));
                        var dirX = dx == 0 ? (dy < 0 ? -1 : 1) : Math.Sign(dx);
                        var dirY = dy == 0 ? (dx < 0 ? -1 : 1) : Math.Sign(dy);
                        MouseOutPixel = new Point(MouseInPixel.X + (dirX * square), MouseInPixel.Y + (dirY * square));
                    }
                    else
                    {
                        MouseOutPixel = cursorPixel;
                    }

                    if (ModifierKeys.HasFlag(Keys.Control))
                    {
                        var delta = MouseOutPixel.Subtract(MouseInPixel);
                        delta = new Point((int)(Math.Round(delta.X / 16.0) * 16), (int)(Math.Round(delta.Y / 16.0) * 16));
                        MouseOutPixel = MouseInPixel.Add(delta);
                    }

                    viewport.Invalidate();
                }
            }
            else if (e.Button == MouseButtons.Middle && isPanning)
            {
                var ofsPoint = e.Location.Subtract(MouseInPixel);
                viewport.PanBy(new Size(ofsPoint));
                MouseInPixel = e.Location;
            }
            else
            {
                var hoverResizeMode = GetResizeMode(e.Location);
                if (hoverResizeMode == ResizeMode.None)
                    hoverResizeMode = GetCanvasResizeMode(e.Location);
                if (hoverResizeMode != ResizeMode.None)
                {
                    Cursor = ResizeCursors[hoverResizeMode];
                }
                else
                {
                    Cursor = EditorCursor.Default;
                }
            }
        }

        private void ViewportMouseUp(object sender, MouseEventArgs e)
        {
            pointerPosition = e.Location;
            pointerButtons = MouseButtons.None;
            if (e.Button == MouseButtons.Left && IsExpandingCanvas)
            {
                EndCanvasExpansion(e.Location);
                return;
            }

            if (isStraightenToolActive)
            {
                if (e.Button == MouseButtons.Left && isStraightenDragging)
                {
                    EndStraightenDrag(e.Location);
                }

                return;
            }

            Cursor = EditorCursor.Default;
            if (isCensorToolActive)
            {
                return;
            }

            if (isFreeRotateToolActive)
            {
                if (e.Button == MouseButtons.Left && isFreeRotateDragging)
                {
                    EndFreeRotateDrag();
                }

                return;
            }

            if (HandleTextToolMouseUp(e.Button, ViewportToImage(e.Location)))
            {
                return;
            }

            if (HandleAnnotationMouseUp(e.Button, ViewportToImage(e.Location)))
            {
                return;
            }

            if (isLayerInteractionActive && e.Button == MouseButtons.Left)
            {
                EndLayerInteraction();
                return;
            }

            if (e.Button == MouseButtons.Left && isDrawingRubberBand)
            {
                var dx = Math.Abs(e.Location.X - rubberBandStartClient.X);
                var dy = Math.Abs(e.Location.Y - rubberBandStartClient.Y);
                var candidate = ClampToImage(GetNormalizedRect(MouseInPixel, MouseOutPixel));
                Selection = (dx >= 4 || dy >= 4) ? candidate : Rectangle.Empty;
                isDrawingRubberBand = false;
                viewport.Invalidate();
            }

            if (e.Button == MouseButtons.Left)
            {
                // A click inside the marquee (no travel, no stamp/clone) dismisses it, the same
                // as a click outside. Otherwise a marquee covering the whole canvas (Ctrl+A)
                // could only be dropped by finding a sliver of viewport around the image.
                bool clickedInsideMarquee = rzMode == ResizeMode.Move && !isCtrlStampingSelection && !isAltCloningSelection && Selection == SelectionGrabOrigin && Math.Abs(e.Location.X - rubberBandStartClient.X) < 4 && Math.Abs(e.Location.Y - rubberBandStartClient.Y) < 4;
                EndSelectionStampGesture();
                EndSelectionCloneGesture();
                EndCtrlResizeGesture();
                if (clickedInsideMarquee)
                {
                    ClearSelection();
                    viewport.Invalidate();
                }

                // The grip a press picked belongs to that press only. Left set, a later left
                // drag whose press was claimed by something else replayed this marquee move.
                rzMode = ResizeMode.None;
            }
            else if (e.Button == MouseButtons.Middle)
            {
                isPanning = false;
            }
        }

        private void ViewportPaint(object? sender, ViewportPaintEventArgs e)
        {
            DrawCanvasResizeOverlay(e.Graphics);
            if (isDrawingRubberBand)
            {
                var rubberBand = ClampToImage(GetNormalizedRect(MouseInPixel, MouseOutPixel));
                DrawMarchingAntsRectangle(e.Graphics, ImageToViewport(rubberBand), 2f);
            }
            else if (!Selection.IsEmpty)
            {
                // Deliberately unclamped: a stamp/clone move may hang the marquee past the
                // canvas edge, and it should be drawn where it actually is.
                DrawMarchingAntsRectangle(e.Graphics, ImageToViewport(Selection), 2f);
            }

            if (isAltCloningSelection && selectionCloneSource != null)
            {
                var destination = ClampToImage(new Rectangle(Selection.Location, selectionCloneSource.Size));
                if (destination.Width > 0 && destination.Height > 0)
                {
                    var sourceRect = new Rectangle(destination.X - Selection.X, destination.Y - Selection.Y, destination.Width, destination.Height);
                    e.Graphics.DrawImage(selectionCloneSource, ImageToViewport(destination), sourceRect, GraphicsUnit.Pixel);
                }
            }

            if (isCtrlResizingSelection && selectionResizeSource != null && !Selection.IsEmpty)
            {
                var dest = ImageToViewport(ClampToImage(Selection));
                if (dest.Width > 0 && dest.Height > 0)
                {
                    e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                    e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
                    e.Graphics.DrawImage(selectionResizeSource, dest);
                }
            }

            DrawImageLayers(e.Graphics, AnnotationSurface.Screen);
            DrawAnnotations(e.Graphics, AnnotationSurface.Screen);
            DrawTextAnnotations(e.Graphics, AnnotationSurface.Screen);
            DrawSelectedLayerOverlay(e.Graphics);
            DrawStraightenOverlay(e.Graphics);
            DrawFreeRotateOverlay(e.Graphics);
            if (isCensorToolActive && censorRegions.Count > 0)
            {
                using (var selectedPen = new Pen(Color.Cyan, 2f))
                using (var unselectedPen = new Pen(Color.Gray, 2f))
                using (var inactiveBrush = new SolidBrush(Color.FromArgb(120, Color.Black)))
                using (var selectedOverlayBrush = new SolidBrush(Color.FromArgb(60, Color.Cyan)))
                {
                    unselectedPen.DashStyle = System.Drawing.Drawing2D.DashStyle.Dash;
                    foreach (var region in censorRegions)
                    {
                        if (region.Bounds.Width <= 0 || region.Bounds.Height <= 0)
                        {
                            continue;
                        }

                        var rect = ImageToViewport(region.Bounds);
                        if (region.Selected)
                        {
                            if (censorPreviewBuffer != null)
                            {
                                e.Graphics.DrawImage(censorPreviewBuffer, rect, region.Bounds, GraphicsUnit.Pixel);
                                e.Graphics.FillRectangle(selectedOverlayBrush, rect);
                            }
                            else
                            {
                                e.Graphics.FillRectangle(selectedOverlayBrush, rect);
                            }
                        }
                        else
                        {
                            e.Graphics.FillRectangle(inactiveBrush, rect);
                        }

                        var pen = region.Selected ? selectedPen : unselectedPen;
                        e.Graphics.DrawRectangle(pen, rect);
                    }
                }
            }
        }
    }
}
