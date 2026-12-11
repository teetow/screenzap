using System.Buffers.Binary;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;

namespace screenzap.lib;

internal sealed record ClipboardGifResult(byte[]? Bytes, bool ReadyToPaste = false, string? Error = null);

internal static class ClipboardGif
{
    internal const string FormatName = "image/gif";
    private const int MaxDownloadBytes = 32 * 1024 * 1024;
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        UseCookies = false,
        MaxAutomaticRedirections = 5
    });
    private static readonly Regex ImageTag = new(
        """<!--.*?-->|<img(?<attributes>(?:\s+(?:"[^"]*"|'[^']*'|[^"'>])*)?|/)>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.NonBacktracking);
    private static readonly Regex ImageAttributes = new(
        """(?<name>[^\s=/"'<>]+)(?:\s*=\s*(?:"(?<value>[^"]*)"|'(?<value>[^']*)'|(?<value>[^\s>]+)))?""",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    internal static Uri? FindSource(IDataObject data, bool allowPlainText = false)
    {
        if (data.GetData(DataFormats.Html, false) is string html)
        {
            var images = ImageTag.Matches(html).Where(match => match.Groups["attributes"].Success).Take(2).ToArray();
            if (images.Length == 1)
            {
                var src = ImageAttributes.Matches(images[0].Groups["attributes"].Value).FirstOrDefault(
                    match => match.Groups["name"].Value.Equals("src", StringComparison.OrdinalIgnoreCase));
                if (src != null && ParseGifUrl(WebUtility.HtmlDecode(src.Groups["value"].Value)) is { } imageUrl)
                    return imageUrl;
            }
        }

        var link = data.GetData("UniformResourceLocatorW", false) switch
        {
            string value => value,
            MemoryStream bytes => Encoding.Unicode.GetString(bytes.ToArray()),
            _ => null
        };
        return ParseGifUrl(link) ?? (allowPlainText ? ParseGifUrl(data.GetData(DataFormats.UnicodeText, false) as string) : null);
    }

    private static Uri? ParseGifUrl(string? value)
    {
        string? text = value?.TrimEnd('\0').Trim();
        return Uri.TryCreate(text, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https"
            && uri.Host.Length > 0
            && uri.UserInfo.Length == 0
            && uri.AbsolutePath.EndsWith(".gif", StringComparison.OrdinalIgnoreCase)
            ? uri : null;
    }

    internal static byte[]? ReadBytes(IDataObject? data)
    {
        return data?.GetData(FormatName, false) is MemoryStream { Length: > 0 and <= MaxDownloadBytes } stream
            ? stream.ToArray() : null;
    }

    internal static async Task<ClipboardGifResult> RecoverAsync(Uri source, CancellationToken cancellationToken)
    {
        try
        {
            byte[] bytes = await DownloadAsync(source, cancellationToken).ConfigureAwait(false);
            return ValidateAnimation(bytes);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new(null);
        }
        catch (Exception error)
        {
            Logger.Log($"Clipboard GIF recovery failed: {error.GetType().Name}");
            return new(null, Error: error switch
            {
                InvalidDataException => error.Message,
                OperationCanceledException => "The GIF download timed out.",
                _ => "Couldn’t recover the GIF from its source."
            });
        }
    }

    internal static ClipboardGifResult ValidateAnimation(byte[] bytes)
    {
        try
        {
            ValidateHeader(bytes);
            using var stream = new MemoryStream(bytes, writable: false);
            using var image = new Bitmap(stream);
            if (!image.FrameDimensionsList.Contains(FrameDimension.Time.Guid) || image.GetFrameCount(FrameDimension.Time) < 2)
                return new(null, Error: "The source GIF contains only one frame.");
            return new(bytes);
        }
        catch (InvalidDataException error)
        {
            return new(null, Error: error.Message);
        }
        catch (ArgumentException)
        {
            return new(null, Error: "The source returned an invalid GIF.");
        }
    }

    private static async Task<byte[]> DownloadAsync(Uri source, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await Client.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxDownloadBytes)
            throw new InvalidDataException("This GIF exceeds the 32 MB download limit.");

        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        byte[] header = new byte[10];
        await input.ReadExactlyAsync(header, timeout.Token).ConfigureAwait(false);
        ValidateHeader(header);

        using var output = new MemoryStream();
        output.Write(header);
        byte[] buffer = new byte[81920];
        int count;
        while ((count = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
        {
            if (output.Length + count > MaxDownloadBytes)
                throw new InvalidDataException("This GIF exceeds the 32 MB download limit.");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    private static void ValidateHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < 10 || (!header[..6].SequenceEqual("GIF87a"u8) && !header[..6].SequenceEqual("GIF89a"u8)))
            throw new InvalidDataException("The source did not return a GIF.");

        int width = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
        int height = BinaryPrimitives.ReadUInt16LittleEndian(header[8..]);
        if (width == 0 || height == 0 || (long)width * height > 16_000_000)
            throw new InvalidDataException("This GIF has unsupported dimensions.");
    }
}
