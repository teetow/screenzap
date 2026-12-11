using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace screenzap.lib;

internal static class ClipboardGifWriter
{
    private const uint FileDrop = 15; // CF_HDROP
    private const uint MoveableMemory = 0x0002; // GMEM_MOVEABLE
    private static readonly string CacheDirectory = Path.Combine(Path.GetTempPath(), "Screenzap", "ClipboardGifs");

    internal static async Task<uint?> TryReplaceAsync(nint owner, uint sourceSequence, byte[] bytes, CancellationToken cancellationToken)
    {
        if (sourceSequence == 0 || GetClipboardSequenceNumber() != sourceSequence) return null;

        Directory.CreateDirectory(CacheDirectory);
        string path = Path.Combine(CacheDirectory, $"Screenzap-{Guid.NewGuid():N}.gif");
        bool filePublished = false;
        try
        {
            await File.WriteAllBytesAsync(path, bytes, cancellationToken);
            // Clipboard locks are brief. Retry while this is still the same copied item.
            for (int attempt = 0; attempt < 8; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (GetClipboardSequenceNumber() != sourceSequence) return null;
                if (TryPublish(owner, sourceSequence, bytes, path, out filePublished) is { } sequence)
                {
                    _ = Task.Run(() => PruneOldFiles(path));
                    return sequence;
                }
                await Task.Delay(25, cancellationToken);
            }
            return null;
        }
        finally
        {
            if (!filePublished) TryDelete(path);
        }
    }

    private static uint? TryPublish(nint owner, uint sourceSequence, byte[] bytes, string path, out bool filePublished)
    {
        filePublished = false;
        uint gifFormat = RegisterClipboardFormat(ClipboardGif.FormatName);
        if (gifFormat == 0) return null;

        nint gif = Allocate(bytes);
        nint files = 0;
        try
        {
            files = Allocate(BuildFileDrop(path));
            if (!OpenClipboard(owner)) return null;
            try
            {
                // Compare under the same lock used to replace the formats. A later Copy wins,
                // even if it happens between the asynchronous download and this write.
                if (GetClipboardSequenceNumber() != sourceSequence || !EmptyClipboard()) return null;
                if (SetClipboardData(gifFormat, gif) != 0) gif = 0;
                if (SetClipboardData(FileDrop, files) != 0)
                {
                    files = 0;
                    filePublished = true;
                }
                return gif == 0 || filePublished ? GetClipboardSequenceNumber() : null;
            }
            finally { CloseClipboard(); }
        }
        finally
        {
            if (gif != 0) GlobalFree(gif);
            if (files != 0) GlobalFree(files);
        }
    }

    internal static byte[] BuildFileDrop(string path)
    {
        const int headerSize = 20; // DROPFILES
        byte[] names = Encoding.Unicode.GetBytes(path + "\0\0");
        byte[] data = new byte[headerSize + names.Length];
        BinaryPrimitives.WriteInt32LittleEndian(data, headerSize); // pFiles
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), 1); // fWide
        names.CopyTo(data, headerSize);
        return data;
    }

    private static nint Allocate(byte[] bytes)
    {
        nint handle = GlobalAlloc(MoveableMemory, (nuint)bytes.Length);
        if (handle == 0) throw new OutOfMemoryException();
        nint address = GlobalLock(handle);
        if (address == 0)
        {
            GlobalFree(handle);
            throw new IOException("Couldn’t allocate clipboard data.");
        }
        try { Marshal.Copy(bytes, 0, address, bytes.Length); }
        finally { GlobalUnlock(handle); }
        return handle;
    }

    private static void PruneOldFiles(string currentPath)
    {
        try
        {
            DateTime cutoff = DateTime.UtcNow.AddDays(-7);
            foreach (string path in Directory.EnumerateFiles(CacheDirectory, "Screenzap-*.gif"))
            {
                if (path != currentPath && File.GetLastWriteTimeUtc(path) < cutoff) TryDelete(path);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string format);
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint handle);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint handle);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint handle);
}
