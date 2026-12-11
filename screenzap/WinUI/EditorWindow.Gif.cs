using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using screenzap.lib;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Button = Microsoft.UI.Xaml.Controls.Button;
using Grid = Microsoft.UI.Xaml.Controls.Grid;
using Image = Microsoft.UI.Xaml.Controls.Image;
using Orientation = Microsoft.UI.Xaml.Controls.Orientation;

namespace screenzap.WinUI;

internal sealed partial class EditorWindow
{
    private readonly Grid gifView = new() { Visibility = Visibility.Collapsed, Padding = new Thickness(16) };
    private readonly Image gifPreview = new() { Margin = new Thickness(0, 16, 0, 16), Stretch = Stretch.Uniform };
    private readonly Button gifBack = new() { Content = "Back to editor" };
    private readonly Button gifPlay = new() { Content = "Play", IsEnabled = false };
    private readonly Button gifSave = new() { Content = "Save GIF…", IsEnabled = false };
    private readonly TextBlock gifStatus = new() { TextWrapping = TextWrapping.Wrap, Opacity = .8 };
    private CancellationTokenSource? gifLoad;
    private Task<ClipboardGifResult>? gifRecovery;
    private byte[]? gifBytes;
    private long gifPlaybackCallback;
    private bool savingGif;
    private bool IsGifViewOpen => gifView.Visibility == Visibility.Visible;

    private void BuildGifView()
    {
        gifView.RowDefinitions.Add(new() { Height = GridLength.Auto });
        gifView.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        gifView.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(gifBack);
        actions.Children.Add(gifPlay);
        actions.Children.Add(gifSave);
        gifBack.Click += (_, _) => CloseGifView();
        gifPlay.Click += (_, _) =>
        {
            if (gifPreview.Source is not BitmapImage image) return;
            if (image.IsPlaying) image.Stop();
            else image.Play();
        };
        gifSave.Click += async (_, _) => await SaveGifAsync();
        Place(gifView, actions, 0);
        Place(gifView, gifPreview, 1);
        Place(gifView, gifStatus, 2);
        Place(root, gifView, 1);

        var backShortcut = new KeyboardAccelerator { Key = VirtualKey.Escape, ScopeOwner = gifView };
        backShortcut.Invoked += (_, e) => { e.Handled = true; CloseGifView(); };
        gifView.KeyboardAccelerators.Add(backShortcut);
        var pasteShortcut = new KeyboardAccelerator { Key = VirtualKey.V, Modifiers = VirtualKeyModifiers.Control, ScopeOwner = gifView };
        pasteShortcut.Invoked += (_, e) =>
        {
            e.Handled = true;
            try
            {
                if (Clipboard.GetDataObject() is { } data && TryOpenClipboardGif(data)) return;
                gifStatus.Text = "The clipboard does not contain a GIF link.";
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                gifStatus.Text = "Couldn’t access the clipboard.";
            }
        };
        gifView.KeyboardAccelerators.Add(pasteShortcut);
    }

    private bool TryOpenClipboardGif(IDataObject data)
    {
        if (ClipboardGif.ReadBytes(data) is { } bytes)
        {
            OpenClipboardGif(Task.Run(() => ClipboardGif.ValidateAnimation(bytes) with { ReadyToPaste = true }));
            return true;
        }
        if (ClipboardGif.FindSource(data, allowPlainText: true) is not { } source) return false;
        gifRecovery = null;
        _ = LoadClipboardGifAsync(cancellation => ClipboardGif.RecoverAsync(source, cancellation), focus: true);
        return true;
    }

    internal void ObserveClipboardImage(Task<ClipboardGifResult>? recovery)
    {
        if (shuttingDown || !AppWindow.IsVisible || (!IsGifViewOpen && host.HistoryStore.ActiveItem?.IsDirty == true))
            return;

        OpenClipboardGif(recovery, focus: false);
    }

    internal void OpenClipboardGif(Task<ClipboardGifResult>? recovery, bool focus = true)
    {
        if (recovery == null)
        {
            CloseGifView(restoreFocus: focus);
            return;
        }

        if (recovery == gifRecovery) return;
        gifRecovery = recovery;
        _ = LoadClipboardGifAsync(cancellation => recovery.WaitAsync(cancellation), focus);
    }

    private async Task LoadClipboardGifAsync(Func<CancellationToken, Task<ClipboardGifResult>> recover, bool focus)
    {
        gifLoad?.Cancel();
        using var load = new CancellationTokenSource();
        gifLoad = load;
        ClearGifPreview();
        gifView.Visibility = Visibility.Visible;
        imageLayout.Visibility = Visibility.Collapsed;
        editorMenu.Visibility = Visibility.Collapsed;
        documentTitle.Text = "GIF";
        documentTitle.Foreground = NormalForeground;
        gifStatus.Text = "Recovering GIF…";
        if (focus) gifBack.Focus(FocusState.Programmatic);
        try
        {
            var result = await recover(load.Token);
            load.Token.ThrowIfCancellationRequested();
            if (result.Bytes is { } bytes)
            {
                await ShowGifAsync(bytes, load.Token);
                if (result.ReadyToPaste) gifStatus.Text += "   ·   Ready to paste";
            }
            else
            {
                gifStatus.Text = result.Error ?? "The clipboard changed before the GIF was recovered.";
            }
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            if (load.IsCancellationRequested) return;
            Logger.Log($"Clipboard GIF recovery failed: {error.GetType().Name}");
            gifStatus.Text = error switch
            {
                InvalidDataException => error.Message,
                OperationCanceledException => "The GIF download timed out.",
                _ => "Couldn’t recover the GIF from its source."
            };
        }
        finally
        {
            if (gifLoad == load) gifLoad = null;
        }
    }

    private async Task ShowGifAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(bytes);
            await writer.StoreAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var image = new BitmapImage { AutoPlay = true };
        await image.SetSourceAsync(stream);
        cancellationToken.ThrowIfCancellationRequested();
        if (!image.IsAnimatedBitmap)
            throw new InvalidDataException("The source GIF contains only one frame.");
        gifPreview.Source = image;
        gifBytes = bytes;
        gifPlaybackCallback = image.RegisterPropertyChangedCallback(BitmapImage.IsPlayingProperty,
            (_, _) => gifPlay.Content = image.IsPlaying ? "Stop" : "Play");
        gifPlay.Content = image.IsPlaying ? "Stop" : "Play";
        gifPlay.IsEnabled = true;
        gifSave.IsEnabled = !savingGif;
        documentTitle.Text = "Animated GIF";
        gifStatus.Text = $"{image.PixelWidth} × {image.PixelHeight} px";
    }

    private async Task SaveGifAsync()
    {
        if (gifBytes is not { } bytes || savingGif) return;
        savingGif = true;
        gifSave.IsEnabled = false;
        try
        {
            var picker = new FileSavePicker { SuggestedFileName = "Screenzap animation", DefaultFileExtension = ".gif" };
            picker.FileTypeChoices.Add("GIF image", new[] { ".gif" });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (await picker.PickSaveFileAsync() is { } file)
            {
                await FileIO.WriteBytesAsync(file, bytes);
                if (gifBytes == bytes) gifStatus.Text = $"Saved {file.Name}";
            }
        }
        catch (Exception error)
        {
            Logger.Log($"Could not save GIF: {error.GetType().Name}");
            if (gifBytes == bytes) gifStatus.Text = "Couldn’t save the GIF.";
        }
        finally
        {
            savingGif = false;
            gifSave.IsEnabled = gifBytes != null;
        }
    }

    private void CloseGifView(bool restoreFocus = true)
    {
        if (!IsGifViewOpen) return;
        gifLoad?.Cancel();
        gifRecovery = null;
        ClearGifPreview();
        gifView.Visibility = Visibility.Collapsed;
        imageLayout.Visibility = Visibility.Visible;
        editorMenu.Visibility = Visibility.Visible;
        displayedDirty = null;
        if (restoreFocus)
        {
            RefreshState();
            canvas.Invalidate();
            canvas.Focus(FocusState.Programmatic);
        }
    }

    private void ClearGifPreview()
    {
        if (gifPreview.Source is BitmapImage image)
        {
            image.UnregisterPropertyChangedCallback(BitmapImage.IsPlayingProperty, gifPlaybackCallback);
            if (image.IsPlaying) image.Stop();
            gifPreview.Source = null;
        }
        gifBytes = null;
        gifPlay.IsEnabled = false;
        gifPlay.Content = "Play";
        gifSave.IsEnabled = false;
    }
}
