using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using screenzap;
using screenzap.Components.Shared;
using screenzap.lib;
using Xunit;

namespace Screenzap.ViewportTests;

public sealed class LivePhotoUpscaleFactAttribute : FactAttribute
{
    public LivePhotoUpscaleFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SCREENZAP_LIVE_UPSCALE") != "1")
            Skip = "Set SCREENZAP_LIVE_UPSCALE=1 and SCREENZAP_LIVE_UPSCALE_INPUT to run real ONNX validation.";
    }
}

public class LivePhotoUpscaleTests
{
    [LivePhotoUpscaleFact]
    public async Task RealPhotoUpscaleAppliesAndSupportsUndoRedo()
    {
        string input = Environment.GetEnvironmentVariable("SCREENZAP_LIVE_UPSCALE_INPUT")
            ?? throw new InvalidOperationException("SCREENZAP_LIVE_UPSCALE_INPUT is required.");
        string output = Environment.GetEnvironmentVariable("SCREENZAP_LIVE_UPSCALE_OUTPUT")
            ?? Path.ChangeExtension(input, ".upscaled.png");
        using var source = new Bitmap(input);
        var elapsed = Stopwatch.StartNew();
        using var result = await new OnnxPhotoUpscaleFilter().UpscaleAsync(source, null, CancellationToken.None);
        Assert.Equal(new Size(source.Width * 2, source.Height * 2), result.Size);
        result.Save(output, ImageFormat.Png);

        StaTest.Run(() =>
        {
            using var editor = new ImageDocumentEditor(source);
            Assert.True(editor.ApplyPhotoUpscale(result, editor.SurfaceRevision));
            var presenter = (IClipboardDocumentPresenter)editor;
            Assert.True(presenter.TryExecute(EditorCommandId.Undo));
            Assert.Equal(source.Size, editor.SurfaceImageSize);
            Assert.True(presenter.TryExecute(EditorCommandId.Redo));
            Assert.Equal(result.Size, editor.SurfaceImageSize);
        });

        File.WriteAllText(Path.ChangeExtension(output, ".json"), JsonSerializer.Serialize(new
        {
            input,
            output,
            seconds = elapsed.Elapsed.TotalSeconds,
            inputSize = $"{source.Width}x{source.Height}",
            outputSize = $"{result.Width}x{result.Height}"
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
