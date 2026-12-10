using System.Numerics;

namespace screenzap.lib;

/// <summary>Recovers coverage from colors already blended into a raster edge.</summary>
internal sealed class BackgroundEdgeMatte
{
    private static readonly Point[] SampleDirections = [new(1, 0), new(0, 1), new(1, 1), new(1, -1)];
    private readonly Size size;
    private readonly int[] pixels;
    private readonly int[] labels;
    private readonly bool[] removedRegions;
    private readonly bool[] edgeBand;

    private readonly record struct Sample(Vector3 Color, int Distance, Vector3? Skipped);

    internal BackgroundEdgeMatte(Size size, int[] pixels, int[] labels, bool[] removedRegions)
    {
        this.size = size;
        this.pixels = pixels;
        this.labels = labels;
        this.removedRegions = removedRegions;
        edgeBand = new bool[labels.Length];
        for (int y = 0; y < size.Height; y++)
        for (int x = 0; x < size.Width; x++)
        {
            int i = y * size.Width + x;
            bool removed = IsRemoved(i);
            if ((x + 1 == size.Width || removed == IsRemoved(i + 1)) &&
                (y + 1 == size.Height || removed == IsRemoved(i + size.Width))) continue;

            // Both sides of the cut can contain original AA. Limit refinement to the
            // two pixels on either side so it cannot spread through a protected gap.
            int left = Math.Max(0, x - 1), right = Math.Min(size.Width, x + 3);
            for (int row = Math.Max(0, y - 1); row < Math.Min(size.Height, y + 3); row++)
                edgeBand.AsSpan(row * size.Width + left, right - left).Fill(true);
        }
    }

    internal int Refine(int x, int y, int hardPixel)
    {
        int i = y * size.Width + x;
        int original = pixels[i];
        if (!edgeBand[i] || (uint)original >> 24 != 255) return hardPixel;

        var color = Rgb(original);
        float bestScore = float.PositiveInfinity, bestAlpha = 0;
        Vector3 straight = default;
        foreach (var direction in SampleDirections)
        {
            Consider(direction.X, direction.Y);
            Consider(-direction.X, -direction.Y);
        }
        int alpha = (int)MathF.Round(bestAlpha * 255);
        if (alpha is 0 or 255 || float.IsPositiveInfinity(bestScore)) return hardPixel;
        return (alpha << 24) | (Channel(straight.X) << 16) | (Channel(straight.Y) << 8) | Channel(straight.Z);

        void Consider(int dx, int dy)
        {
            // Opposing rays sample across the cut, avoiding unrelated same-color areas
            // further along the edge. An existing alpha pixel cannot supply backdrop RGB.
            if (!TrySample(x, y, dx, dy, color, removed: true, out var background) ||
                !TrySample(x, y, -dx, -dy, color, removed: false, out var foreground)) return;

            var contrast = foreground.Color - background.Color;
            float contrastSquared = contrast.LengthSquared();
            if (contrastSquared < 24 * 24) return;

            // Fit C = alpha * F + (1 - alpha) * B in the source RGB space.
            float Project(Vector3 sample) => Vector3.Dot(sample - background.Color, contrast) / contrastSquared;
            float alpha = Math.Clamp(Project(color), 0, 1);
            if ((background.Skipped is { } towardBackground && Project(towardBackground) > alpha + .03f) ||
                (foreground.Skipped is { } towardForeground && Project(towardForeground) < alpha - .03f)) return;

            var residual = color - (background.Color + contrast * alpha);
            float error = residual.LengthSquared();
            if (error > 36) return;
            float score = error + .5f * (background.Distance + foreground.Distance);
            if (score >= bestScore) return;

            bestScore = score;
            bestAlpha = alpha;
            // Subtract the backdrop and unpremultiply. Regularize the residual at low
            // coverage, where dividing a one-byte rounding error can create colored halos.
            straight = foreground.Color + residual / Math.Max(.25f, alpha);
        }
    }

    private bool TrySample(int x, int y, int dx, int dy, Vector3 edgeColor, bool removed, out Sample sample)
    {
        sample = default;
        Sample previous = default;
        Vector3? skipped = null;
        float strongest = -1;
        for (int distance = 1; distance <= 4; distance++)
        {
            int column = x + dx * distance, row = y + dy * distance;
            if ((uint)column >= (uint)size.Width || (uint)row >= (uint)size.Height) break;
            int i = row * size.Width + column;
            int pixel = pixels[i];
            if ((uint)pixel >> 24 != 255) break;
            if (IsRemoved(i) != removed)
            {
                if (distance != 1) break;
                skipped = Rgb(pixel);
                continue;
            }

            var color = Rgb(pixel);
            float separation = Vector3.DistanceSquared(edgeColor, color);
            // Thin strokes can reach their solid color for just one pixel. Stop at
            // that peak if the samples start returning to the color of the fringe.
            if (separation + 36 < strongest) break;
            if (previous.Distance != 0 && Vector3.DistanceSquared(previous.Color, color) <= 9)
            {
                sample = previous;
                return true;
            }
            previous = new Sample(color, distance, skipped);
            if (separation <= strongest) continue;
            sample = previous;
            strongest = separation;
        }
        return sample.Distance != 0;
    }

    private bool IsRemoved(int i) => removedRegions[labels[i]];
    private static Vector3 Rgb(int argb) => new((argb >> 16) & 255, (argb >> 8) & 255, argb & 255);
    private static int Channel(float value) => (int)Math.Clamp(MathF.Round(value), 0, 255);
}
