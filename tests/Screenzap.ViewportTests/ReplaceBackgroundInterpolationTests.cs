using System.Drawing;
using screenzap.Components.Shared;
using Xunit;

namespace Screenzap.ViewportTests
{
    public class ReplaceBackgroundInterpolationTests
    {
        [Fact]
        [Trait("Suite", "Core")]
        public void ReplaceBackground_RemovesObjectTouchingLeftEdge_AndUndoRestoresIt()
        {
            StaTest.Run(() =>
            {
                var selection = new Rectangle(0, 3, 12, 10);
                using var editor = EditorFixture.WithCanvas(24, 16, g =>
                {
                    g.Clear(Color.SteelBlue);
                    g.FillRectangle(Brushes.Red, 0, 5, 7, 6);
                    g.FillRectangle(Brushes.Gold, 13, 5, 5, 6);
                });
                using var before = editor.CloneBaseBitmapForTests()!;
                editor.SetSelectionForDiagnostics(selection);
                var commands = (IClipboardDocumentPresenter)editor;
                Assert.True(commands.TryExecute(EditorCommandId.ReplaceBackground));
                using var result = editor.CloneBaseBitmapForTests()!;
                Assert.True(commands.TryExecute(EditorCommandId.Undo));
                using var undone = editor.CloneBaseBitmapForTests()!;
                for (int y = 0; y < before.Height; y++)
                    for (int x = 0; x < before.Width; x++)
                    {
                        var original = before.GetPixel(x, y);
                        var expected = selection.Contains(x, y) ? Color.SteelBlue : original;
                        Assert.Equal(expected.ToArgb(), result.GetPixel(x, y).ToArgb());
                        Assert.Equal(original, undone.GetPixel(x, y));
                    }
            });
        }

        [Fact]
        public void DetermineSourceEdges_SelectionTouchingLeftEdge_ExcludesLeftOnly()
        {
            var edges = ReplaceBackgroundInterpolation.DetermineSourceEdges(
                new Rectangle(0, 10, 20, 30),
                new Size(100, 100));

            Assert.False(edges.UseLeft);
            Assert.True(edges.UseTop);
            Assert.True(edges.UseRight);
            Assert.True(edges.UseBottom);
            Assert.True(edges.HasAnySource);
        }

        [Fact]
        public void DetermineSourceEdges_SelectionTouchingTopAndRight_ExcludesBoth()
        {
            var edges = ReplaceBackgroundInterpolation.DetermineSourceEdges(
                new Rectangle(40, 0, 60, 20),
                new Size(100, 100));

            Assert.True(edges.UseLeft);
            Assert.False(edges.UseTop);
            Assert.False(edges.UseRight);
            Assert.True(edges.UseBottom);
            Assert.True(edges.HasAnySource);
        }

        [Fact]
        public void DetermineSourceEdges_SelectionCoveringEntireImage_HasNoSourceEdges()
        {
            var edges = ReplaceBackgroundInterpolation.DetermineSourceEdges(
                new Rectangle(0, 0, 100, 100),
                new Size(100, 100));

            Assert.False(edges.UseLeft);
            Assert.False(edges.UseTop);
            Assert.False(edges.UseRight);
            Assert.False(edges.UseBottom);
            Assert.False(edges.HasAnySource);
        }
    }
}
