using System;
using System.Buffers.Binary;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using screenzap.lib;
using Xunit;

namespace Screenzap.ViewportTests;

public class ClipboardGifWriterTests
{
    [Fact]
    public void FileDropUsesWidePathAndDoubleNullTerminator()
    {
        const string path = @"C:\Users\テスト\Screenzap animation.gif";
        byte[] payload = ClipboardGifWriter.BuildFileDrop(path);
        Assert.Equal(20, BinaryPrimitives.ReadInt32LittleEndian(payload));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(payload.AsSpan(16)));
        Assert.Equal(path + "\0\0", Encoding.Unicode.GetString(payload, 20, payload.Length - 20));
    }

    [Fact]
    public async Task MissingSourceSequenceSkipsClipboardReplacement()
    {
        Assert.Null(await ClipboardGifWriter.TryReplaceAsync(IntPtr.Zero, 0, Array.Empty<byte>(), CancellationToken.None));
    }
}
