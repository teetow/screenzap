using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace screenzap.lib;

internal static class ObjectRemovalFilter
{
    private const int Side = 512;
    private const int Plane = Side * Side;

    internal static Rectangle Context(Size image, Rectangle selection)
    {
        int side = Math.Max(256, 2 * Math.Max(selection.Width, selection.Height));
        int width = Math.Min(image.Width, side), height = Math.Min(image.Height, side);
        return new Rectangle(
            Math.Clamp(selection.X - (width - selection.Width) / 2, 0, image.Width - width),
            Math.Clamp(selection.Y - (height - selection.Height) / 2, 0, image.Height - height),
            width, height);
    }

    // The caller owns the context bitmap. The selection is relative to that crop.
    internal static Task<Bitmap> RemoveAsync(Bitmap crop, Rectangle selection, CancellationToken token) =>
        FillAsync(crop, selection, false, token);

    internal static Task<Bitmap> OutpaintAsync(Bitmap canvas, Rectangle retained, CancellationToken token) =>
        FillAsync(canvas, retained, true, token);

    private static async Task<Bitmap> FillAsync(Bitmap crop, Rectangle selection, bool outside, CancellationToken token)
    {
        await OnnxInferenceRuntime.Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Fill(crop, selection, outside, token), token).ConfigureAwait(false);
        }
        finally { OnnxInferenceRuntime.Gate.Release(); }
    }

    private static Bitmap Fill(Bitmap crop, Rectangle selection, bool outside, CancellationToken token)
    {
        float scale = (float)Side / Math.Max(crop.Width, crop.Height);
        int width = Math.Max(1, (int)Math.Round(crop.Width * scale));
        int height = Math.Max(1, (int)Math.Round(crop.Height * scale));
        float sx = (float)width / crop.Width, sy = (float)height / crop.Height;
        var target = new RectangleF(selection.X * sx, selection.Y * sy, selection.Width * sx, selection.Height * sy);
        var pixels = GC.AllocateArray<int>(Plane, pinned: true);
        using var tile = new Bitmap(Side, Side, Side * 4, PixelFormat.Format32bppArgb,
            Marshal.UnsafeAddrOfPinnedArrayElement(pixels, 0));
        using (var graphics = Graphics.FromImage(tile))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            using var edges = new ImageAttributes();
            edges.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(crop, new Rectangle(0, 0, width, height), 0, 0, crop.Width, crop.Height, GraphicsUnit.Pixel, edges);
        }

        // Mirror both the image and mask across short edges. Keep resampling bleed
        // out of the model's context without enlarging the edit on the canvas.
        var mask = Rectangle.FromLTRB((int)Math.Floor(target.Left), (int)Math.Floor(target.Top),
            (int)Math.Ceiling(target.Right), (int)Math.Ceiling(target.Bottom));
        if (outside)
        {
            // Keep bicubic bleed from the empty border out of the known region.
            int dx = target.Width > 6 ? 2 : 0, dy = target.Height > 6 ? 2 : 0;
            mask = Rectangle.FromLTRB(
                selection.Left == 0 ? 0 : mask.Left + dx,
                selection.Top == 0 ? 0 : mask.Top + dy,
                selection.Right == crop.Width ? width : mask.Right - dx,
                selection.Bottom == crop.Height ? height : mask.Bottom - dy);
        }
        else if (mask.Width + 4 < width || mask.Height + 4 < height) mask.Inflate(2, 2);
        var input = new float[4 * Plane];
        for (int i = 0; i < Plane; i++)
        {
            int x = Mirror(i % Side, width), y = Mirror(i / Side, height);
            if (mask.Contains(x, y) != outside)
            {
                input[3 * Plane + i] = 1;
                continue;
            }
            int rgb = pixels[y * Side + x];
            input[i] = ((rgb >> 16) & 255) / 255f;
            input[Plane + i] = ((rgb >> 8) & 255) / 255f;
            input[2 * Plane + i] = (rgb & 255) / 255f;
        }

        token.ThrowIfCancellationRequested();
        // DirectML rejects this graph at session creation. Use the bundled CPU provider.
        using var options = new SessionOptions { IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount - 2, 1, 4) };
        using var session = new InferenceSession(Path.Combine(AppContext.BaseDirectory, "Models", "lama-512.onnx"), options);
        using var run = new RunOptions();
        using var cancel = token.Register(() => run.Terminate = true);
        using var value = OrtValue.CreateTensorValueFromMemory(input, new long[] { 1, 4, Side, Side });
        try
        {
            using var result = session.Run(run, new[] { "input" }, new[] { value }, new[] { "output" });
            var output = result[0].GetTensorDataAsSpan<float>();
            for (int i = 0; i < Plane; i++)
                pixels[i] = (255 << 24) | (Channel(output[i]) << 16) | (Channel(output[Plane + i]) << 8) | Channel(output[2 * Plane + i]);
        }
        catch (OnnxRuntimeException) when (token.IsCancellationRequested)
        { throw new OperationCanceledException(token); }
        token.ThrowIfCancellationRequested();
        if (outside) target = new RectangleF(0, 0, width, height);
        var patch = new Bitmap(outside ? crop.Width : selection.Width, outside ? crop.Height : selection.Height);
        using (var graphics = Graphics.FromImage(patch))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            using var edges = new ImageAttributes();
            edges.SetWrapMode(WrapMode.TileFlipXY);
            graphics.DrawImage(tile, new Rectangle(Point.Empty, patch.Size), target.X, target.Y, target.Width, target.Height, GraphicsUnit.Pixel, edges);
        }
        GC.KeepAlive(pixels);
        if (outside)
        {
            using (var graphics = Graphics.FromImage(patch))
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.DrawImage(crop, selection, selection, GraphicsUnit.Pixel);
            }
            // Only the four straight seams touch original pixels. Leave generated corners intact.
            int l = selection.Left, t = selection.Top, r = selection.Right, b = selection.Bottom;
            BlendStrip(new Rectangle(0, t, l, selection.Height));
            BlendStrip(new Rectangle(r, t, crop.Width - r, selection.Height));
            BlendStrip(new Rectangle(l, 0, selection.Width, t));
            BlendStrip(new Rectangle(l, b, selection.Width, crop.Height - b));

            void BlendStrip(Rectangle strip)
            {
                if (strip.Width > 0 && strip.Height > 0)
                    BlendEdges(crop, strip, patch, selection);
            }
        }
        else BlendEdges(crop, selection, patch);
        return patch;
    }

    // Fade the color difference across the seam into the generated texture.
    // Sample only outside the selection so a tight rectangle cannot ghost the object.
    internal static void BlendEdges(Bitmap crop, Rectangle selection, Bitmap patch, Rectangle? retained = null)
    {
        var context = retained ?? new Rectangle(Point.Empty, crop.Size);
        var origin = retained.HasValue ? selection.Location : Point.Empty;
        int w = selection.Width, h = selection.Height;
        int band = Math.Clamp(Math.Min(w, h) / 10, 3, 16);
        var left = selection.Left > context.Left ? Edge(0, 0, -1, 0, h) : null;
        var right = selection.Right < context.Right ? Edge(w - 1, 0, 1, 0, h) : null;
        var top = selection.Top > context.Top ? Edge(0, 0, 0, -1, w) : null;
        var bottom = selection.Bottom < context.Bottom ? Edge(0, h - 1, 0, 1, w) : null;

        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (y >= band && y < h - band && x == band && w > 2 * band)
                    x = w - band;
                Vector3 correction = Vector3.Zero;
                float weight = 0;
                Add(left, y, x);
                Add(right, y, w - 1 - x);
                Add(top, x, y);
                Add(bottom, x, h - 1 - y);
                if (weight == 0) continue;
                var color = patch.GetPixel(origin.X + x, origin.Y + y);
                var rgb = Rgb(color) + correction / Math.Max(1, weight);
                patch.SetPixel(origin.X + x, origin.Y + y, Color.FromArgb(color.A, Byte(rgb.X), Byte(rgb.Y), Byte(rgb.Z)));

                void Add(Vector3[]? sums, int index, int depth)
                {
                    if (sums == null || depth >= band) return;
                    // Average over a wider span deeper in the patch to avoid streaks.
                    int start = Math.Max(0, index - depth - 1);
                    int end = Math.Min(sums.Length - 1, index + depth + 2);
                    float t = 1f - (depth + .5f) / band;
                    float fade = t * t * (3 - 2 * t);
                    correction += (sums[end] - sums[start]) * (fade / (end - start));
                    weight += fade;
                }
            }
        }

        // Prefix sums make each local average constant time.
        Vector3[] Edge(int x, int y, int dx, int dy, int length)
        {
            var sums = new Vector3[length + 1];
            for (int i = 0; i < length; i++)
            {
                int px = x + (dx == 0 ? i : 0), py = y + (dy == 0 ? i : 0);
                var outside = crop.GetPixel(selection.X + px + dx, selection.Y + py + dy);
                sums[i + 1] = sums[i] + (Rgb(outside) - Rgb(patch.GetPixel(origin.X + px, origin.Y + py))) * (outside.A / 255f);
            }
            return sums;
        }

        static Vector3 Rgb(Color c) => new(c.R, c.G, c.B);
        static int Byte(float value) => (int)Math.Clamp(MathF.Round(value), 0, 255);
    }

    private static int Mirror(int position, int length)
    {
        int phase = position % (length * 2);
        return Math.Min(phase, 2 * length - 1 - phase);
    }

    private static int Channel(float value) => float.IsFinite(value)
        ? Math.Clamp((int)MathF.Round(value * 255), 0, 255)
        : throw new InvalidOperationException("The object removal model returned invalid pixels.");
}
