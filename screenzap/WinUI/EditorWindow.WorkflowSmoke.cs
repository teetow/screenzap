using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Button = Microsoft.UI.Xaml.Controls.Button;
using screenzap.Components.Shared;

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
