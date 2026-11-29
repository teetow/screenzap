using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace screenzap.lib;

internal interface IPhotoUpscaleFilter
{
    Task<Bitmap> UpscaleAsync(Bitmap source, IProgress<string>? progress, CancellationToken cancellation);
}

internal sealed class OnnxPhotoUpscaleFilter : IPhotoUpscaleFilter
{
    internal static string ModelPath => Path.Combine(AppContext.BaseDirectory, "Models", "nomos-webphoto-4x.onnx");

    public async Task<Bitmap> UpscaleAsync(Bitmap source, IProgress<string>? progress, CancellationToken cancellation)
    {
        progress?.Report("Preparing AI photo upscale…");
        await OnnxInferenceRuntime.Gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            await OnnxInferenceRuntime.PrepareProvidersAsync(progress, cancellation).ConfigureAwait(false);
            using var owned = new Bitmap(source);
            return await Task.Run(() => Upscale(owned, progress, cancellation), cancellation).ConfigureAwait(false);
        }
        finally { OnnxInferenceRuntime.Gate.Release(); }
    }

    private static Bitmap Upscale(Bitmap source, IProgress<string>? progress, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!File.Exists(ModelPath))
            throw new FileNotFoundException("The photo upscale model is missing. Reinstall Screenzap with its Models folder.", ModelPath);
        if (source.Width <= 0 || source.Height <= 0 || source.Width > 16384 / 2 || source.Height > 16384 / 2)
            throw new ArgumentOutOfRangeException(nameof(source), "The image is too large to upscale. Resize it to less than 8,192 pixels per side first.");
        long outputPixels = (long)source.Width * source.Height * 4;
        if (outputPixels > 48_000_000)
            throw new ArgumentException("AI upscale is limited to 48 megapixels of output. Resize the image first.", nameof(source));

        using var options = new SessionOptions
        {
            EnableMemoryPattern = false,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            IntraOpNumThreads = Math.Max(1, Math.Min(4, Environment.ProcessorCount - 2)),
            InterOpNumThreads = 1,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL
        };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        options.SetEpSelectionPolicy(ExecutionProviderDevicePolicy.MAX_PERFORMANCE);
        using var session = new InferenceSession(ModelPath, options);
        using var run = new RunOptions();
        using var cancelRun = cancellation.Register(() => run.Terminate = true);
        try
        {
            return PhotoUpscaleTiles.Upscale(source, tile =>
            {
                using var input = OrtValue.CreateTensorValueFromMemory(tile, new long[] { 1, 3, PhotoUpscaleTiles.TileSize, PhotoUpscaleTiles.TileSize });
                using var output = session.Run(run, new[] { "input" }, new[] { input }, new[] { "output" });
                return output[0].GetTensorDataAsSpan<float>().ToArray();
            }, progress, cancellation);
        }
        catch (OnnxRuntimeException) when (cancellation.IsCancellationRequested)
        { throw new OperationCanceledException(cancellation); }
    }
}

internal static class PhotoUpscaleTiles
{
    internal const int TileSize = 128;
    internal const int ModelScale = 4;
    private const int Context = 24;
    private const int KeepMargin = 8;
    private const int Step = TileSize - Context * 2;
    private const int Blend = Context - KeepMargin;

    internal static Bitmap Upscale(Bitmap source, Func<float[], float[]> infer, IProgress<string>? progress, CancellationToken cancellation)
    {
        int width = source.Width, height = source.Height;
        if (width < 1 || height < 1)
            throw new ArgumentException("Cannot upscale an empty image.", nameof(source));
        var bounds = new Rectangle(0, 0, width, height);
        var sourcePixels = new byte[checked(width * height * 4)];
        using (var rgba = source.Clone(bounds, PixelFormat.Format32bppArgb))
        {
            var data = rgba.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < height; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, sourcePixels, y * width * 4, width * 4);
            }
            finally { rgba.UnlockBits(data); }
        }

        int targetWidth = checked(width * 2), targetHeight = checked(height * 2);
        var outputPixels = new byte[checked(targetWidth * targetHeight * 4)];
        var tile = new float[3 * TileSize * TileSize];
        int horizontalTiles = (width + Step - 1) / Step;
        int verticalTiles = (height + Step - 1) / Step;
        int total = horizontalTiles * verticalTiles, done = 0;
        for (int top = 0; top < height; top += Step)
        for (int left = 0; left < width; left += Step)
        {
            cancellation.ThrowIfCancellationRequested();
            progress?.Report($"Upscaling photo… {++done}/{total}");
            FillTile(sourcePixels, width, height, left, top, tile);
            var result = infer(tile);
            cancellation.ThrowIfCancellationRequested();
            int expected = 3 * TileSize * ModelScale * TileSize * ModelScale;
            if (result.Length != expected)
                throw new InvalidOperationException("The photo upscale model returned an unexpected image size.");
            using var generated4x = ToBitmap(result, TileSize * ModelScale, TileSize * ModelScale);
            using var generated2x = new Bitmap(TileSize * 2, TileSize * 2, PixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(generated2x))
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.CompositingQuality = CompositingQuality.HighQuality;
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.DrawImage(generated4x, new Rectangle(0, 0, generated2x.Width, generated2x.Height));
            }
            CompositeTile(outputPixels, targetWidth, targetHeight, generated2x, left, top, cancellation);
        }

        var resultImage = new Bitmap(targetWidth, targetHeight, PixelFormat.Format32bppArgb);
        try
        {
            var data = resultImage.LockBits(new Rectangle(0, 0, targetWidth, targetHeight), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < targetHeight; y++)
                    Marshal.Copy(outputPixels, y * targetWidth * 4, data.Scan0 + y * data.Stride, targetWidth * 4);
            }
            finally { resultImage.UnlockBits(data); }
            RestoreAlpha(sourcePixels, width, height, resultImage);
            try { resultImage.SetResolution(source.HorizontalResolution, source.VerticalResolution); }
            catch (ArgumentException) { }
            return resultImage;
        }
        catch { resultImage.Dispose(); throw; }
    }

    private static void FillTile(byte[] source, int width, int height, int left, int top, float[] tile)
    {
        int plane = TileSize * TileSize;
        for (int y = 0; y < TileSize; y++)
        for (int x = 0; x < TileSize; x++)
        {
            int pixel = (Reflect(top + y - Context, height) * width + Reflect(left + x - Context, width)) * 4;
            byte alpha = source[pixel + 3];
            float r = (alpha == 0 ? 255 : source[pixel + 2]) / 255f;
            float g = (alpha == 0 ? 255 : source[pixel + 1]) / 255f;
            float b = (alpha == 0 ? 255 : source[pixel]) / 255f;
            if (alpha != 255)
            {
                float a = alpha / 255f;
                r = r * a + 1 - a;
                g = g * a + 1 - a;
                b = b * a + 1 - a;
            }
            int index = y * TileSize + x;
            tile[index] = r;
            tile[plane + index] = g;
            tile[plane * 2 + index] = b;
        }
    }

    private static Bitmap ToBitmap(float[] pixels, int width, int height)
    {
        int plane = width * height;
        var bytes = new byte[plane * 4];
        for (int index = 0; index < plane; index++)
        {
            bytes[index * 4] = ToByte(pixels[plane * 2 + index]);
            bytes[index * 4 + 1] = ToByte(pixels[plane + index]);
            bytes[index * 4 + 2] = ToByte(pixels[index]);
            bytes[index * 4 + 3] = 255;
        }
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < height; y++)
                Marshal.Copy(bytes, y * width * 4, data.Scan0 + y * data.Stride, width * 4);
        }
        finally { bitmap.UnlockBits(data); }
        return bitmap;
    }

    private static void CompositeTile(byte[] target, int targetWidth, int targetHeight, Bitmap tile, int left, int top, CancellationToken cancellation)
    {
        var bounds = new Rectangle(0, 0, tile.Width, tile.Height);
        var pixels = new byte[tile.Width * tile.Height * 4];
        var data = tile.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < tile.Height; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * tile.Width * 4, tile.Width * 4);
        }
        finally { tile.UnlockBits(data); }

        int offsetX = (left - Context) * 2;
        int offsetY = (top - Context) * 2;
        for (int y = 0; y < tile.Height; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            int targetY = offsetY + y;
            if (targetY < 0 || targetY >= targetHeight) continue;
            float sourceY = y / 2f;
            float wy = EdgeWeight(sourceY);
            if (wy <= 0) continue;
            for (int x = 0; x < tile.Width; x++)
            {
                int targetX = offsetX + x;
                if (targetX < 0 || targetX >= targetWidth) continue;
                float sourceX = x / 2f;
                float weight = wy * EdgeWeight(sourceX);
                if (weight <= 0) continue;
                int src = (y * tile.Width + x) * 4;
                int dst = (targetY * targetWidth + targetX) * 4;
                float inverse = 1 - weight;
                target[dst] = (byte)MathF.Round(target[dst] * inverse + pixels[src] * weight);
                target[dst + 1] = (byte)MathF.Round(target[dst + 1] * inverse + pixels[src + 1] * weight);
                target[dst + 2] = (byte)MathF.Round(target[dst + 2] * inverse + pixels[src + 2] * weight);
                target[dst + 3] = 255;
            }
        }
    }

    private static float EdgeWeight(float coordinate)
    {
        float fromStart = (coordinate - KeepMargin) / Blend;
        float fromEnd = (TileSize - KeepMargin - coordinate) / Blend;
        return Math.Clamp(Math.Min(fromStart, fromEnd), 0, 1);
    }

    private static void RestoreAlpha(byte[] source, int width, int height, Bitmap target)
    {
        using var alpha = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var original = alpha.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < height; y++)
                Marshal.Copy(source, y * width * 4, original.Scan0 + y * original.Stride, width * 4);
        }
        finally { alpha.UnlockBits(original); }
        using var scaled = new Bitmap(width * 2, height * 2, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(scaled))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(alpha, new Rectangle(0, 0, scaled.Width, scaled.Height));
        }
        var targetData = target.LockBits(new Rectangle(0, 0, target.Width, target.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        var alphaData = scaled.LockBits(new Rectangle(0, 0, scaled.Width, scaled.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[target.Width * 4];
            var alphaRow = new byte[target.Width * 4];
            for (int y = 0; y < target.Height; y++)
            {
                Marshal.Copy(targetData.Scan0 + y * targetData.Stride, row, 0, row.Length);
                Marshal.Copy(alphaData.Scan0 + y * alphaData.Stride, alphaRow, 0, alphaRow.Length);
                for (int x = 3; x < row.Length; x += 4) row[x] = alphaRow[x];
                Marshal.Copy(row, 0, targetData.Scan0 + y * targetData.Stride, row.Length);
            }
        }
        finally
        {
            scaled.UnlockBits(alphaData);
            target.UnlockBits(targetData);
        }
    }

    private static byte ToByte(float value)
    {
        if (!float.IsFinite(value)) throw new InvalidOperationException("The photo upscale model returned invalid pixels.");
        return (byte)Math.Clamp((int)MathF.Round(value * 255), 0, 255);
    }

    private static int Reflect(int position, int length)
    {
        if (length == 1) return 0;
        int period = 2 * (length - 1);
        position = (position % period + period) % period;
        return position < length ? position : period - position;
    }
}
