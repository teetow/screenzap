using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace screenzap.lib;

internal static class CanvasPattern
{
    // A band across a joint contains the bottom of one course and the top of
    // the next. Reflect at each course midpoint to complete the sampled
    // joints without cutting them where the photographed rows drift sideways.
    internal static Bitmap CreateTile(Bitmap source, Rectangle sample, out Point origin)
    {
        origin = sample.Location;
        int shift = FindStagger(source, sample);
        if (shift == 0)
            return source.Clone(sample, PixelFormat.Format32bppArgb);

        int pitch = FindRowPitch(source, sample);
        int period = 2 * shift;
        // Keep whole repeats away from partial motifs at the ends.
        int width = (sample.Width / period - 1) * period;
        int joint = FindJoint(source, sample);
        int half = Math.Min(joint - sample.Top, sample.Bottom - joint);
        origin = new Point(sample.X + (sample.Width - width) / 2, joint - pitch / 2);
        var tile = new Bitmap(width, pitch * 2);
        using var graphics = Graphics.FromImage(tile);
        graphics.CompositingMode = CompositingMode.SourceCopy;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
        using var band = source.Clone(new Rectangle(origin.X, joint - half, width, half * 2), PixelFormat.Format32bppArgb);
        using var edges = new ImageAttributes();
        edges.SetWrapMode(WrapMode.TileFlipXY);
        DrawBand();
        graphics.TranslateTransform(0, pitch * 2);
        graphics.ScaleTransform(1, -1);
        DrawBand();
        return tile;

        void DrawBand() => graphics.DrawImage(band, new Rectangle(0, 0, width, pitch),
            0, 0, width, band.Height, GraphicsUnit.Pixel, edges);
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
        double baseline = (Row(sample.Top) + Row(sample.Bottom - 1)) / 2;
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

        int pitch = sample.Height;
        double best = .45;
        for (int k = Math.Max(2, sample.Height * 2 / (3 * step)); k <= Math.Min(rows.Length / 2, sample.Height * 3 / (2 * step)); k++)
        {
            double score = Correlation(rows, rows, k);
            if (score > best)
            {
                pitch = k * step;
                best = score;
            }
        }
        return pitch;
    }

    private static double Luma(Color c) => .299 * c.R + .587 * c.G + .114 * c.B;

    private static double Correlation(double[] a, double[] b, int lag)
    {
        int n = a.Length - lag;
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
