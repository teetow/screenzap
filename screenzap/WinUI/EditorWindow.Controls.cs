using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using screenzap.Components.Shared;
using screenzap.lib;
using System.Drawing.Imaging;
using Windows.Storage.Streams;
using Button = Microsoft.UI.Xaml.Controls.Button;
using Color = Windows.UI.Color;
using ComboBox = Microsoft.UI.Xaml.Controls.ComboBox;
using CheckBox = Microsoft.UI.Xaml.Controls.CheckBox;
using ProgressBar = Microsoft.UI.Xaml.Controls.ProgressBar;
using FontFamily = Microsoft.UI.Xaml.Media.FontFamily;
using Orientation = Microsoft.UI.Xaml.Controls.Orientation;
using HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment;
using Image = Microsoft.UI.Xaml.Controls.Image;
using MenuFlyoutItem = Microsoft.UI.Xaml.Controls.MenuFlyoutItem;

namespace screenzap.WinUI;

internal sealed partial class EditorWindow
{
    private MenuBar BuildMenus()
    {
        var menu = new MenuBar { VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center };
        void Group(string name, params EditorCommandId[] commands)
        {
            var group = new MenuBarItem { Title = name };
            foreach (var command in commands)
            {
                var descriptor = EditorCommandCatalog.All[command];
                var item = new MenuFlyoutItem { Text = descriptor.Label.Replace("&&", "&"), KeyboardAcceleratorTextOverride = descriptor.Shortcut.HasValue ? EditorCommandCatalog.FormatShortcut(descriptor.Shortcut.Value) : string.Empty };
                menuCommands.Add((command, item));
                item.Click += (_, _) => Execute(command);
                group.Items.Add(item);
            }
            menu.Items.Add(group);
        }
        Group("File", EditorCommandId.ImportImages, EditorCommandId.Save, EditorCommandId.SaveAs, EditorCommandId.Copy, EditorCommandId.CommitEdits, EditorCommandId.Reload);
        menu.Items[0].Items.Add(new MenuFlyoutSeparator());
        var svg = new MenuFlyoutSubItem { Text = "Copy as SVG" };
        foreach (var command in new[] { EditorCommandId.CopySvgPoster, EditorCommandId.CopySvgPhoto, EditorCommandId.CopySvgBlackAndWhite })
        {
            var item = new MenuFlyoutItem { Text = EditorCommandCatalog.All[command].Label.Replace("&&", "&") };
            menuCommands.Add((command, item));
            item.Click += (_, _) => Execute(command);
            svg.Items.Add(item);
        }
        menu.Items[0].Items.Add(svg);
        var saveClipboard = new MenuFlyoutItem { Text = "Save original clipboard image" };
        saveClipboard.Click += (_, _) => host.SaveClipboardImageRequested?.Invoke(); menu.Items[0].Items.Add(saveClipboard);
        var close = new MenuFlyoutItem { Text = "Close" };
        close.Click += (_, _) => { AppWindow.Hide(); stateTimer.Stop(); }; menu.Items[0].Items.Add(close);
        Group("Edit", EditorCommandId.Undo, EditorCommandId.Redo, EditorCommandId.Duplicate, EditorCommandId.Revert, EditorCommandId.Delete, EditorCommandId.ApplyFloatingPaste);
        Group("View", EditorCommandId.FitImageToView, EditorCommandId.ToggleTransparencyGrid);
        Group("Image", EditorCommandId.CropTool, EditorCommandId.RemoveObject, EditorCommandId.ResizeImage, EditorCommandId.ExpandCanvas, EditorCommandId.RotateRight, EditorCommandId.FlipHorizontal, EditorCommandId.FlipVertical, EditorCommandId.ReplaceBackground, EditorCommandId.RemoveBackground, EditorCommandId.ColorCorrect, EditorCommandId.OptimizeText, EditorCommandId.DeJpeg, EditorCommandId.UpscalePhoto);
        var settings = new MenuBarItem { Title = "Settings" };
        void Toggle(string title, Func<bool>? get, Action<bool>? set)
        {
            var item = new ToggleMenuFlyoutItem { Text = title, IsChecked = get?.Invoke() ?? false };
            item.Click += (_, _) => set?.Invoke(item.IsChecked); settings.Items.Add(item);
        }
        Toggle("Start on login", () => host.GetStartOnLogin?.Invoke() ?? false, value => host.SetStartOnLogin?.Invoke(value));
        Toggle("Show startup notification", () => host.GetStartupNotificationEnabled?.Invoke() ?? false, value => host.SetStartupNotificationEnabled?.Invoke(value));
        void ActionItem(string title, Action action) { var item = new MenuFlyoutItem { Text = title }; item.Click += (_, _) => action(); settings.Items.Add(item); }
        ActionItem("Capture folder…", async () => await CaptureFolderDialog());
        ActionItem("Capture shortcut…", async () => await CaptureShortcutDialog());
        ActionItem("Transparency colors…", async () => await CheckerboardDialog());
        menu.Items.Add(settings);
        return menu;
    }

    private void BuildInspector(string kind)
    {
        inspector.Children.Clear();
        toolApplyButton = null;
        backgroundToolStatus = null;
        inspectorNumbers.Clear();
        colorScopeText = null;
        string title = kind switch { "None" => "Selection", "Straighten" => "Perspective", "FreeRotate" => "Free rotate", "Color" => "Color correction", "RemoveBackground" => "Remove Background", _ => kind };
        inspector.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        void Field(string label, UIElement control)
        {
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(control, label);
            var stack = new StackPanel { Spacing = 7 };
            stack.Children.Add(new TextBlock { Text = label, FontSize = 12, Opacity = .8 }); stack.Children.Add(control); inspector.Children.Add(stack);
        }
        void Number(string label, double value, double min, double max, Action<float> change)
        {
            var box = NumericInput(value, min, max, label.Contains("scale") ? .1 : 1);
            box.GotFocus += (_, _) => editor.SurfaceSuspendText();
            box.ValueChanged += (_, args) => { if (!synchronizingInspector && double.IsFinite(args.NewValue)) change((float)args.NewValue); };
            inspectorNumbers[label] = box;
            Field(label, box);
        }
        void ColorField(string label, System.Drawing.Color color, bool outline = false)
        {
            var picker = new ColorPicker { Color = Color.FromArgb(color.A, color.R, color.G, color.B), IsAlphaEnabled = true, IsColorSliderVisible = true, IsColorChannelTextInputVisible = true, IsHexInputVisible = true, MinWidth = 200 };
            var flyout = new Flyout { Content = picker };
            var button = new Button { Style = ChromeButtonStyle, HorizontalAlignment = HorizontalAlignment.Stretch, Flyout = flyout };
            void ShowColor(System.Drawing.Color value)
            {
                button.Content = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
                button.Background = new SolidColorBrush(picker.Color);
                button.Foreground = new SolidColorBrush(value.GetBrightness() > .6 ? Colors.Black : Colors.White);
            }
            ShowColor(color);
            (Action<System.Drawing.Color> Preview, Action Commit, Action Cancel)? edit = null;
            var original = picker.Color;
            bool canceled = false;
            flyout.Opening += (_, _) =>
            {
                editor.SurfaceSuspendText();
                original = picker.Color;
                canceled = false;
            };
            picker.PreviewKeyDown += (_, args) =>
            {
                if (args.Key != Windows.System.VirtualKey.Escape) return;
                args.Handled = true;
                canceled = true;
                flyout.Hide();
            };
            picker.ColorChanged += (_, args) =>
            {
                var c = args.NewColor;
                var value = System.Drawing.Color.FromArgb(c.A, c.R, c.G, c.B);
                ShowColor(value);
                if (canceled) return;
                edit ??= editor.BeginColorEdit(outline);
                edit.Value.Preview(value);
            };
            flyout.Closed += (_, _) =>
            {
                if (canceled)
                {
                    edit?.Cancel();
                    picker.Color = original;
                }
                else edit?.Commit();
                edit = null;
            };
            Field(label, button);
        }
        switch (kind)
        {
            case "None":
                inspector.Children.Add(new TextBlock { Text = "Drag a rectangle around the object and its shadow.", TextWrapping = TextWrapping.Wrap, Opacity = .8 });
                inspector.Children.Add(CommandButton(EditorCommandId.RemoveObject, "\uE75C", "Remove object"));
                break;
            case "Arrow":
            case "Rectangle":
            case "Highlighter":
                ColorField("Color", editor.SurfaceColor);
                Number("Width", editor.SurfaceWidth, 1, 200, value => editor.SurfaceStyle("Width", value));
                if (kind == "Arrow")
                {
                    var arrowScale = NumericInput((double)editor.SurfaceArrowSize, 0, 5, .1);
                    arrowScale.GotFocus += (_, _) => editor.SurfaceSuspendText();
                    arrowScale.ValueChanged += (_, args) => { if (!synchronizingInspector && double.IsFinite(args.NewValue)) editor.SurfaceStyle("Arrow", (decimal)args.NewValue); };
                    Field("Arrowhead scale", arrowScale);
                }
                if (kind == "Highlighter") Number("Opacity (%)", editor.SurfaceOpacity * 100, 0, 100, value => editor.SurfaceStyle("Opacity", value / 100));
                break;
            case "Text":
                var choices = editor.SurfaceFontChoices;
                var family = new ComboBox { IsEditable = true, IsTextSearchEnabled = true, ItemsSource = choices, Text = editor.SurfaceFont, HorizontalAlignment = HorizontalAlignment.Stretch };
                family.GotFocus += (_, _) => editor.SurfaceSuspendText();
                family.SelectionChanged += (_, _) => { if (family.SelectedItem is string font) editor.SurfaceStyle("Font", font); };
                family.LostFocus += (_, _) => { var font = choices.FirstOrDefault(choice => choice.Equals(family.Text, StringComparison.OrdinalIgnoreCase)); if (font != null) editor.SurfaceStyle("Font", font); else family.Text = editor.SurfaceFont; };
                Field("Font", family);
                Number("Size", editor.SurfaceFontSize, 1, 200, value => editor.SurfaceStyle("Size", value));
                var style = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var name in new[] { "Regular", "Bold", "Italic", "Bold italic" }) style.Items.Add(name);
                style.SelectedIndex = (int)editor.SurfaceFontStyle & 3;
                style.SelectionChanged += (_, _) => editor.SurfaceStyle("Style", (System.Drawing.FontStyle)style.SelectedIndex);
                Field("Style", style);
                ColorField("Text color", editor.SurfaceColor);
                Number("Outline width", editor.SurfaceOutline, 0, 20, value => editor.SurfaceStyle("Outline", value));
                ColorField("Outline color", editor.SurfaceOutlineColor, outline: true);
                break;
            case "Straighten":
                inspector.Children.Add(new TextBlock { Text = "Drag a rectangle, then adjust the four corners. Middle-drag to pan.", TextWrapping = TextWrapping.Wrap, Opacity = .8 });
                var crop = new CheckBox { Content = "Crop to outline", IsChecked = editor.CropPerspective };
                crop.Checked += (_, _) => editor.CropPerspective = true;
                crop.Unchecked += (_, _) => editor.CropPerspective = false;
                inspector.Children.Add(crop);
                ToolApplyButtons(); break;
            case "FreeRotate":
                Number("Angle (°)", editor.SurfaceAngleValue, -180, 180, editor.SurfaceAngle);
                ToolApplyButtons(); break;
            case "Censor":
                BuildCensorInspector(Field, Number);
                ToolApplyButtons(); break;
            case "RemoveBackground":
                BuildBackgroundRemovalInspector();
                ToolApplyButtons();
                return;
            case "Layer":
                BuildLayerInspector(Field, Number); break;
            case "Color":
                BuildColorInspector(); return;
            default:
                break;
        }
        BuildLayerList();
    }

    private void BuildBackgroundRemovalInspector()
    {
        backgroundToolStatus = new TextBlock { Text = editor.SurfaceBackgroundStatus, TextWrapping = TextWrapping.Wrap, Opacity = .8 };
        inspector.Children.Add(backgroundToolStatus);

        var modes = new StackPanel { Spacing = 2 };
        void Mode(string label, BackgroundMark mark, System.Drawing.Color color)
        {
            var button = new Microsoft.UI.Xaml.Controls.RadioButton
            {
                Content = label,
                GroupName = "BackgroundMark",
                Foreground = Brush(color.R, color.G, color.B),
                IsChecked = editor.SurfaceBackgroundMode == mark
            };
            button.Checked += (_, _) => editor.SurfaceSetBackgroundMode(mark);
            modes.Children.Add(button);
        }
        Mode("Keep", BackgroundMark.Keep, ImageDocumentEditor.BackgroundKeepColor);
        Mode("Make transparent", BackgroundMark.Remove, ImageDocumentEditor.BackgroundRemoveColor);
        inspector.Children.Add(modes);

        var tolerance = NumericInput(editor.SurfaceBackgroundTolerance, 0, 96, header: "Color tolerance");
        tolerance.ValueChanged += (_, e) =>
        {
            if (double.IsFinite(e.NewValue)) editor.SurfaceSetBackgroundTolerance((int)e.NewValue);
        };
        inspector.Children.Add(tolerance);

        var gap = new ComboBox { Header = "Gap protection" };
        foreach (string option in new[] { "Off", "Small gaps (1–2 px)", "Larger gaps (up to 4 px)" }) gap.Items.Add(option);
        gap.SelectedIndex = editor.SurfaceBackgroundGapRadius;
        gap.SelectionChanged += (_, _) =>
        {
            if (gap.SelectedIndex >= 0) editor.SurfaceSetBackgroundGapRadius(gap.SelectedIndex);
        };
        inspector.Children.Add(gap);

        var suggest = new CheckBox { Content = "Suggest from edges", IsChecked = editor.SurfaceBackgroundSuggestions };
        suggest.Checked += (_, _) => editor.SurfaceSetBackgroundSuggestions(true);
        suggest.Unchecked += (_, _) => editor.SurfaceSetBackgroundSuggestions(false);
        inspector.Children.Add(suggest);

        var antialias = new CheckBox { Content = "Preserve antialiasing", IsChecked = editor.SurfaceBackgroundPreserveAntialiasing };
        antialias.Checked += (_, _) => editor.SurfaceSetBackgroundPreserveAntialiasing(true);
        antialias.Unchecked += (_, _) => editor.SurfaceSetBackgroundPreserveAntialiasing(false);
        inspector.Children.Add(antialias);

        var reset = new Button { Content = "Clear marks" };
        reset.Click += (_, _) => editor.SurfaceResetBackgroundMarks();
        inspector.Children.Add(reset);
    }

    private void ToolApplyButtons()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var apply = new Button { Content = "Apply", IsEnabled = editor.SurfaceCanApply };
        toolApplyButton = apply;
        apply.Click += (_, _) => { editor.SurfaceApplyTool(true); inspectorKey = ""; RefreshState(); };
        var cancel = new Button { Content = "Cancel" };
        cancel.Click += (_, _) => { editor.SurfaceApplyTool(false); inspectorKey = ""; RefreshState(); };
        row.Children.Add(apply); row.Children.Add(cancel); inspector.Children.Add(row);
    }
    private static async Task<BitmapImage> BitmapSource(System.Drawing.Bitmap bitmap)
    {
        using var encoded = new MemoryStream(); bitmap.Save(encoded, ImageFormat.Png);
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream)) { writer.WriteBytes(encoded.ToArray()); await writer.StoreAsync(); writer.DetachStream(); }
        stream.Seek(0); var image = new BitmapImage(); await image.SetSourceAsync(stream); return image;
    }
}
