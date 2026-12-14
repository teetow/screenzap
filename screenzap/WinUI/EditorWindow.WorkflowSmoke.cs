using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Button = Microsoft.UI.Xaml.Controls.Button;
using screenzap.Components.Shared;
using screenzap.lib;

namespace screenzap.WinUI;

internal sealed partial class EditorWindow
{
    internal async Task VerifyHistoryWorkflowAsync()
    {
        try
        {
            await WaitForSize(960, 600);
            var edited = host.HistoryStore.ActiveItem!;
            var untouched = host.HistoryStore.Items.Single(item => item.Id != edited.Id);

            await WaitForUi(() => canvas.IsLoaded && root.XamlRoot != null, "Canvas did not load.");
            editor.TestFireMouseDownAtImagePixel(new(500, 150), MouseButtons.Left);
            editor.TestFireMouseMoveAtImagePixel(new(870, 430), MouseButtons.Left);
            editor.TestFireMouseUpAtImagePixel(new(870, 430), MouseButtons.Left);
            if (!HandleCanvasKey(Keys.Shift | Keys.Back))
                throw new InvalidOperationException("Shift+Backspace did not start object removal.");
            await WaitForUi(() => editor.SurfaceSelection.IsEmpty && commandButtons[EditorCommandId.Undo].IsEnabled &&
                canvas.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused, "Object removal did not finish with canvas focus.");
            if (!HandleCanvasKey(Keys.Control | Keys.Z) || host.CanExecuteHostCommand(EditorCommandId.Undo))
                throw new InvalidOperationException("Object removal should require exactly one undo.");
            using (var original = editor.SurfaceCopyBase())
            {
                if (original!.GetPixel(680, 300).ToArgb() != System.Drawing.Color.DarkOrange.ToArgb())
                    throw new InvalidOperationException("One undo did not restore the removed object.");
            }
            RefreshState();
            var remove = commandButtons[EditorCommandId.RemoveObject];
            remove.Focus(Microsoft.UI.Xaml.FocusState.Pointer);
            Invoke(remove);
            await WaitForUi(() => editor.SurfaceSelection.IsEmpty && canvas.FocusState != Microsoft.UI.Xaml.FocusState.Unfocused,
                "Remove object button did not return focus to the canvas.");
            if (!HandleCanvasKey(Keys.Control | Keys.Z) || host.CanExecuteHostCommand(EditorCommandId.Undo))
                throw new InvalidOperationException("Button removal should require exactly one undo.");
            HandleCanvasKey(Keys.Escape);
            RefreshState();
            Console.WriteLine("PASS: Shift+Backspace and Remove object each restore canvas focus and undo in one step.");

            Invoke(commandButtons[EditorCommandId.RemoveBackground]);
            await WaitForUi(() => toolApplyButton?.IsEnabled == true, "Background regions were unavailable.");
            Invoke(toolApplyButton!);
            await WaitForUi(() => toolApplyButton == null && commandButtons[EditorCommandId.Undo].IsEnabled, "Background removal did not apply.");
            using (var removed = (System.Drawing.Bitmap)host.ActivePresenter!.GetCurrentContent()!)
            {
                if (removed.GetPixel(0, 0).A != 0 || removed.GetPixel(100, 200).A != 255)
                    throw new InvalidOperationException("Background removal did not preserve the foreground.");
            }
            Invoke(commandButtons[EditorCommandId.Undo]);
            await WaitForUi(() => !commandButtons[EditorCommandId.Undo].IsEnabled, "Background removal did not undo.");
            using (var restored = (System.Drawing.Bitmap)host.ActivePresenter!.GetCurrentContent()!)
            {
                if (restored.GetPixel(0, 0).A != 255)
                    throw new InvalidOperationException("Undo did not restore the background.");
            }
            Console.WriteLine("PASS: WinUI background removal and undo.");

            Invoke(commandButtons[EditorCommandId.ExpandCanvas]);
            await WaitForSize(976, 616);

            Invoke(historyTiles[untouched.Id].Button);
            await WaitForSize(48, 32);
            if (commandButtons[EditorCommandId.Undo].IsEnabled)
                throw new InvalidOperationException("Undo remained enabled on the untouched history image.");

            Invoke(historyTiles[edited.Id].Button);
            await WaitForSize(976, 616);
            Invoke(commandButtons[EditorCommandId.Undo]);
            await WaitForSize(960, 600);
            Invoke(commandButtons[EditorCommandId.Redo]);
            await WaitForSize(976, 616);
            Console.WriteLine("PASS: WinUI canvas editing, history switching, undo and redo.");

            Invoke(historyTiles[untouched.Id].Button);
            await WaitForSize(48, 32);
            await VerifyClipboardGifAsync();
            Console.WriteLine("PASS: WinUI clipboard viewer automatically recovers and plays a GIF.");
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            Environment.ExitCode = 1;
        }
        finally
        {
            Shutdown();
            Microsoft.UI.Xaml.Application.Current.Exit();
        }
    }

    private async Task VerifyClipboardGifAsync()
    {
        // A looping red/blue GIF and a separate, single-frame bitmap like a browser copy.
        byte[] expected = Convert.FromBase64String("R0lGODlhAwACAIEAAP8AAAAAAAAAAAAAACH/C05FVFNDQVBFMi4wAwEAAAAh+QQAGQAAACwAAAAAAwACAAAIBgABCBwYEAAh+QQBGQABACwAAAAAAwACAIEAAP8AAAAAAAAAAAAIBgABCBwYEAA7");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task response = ServeResponseAsync(expected);
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var still = new Bitmap(3, 2);
        editor.SetInternalClipboardImageForDiagnostics(still);
        using var png = new MemoryStream();
        still.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        var data = new DataObject();
        data.SetData("PNG", false, png);
        data.SetData(DataFormats.Html, false,
            $"""<!--StartFragment--><img alt="src='wrong.gif'" src="http://127.0.0.1:{port}/original.GIF?v=1&amp;size=small"><!--EndFragment-->""");
        var source = ClipboardGif.FindSource(data) ?? throw new InvalidOperationException("The clipboard GIF source was not found.");
        var recovery = ClipboardGif.RecoverAsync(source, timeout.Token);
        AppWindow.Hide();
        ObserveClipboardImage(recovery);
        if (IsGifViewOpen) throw new InvalidOperationException("The hidden viewer opened a GIF.");
        ShowEditor();
        ObserveClipboardImage(recovery);
        if (!IsGifViewOpen)
            throw new InvalidOperationException("The visible viewer did not take the GIF source over the clipboard PNG.");
        var firstLoad = gifLoad;
        ObserveClipboardImage(recovery);
        if (gifLoad != firstLoad) throw new InvalidOperationException("A repeated clipboard notification restarted GIF recovery.");
        await WaitForUi(() => gifLoad == null, "GIF recovery did not finish.");
        if (gifPreview.Source is not BitmapImage { IsAnimatedBitmap: true } image || gifBytes == null || !gifBytes.SequenceEqual(expected))
            throw new InvalidOperationException($"GIF recovery didn't retain the animated image and its bytes. {gifStatus.Text}");
        await response;

        await WaitForUi(() => image.IsPlaying, "The GIF did not start playing after paste.");
        image.Stop();
        await WaitForUi(() => !image.IsPlaying, "The GIF did not stop.");
        Invoke(gifPlay);
        await WaitForUi(() => image.IsPlaying, "The GIF did not play.");
        Invoke(gifBack);
        await WaitForUi(() => !IsGifViewOpen, "The GIF view did not close.");
        await WaitForSize(48, 32);

        response = ServeResponseAsync("This is not a GIF."u8.ToArray());
        if (!editor.PasteFromClipboardForDiagnostics(data))
            throw new InvalidOperationException("The second GIF paste was not handled.");
        await WaitForUi(() => gifLoad == null, "The invalid GIF download did not finish.");
        await response;
        if (!IsGifViewOpen || gifPreview.Source != null || gifSave.IsEnabled || gifStatus.Text != "The source did not return a GIF.")
            throw new InvalidOperationException("A failed GIF recovery did not display an error in the GIF view.");
        ObserveClipboardImage(null);
        if (IsGifViewOpen) throw new InvalidOperationException("The viewer remained in GIF mode after a new still image.");

        async Task ServeResponseAsync(byte[] body)
        {
            using var connection = await listener.AcceptTcpClientAsync(timeout.Token);
            using var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            string? request = await reader.ReadLineAsync(timeout.Token);
            if (request != "GET /original.GIF?v=1&size=small HTTP/1.1")
                throw new InvalidOperationException("The GIF request lost the clipboard URL.");
            while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: image/gif\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"), timeout.Token);
            await stream.WriteAsync(body, timeout.Token);
        }
    }

    private Task WaitForSize(int width, int height)
    {
        string expected = $"{width} × {height} px";
        return WaitForUi(() => status.Text.StartsWith(expected, StringComparison.Ordinal), $"Expected {expected}.");
    }

    private static async Task WaitForUi(Func<bool> ready, string error)
    {
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!ready())
        {
            if (timeout.Elapsed >= TimeSpan.FromSeconds(5))
                throw new InvalidOperationException(error);
            await Task.Delay(50);
        }
    }

    private static void Invoke(Button button)
    {
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button);
        if (peer?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider provider)
            throw new InvalidOperationException("Missing Invoke pattern on the editor button.");
        provider.Invoke();
    }
}
