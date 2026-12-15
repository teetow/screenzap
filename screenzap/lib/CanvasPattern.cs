using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace screenzap.lib;

internal static class CanvasPattern
{
    internal static Bitmap CreateTile(Bitmap source, Rectangle sample, Rectangle bounds, out Point origin)
    {
        origin = sample.Location;
        int shift = FindStagger(source, sample);
        if (shift == 0)
            return source.Clone(sample, PixelFormat.Format32bppArgb);

        int pitch = FindRowPitch(source, sample);
        int period = 2 * shift;
        // Keep the original columns when the sample already spans the fill.
        int width = sample.Left <= bounds.Left && sample.Right >= bounds.Right
            ? sample.Width : (sample.Width / period - 1) * period;
        int joint = FindJoint(source, sample);
        bool complete = sample.Height >= 2 * pitch;
        int half = complete ? pitch : Math.Min(pitch, sample.Height) / 2;
        int center = Math.Clamp(joint, sample.Top + half, sample.Bottom - half);
        origin = new Point(sample.X + (sample.Width - width) / 2, center - (complete ? pitch : pitch / 2));
        var tile = new Bitmap(width, pitch * 2);
        using (var graphics = Graphics.FromImage(tile))
        {
            DrawRows(graphics, source, new Rectangle(origin.X, center - half, width, half * 2), pitch, complete);
        }
        if (tile.Height <= source.Height && (bounds.Top < 0 || bounds.Bottom > source.Height))
        {
            int edge = bounds.Top < 0 ? 0 : source.Height - tile.Height;
            origin.Y += MatchEdge(source, tile, origin, edge, shift);
        }
        return tile;
    }

    private static void DrawRows(Graphics graphics, Bitmap source, Rectangle sample, int pitch, bool complete)
    {
        graphics.CompositingMode = CompositingMode.SourceCopy;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
        using var band = source.Clone(sample, PixelFormat.Format32bppArgb);
        using var edges = new ImageAttributes();
        edges.SetWrapMode(WrapMode.TileFlipXY);
        DrawBand();
        // A complete pair already contains both phases. Only a narrow
        // strip across the joint needs its two half-rows reflected.
        if (complete) return;
        graphics.TranslateTransform(0, pitch * 2);
        graphics.ScaleTransform(1, -1);
        DrawBand();

        void DrawBand() => graphics.DrawImage(band, new Rectangle(0, 0, band.Width, complete ? pitch * 2 : pitch),
            0, 0, band.Width, band.Height, GraphicsUnit.Pixel, edges);
    }

    // Compare the two-row texture with visible columns at the destination.
    // Including vertical joints disambiguates offsets one course apart.
    private static int MatchEdge(Bitmap source, Bitmap tile, Point origin, int edge, int shift)
    {
        int n = Math.Min(192, tile.Height);
        int strip = Math.Min(shift, tile.Width / 2);
        const int columns = 32;
        var reference = new double[n * columns];
        var pattern = new double[n * columns * 2];
        for (int i = 0; i < n; i++)
        {
            int y = i * tile.Height / n;
            int ty = ((edge + y - origin.Y) % tile.Height + tile.Height) % tile.Height;
            for (int j = 0; j < columns; j++)
            {
                int x = j / 2 * strip / (columns / 2);
                if (j % 2 == 1) x = tile.Width - 1 - x;
                int index = i * columns + j;
                reference[index] = Luma(source.GetPixel(origin.X + x, edge + y));
                pattern[index] = pattern[index + reference.Length] = Luma(tile.GetPixel(x, ty));
            }
        }

        double best = .35;
        int offset = 0;
        for (int i = 0; i < n; i++)
        {
            double score = Correlation(reference, pattern, i * columns, reference.Length);
            if (score > best)
            {
                best = score;
                offset = (int)Math.Round((i > n / 2 ? n - i : -i) * tile.Height / (double)n);
            }
        }
        return offset;
    }

    private static int FindJoint(Bitmap image, Rectangle sample)
    {
        // Locate the shared horizontal seam by its contrast with both outer rows.
        int step = Math.Max(1, sample.Height / 256);
        double Row(int y)
        {
            double sum = 0;
            for (int x = sample.Left; x < sample.Right; x += Math.Max(1, sample.Width / 64))
                sum += Luma(image.GetPixel(x, y));
            return sum;
        }
        int inset = sample.Height / 6;
        double baseline = (Row(sample.Top + inset) + Row(sample.Bottom - 1 - inset)) / 2;
        double weight = 0, center = 0;
        for (int y = sample.Top + sample.Height / 4; y < sample.Bottom - sample.Height / 4; y += step)
        {
            double delta = Row(y) - baseline;
            weight += delta * delta;
            center += (y + .5) * delta * delta;
        }
        return weight > 0 ? (int)Math.Round(center / weight) : sample.Top + sample.Height / 2;
    }

    private static int FindStagger(Bitmap image, Rectangle sample)
    {
        if (sample.Height < 4 || sample.Width < 12) return 0;
        // Bound the correlation search even for very wide screenshots.
        int step = (sample.Width + 2047) / 2048;
        var top = new double[sample.Width / step];
        var bottom = new double[top.Length];
        int depth = sample.Height / 4;
        for (int i = 0; i < top.Length; i++)
        {
            int x = sample.Left + i * step;
            for (int j = 0; j < depth; j += Math.Max(1, depth / 12))
            {
                top[i] += Luma(image.GetPixel(x, sample.Top + j));
                bottom[i] += Luma(image.GetPixel(x, sample.Bottom - 1 - j));
            }
        }

        // Require both a repeated motif within rows and a better match
        // between rows at half its period than at zero displacement.
        double best = Math.Max(.36, Correlation(top, bottom, 0) + .12);
        int shift = 0;
        for (int k = 2; 4 * k <= top.Length; k++)
        {
            double across = (Correlation(top, bottom, k) + Correlation(bottom, top, k)) / 2;
            if (across < .25) continue;
            double within = (Correlation(top, top, 2 * k) + Correlation(bottom, bottom, 2 * k)) / 2;
            double score = (across + within) / 2;
            if (within > .25 && score > best)
            {
                best = score;
                shift = k * step;
            }
        }
        return shift;
    }

    private static int FindRowPitch(Bitmap image, Rectangle sample)
    {
        // The middle of the scene may be obscured. Measure the vertical
        // repeat in narrow strips continuing both ends of the sample.
        int start = Math.Max(0, sample.Top - 12 * sample.Height);
        int end = Math.Min(image.Height, sample.Bottom + 12 * sample.Height);
        int step = (end - start + 2047) / 2048;
        var rows = new double[(end - start) / step];
        int strip = Math.Max(1, sample.Width / 28);
        for (int i = 0; i < rows.Length; i++)
        {
            int y = start + i * step;
            for (int j = 0; j < strip; j += Math.Max(1, strip / 12))
                rows[i] += Luma(image.GetPixel(sample.Left + j, y)) + Luma(image.GetPixel(sample.Right - 1 - j, y));
        }

        // A two-course sample has peaks at both the row and pair periods.
        // Prefer the first strong peak so the pair is not duplicated backwards.
        int min = Math.Max(2, sample.Height * 2 / (5 * step));
        int max = Math.Min(rows.Length / 2, sample.Height * 3 / (2 * step));
        var scores = new double[max + 2];
        for (int k = min; k <= max; k++)
            scores[k] = Correlation(rows, rows, k);
        double threshold = Math.Max(.45, scores.Max() * .85);
        for (int k = min; k <= max; k++)
            if (scores[k] >= threshold && scores[k] >= scores[k - 1] && scores[k] >= scores[k + 1])
                return k * step;
        return sample.Height;
    }

    private static double Luma(Color c) => .299 * c.R + .587 * c.G + .114 * c.B;

    private static double Correlation(double[] a, double[] b, int lag, int? count = null)
    {
        int n = count ?? (a.Length - lag);
        double x = 0, y = 0, xx = 0, yy = 0, xy = 0;
        for (int i = 0; i < n; i++)
        {
            double u = a[i], v = b[i + lag];
            x += u; y += v;
            xx += u * u; yy += v * v; xy += u * v;
        }
        double variance = (n * xx - x * x) * (n * yy - y * y);
        return variance > 0 ? (n * xy - x * y) / Math.Sqrt(variance) : 0;
    }
}
