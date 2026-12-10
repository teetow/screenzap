using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using screenzap.lib;

namespace screenzap;

public partial class ImageDocumentEditor
{
    internal static readonly Color BackgroundKeepColor = Color.FromArgb(43, 216, 113);
    internal static readonly Color BackgroundRemoveColor = Color.FromArgb(247, 66, 83);
    private BackgroundRemovalSession? backgroundRemoval;

    private sealed class BackgroundRemovalSession : IDisposable
    {
        internal int Tolerance = 24;
        internal int GapRadius = 1;
        internal bool Suggest = true;
        internal bool PreserveAntialiasing = true;
        internal BackgroundMark Mode = BackgroundMark.Remove;
        internal readonly List<(Point Pixel, BackgroundMark Mark)> Overrides = new();
        internal CancellationTokenSource? Cancellation;
        internal Task<BackgroundRegions?>? Analysis;
        internal BackgroundRegions? Regions;
        internal BackgroundMark[] Marks = [];
        internal int[] Colors = [];
        internal bool CanApply;
        internal bool PointerInside;
        internal int Hover;
        internal Bitmap? Overlay;
        internal RectangleF OverlayImageBounds;
        internal Rectangle OverlayBounds;
        internal bool OverlayDirty = true;

        internal void CancelAnalysis()
        {
            Cancellation?.Cancel();
            Cancellation?.Dispose();
            Cancellation = null;
            Analysis = null;
        }

        public void Dispose()
        {
            CancelAnalysis();
            Overlay?.Dispose();
        }
    }

    private bool BeginRemoveBackground()
    {
        if (!HasEditableImage || viewport.Image is not Bitmap image) return false;
        if (backgroundRemoval == null)
        {
            SurfaceEndColorAdjustment(false);
            SetActiveTool(ActiveTool.RemoveBackground);
            backgroundRemoval = new BackgroundRemovalSession();
            AnalyzeBackground(image, backgroundRemoval);
        }

        RequestCanvasFocus();
        return true;
    }

    private void AnalyzeBackground(Bitmap image, BackgroundRemovalSession session)
    {
        session.CancelAnalysis();
        session.Regions = null;
        session.Hover = 0;
        session.CanApply = false;
        session.Marks = [];
        session.Colors = [];
        session.OverlayDirty = true;
        session.Cancellation = new CancellationTokenSource();
        var cancellation = session.Cancellation.Token;
        int tolerance = session.Tolerance;
        int gapRadius = session.GapRadius;
        var snapshot = BitmapPixels.Copy(image);
        session.Analysis = Task.Run(() =>
        {
            using (snapshot)
            {
                try { return BackgroundRegions.Analyze(snapshot, tolerance, gapRadius, cancellation); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return null; }
                catch (Exception ex) { Logger.Log($"Background analysis failed: {ex}"); return null; }
            }
        });
        viewport.Invalidate();
    }

    // Adopt the worker result on the editor thread during the regular view/inspector refresh.
    private BackgroundRemovalSession? GetBackgroundRemoval()
    {
        if (backgroundRemoval is not { } session) return null;
        if (session.Analysis is not { IsCompletedSuccessfully: true } finished) return session;

        session.Analysis = null;
        session.Cancellation?.Dispose();
        session.Cancellation = null;
        session.Regions = finished.Result;
        if (session.Regions != null)
        {
            session.Marks = new BackgroundMark[session.Regions.Count];
            foreach (var (pixel, mark) in session.Overrides)
                session.Marks[session.Regions.At(pixel.X, pixel.Y)] = mark;
            RefreshBackgroundPalette(session);
            if (session.PointerInside) UpdateBackgroundHover(session, pointerPosition);
        }
        viewport.Invalidate();
        return session;
    }

    internal string SurfaceBackgroundStatus => GetBackgroundRemoval() switch
    {
        { Analysis: not null } => "Detecting regions…",
        { Regions: not null } => "Hover over the base image. Click to mark a region.",
        _ => "Couldn’t detect regions."
    };

    internal int SurfaceBackgroundTolerance => backgroundRemoval?.Tolerance ?? 24;
    internal int SurfaceBackgroundGapRadius => backgroundRemoval?.GapRadius ?? 1;
    internal bool SurfaceBackgroundSuggestions => backgroundRemoval?.Suggest ?? true;
    internal bool SurfaceBackgroundPreserveAntialiasing => backgroundRemoval?.PreserveAntialiasing ?? true;
    internal BackgroundMark SurfaceBackgroundMode => backgroundRemoval?.Mode ?? BackgroundMark.Remove;

    internal void SurfaceSetBackgroundTolerance(int value)
    {
        if (backgroundRemoval is not { } session || session.Tolerance == value || viewport.Image is not Bitmap image) return;
        session.Tolerance = value;
        AnalyzeBackground(image, session);
    }

    internal void SurfaceSetBackgroundGapRadius(int radius)
    {
        if (backgroundRemoval is not { } session || session.GapRadius == radius || viewport.Image is not Bitmap image) return;
        session.GapRadius = radius;
        AnalyzeBackground(image, session);
    }

    internal void SurfaceSetBackgroundSuggestions(bool suggest)
    {
        if (backgroundRemoval is not { } session) return;
        session.Suggest = suggest;
        RefreshBackgroundPalette(session);
    }

    internal void SurfaceSetBackgroundPreserveAntialiasing(bool preserve)
    {
        if (backgroundRemoval is { } session) session.PreserveAntialiasing = preserve;
    }

    internal void SurfaceSetBackgroundMode(BackgroundMark mode)
    {
        if (backgroundRemoval is not { } session || session.Mode == mode) return;
        session.Mode = mode;
        session.OverlayDirty = true;
        viewport.Invalidate();
    }

    internal void SurfaceResetBackgroundMarks()
    {
        if (backgroundRemoval is not { } session) return;
        session.Overrides.Clear();
        Array.Clear(session.Marks);
        RefreshBackgroundPalette(session);
    }

    private void RefreshBackgroundPalette(BackgroundRemovalSession session)
    {
        if (session.Regions is not { } regions) return;
        if (session.Colors.Length != regions.Count) session.Colors = new int[regions.Count];
        session.CanApply = false;
        int keepColor = Color.FromArgb(84, BackgroundKeepColor).ToArgb();
        int removeColor = Color.FromArgb(105, BackgroundRemoveColor).ToArgb();
        int suggestionColor = Color.FromArgb(66, BackgroundRemoveColor).ToArgb();
        for (int i = 1; i < regions.Count; i++)
        {
            var mark = session.Marks[i];
            bool remove = regions.Removes(i, mark, session.Suggest) && regions.IsVisible(i);
            session.CanApply |= remove;
            session.Colors[i] = mark == BackgroundMark.Keep ? keepColor
                : remove ? (mark == BackgroundMark.Remove ? removeColor : suggestionColor) : 0;
        }
        session.OverlayDirty = true;
        viewport.Invalidate();
    }

    private void BackgroundPointer(int phase, Point point, MouseButtons button)
    {
        if (GetBackgroundRemoval() is not { } session) return;
        if (button == MouseButtons.Middle)
        {
            if (phase == 0)
            {
                isPanning = true;
                MouseInPixel = point;
                SetBackgroundHover(session, 0);
            }
            else if (phase == 1 && isPanning)
            {
                viewport.PanBy(new Size(point.X - MouseInPixel.X, point.Y - MouseInPixel.Y));
                MouseInPixel = point;
            }
            else if (phase == 2)
            {
                isPanning = false;
                UpdateBackgroundHover(session, point);
            }
            if (isPanning) Cursor = EditorCursor.SizeAll;
            return;
        }

        if (phase == 3) return;
        session.PointerInside = true;
        Point pixel = UpdateBackgroundHover(session, point);
        if (phase == 0 && button == MouseButtons.Left && session.Hover != 0 && session.Marks[session.Hover] != session.Mode)
        {
            var regions = session.Regions!;
            session.Overrides.RemoveAll(entry => regions.At(entry.Pixel.X, entry.Pixel.Y) == session.Hover);
            session.Overrides.Add((pixel, session.Mode));
            session.Marks[session.Hover] = session.Mode;
            RefreshBackgroundPalette(session);
        }
    }

    private Point UpdateBackgroundHover(BackgroundRemovalSession session, Point point)
    {
        var imageBounds = viewport.GetImageClientRectangle();
        var position = ViewportToImageF(point);
        var pixel = new Point((int)MathF.Floor(position.X), (int)MathF.Floor(position.Y));
        int hovered = 0;
        if (session.Regions is { } regions && imageBounds.Contains(point) &&
            (uint)pixel.X < (uint)regions.Size.Width && (uint)pixel.Y < (uint)regions.Size.Height)
        {
            int region = regions.At(pixel.X, pixel.Y);
            if (regions.IsVisible(region)) hovered = region;
        }
        SetBackgroundHover(session, hovered);
        return pixel;
    }

    private void SetBackgroundHover(BackgroundRemovalSession session, int region)
    {
        Cursor = region != 0 ? EditorCursor.Hand : EditorCursor.Default;
        if (session.Hover == region) return;
        session.Hover = region;
        session.OverlayDirty = true;
        viewport.Invalidate();
    }

    private void DrawBackgroundRegions(Graphics graphics, Rectangle clip)
    {
        if (GetBackgroundRemoval() is not { Regions: { } regions } session) return;
        var imageBounds = viewport.GetImageClientRectangle();
        var bounds = Rectangle.Intersect(clip, Rectangle.Ceiling(imageBounds));
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        if (session.Overlay?.Size != bounds.Size)
        {
            session.Overlay?.Dispose();
            session.Overlay = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
            session.OverlayDirty = true;
        }
        if (session.OverlayDirty || session.OverlayImageBounds != imageBounds || session.OverlayBounds != bounds)
        {
            var overlay = session.Overlay!;
            var data = overlay.LockBits(new Rectangle(Point.Empty, bounds.Size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                float inverseZoom = 1f / (float)viewport.ZoomLevel;
                var row = new int[bounds.Width];
                var columns = new int[bounds.Width];
                for (int x = 0; x < bounds.Width; x++)
                    columns[x] = Math.Clamp((int)((bounds.X + x - imageBounds.X) * inverseZoom), 0, regions.Size.Width - 1);
                int hoverColor = Color.FromArgb(157, session.Mode == BackgroundMark.Keep ? BackgroundKeepColor : BackgroundRemoveColor).ToArgb();
                for (int y = 0; y < bounds.Height; y++)
                {
                    int sourceY = Math.Clamp((int)((bounds.Y + y - imageBounds.Y) * inverseZoom), 0, regions.Size.Height - 1);
                    for (int x = 0; x < bounds.Width; x++)
                    {
                        int label = regions.At(columns[x], sourceY);
                        row[x] = label == session.Hover ? hoverColor : session.Colors[label];
                    }
                    Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, y * data.Stride), row.Length);
                }
            }
            finally { overlay.UnlockBits(data); }
            session.OverlayDirty = false;
            session.OverlayBounds = bounds;
            session.OverlayImageBounds = imageBounds;
        }
        graphics.DrawImageUnscaled(session.Overlay!, bounds.Location);
    }

    private void ApplyBackgroundRemoval()
    {
        if (GetBackgroundRemoval() is not { CanApply: true, Regions: { } regions } session || viewport.Image is not Bitmap before) return;
        var after = BitmapPixels.Copy(before);
        Bitmap undoAfter;
        try
        {
            CopyImageResolution(before, after);
            regions.Apply(after, session.Marks, session.Suggest, session.PreserveAntialiasing);
            undoAfter = BitmapPixels.Copy(after);
            CopyImageResolution(after, undoAfter);
        }
        catch
        {
            after.Dispose();
            throw;
        }

        SetActiveTool(ActiveTool.None);
        ReplaceImageKeepingView(after);
        PushUndoStep(Rectangle.Empty, before, undoAfter, Selection, Selection, replacesImage: true);
    }

    private void EndRemoveBackground()
    {
        if (backgroundRemoval is not { } session) return;
        session.Dispose();
        backgroundRemoval = null;
        isPanning = false;
        Cursor = EditorCursor.Default;
        viewport.Invalidate();
    }
}
