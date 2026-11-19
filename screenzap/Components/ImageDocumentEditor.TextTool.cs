using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SkiaSharp;
using screenzap.Components;
using screenzap.lib;

namespace screenzap
{
    internal sealed class TextAnnotation
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public Point Position { get; set; }
        public string Text { get; set; } = string.Empty;
        public string FontFamily { get; set; } = "Segoe UI";
        public float FontSize { get; set; } = 16f;
        public FontStyle FontStyle { get; set; } = FontStyle.Regular;
        public Color TextColor { get; set; } = Color.Red;
        // OutlineThickness == 0 means no outline
        public float OutlineThickness { get; set; } = 1f;
        public Color OutlineColor { get; set; } = Color.Black;
        public bool Selected { get; set; }
        public bool IsEditing { get; set; }
        public int CaretPosition { get; set; }
        public int? SelectionAnchor { get; set; }

        // Returns (start, end) of the selected character range.
        // start == end means no selection (caret only).
        public (int start, int end) GetSelectionRange()
        {
            if (!SelectionAnchor.HasValue)
                return (CaretPosition, CaretPosition);
            int a = Math.Min(CaretPosition, SelectionAnchor.Value);
            int b = Math.Max(CaretPosition, SelectionAnchor.Value);
            return (a, b);
        }

        public void ClampCaret()
        {
            CaretPosition = Math.Clamp(CaretPosition, 0, Text.Length);
            if (SelectionAnchor.HasValue)
                SelectionAnchor = Math.Clamp(SelectionAnchor.Value, 0, Text.Length);
        }

        public TextAnnotation Clone()
        {
            return new TextAnnotation
            {
                Id = Id,
                Position = Position,
                Text = Text,
                FontFamily = FontFamily,
                FontSize = FontSize,
                FontStyle = FontStyle,
                TextColor = TextColor,
                OutlineThickness = OutlineThickness,
                OutlineColor = OutlineColor,
                Selected = Selected,
                IsEditing = false,
                CaretPosition = CaretPosition,
                SelectionAnchor = null
            };
        }

        public Rectangle GetBounds(Graphics graphics)
        {
            if (string.IsNullOrEmpty(Text))
            {
                return new Rectangle(Position, new Size(100, (int)(FontSize * 1.5f)));
            }

            var size = EmojiTextRenderer.MeasureText(graphics, Text, FontFamily, FontSize, FontStyle);
            return new Rectangle(Position, new Size((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height)));
        }

        internal bool ContentEquals(TextAnnotation other) => Id == other.Id && Position == other.Position && Text == other.Text && FontFamily == other.FontFamily && FontSize == other.FontSize && FontStyle == other.FontStyle && TextColor == other.TextColor && OutlineThickness == other.OutlineThickness && OutlineColor == other.OutlineColor;
        public bool IsValid()
        {
            return !string.IsNullOrWhiteSpace(Text);
        }
    }

    internal static class EmojiTextRenderer
    {
        private const string EmojiFontFamily = "Segoe UI Emoji";
        private readonly struct TextRun
        {
            public string Text { get; }
            public bool UseEmojiFont { get; }

            public TextRun(string text, bool useEmojiFont)
            {
                Text = text;
                UseEmojiFont = useEmojiFont;
            }
        }

        public static SizeF MeasureText(Graphics graphics, string text, string baseFontFamily, float fontSize, FontStyle fontStyle)
        {
            if (string.IsNullOrEmpty(text))
            {
                return new SizeF(0f, Math.Max(1f, fontSize));
            }

            if (TryMeasureWithSkia(text, baseFontFamily, fontSize, fontStyle, out var skiaSize))
            {
                return skiaSize;
            }

            using var fallbackFont = CreateGdiFont(baseFontFamily, fontSize, fontStyle);
            return graphics.MeasureString(text, fallbackFont, PointF.Empty, StringFormat.GenericTypographic);
        }

        public static void DrawText(Graphics graphics, string text, PointF position, Color color, string baseFontFamily, float fontSize, FontStyle fontStyle, float outlineThickness = 0f, Color? outlineColor = null)
        {
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            if (TryDrawWithSkia(graphics, text, position, color, baseFontFamily, fontSize, fontStyle, outlineThickness, outlineColor))
            {
                return;
            }

            DrawTextWithGdiPath(graphics, text, position, color, baseFontFamily, fontSize, fontStyle, outlineThickness, outlineColor);
        }

        private static bool TryMeasureWithSkia(string text, string baseFontFamily, float fontSize, FontStyle fontStyle, out SizeF size)
        {
            try
            {
                using var baseTypeface = CreateSkTypeface(baseFontFamily, fontStyle);
                using var emojiTypeface = CreateSkTypeface(EmojiFontFamily, FontStyle.Regular);
                if (baseTypeface == null && emojiTypeface == null)
                {
                    size = SizeF.Empty;
                    return false;
                }

                float maxWidth = 0f;
                float totalHeight = 0f;
                foreach (var line in SplitLines(text))
                {
                    float lineWidth = 0f;
                    float lineHeight = Math.Max(fontSize, 1f);
                    foreach (var run in BuildRuns(line))
                    {
                        using var paint = CreateSkPaint(run.UseEmojiFont ? emojiTypeface ?? baseTypeface! : baseTypeface ?? emojiTypeface!, fontSize, SKColors.White);
                        var metrics = paint.FontMetrics;
                        var runHeight = Math.Max(1f, metrics.Descent - metrics.Ascent + metrics.Leading);
                        lineHeight = Math.Max(lineHeight, runHeight);
                        lineWidth += paint.MeasureText(run.Text);
                    }

                    maxWidth = Math.Max(maxWidth, lineWidth);
                    totalHeight += lineHeight;
                }

                size = new SizeF((float)Math.Ceiling(maxWidth), (float)Math.Ceiling(totalHeight));
                return true;
            }
            catch
            {
                size = SizeF.Empty;
                return false;
            }
        }

        private static bool TryDrawWithSkia(Graphics graphics, string text, PointF position, Color color, string baseFontFamily, float fontSize, FontStyle fontStyle, float outlineThickness, Color? outlineColor)
        {
            try
            {
                using var baseTypeface = CreateSkTypeface(baseFontFamily, fontStyle);
                using var emojiTypeface = CreateSkTypeface(EmojiFontFamily, FontStyle.Regular);
                if (baseTypeface == null && emojiTypeface == null)
                {
                    return false;
                }

                if (!TryMeasureWithSkia(text, baseFontFamily, fontSize, fontStyle, out var measuredSize))
                {
                    return false;
                }

                int padding = Math.Max(1, (int)Math.Ceiling(outlineThickness) + 2);
                int width = Math.Max(1, (int)Math.Ceiling(measuredSize.Width) + padding * 2);
                int height = Math.Max(1, (int)Math.Ceiling(measuredSize.Height) + padding * 2);
                using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
                using (var canvas = new SKCanvas(bitmap))
                {
                    canvas.Clear(SKColors.Transparent);
                    float y = padding;
                    var fillColor = new SKColor(color.R, color.G, color.B, color.A);
                    var strokeColor = outlineColor.HasValue ? new SKColor(outlineColor.Value.R, outlineColor.Value.G, outlineColor.Value.B, outlineColor.Value.A) : fillColor;
                    foreach (var line in SplitLines(text))
                    {
                        float x = padding;
                        float lineHeight = Math.Max(fontSize, 1f);
                        float baseline = y + fontSize;
                        foreach (var run in BuildRuns(line))
                        {
                            var typeface = run.UseEmojiFont ? emojiTypeface ?? baseTypeface! : baseTypeface ?? emojiTypeface!;
                            using var fillPaint = CreateSkPaint(typeface, fontSize, fillColor);
                            var metrics = fillPaint.FontMetrics;
                            var runHeight = Math.Max(1f, metrics.Descent - metrics.Ascent + metrics.Leading);
                            lineHeight = Math.Max(lineHeight, runHeight);
                            baseline = y - metrics.Ascent;
                            if (outlineThickness > 0f && !run.UseEmojiFont)
                            {
                                using var strokePaint = CreateSkStrokePaint(typeface, fontSize, strokeColor, outlineThickness * 2f);
                                canvas.DrawText(run.Text, x, baseline, strokePaint);
                                if (fontStyle.HasFlag(FontStyle.Underline))
                                {
                                    float underlineY = baseline + Math.Max(1f, fontSize * 0.08f);
                                    canvas.DrawLine(x, underlineY, x + fillPaint.MeasureText(run.Text), underlineY, strokePaint);
                                }
                            }

                            canvas.DrawText(run.Text, x, baseline, fillPaint);
                            if (fontStyle.HasFlag(FontStyle.Underline) && !run.UseEmojiFont)
                            {
                                float underlineY = baseline + Math.Max(1f, fontSize * 0.08f);
                                canvas.DrawLine(x, underlineY, x + fillPaint.MeasureText(run.Text), underlineY, fillPaint);
                            }

                            x += fillPaint.MeasureText(run.Text);
                        }

                        y += lineHeight;
                    }
                }

                using var output = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                var lockRect = new Rectangle(0, 0, width, height);
                var bitmapData = output.LockBits(lockRect, System.Drawing.Imaging.ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                try
                {
                    var bytes = new byte[bitmap.ByteCount];
                    Marshal.Copy(bitmap.GetPixels(), bytes, 0, bytes.Length);
                    Marshal.Copy(bytes, 0, bitmapData.Scan0, bytes.Length);
                }
                finally
                {
                    output.UnlockBits(bitmapData);
                }

                graphics.DrawImage(output, position.X - padding, position.Y - padding, width, height);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static IEnumerable<string> SplitLines(string text)
        {
            var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            return normalized.Split('\n');
        }

        private static IEnumerable<TextRun> BuildRuns(string line)
        {
            if (string.IsNullOrEmpty(line))
            {
                yield break;
            }

            var current = new StringBuilder();
            bool? currentEmoji = null;
            foreach (var element in EnumerateTextElements(line))
            {
                bool isEmoji = IsEmojiTextElement(element);
                if (currentEmoji.HasValue && currentEmoji.Value != isEmoji)
                {
                    yield return new TextRun(current.ToString(), currentEmoji.Value);
                    current.Clear();
                }

                current.Append(element);
                currentEmoji = isEmoji;
            }

            if (current.Length > 0 && currentEmoji.HasValue)
            {
                yield return new TextRun(current.ToString(), currentEmoji.Value);
            }
        }

        private static IEnumerable<string> EnumerateTextElements(string text)
        {
            var enumerator = StringInfo.GetTextElementEnumerator(text);
            while (enumerator.MoveNext())
            {
                if (enumerator.GetTextElement()is string element)
                {
                    yield return element;
                }
            }
        }

        internal static bool IsEmojiTextElement(string textElement)
        {
            if (string.IsNullOrEmpty(textElement))
            {
                return false;
            }

            foreach (var rune in textElement.EnumerateRunes())
            {
                if (rune.Value == 0xFE0F || rune.Value == 0x200D || rune.Value == 0x20E3)
                {
                    return true;
                }

                if ((rune.Value >= 0x1F000 && rune.Value <= 0x1FAFF) || (rune.Value >= 0x2600 && rune.Value <= 0x27BF) || rune.Value is 0x00A9 or 0x00AE or 0x203C or 0x2049 or 0x2122 or 0x2139 or 0x24C2 or 0x2B50 or 0x2B55 or 0x3030 or 0x303D or 0x3297 or 0x3299 || (rune.Value >= 0x2194 && rune.Value <= 0x2199) || (rune.Value >= 0x21A9 && rune.Value <= 0x21AA) || (rune.Value >= 0x231A && rune.Value <= 0x231B) || rune.Value is 0x2328 or 0x23CF or 0x23F0 or 0x23F3 || (rune.Value >= 0x23E9 && rune.Value <= 0x23FA) || rune.Value is 0x25AA or 0x25AB or 0x25B6 or 0x25C0 || (rune.Value >= 0x25FB && rune.Value <= 0x25FE) || (rune.Value >= 0x2934 && rune.Value <= 0x2935) || (rune.Value >= 0x2B05 && rune.Value <= 0x2B07) || (rune.Value >= 0x2B1B && rune.Value <= 0x2B1C))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool FontNameContains(string familyName, params string[] tokens)
        {
            return tokens.Any(token => familyName.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static string StripVariantSuffixes(string familyName)
        {
            if (string.IsNullOrWhiteSpace(familyName))
            {
                return SystemFonts.DefaultFont.FontFamily.Name;
            }

            string result = familyName.Trim();
            string[] suffixes =
            {
                " Extra Black",
                " ExtraBlack",
                " Ultra Black",
                " UltraBlack",
                " Black",
                " Heavy",
                " Fat",
                " Extra Bold",
                " ExtraBold",
                " Ultra Bold",
                " UltraBold",
                " Semi Bold",
                " SemiBold",
                " Demi Bold",
                " DemiBold",
                " Extra Light",
                " ExtraLight",
                " Ultra Light",
                " UltraLight",
                " Semi Light",
                " SemiLight",
                " Demi Light",
                " DemiLight",
                " Thin",
                " Hairline",
                " Light",
                " Medium",
                " Regular",
                " Normal",
                " Book",
                " Text",
                " Roman",
                " Italic",
                " Oblique",
                " Slanted"
            };
            bool removed;
            do
            {
                removed = false;
                foreach (var suffix in suffixes.OrderByDescending(s => s.Length))
                {
                    if (result.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        var trimmed = result.Substring(0, result.Length - suffix.Length).TrimEnd();
                        if (!string.IsNullOrWhiteSpace(trimmed))
                        {
                            result = trimmed;
                            removed = true;
                            break;
                        }
                    }
                }
            }
            while (removed);
            return result;
        }

        private static int DetermineRequestedFontWeight(string familyName, FontStyle style)
        {
            int weight = 400;
            if (FontNameContains(familyName, "Extra Black", "ExtraBlack", "Ultra Black", "UltraBlack", "Fat"))
            {
                weight = 950;
            }
            else if (FontNameContains(familyName, "Black", "Heavy"))
            {
                weight = 900;
            }
            else if (FontNameContains(familyName, "Extra Bold", "ExtraBold", "Ultra Bold", "UltraBold"))
            {
                weight = 800;
            }
            else if (FontNameContains(familyName, "Semi Bold", "SemiBold", "Demi Bold", "DemiBold"))
            {
                weight = 600;
            }
            else if (FontNameContains(familyName, "Medium"))
            {
                weight = 500;
            }
            else if (FontNameContains(familyName, "Extra Light", "ExtraLight", "Ultra Light", "UltraLight"))
            {
                weight = 200;
            }
            else if (FontNameContains(familyName, "Thin", "Hairline"))
            {
                weight = 100;
            }
            else if (FontNameContains(familyName, "Light", "Semi Light", "SemiLight", "Demi Light", "DemiLight"))
            {
                weight = 300;
            }

            if (style.HasFlag(FontStyle.Bold) && weight < 700)
            {
                weight = 700;
            }

            return weight;
        }

        private static SKFontStyleSlant DetermineRequestedFontSlant(string familyName, FontStyle style)
        {
            if (style.HasFlag(FontStyle.Italic) || FontNameContains(familyName, "Italic", "Oblique", "Slanted"))
            {
                return SKFontStyleSlant.Italic;
            }

            return SKFontStyleSlant.Upright;
        }

        private static SKTypeface? CreateSkTypeface(string familyName, FontStyle style)
        {
            string normalizedFamilyName = string.IsNullOrWhiteSpace(familyName) ? SystemFonts.DefaultFont.FontFamily.Name : familyName.Trim();
            string baseFamilyName = StripVariantSuffixes(normalizedFamilyName);
            var weight = (SKFontStyleWeight)DetermineRequestedFontWeight(normalizedFamilyName, style);
            var slant = DetermineRequestedFontSlant(normalizedFamilyName, style);
            var fontStyle = new SKFontStyle(weight, SKFontStyleWidth.Normal, slant);
            return SKTypeface.FromFamilyName(normalizedFamilyName, fontStyle) ?? SKTypeface.FromFamilyName(normalizedFamilyName) ?? (!string.Equals(baseFamilyName, normalizedFamilyName, StringComparison.OrdinalIgnoreCase) ? SKTypeface.FromFamilyName(baseFamilyName, fontStyle) ?? SKTypeface.FromFamilyName(baseFamilyName) : null);
        }

        private static SKPaint CreateSkPaint(SKTypeface typeface, float fontSize, SKColor color)
        {
            return new SKPaint
            {
                Typeface = typeface,
                TextSize = fontSize,
                Color = color,
                IsAntialias = true,
                LcdRenderText = true,
                SubpixelText = true,
                Style = SKPaintStyle.Fill,
                IsStroke = false
            };
        }

        private static SKPaint CreateSkStrokePaint(SKTypeface typeface, float fontSize, SKColor color, float strokeWidth)
        {
            return new SKPaint
            {
                Typeface = typeface,
                TextSize = fontSize,
                Color = color,
                IsAntialias = true,
                LcdRenderText = true,
                SubpixelText = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = Math.Max(1f, strokeWidth),
                StrokeJoin = SKStrokeJoin.Round,
                StrokeCap = SKStrokeCap.Round,
                IsStroke = true
            };
        }

        private static void DrawTextWithGdiPath(Graphics graphics, string text, PointF position, Color fillColor, string familyName, float fontSize, FontStyle fontStyle, float outlineThickness, Color? outlineColor)
        {
            using var fallbackFont = CreateGdiFont(familyName, fontSize, fontStyle);
            if (outlineThickness <= 0f)
            {
                using var brush = new SolidBrush(fillColor);
                graphics.DrawString(text, fallbackFont, brush, position, StringFormat.GenericTypographic);
                return;
            }

            try
            {
                using var path = new GraphicsPath();
                path.AddString(text, fallbackFont.FontFamily, (int)fallbackFont.Style, fallbackFont.Size, position, StringFormat.GenericTypographic);
                using var outlinePen = new Pen(outlineColor ?? Color.Black, Math.Max(1f, outlineThickness * 2f))
                {
                    LineJoin = LineJoin.Round
                };
                using var fillBrush = new SolidBrush(fillColor);
                graphics.DrawPath(outlinePen, path);
                graphics.FillPath(fillBrush, path);
            }
            catch
            {
                using var outlineBrush = new SolidBrush(outlineColor ?? Color.Black);
                int radius = Math.Max(1, (int)Math.Ceiling(outlineThickness));
                for (int dx = -radius; dx <= radius; dx++)
                {
                    for (int dy = -radius; dy <= radius; dy++)
                    {
                        if (dx == 0 && dy == 0)
                        {
                            continue;
                        }

                        if ((dx * dx) + (dy * dy) > radius * radius)
                        {
                            continue;
                        }

                        graphics.DrawString(text, fallbackFont, outlineBrush, new PointF(position.X + dx, position.Y + dy), StringFormat.GenericTypographic);
                    }
                }

                using var fillBrush = new SolidBrush(fillColor);
                graphics.DrawString(text, fallbackFont, fillBrush, position, StringFormat.GenericTypographic);
            }
        }

        private static Font CreateGdiFont(string familyName, float fontSize, FontStyle requestedStyle)
        {
            static Font? TryCreate(string candidateFamily, float size, FontStyle style)
            {
                try
                {
                    var family = new FontFamily(candidateFamily);
                    var resolvedStyle = family.IsStyleAvailable(style) ? style : family.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : FontStyle.Bold;
                    return new Font(family, size, resolvedStyle, GraphicsUnit.Pixel);
                }
                catch
                {
                    return null;
                }
            }

            var exactFont = TryCreate(familyName, fontSize, requestedStyle);
            if (exactFont != null)
            {
                return exactFont;
            }

            string baseFamily = StripVariantSuffixes(familyName);
            var fallbackFont = TryCreate(baseFamily, fontSize, requestedStyle);
            if (fallbackFont != null)
            {
                return fallbackFont;
            }

            return new Font(SystemFonts.DefaultFont.FontFamily, fontSize, FontStyle.Regular, GraphicsUnit.Pixel);
        }
    }

    public partial class ImageDocumentEditor
    {
        private string[] availableFontChoices = Array.Empty<string>();
        private void EnsureFontChoicesLoaded()
        {
            if (fontVariantMap != null)
                return;
            fontVariantMap = BuildFontVariantMap();
            var baseNames = new HashSet<string>(fontVariantMap.Keys, StringComparer.OrdinalIgnoreCase);
            using var fonts = new InstalledFontCollection();
            availableFontChoices = fonts.Families.Select(f => f.Name).Where(name => baseNames.Contains(name) || !IsVariantOfAnotherFont(name, baseNames)).ToArray();
        }

        private void RecallTextStyle(TextAnnotation annotation)
        {
            ResolveTextFont(annotation.FontFamily, out var family, out var variant, out _);
            textToolFontFamily = family;
            textToolFontVariant = variant;
            textToolFontSize = annotation.FontSize;
            textToolFontStyle = annotation.FontStyle;
            textToolColor = annotation.TextColor;
            textToolOutlineThickness = annotation.OutlineThickness;
            textToolOutlineColor = annotation.OutlineColor;
        }

        private readonly List<TextAnnotation> textAnnotations = new List<TextAnnotation>();
        // isTextToolActive lives on ImageDocumentEditor.Tool.cs as a computed accessor.
        private TextAnnotation? activeTextAnnotation;
        // Same model as shapes (see selectedShapes): each text's Selected flag is the only
        // record of selection, and these are derived views. An empty text box discarded at the
        // end of its edit session used to stay in a separate selection list, invisible but
        // "selected", holding the inspector open and eating the next Escape.
        private List<TextAnnotation> selectedTexts => textAnnotations.Where(t => t.Selected).ToList();
        private TextAnnotation? primaryText;
        private TextAnnotation? selectedTextAnnotation => primaryText is { Selected: true } primary && textAnnotations.Contains(primary) ? primary : textAnnotations.LastOrDefault(t => t.Selected);
        private TextAnnotation? hoveredTextAnnotation;
        private Point textDragOriginPixel;
        private bool isTextAnnotationDragging;
        private List<TextAnnotation>? textAnnotationSnapshotBeforeEdit;
        private bool textAnnotationChangedDuringDrag;
        // The edit session that focus moving to the inspector suspended, so the next canvas click
        // resumes typing instead of starting a new box. It belongs to that session and dies with
        // it. It used to be a bare flag set on ANY focus loss while a text was merely selected
        // and never cleared, after which every empty-canvas click was swallowed as a "resume"
        // that did nothing: the text could not be deselected and no marquee could be drawn.
        private TextAnnotation? suspendedTextEdit;
        private bool HasSuspendedTextEdit => isTextToolActive && suspendedTextEdit != null && ReferenceEquals(suspendedTextEdit, activeTextAnnotation) && textAnnotations.Contains(suspendedTextEdit);
        // Text tool settings — initialised from persisted settings in InitializeTextToolbar
        private string textToolFontFamily = Properties.Settings.Default.textToolFontFamily;
        private string? textToolFontVariant = string.IsNullOrEmpty(Properties.Settings.Default.textToolFontVariant) ? null : Properties.Settings.Default.textToolFontVariant;
        private float textToolFontSize = Properties.Settings.Default.textToolFontSize;
        private FontStyle textToolFontStyle = (FontStyle)Properties.Settings.Default.textToolFontStyle;
        private Color textToolColor = Color.FromArgb(Properties.Settings.Default.textToolColorArgb);
        private float textToolOutlineThickness = Properties.Settings.Default.textToolOutlineThickness;
        private Color textToolOutlineColor = Color.FromArgb(Properties.Settings.Default.textToolOutlineColorArgb);
        // Font variant mapping: base name -> list of (display name, full font name)
        private Dictionary<string, List<(string DisplayName, string FullName)>>? fontVariantMap;
        internal bool FontChoicesLoadedForDiagnostics => fontVariantMap != null;

        internal void LoadFontChoicesForDiagnostics() => EnsureFontChoicesLoaded();
        private List<TextAnnotation> CloneTextAnnotations()
        {
            return textAnnotations.Select(t => t.Clone()).ToList();
        }

        private void SelectTextAnnotation(TextAnnotation? target, bool add = false)
        {
            if (target != null)
            {
                RecallTextStyle(target);
                DeselectImageLayerIfAny();
            }

            if (add)
            {
                if (target == null)
                {
                    return;
                }

                target.Selected = !target.Selected;
                if (target.Selected)
                {
                    primaryText = target;
                }
            }
            else
            {
                foreach (var annotation in textAnnotations)
                {
                    annotation.Selected = ReferenceEquals(annotation, target);
                }

                primaryText = target;
            }

            foreach (var annotation in textAnnotations)
            {
                if (!annotation.Selected)
                {
                    annotation.IsEditing = false;
                }
            }

            viewport?.Invalidate();
        }

        private void ResolveTextFont(string fontFamily, out string baseFamily, out string? variantFullName, out string? variantDisplayName)
        {
            baseFamily = fontFamily;
            variantFullName = null;
            variantDisplayName = null;
            if (string.IsNullOrWhiteSpace(fontFamily) || fontVariantMap == null)
            {
                return;
            }

            foreach (var kvp in fontVariantMap)
            {
                var match = kvp.Value.Find(v => v.FullName.Equals(fontFamily, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrEmpty(match.FullName))
                {
                    baseFamily = kvp.Key;
                    variantFullName = match.FullName;
                    variantDisplayName = match.DisplayName;
                    return;
                }
            }
        }

        private void ToggleTextTool()
        {
            if (!HasEditableImage)
            {
                return;
            }

            // SetActiveTool tears down whichever tool was engaged (and finalizes the edit when
            // this toggles the text tool off), so this is a single transition.
            SetActiveTool(isTextToolActive ? ActiveTool.None : ActiveTool.Text);
        }

        private void CancelTextEditing()
        {
            if (activeTextAnnotation != null)
            {
                if (!activeTextAnnotation.IsValid())
                {
                    textAnnotations.Remove(activeTextAnnotation);
                }

                activeTextAnnotation.IsEditing = false;
            }

            activeTextAnnotation = null;
            suspendedTextEdit = null;
            isTextAnnotationDragging = false;
            textAnnotationSnapshotBeforeEdit = null;
            textAnnotationChangedDuringDrag = false;
            viewport?.Invalidate();
        }

        private void FinalizeActiveTextAnnotation()
        {
            if (activeTextAnnotation != null)
            {
                activeTextAnnotation.IsEditing = false;
                if (!activeTextAnnotation.IsValid())
                {
                    textAnnotations.Remove(activeTextAnnotation);
                }
                else
                {
                    CommitTextAnnotationUndo();
                }
            }

            activeTextAnnotation = null;
            suspendedTextEdit = null;
            viewport?.Invalidate();
        }

        private void DrawTextAnnotations(Graphics graphics, AnnotationSurface surface)
        {
            if (textAnnotations.Count == 0)
            {
                return;
            }

            float scale = surface == AnnotationSurface.Screen ? (float)ZoomLevel : 1f;
            var previousTextRenderingHint = graphics.TextRenderingHint;
            var previousSmoothingMode = graphics.SmoothingMode;
            graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            try
            {
                foreach (var annotation in textAnnotations)
                {
                    DrawTextAnnotation(graphics, annotation, surface, scale);
                    if (surface == AnnotationSurface.Screen)
                    {
                        // Draw hover hitbox for non-selected annotations
                        if (annotation == hoveredTextAnnotation && !annotation.Selected)
                        {
                            DrawTextAnnotationHoverHitbox(graphics, annotation);
                        }

                        if (annotation.Selected)
                        {
                            DrawTextAnnotationHandles(graphics, annotation);
                        }
                    }
                }
            }
            finally
            {
                graphics.TextRenderingHint = previousTextRenderingHint;
                graphics.SmoothingMode = previousSmoothingMode;
            }
        }

        // Measure the width of text[0..charIndex] on a single line.
        private SizeF MeasureTextPrefix(Graphics graphics, string text, int charIndex, string fontFamily, float fontSize, FontStyle fontStyle)
        {
            if (charIndex <= 0)
                return SizeF.Empty;
            var prefix = text.Substring(0, charIndex);
            return EmojiTextRenderer.MeasureText(graphics, prefix, fontFamily, fontSize, fontStyle);
        }

        // For a flat (single-line) caret position, return (lineIndex, column) and the
        // pixel (x, lineTop) offset from the annotation origin.
        private (float x, float y, float lineH) CaretPixelOffset(Graphics graphics, string text, int caretPos, string fontFamily, float fontSize, FontStyle fontStyle)
        {
            // Normalize line endings
            var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            int lineStart = 0;
            float lineTop = 0f;
            string[] lines = normalized.Split('\n');
            for (int li = 0; li < lines.Length; li++)
            {
                string line = lines[li];
                int lineEnd = lineStart + line.Length;
                bool lastLine = li == lines.Length - 1;
                // caretPos is inside this line or at its end
                if (caretPos <= lineEnd || lastLine)
                {
                    int col = Math.Min(caretPos - lineStart, line.Length);
                    col = Math.Max(col, 0);
                    float x = MeasureTextPrefix(graphics, line, col, fontFamily, fontSize, fontStyle).Width;
                    float lineH = Math.Max(fontSize, 1f);
                    if (line.Length > 0)
                    {
                        var lsz = EmojiTextRenderer.MeasureText(graphics, line, fontFamily, fontSize, fontStyle);
                        lineH = Math.Max(lineH, lsz.Height);
                    }
                    else
                    {
                        var refSz = EmojiTextRenderer.MeasureText(graphics, "M", fontFamily, fontSize, fontStyle);
                        lineH = Math.Max(lineH, refSz.Height);
                    }

                    return (x, lineTop, lineH);
                }

                // advance past this line + newline character
                lineStart = lineEnd + 1;
                var sz = EmojiTextRenderer.MeasureText(graphics, line.Length > 0 ? line : "M", fontFamily, fontSize, fontStyle);
                lineTop += Math.Max(fontSize, sz.Height);
            }

            return (0f, lineTop, fontSize);
        }

        private void DrawTextAnnotation(Graphics graphics, TextAnnotation annotation, AnnotationSurface surface, float scale)
        {
            var text = annotation.Text;
            bool isEmpty = string.IsNullOrEmpty(text);
            if (isEmpty && !annotation.IsEditing)
                return;
            float fontSize = surface == AnnotationSurface.Screen ? annotation.FontSize * scale : annotation.FontSize;
            PointF position = surface == AnnotationSurface.Screen ? ImageToViewportF(annotation.Position) : new PointF(annotation.Position.X, annotation.Position.Y);
            // ── draw text with outline ────────────────────────────────────────
            if (!isEmpty)
            {
                float outlineThickness = surface == AnnotationSurface.Screen ? annotation.OutlineThickness * scale : annotation.OutlineThickness;
                EmojiTextRenderer.DrawText(graphics, text, position, annotation.TextColor, annotation.FontFamily, fontSize, annotation.FontStyle, outlineThickness, annotation.OutlineColor);
            }

            // ── caret + selection (screen only, editing mode) ─────────────────
            if (annotation.IsEditing && surface == AnnotationSurface.Screen)
            {
                annotation.ClampCaret();
                var(selStart, selEnd) = annotation.GetSelectionRange();
                // Draw selection highlight
                if (selStart < selEnd)
                {
                    DrawTextSelectionHighlight(graphics, annotation, position, fontSize, selStart, selEnd);
                }

                // Draw caret
                var(cx, cy, ch) = CaretPixelOffset(graphics, annotation.Text, annotation.CaretPosition, annotation.FontFamily, fontSize, annotation.FontStyle);
                using var caretPen = new Pen(annotation.TextColor, 2f);
                graphics.DrawLine(caretPen, position.X + cx, position.Y + cy, position.X + cx, position.Y + cy + ch);
            }
            else if (annotation.IsEditing && isEmpty)
            {
                // brand-new annotation with no text yet – draw a placeholder bar
                float lineH = Math.Max(fontSize, 4f);
                using var caretPen = new Pen(annotation.TextColor, 2f);
                graphics.DrawLine(caretPen, position.X, position.Y, position.X, position.Y + lineH);
            }
        }

        private void DrawTextSelectionHighlight(Graphics graphics, TextAnnotation annotation, PointF origin, float fontSize, int selStart, int selEnd)
        {
            // Handle multi-line selections by iterating line by line
            var normalized = annotation.Text.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = normalized.Split('\n');
            int lineCharStart = 0;
            float lineTop = 0f;
            using var hlBrush = new SolidBrush(Color.FromArgb(120, 51, 153, 255));
            foreach (var line in lines)
            {
                int lineEnd = lineCharStart + line.Length;
                int overlapStart = Math.Max(selStart, lineCharStart);
                int overlapEnd = Math.Min(selEnd, lineEnd);
                if (overlapStart < overlapEnd)
                {
                    float x0 = MeasureTextPrefix(graphics, line, overlapStart - lineCharStart, annotation.FontFamily, fontSize, annotation.FontStyle).Width;
                    float x1 = MeasureTextPrefix(graphics, line, overlapEnd - lineCharStart, annotation.FontFamily, fontSize, annotation.FontStyle).Width;
                    float lineH = line.Length > 0 ? EmojiTextRenderer.MeasureText(graphics, line, annotation.FontFamily, fontSize, annotation.FontStyle).Height : EmojiTextRenderer.MeasureText(graphics, "M", annotation.FontFamily, fontSize, annotation.FontStyle).Height;
                    lineH = Math.Max(lineH, fontSize);
                    graphics.FillRectangle(hlBrush, origin.X + x0, origin.Y + lineTop, Math.Max(1f, x1 - x0), lineH);
                }

                // advance: +1 for the \n character
                float advanceH = line.Length > 0 ? EmojiTextRenderer.MeasureText(graphics, line, annotation.FontFamily, fontSize, annotation.FontStyle).Height : EmojiTextRenderer.MeasureText(graphics, "M", annotation.FontFamily, fontSize, annotation.FontStyle).Height;
                lineTop += Math.Max(fontSize, advanceH);
                lineCharStart = lineEnd + 1;
                if (lineCharStart > selEnd)
                    break;
            }
        }

        private static Color GetContrastColor(Color color)
        {
            double luminance = (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255;
            return luminance > 0.5 ? Color.Black : Color.White;
        }

        private void DrawTextAnnotationHandles(Graphics graphics, TextAnnotation annotation)
        {
            using var tempBitmap = new Bitmap(1, 1);
            using var tempGraphics = Graphics.FromImage(tempBitmap);
            var bounds = annotation.GetBounds(tempGraphics);
            bounds.Inflate(3, 2);
            var screenBounds = ImageToViewport(bounds);
            if (annotation.IsEditing)
            {
                using var glowBrush = new SolidBrush(Color.FromArgb(22, 255, 191, 0));
                graphics.FillRectangle(glowBrush, screenBounds);
                using var outerPen = new Pen(Color.FromArgb(230, 255, 170, 0), 2f);
                outerPen.DashStyle = DashStyle.Solid;
                graphics.DrawRectangle(outerPen, screenBounds);
                var inner = Rectangle.Inflate(screenBounds, -2, -2);
                if (inner.Width > 0 && inner.Height > 0)
                {
                    using var innerPen = new Pen(Color.FromArgb(180, 255, 248, 220), 1f);
                    graphics.DrawRectangle(innerPen, inner);
                }
            }
            else
            {
                using var fillBrush = new SolidBrush(Color.FromArgb(18, Color.Cyan));
                graphics.FillRectangle(fillBrush, screenBounds);
                using var pen = new Pen(Color.Cyan, 1.2f);
                pen.DashStyle = DashStyle.Dash;
                graphics.DrawRectangle(pen, screenBounds);
            }

            const int handleSize = 7;
            int half = handleSize / 2;
            var handleRect = new Rectangle(screenBounds.X - half, screenBounds.Y - half, handleSize, handleSize);
            using var handleBrush = new SolidBrush(annotation.IsEditing ? Color.Gold : Color.White);
            using var handlePen = new Pen(annotation.IsEditing ? Color.DarkOrange : Color.Black, 1f);
            graphics.FillRectangle(handleBrush, handleRect);
            graphics.DrawRectangle(handlePen, handleRect);
        }

        private void DrawTextAnnotationHoverHitbox(Graphics graphics, TextAnnotation annotation)
        {
            using var tempBitmap = new Bitmap(1, 1);
            using var tempGraphics = Graphics.FromImage(tempBitmap);
            var bounds = annotation.GetBounds(tempGraphics);
            // Add padding to make the hitbox more visible and easier to click
            const int padding = 4;
            bounds.Inflate(padding, padding);
            var screenBounds = ImageToViewport(bounds);
            using var fillBrush = new SolidBrush(Color.FromArgb(30, Color.Cyan));
            graphics.FillRectangle(fillBrush, screenBounds);
            using var pen = new Pen(Color.FromArgb(128, Color.Cyan), 1f);
            pen.DashStyle = DashStyle.Dot;
            graphics.DrawRectangle(pen, screenBounds);
        }

        private TextAnnotation? HitTestTextAnnotation(Point pixelPoint, Point formPoint)
        {
            using var tempBitmap = new Bitmap(1, 1);
            using var tempGraphics = Graphics.FromImage(tempBitmap);
            for (int i = textAnnotations.Count - 1; i >= 0; i--)
            {
                var annotation = textAnnotations[i];
                var bounds = annotation.GetBounds(tempGraphics);
                var screenBounds = ImageToViewport(bounds);
                if (screenBounds.Contains(formPoint))
                {
                    return annotation;
                }
            }

            return null;
        }

        private bool HandleTextToolMouseDown(Point pixelPoint, Point formPoint)
        {
            if (!HasEditableImage)
            {
                return false;
            }

            // While a drawing tool is armed the annotation handler owns the gesture:
            // drag draws, click selects (ResolveArmedToolClick picks texts up there).
            if (activeDrawingTool != DrawingTool.None)
            {
                return false;
            }

            bool resumingFromToolbarInput = HasSuspendedTextEdit;
            // Check if clicking on existing text annotation (works even when tool isn't active)
            var hit = HitTestTextAnnotation(pixelPoint, formPoint);
            if (hit != null)
            {
                bool addToSelection = IsMultiSelectModifierDown;
                // Finalize previous annotation if different
                if (activeTextAnnotation != null && activeTextAnnotation != hit)
                {
                    FinalizeActiveTextAnnotation();
                }

                // Move-tool model: clicking on existing text in default mode just SELECTS it.
                // The text tool only auto-activates when the user explicitly entered text mode
                // (toolbar / shortcut). Double-click promotes to edit and engages the tool.
                if (!isTextToolActive)
                {
                    if (addToSelection)
                    {
                        SelectTextAnnotation(hit, add: true);
                    }
                    else if (!selectedTexts.Contains(hit))
                    {
                        // Plain click replaces the WHOLE selection, shapes included (see
                        // the mirror-image comment in HandleAnnotationMouseDown).
                        if (selectedShapes.Count > 0)
                        {
                            SelectAnnotation(null);
                        }

                        SelectTextAnnotation(hit, add: false);
                    }

                    // else: plain click on already-selected text — preserve the multi-
                    // selection so a group drag works without collapsing.
                    // Don't arm a drag for shift-deselect (toggling off).
                    if (selectedTexts.Contains(hit))
                    {
                        textDragOriginPixel = pixelPoint;
                        isTextAnnotationDragging = true;
                        textAnnotationChangedDuringDrag = false;
                        textAnnotationSnapshotBeforeEdit = CloneTextAnnotations();
                        // Snapshot shapes too so a multi-drag including shapes commits as
                        // a single combined undo step.
                        if (selectedShapes.Count > 0)
                        {
                            annotationSnapshotBeforeEdit = CloneAnnotations();
                        }
                    }

                    viewport?.Invalidate();
                    return true;
                }

                textAnnotationSnapshotBeforeEdit = CloneTextAnnotations();
                SelectTextAnnotation(hit, add: addToSelection);
                activeTextAnnotation = hit;
                if (resumingFromToolbarInput)
                {
                    ReturnFocusToCanvas(resumeEditing: true);
                    return true;
                }

                // Single click → selection mode only. Enter or double-click to edit.
                if (selectedTexts.Contains(hit))
                {
                    textDragOriginPixel = pixelPoint;
                    isTextAnnotationDragging = true;
                    textAnnotationChangedDuringDrag = false;
                }

                viewport?.Invalidate();
                return true;
            }

            if (resumingFromToolbarInput)
            {
                ReturnFocusToCanvas(resumeEditing: true);
                return true;
            }

            // For creating new text, require tool to be active
            if (!isTextToolActive)
            {
                return false;
            }

            // Finalize previous annotation
            FinalizeActiveTextAnnotation();
            // Create new text annotation — go straight to edit mode
            textAnnotationSnapshotBeforeEdit = CloneTextAnnotations();
            var clampedPoint = ClampPointToImage(pixelPoint);
            var newAnnotation = new TextAnnotation
            {
                Position = clampedPoint,
                FontFamily = GetEffectiveFontFamily(),
                FontSize = textToolFontSize,
                FontStyle = textToolFontStyle,
                TextColor = textToolColor,
                OutlineThickness = textToolOutlineThickness,
                OutlineColor = textToolOutlineColor,
                Text = string.Empty,
                Selected = true,
                IsEditing = true,
                CaretPosition = 0
            };
            textAnnotations.Add(newAnnotation);
            SelectTextAnnotation(newAnnotation);
            activeTextAnnotation = newAnnotation;
            textAnnotationChangedDuringDrag = false;
            viewport?.Invalidate();
            return true;
        }

        private void HandleTextToolDoubleClick(Point pixelPoint, Point formPoint)
        {
            if (!isTextToolActive && !textAnnotations.Any())
            {
                return;
            }

            var hit = HitTestTextAnnotation(pixelPoint, formPoint);
            if (hit == null)
            {
                return;
            }

            // Enter edit mode for the hit annotation
            if (activeTextAnnotation != null && activeTextAnnotation != hit)
            {
                FinalizeActiveTextAnnotation();
            }

            // Engage the text tool implicitly, exactly like the Enter/F2 promotion in
            // HandleTextToolKeyDown. Without it the annotation entered edit mode but every
            // keystroke was routed as a document shortcut (HandleTextToolKeyDown and
            // ProcessCmdKey both gate on isTextToolActive), so the caret blinked in a text
            // box that could not be typed into and the user had to arm the tool by hand.
            if (!isTextToolActive)
            {
                isTextToolActive = true;
            }

            SelectTextAnnotation(hit);
            activeTextAnnotation = hit;
            EnterTextEditMode(hit);
        }

        private bool HandleTextToolMouseMove(Point pixelPoint, Point formPoint, MouseButtons buttons)
        {
            if (!HasEditableImage)
            {
                return false;
            }

            // Handle dragging a selected text annotation (works whether tool is active or not).
            if (buttons == MouseButtons.Left && isTextAnnotationDragging)
            {
                var target = activeTextAnnotation ?? selectedTextAnnotation;
                if (target != null)
                {
                    var delta = pixelPoint.Subtract(textDragOriginPixel);
                    if (delta.X != 0 || delta.Y != 0)
                    {
                        // While text-editing (activeTextAnnotation != null), the user is
                        // dragging a single text annotation that's being authored. Keep the
                        // legacy single-target clamp/move for that case.
                        if (activeTextAnnotation != null)
                        {
                            var newPos = target.Position.Add(delta);
                            target.Position = ClampPointToImage(newPos);
                        }
                        else
                        {
                            // Object-mode drag: translate the WHOLE multi-selection (texts +
                            // shapes) by the clamped delta so shift-selected items move
                            // together.
                            var clampedDelta = ClampMultiSelectionMoveDelta(delta);
                            if (clampedDelta.X != 0 || clampedDelta.Y != 0)
                            {
                                TranslateSelectionBy(clampedDelta);
                                if (selectedShapes.Count > 0)
                                {
                                    annotationChangedDuringDrag = true;
                                }
                            }
                        }

                        textDragOriginPixel = pixelPoint;
                        textAnnotationChangedDuringDrag = true;
                        viewport?.Invalidate();
                    }

                    return true;
                }
            }

            // Show cursor when hovering over text (even when tool isn't active)
            if (buttons == MouseButtons.None && textAnnotations.Count > 0)
            {
                var hit = HitTestTextAnnotation(pixelPoint, formPoint);
                SetHoveredTextAnnotation(hit);
                if (hit != null)
                {
                    SetHoveredAnnotation(null);
                    Cursor = EditorCursor.IBeam;
                    return true;
                }
            }
            else if (buttons == MouseButtons.None)
            {
                SetHoveredTextAnnotation(null);
            }

            // Only set cross cursor when text tool is actively selected
            if (isTextToolActive && buttons == MouseButtons.None)
            {
                Cursor = EditorCursor.Cross;
            }

            return false;
        }

        private void SetHoveredTextAnnotation(TextAnnotation? annotation)
        {
            if (hoveredTextAnnotation != annotation)
            {
                hoveredTextAnnotation = annotation;
                viewport?.Invalidate();
            }
        }

        private bool HandleTextToolMouseUp(MouseButtons button, Point releasePixel)
        {
            if (!HasEditableImage || button != MouseButtons.Left)
            {
                return false;
            }

            if (isTextAnnotationDragging)
            {
                isTextAnnotationDragging = false;
                if (textAnnotationChangedDuringDrag)
                {
                    // If the text tool is active, the move will be committed when the
                    // annotation is finalized (editor exits). Otherwise we're in the
                    // object-mode select/drag flow and the move must be committed now,
                    // since there's no edit session to wrap it up.
                    if (!isTextToolActive && activeTextAnnotation == null)
                    {
                        // Multi-drag that touched shapes too → push one combined undo step.
                        // CommitAnnotationUndo now handles both shape and text snapshots in
                        // a single PushUndoStep so a single Ctrl+Z undoes the whole gesture.
                        if (annotationSnapshotBeforeEdit != null)
                        {
                            CommitAnnotationUndo();
                            annotationChangedDuringDrag = false;
                        }
                        else
                        {
                            CommitTextAnnotationUndo();
                        }
                    }
                }
                else if (!isTextToolActive && activeTextAnnotation == null)
                {
                    // No movement → discard snapshots we took in mouse-down so they can't
                    // leak into a later edit and produce a misleading undo step.
                    textAnnotationSnapshotBeforeEdit = null;
                    annotationSnapshotBeforeEdit = null;
                }

                return true;
            }

            return false;
        }

        // ── caret helpers ─────────────────────────────────────────────────────
        private void EnterTextEditMode(TextAnnotation annotation, bool moveCaretToEnd = true)
        {
            if (textAnnotationSnapshotBeforeEdit == null)
                textAnnotationSnapshotBeforeEdit = CloneTextAnnotations();
            annotation.IsEditing = true;
            if (moveCaretToEnd)
            {
                annotation.CaretPosition = annotation.Text.Length;
            }
            else
            {
                annotation.ClampCaret();
            }

            annotation.SelectionAnchor = null;
            textAnnotationChangedDuringDrag = false;
            viewport?.Invalidate();
        }

        private void ResumeSelectedTextEditing()
        {
            if (!isTextToolActive || selectedTextAnnotation == null)
            {
                return;
            }

            suspendedTextEdit = null;
            RequestCanvasFocus();
            activeTextAnnotation = selectedTextAnnotation;
            EnterTextEditMode(activeTextAnnotation, moveCaretToEnd: false);
        }

        // Returns the caret index at the left edge of grapheme cluster that contains charIndex.
        // We treat text as a flat string and navigate by StringInfo elements so surrogate pairs
        // and combining characters move as one unit.
        private static int PrevGrapheme(string text, int pos)
        {
            if (pos <= 0)
                return 0;
            var info = new System.Globalization.StringInfo(text);
            int len = info.LengthInTextElements;
            // find which element starts at or before pos
            int elem = 0;
            for (int i = 0; i < len; i++)
            {
                int next = elem + System.Globalization.StringInfo.GetNextTextElement(text, elem).Length;
                if (next >= pos)
                    break;
                elem = next;
            }

            return elem;
        }

        private static int NextGrapheme(string text, int pos)
        {
            if (pos >= text.Length)
                return text.Length;
            return pos + System.Globalization.StringInfo.GetNextTextElement(text, pos).Length;
        }

        // Move caret within current line. Returns new position.
        private static int MoveCaretLineStart(string text, int pos)
        {
            int lineStart = pos;
            while (lineStart > 0 && text[lineStart - 1] != '\n')
                lineStart--;
            return lineStart;
        }

        private static int MoveCaretLineEnd(string text, int pos)
        {
            int lineEnd = pos;
            while (lineEnd < text.Length && text[lineEnd] != '\n')
                lineEnd++;
            return lineEnd;
        }

        private void MoveCaret(TextAnnotation ta, int newPos, bool extend)
        {
            newPos = Math.Clamp(newPos, 0, ta.Text.Length);
            if (extend)
            {
                if (!ta.SelectionAnchor.HasValue)
                    ta.SelectionAnchor = ta.CaretPosition;
            }
            else
            {
                ta.SelectionAnchor = null;
            }

            ta.CaretPosition = newPos;
            viewport?.Invalidate();
        }

        // Delete selected text (or nothing if no selection).  Returns true if anything deleted.
        private bool DeleteSelectedText(TextAnnotation ta)
        {
            var(start, end) = ta.GetSelectionRange();
            if (start == end)
                return false;
            ta.Text = ta.Text.Remove(start, end - start);
            ta.CaretPosition = start;
            ta.SelectionAnchor = null;
            textAnnotationChangedDuringDrag = true;
            return true;
        }

        private void InsertTextAtCaret(TextAnnotation ta, string insert)
        {
            // Normalize line endings so caret indices always match the stored text
            var normalized = insert.Replace("\r\n", "\n").Replace('\r', '\n');
            DeleteSelectedText(ta); // delete selection first
            ta.Text = ta.Text.Insert(ta.CaretPosition, normalized);
            ta.CaretPosition += normalized.Length;
            ta.SelectionAnchor = null;
            textAnnotationChangedDuringDrag = true;
            viewport?.Invalidate();
        }

        private bool IsCanvasTextInputContext() => true;
        private void SuspendTextEditingForUiFocus()
        {
            // Only a live edit is suspended. A text that is merely selected has no session to
            // come back to, and focus visiting the inspector must not change what the next
            // canvas click does.
            if (activeTextAnnotation?.IsEditing != true)
            {
                return;
            }

            suspendedTextEdit = activeTextAnnotation;
            CommitTextAnnotationUndo();
            activeTextAnnotation.IsEditing = false;
            activeTextAnnotation.SelectionAnchor = null;
            viewport?.Invalidate();
        }

        // ── selection-mode (object selected, not editing) key handler ─────────
        private bool HandleTextToolKeyDown(KeyEventArgs e)
        {
            // Move-tool model: object-selection key handling (Enter/Delete/Escape on a selected
            // text) still works when the text tool isn't explicitly active. The tool only needs to
            // be active for active text-editing or for creating new annotations.
            bool inObjectSelectionMode = !isTextToolActive && selectedTextAnnotation != null && (activeTextAnnotation == null || !activeTextAnnotation.IsEditing);
            if (!isTextToolActive && !inObjectSelectionMode)
                return false;
            if (!IsCanvasTextInputContext())
            {
                SuspendTextEditingForUiFocus();
                return false;
            }

            // ── object-selection mode (annotation selected but not editing text) ──
            if (activeTextAnnotation == null || !activeTextAnnotation.IsEditing)
            {
                if (selectedTextAnnotation == null)
                    return false;
                // Escape deliberately not handled here: it falls through to the unified
                // ladder in HandleKeyDown (deselect first, exit the tool on the
                // NEXT press — one level per Escape).
                if (e.KeyCode == Keys.Delete)
                {
                    var before = CloneTextAnnotations();
                    textAnnotations.Remove(selectedTextAnnotation);
                    activeTextAnnotation = null;
                    var after = CloneTextAnnotations();
                    PushTextUndoStep(before, after);
                    viewport?.Invalidate();
                    e.Handled = true;
                    return true;
                }

                // Enter → enter text-edit mode. Activates the text tool implicitly so subsequent
                // keystrokes are routed here (Move-mode entry path).
                if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.F2)
                {
                    if (textAnnotationSnapshotBeforeEdit == null)
                        textAnnotationSnapshotBeforeEdit = CloneTextAnnotations();
                    // Hold the target across the tool switch: engaging a tool clears the
                    // selection, and this promotion is about the annotation already picked.
                    var promoted = selectedTextAnnotation;
                    if (!isTextToolActive)
                    {
                        isTextToolActive = true;
                    }

                    SelectTextAnnotation(promoted);
                    activeTextAnnotation = promoted;
                    EnterTextEditMode(activeTextAnnotation);
                    e.Handled = true;
                    return true;
                }

                // Selection mode stays passive; use Enter, F2, or double-click to edit.
                return false;
            }

            // ── text-editing mode ──────────────────────────────────────────────
            var ta = activeTextAnnotation;
            textAnnotationSnapshotBeforeEdit ??= CloneTextAnnotations();
            bool shift = e.Shift;
            bool ctrl = e.Control;
            switch (e.KeyCode)
            {
                // ── exit editing ──────────────────────────────────────────────
                case Keys.Escape:
                case Keys.Enter when !shift:
                {
                    // Escape → discard empty new annotations; Enter → confirm
                    if (e.KeyCode == Keys.Escape && !ta.IsValid())
                    {
                        textAnnotations.Remove(ta);
                        textAnnotationSnapshotBeforeEdit = null;
                    }
                    else
                    {
                        CommitTextAnnotationUndo();
                    }

                    ta.IsEditing = false;
                    ta.SelectionAnchor = null;
                    // Keep annotation selected (object-selection mode)
                    activeTextAnnotation = null;
                    viewport?.Invalidate();
                    e.Handled = true;
                    return true;
                }

                // ── navigation ────────────────────────────────────────────────
                case Keys.Left:
                {
                    int newPos = ctrl ? MovePrevWord(ta.Text, ta.CaretPosition) : (shift || ta.SelectionAnchor == null || ta.CaretPosition == ta.SelectionAnchor.Value) ? PrevGrapheme(ta.Text, ta.CaretPosition) : ta.GetSelectionRange().start;
                    if (!shift && ta.SelectionAnchor.HasValue)
                        newPos = ta.GetSelectionRange().start;
                    MoveCaret(ta, newPos, shift);
                    e.Handled = true;
                    return true;
                }

                case Keys.Right:
                {
                    int newPos = ctrl ? MoveNextWord(ta.Text, ta.CaretPosition) : (shift || ta.SelectionAnchor == null || ta.CaretPosition == ta.SelectionAnchor.Value) ? NextGrapheme(ta.Text, ta.CaretPosition) : ta.GetSelectionRange().end;
                    if (!shift && ta.SelectionAnchor.HasValue)
                        newPos = ta.GetSelectionRange().end;
                    MoveCaret(ta, newPos, shift);
                    e.Handled = true;
                    return true;
                }

                // No vertical caret movement yet, but the text editor still has to CLAIM
                // Up/Down while editing: unhandled they leak past ProcessCmdKey and become
                // either focus navigation or a nudge of the very box being typed into.
                case Keys.Up:
                case Keys.Down:
                    e.Handled = true;
                    return true;
                case Keys.Home:
                    MoveCaret(ta, ctrl ? 0 : MoveCaretLineStart(ta.Text, ta.CaretPosition), shift);
                    e.Handled = true;
                    return true;
                case Keys.End:
                    MoveCaret(ta, ctrl ? ta.Text.Length : MoveCaretLineEnd(ta.Text, ta.CaretPosition), shift);
                    e.Handled = true;
                    return true;
                // ── deletion ──────────────────────────────────────────────────
                case Keys.Back:
                {
                    if (!DeleteSelectedText(ta))
                    {
                        int prev = ctrl ? MovePrevWord(ta.Text, ta.CaretPosition) : PrevGrapheme(ta.Text, ta.CaretPosition);
                        if (prev < ta.CaretPosition)
                        {
                            ta.Text = ta.Text.Remove(prev, ta.CaretPosition - prev);
                            ta.CaretPosition = prev;
                            ta.SelectionAnchor = null;
                            textAnnotationChangedDuringDrag = true;
                        }
                    }

                    viewport?.Invalidate();
                    e.Handled = true;
                    return true;
                }

                case Keys.Delete:
                {
                    if (!DeleteSelectedText(ta))
                    {
                        int next = ctrl ? MoveNextWord(ta.Text, ta.CaretPosition) : NextGrapheme(ta.Text, ta.CaretPosition);
                        if (next > ta.CaretPosition)
                        {
                            ta.Text = ta.Text.Remove(ta.CaretPosition, next - ta.CaretPosition);
                            ta.SelectionAnchor = null;
                            textAnnotationChangedDuringDrag = true;
                        }
                    }

                    viewport?.Invalidate();
                    e.Handled = true;
                    return true;
                }

                // ── clipboard ─────────────────────────────────────────────────
                case Keys.A when ctrl:
                    ta.SelectionAnchor = 0;
                    ta.CaretPosition = ta.Text.Length;
                    viewport?.Invalidate();
                    e.Handled = true;
                    return true;
                case Keys.C when ctrl:
                case Keys.X when ctrl:
                {
                    var(selStart, selEnd) = ta.GetSelectionRange();
                    if (selStart < selEnd)
                    {
                        Clipboard.SetText(ta.Text.Substring(selStart, selEnd - selStart));
                        if (e.KeyCode == Keys.X)
                        {
                            DeleteSelectedText(ta);
                            viewport?.Invalidate();
                        }
                    }

                    e.SuppressKeyPress = true;
                    e.Handled = true;
                    return true;
                }

                case Keys.V when ctrl:
                {
                    if (Clipboard.ContainsText())
                    {
                        var pasted = Clipboard.GetText();
                        if (!string.IsNullOrEmpty(pasted))
                            InsertTextAtCaret(ta, pasted);
                    }

                    e.SuppressKeyPress = true;
                    e.Handled = true;
                    return true;
                }
            }

            return false;
        }

        private static int MovePrevWord(string text, int pos)
        {
            if (pos <= 0)
                return 0;
            int p = pos - 1;
            while (p > 0 && char.IsWhiteSpace(text[p]))
                p--;
            while (p > 0 && !char.IsWhiteSpace(text[p - 1]))
                p--;
            return p;
        }

        private static int MoveNextWord(string text, int pos)
        {
            if (pos >= text.Length)
                return text.Length;
            int p = pos;
            while (p < text.Length && !char.IsWhiteSpace(text[p]))
                p++;
            while (p < text.Length && char.IsWhiteSpace(text[p]))
                p++;
            return p;
        }

        private bool HandleTextToolKeyPress(KeyPressEventArgs e)
        {
            if (!isTextToolActive)
                return false;
            if (!IsCanvasTextInputContext())
            {
                SuspendTextEditingForUiFocus();
                return false;
            }

            if (activeTextAnnotation == null || !activeTextAnnotation.IsEditing)
                return false;
            if (char.IsControl(e.KeyChar) && e.KeyChar != '\r' && e.KeyChar != '\n')
                return false;
            textAnnotationSnapshotBeforeEdit ??= CloneTextAnnotations();
            // Shift+Enter → newline
            if (e.KeyChar == '\r' || e.KeyChar == '\n')
            {
                if (ModifierKeys.HasFlag(Keys.Shift))
                {
                    InsertTextAtCaret(activeTextAnnotation, "\n");
                    e.Handled = true;
                    return true;
                }

                return false; // plain Enter handled in KeyDown
            }

            InsertTextAtCaret(activeTextAnnotation, e.KeyChar.ToString());
            e.Handled = true;
            return true;
        }

        private void CommitTextAnnotationUndo()
        {
            if (textAnnotationSnapshotBeforeEdit == null)
            {
                return;
            }

            var afterState = CloneTextAnnotations();
            if (textAnnotationSnapshotBeforeEdit.Count != afterState.Count || !textAnnotationSnapshotBeforeEdit.Zip(afterState, (before, after) => before.ContentEquals(after)).All(equal => equal))
                PushTextUndoStep(textAnnotationSnapshotBeforeEdit, afterState);
            textAnnotationSnapshotBeforeEdit = null;
        }

        private void PushTextUndoStep(List<TextAnnotation>? before, List<TextAnnotation>? after)
        {
            if (before == null || after == null)
            {
                return;
            }

            undoStack.Push(new TextAnnotationUndoStep(before, after));
            MarkDirtyAndNotify();
        }

        private void ApplyTextAnnotationState(List<TextAnnotation>? source)
        {
            if (source == null)
            {
                return;
            }

            activeTextAnnotation = null;
            suspendedTextEdit = null;
            textAnnotationSnapshotBeforeEdit = null;
            textAnnotations.Clear();
            foreach (var annotation in source)
            {
                textAnnotations.Add(annotation.Clone());
            }
        }

        private void ApplyCropToTextAnnotations(Point cropOrigin, Size newSize)
        {
            if (textAnnotations.Count == 0)
            {
                return;
            }

            var newBounds = new Rectangle(Point.Empty, newSize);
            var updated = new List<TextAnnotation>();
            foreach (var annotation in textAnnotations)
            {
                var clone = annotation.Clone();
                clone.Position = clone.Position.Subtract(cropOrigin);
                // Keep if position is within new bounds
                if (newBounds.Contains(clone.Position))
                {
                    updated.Add(clone);
                }
            }

            textAnnotations.Clear();
            textAnnotations.AddRange(updated);
        }

        private void ReturnFocusToCanvas(bool resumeEditing = false)
        {
            if (!resumeEditing)
                suspendedTextEdit = null;
            RequestCanvasFocus();
            if (resumeEditing)
                ResumeSelectedTextEditing();
        }

        private void SaveTextToolSettings()
        {
            var s = Properties.Settings.Default;
            s.textToolFontFamily = textToolFontFamily;
            s.textToolFontVariant = textToolFontVariant ?? string.Empty;
            s.textToolFontSize = textToolFontSize;
            s.textToolFontStyle = (int)textToolFontStyle;
            s.textToolColorArgb = textToolColor.ToArgb();
            s.textToolOutlineThickness = textToolOutlineThickness;
            s.textToolOutlineColorArgb = textToolOutlineColor.ToArgb();
            s.Save();
        }

        private Dictionary<string, List<(string DisplayName, string FullName)>> BuildFontVariantMap()
        {
            var map = new Dictionary<string, List<(string DisplayName, string FullName)>>(StringComparer.OrdinalIgnoreCase);
            using var installedFonts = new InstalledFontCollection();
            var allFontNames = installedFonts.Families.Select(f => f.Name).ToList();
            // Common weight/style suffixes to detect variants
            string[] variantSuffixes =
            {
                " Thin",
                " Hairline",
                " ExtraLight",
                " Extra Light",
                " UltraLight",
                " Ultra Light",
                " Light",
                " SemiLight",
                " Semi Light",
                " DemiLight",
                " Demi Light",
                " Regular",
                " Normal",
                " Book",
                " Text",
                " Roman",
                " Medium",
                " SemiBold",
                " Semi Bold",
                " DemiBold",
                " Demi Bold",
                " Bold",
                " ExtraBold",
                " Extra Bold",
                " UltraBold",
                " Ultra Bold",
                " Heavy",
                " Black",
                " ExtraBlack",
                " Extra Black",
                " UltraBlack",
                " Ultra Black",
                " Fat",
                " Condensed",
                " Cond",
                " Narrow",
                " Compressed",
                " Extended",
                " Expanded",
                " Wide",
                " Italic",
                " Oblique",
                " Slanted"
            };
            foreach (var fontName in allFontNames)
            {
                // Try to find the base name by removing known suffixes
                string baseName = fontName;
                string variantPart = "";
                foreach (var suffix in variantSuffixes)
                {
                    if (fontName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        var potentialBase = fontName.Substring(0, fontName.Length - suffix.Length);
                        // Check if the base exists as a font or has other variants
                        if (allFontNames.Any(f => f.Equals(potentialBase, StringComparison.OrdinalIgnoreCase)) || allFontNames.Any(f => f.StartsWith(potentialBase + " ", StringComparison.OrdinalIgnoreCase) && f != fontName))
                        {
                            baseName = potentialBase;
                            variantPart = suffix.Trim();
                            break;
                        }
                    }
                }

                if (!map.ContainsKey(baseName))
                {
                    map[baseName] = new List<(string DisplayName, string FullName)>();
                }

                string displayName = string.IsNullOrEmpty(variantPart) ? "Regular" : variantPart;
                map[baseName].Add((displayName, fontName));
            }

            // Sort variants by typical weight order
            var weightOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["Thin"] = 100,
                ["Hairline"] = 100,
                ["ExtraLight"] = 200,
                ["Extra Light"] = 200,
                ["UltraLight"] = 200,
                ["Ultra Light"] = 200,
                ["Light"] = 300,
                ["SemiLight"] = 350,
                ["Semi Light"] = 350,
                ["DemiLight"] = 350,
                ["Demi Light"] = 350,
                ["Regular"] = 400,
                ["Normal"] = 400,
                ["Book"] = 400,
                ["Text"] = 400,
                ["Roman"] = 400,
                ["Medium"] = 500,
                ["SemiBold"] = 600,
                ["Semi Bold"] = 600,
                ["DemiBold"] = 600,
                ["Demi Bold"] = 600,
                ["Bold"] = 700,
                ["ExtraBold"] = 800,
                ["Extra Bold"] = 800,
                ["UltraBold"] = 800,
                ["Ultra Bold"] = 800,
                ["Heavy"] = 800,
                ["Black"] = 900,
                ["ExtraBlack"] = 950,
                ["Extra Black"] = 950,
                ["UltraBlack"] = 950,
                ["Ultra Black"] = 950,
                ["Fat"] = 950
            };
            foreach (var kvp in map)
            {
                kvp.Value.Sort((a, b) =>
                {
                    int orderA = weightOrder.TryGetValue(a.DisplayName, out int wA) ? wA : 400;
                    int orderB = weightOrder.TryGetValue(b.DisplayName, out int wB) ? wB : 400;
                    return orderA.CompareTo(orderB);
                });
            }

            return map;
        }

        private bool IsVariantOfAnotherFont(string fontName, HashSet<string> baseNames)
        {
            // Check if this font name starts with any base name followed by a space
            foreach (var baseName in baseNames)
            {
                if (fontName.StartsWith(baseName + " ", StringComparison.OrdinalIgnoreCase) && fontName != baseName)
                {
                    return true;
                }
            }

            return false;
        }

        private string GetEffectiveFontFamily()
        {
            // If a variant is selected, return that; otherwise return base family
            if (textToolFontVariant != null)
            {
                return textToolFontVariant;
            }

            return textToolFontFamily;
        }
    }

    internal sealed class TextAnnotationUndoStep : IUndoStep
    {
        public List<TextAnnotation> Before { get; }
        public List<TextAnnotation> After { get; }

        public TextAnnotationUndoStep(List<TextAnnotation> before, List<TextAnnotation> after)
        {
            Before = before.Select(t => t.Clone()).ToList();
            After = after.Select(t => t.Clone()).ToList();
        }

        public void Dispose()
        {
        // No unmanaged resources
        }
    }
}
