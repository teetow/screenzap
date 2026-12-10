using System.Buffers;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace screenzap.lib;

internal enum BackgroundMark : byte { Automatic, Keep, Remove }

internal sealed class BackgroundRegions
{
    private const int UnclaimedCore = int.MinValue;
    private readonly int[] labels;
    private readonly bool[] suggested;
    private readonly bool[] hasVisiblePixels;

    private BackgroundRegions(Size size, int[] labels, bool[] suggested, bool[] hasVisiblePixels)
    {
        Size = size;
        this.labels = labels;
        this.suggested = suggested;
        this.hasVisiblePixels = hasVisiblePixels;
    }

    internal Size Size { get; }
    internal int Count => suggested.Length;
    internal int At(int x, int y) => labels[y * Size.Width + x];
    internal bool IsVisible(int region) => hasVisiblePixels[region];
    internal bool Removes(int region, BackgroundMark mark, bool useSuggestions) =>
        mark == BackgroundMark.Remove || (useSuggestions && mark == BackgroundMark.Automatic && suggested[region]);

    internal static BackgroundRegions Analyze(Bitmap image, int tolerance, int gapRadius, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        int width = image.Width, height = image.Height;
        int length = checked(width * height);
        var pixels = new int[length];
        var bounds = new Rectangle(0, 0, width, height);
        var data = image.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * width, width);
        }
        finally { image.UnlockBits(data); }

        var provisional = new int[length];
        var labels = new int[length];
        var visible = new List<bool> { false };
        var coreSizes = new List<int> { 0 };
        bool followDiagonals = gapRadius > 0;
        int[] queue = ArrayPool<int>.Shared.Rent(length);
        try
        {
            // Compare each pixel to the region's seed. Comparing only to its neighbor would
            // let a fill travel across a gradient one small color change at a time.
            int seed = 0, id = 0;
            bool ClaimColor(int i)
            {
                if (provisional[i] != 0 || !Matches(seed, pixels[i], tolerance)) return false;
                provisional[i] = id;
                return true;
            }
            for (int i = 0; i < length; i++)
            {
                if (provisional[i] != 0) continue;
                seed = pixels[i];
                id++;
                Flood(i, width, height, queue, ClaimColor, followDiagonals, cancellation);
            }

            // Find connectivity on the region interiors. A pinhole or diagonal contact in
            // an outline cannot connect two interiors across the excluded rim.
            for (int y = 0; y < height; y++)
            {
                cancellation.ThrowIfCancellationRequested();
                for (int x = 0; x < width; x++)
                {
                    int i = y * width + x;
                    if (IsInterior(provisional, width, height, x, y, gapRadius)) labels[i] = UnclaimedCore;
                }
            }

            int group = 0, unclaimed = UnclaimedCore;
            bool ClaimRegion(int i)
            {
                if (labels[i] != unclaimed || provisional[i] != group) return false;
                labels[i] = id;
                return true;
            }
            void LabelRegions(int emptyLabel)
            {
                unclaimed = emptyLabel;
                for (int i = 0; i < length; i++)
                {
                    if (labels[i] != emptyLabel) continue;
                    id = visible.Count;
                    visible.Add((uint)pixels[i] >> 24 != 0);
                    group = provisional[i];
                    int count = Flood(i, width, height, queue, ClaimRegion, followDiagonals, cancellation);
                    if (emptyLabel == UnclaimedCore) coreSizes.Add(count);
                }
            }
            LabelRegions(UnclaimedCore);

            // Restore the immediate rim where it borders one interior. The connected
            // remnants are resolved afterwards without joining separate interiors.
            for (int y = 0; y < height; y++)
            {
                cancellation.ThrowIfCancellationRequested();
                for (int x = 0; x < width; x++)
                {
                    int i = y * width + x;
                    if (labels[i] != 0) continue;
                    labels[i] = -AdjacentInterior(provisional, labels, width, height, x, y, gapRadius);
                }
            }

            var suggestions = new HashSet<int>();
            if (FindBorderColor(pixels, width, height, tolerance) is int borderColor)
            {
                foreach (int i in BorderPixels(width, height))
                {
                    if (labels[i] > 0 && Matches(borderColor, pixels[i], tolerance))
                        suggestions.Add(labels[i]);
                }
            }
            if (followDiagonals)
                RestoreNarrowRegions(provisional, labels, coreSizes, suggestions, width, height, gapRadius, queue, cancellation);
            LabelRegions(0);
            for (int i = 0; i < length; i++) labels[i] = Math.Abs(labels[i]);

            var suggested = new bool[visible.Count];
            foreach (int region in suggestions) suggested[region] = true;
            return new BackgroundRegions(image.Size, labels, suggested, visible.ToArray());
        }
        finally { ArrayPool<int>.Shared.Return(queue); }
    }

    private static int Flood(int start, int width, int height, int[] queue, Func<int, bool> claim, bool followDiagonals, CancellationToken cancellation)
    {
        claim(start);
        queue[0] = start;
        int count = 1;
        for (int head = 0; head < count; head++)
        {
            if ((head & 16383) == 0) cancellation.ThrowIfCancellationRequested();
            int i = queue[head], x = i % width;
            if (x > 0 && claim(i - 1)) queue[count++] = i - 1;
            if (x + 1 < width && claim(i + 1)) queue[count++] = i + 1;
            if (i >= width && claim(i - width)) queue[count++] = i - width;
            if (i < (height - 1) * width && claim(i + width)) queue[count++] = i + width;
            if (!followDiagonals) continue;
            if (i >= width)
            {
                if (x > 0 && claim(i - width - 1)) queue[count++] = i - width - 1;
                if (x + 1 < width && claim(i - width + 1)) queue[count++] = i - width + 1;
            }
            if (i < (height - 1) * width)
            {
                if (x > 0 && claim(i + width - 1)) queue[count++] = i + width - 1;
                if (x + 1 < width && claim(i + width + 1)) queue[count++] = i + width + 1;
            }
        }
        return count;
    }

    private static void RestoreNarrowRegions(int[] provisional, int[] labels, List<int> coreSizes,
        HashSet<int> suggested, int width, int height, int radius, int[] queue, CancellationToken cancellation)
    {
        int smallCoreLimit = (radius + 1) * (radius + 1);
        var anchors = new bool[coreSizes.Count];
        for (int id = 1; id < anchors.Length; id++)
            anchors[id] = coreSizes[id] > smallCoreLimit || suggested.Contains(id);

        // A tapered channel may contain a few tiny islands left by erosion. Walk the
        // remaining same-color pixels and see which established regions they touch.
        var visited = new bool[labels.Length];
        int group = 0;
        bool Claim(int i)
        {
            if (visited[i] || provisional[i] != group || anchors[Math.Abs(labels[i])]) return false;
            visited[i] = true;
            return true;
        }

        for (int start = 0; start < labels.Length; start++)
        {
            if (visited[start] || anchors[Math.Abs(labels[start])]) continue;
            group = provisional[start];
            int count = Flood(start, width, height, queue, Claim, followDiagonals: true, cancellation);
            int owner = 0;
            int left = width, top = height, right = -1, bottom = -1;
            bool containsCore = false;
            for (int p = 0; p < count && owner >= 0; p++)
            {
                int i = queue[p], x = i % width, y = i / width;
                containsCore |= labels[i] > 0;
                for (int row = Math.Max(0, y - 1); row <= Math.Min(height - 1, y + 1) && owner >= 0; row++)
                for (int column = Math.Max(0, x - 1); column <= Math.Min(width - 1, x + 1); column++)
                {
                    int neighbor = row * width + column, label = Math.Abs(labels[neighbor]);
                    if (provisional[neighbor] != group || !anchors[label]) continue;
                    if (owner > 0 && owner != label)
                    {
                        owner = -1;
                        break;
                    }
                    owner = label;
                    left = Math.Min(left, column);
                    top = Math.Min(top, row);
                    right = Math.Max(right, column);
                    bottom = Math.Max(bottom, row);
                }
            }

            // A strip without its own interior belongs to its one neighbor. A strip with
            // tiny interiors needs two distant contacts with that same region. A small
            // enclosed area reached through a single pinhole has only a local contact.
            int contactSpan = Math.Max(right - left, bottom - top);
            if (owner <= 0 || (containsCore && contactSpan < 4 * (radius + 1))) continue;
            for (int p = 0; p < count; p++) labels[queue[p]] = -owner;
        }
    }

    private static bool IsInterior(int[] provisional, int width, int height, int x, int y, int radius)
    {
        int group = provisional[y * width + x];
        for (int row = Math.Max(0, y - radius); row <= Math.Min(height - 1, y + radius); row++)
        for (int column = Math.Max(0, x - radius); column <= Math.Min(width - 1, x + radius); column++)
            if (provisional[row * width + column] != group) return false;
        return true;
    }

    private static int AdjacentInterior(int[] provisional, int[] labels, int width, int height, int x, int y, int radius)
    {
        int group = provisional[y * width + x], neighbor = 0;
        for (int row = Math.Max(0, y - radius); row <= Math.Min(height - 1, y + radius); row++)
        for (int column = Math.Max(0, x - radius); column <= Math.Min(width - 1, x + radius); column++)
        {
            int i = row * width + column;
            if (labels[i] <= 0 || provisional[i] != group) continue;
            if (neighbor != 0 && neighbor != labels[i]) return 0;
            neighbor = labels[i];
        }
        return neighbor;
    }

    private static bool Matches(int a, int b, int tolerance)
    {
        const uint alpha = 0xff000000;
        if (((uint)a & alpha) == 0 || ((uint)b & alpha) == 0) return ((uint)(a | b) & alpha) == 0;
        return Math.Abs((a & 255) - (b & 255)) <= tolerance
            && Math.Abs(((a >> 8) & 255) - ((b >> 8) & 255)) <= tolerance
            && Math.Abs(((a >> 16) & 255) - ((b >> 16) & 255)) <= tolerance;
    }

    private static int? FindBorderColor(int[] pixels, int width, int height, int tolerance)
    {
        var counts = new int[4096];
        int borderCount = 0, highest = 0, candidate = 0;
        foreach (int i in BorderPixels(width, height))
        {
            borderCount++;
            int pixel = pixels[i];
            if ((uint)pixel >> 24 == 0) continue;
            int bucket = ((pixel >> 12) & 0xf00) | ((pixel >> 8) & 0xf0) | ((pixel >> 4) & 0xf);
            if (++counts[bucket] <= highest) continue;
            highest = counts[bucket];
            candidate = pixel;
        }

        int matching = 0;
        foreach (int i in BorderPixels(width, height))
            if (Matches(candidate, pixels[i], tolerance)) matching++;
        return highest > 0 && matching > borderCount / 2 ? candidate : null;
    }

    private static IEnumerable<int> BorderPixels(int width, int height)
    {
        for (int x = 0; x < width; x++) yield return x;
        for (int y = 1; y < height - 1; y++)
        {
            yield return y * width;
            if (width > 1) yield return y * width + width - 1;
        }
        if (height > 1)
            for (int x = 0; x < width; x++) yield return (height - 1) * width + x;
    }

    internal void Apply(Bitmap image, BackgroundMark[] marks, bool useSuggestions, bool preserveAntialiasing = true)
    {
        var remove = new bool[Count];
        for (int i = 1; i < Count; i++)
            remove[i] = Removes(i, marks[i], useSuggestions);

        int width = Size.Width;
        var row = new int[width];
        var data = image.LockBits(new Rectangle(Point.Empty, Size), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            BackgroundEdgeMatte? matte = null;
            if (preserveAntialiasing)
            {
                var source = new int[labels.Length];
                for (int y = 0; y < Size.Height; y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), source, y * width, width);
                matte = new BackgroundEdgeMatte(Size, source, labels, remove);
            }

            for (int y = 0; y < Size.Height; y++)
            {
                var address = IntPtr.Add(data.Scan0, y * data.Stride);
                Marshal.Copy(address, row, 0, width);
                for (int x = 0; x < width; x++)
                {
                    int region = At(x, y);
                    if (remove[region]) row[x] &= 0x00ffffff;
                    if (matte != null && marks[region] != BackgroundMark.Keep)
                        row[x] = matte.Refine(x, y, row[x]);
                }
                Marshal.Copy(row, 0, address, width);
            }
        }
        finally { image.UnlockBits(data); }
    }
}
