using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using screenzap.Components.Shared;
using Xunit;

namespace Screenzap.ViewportTests
{
    public class ImageEditorSaveTests
    {
        [Fact]
        public void Save_CreatesDefaultPngPath_AndSubsequentSaveReusesSameFile()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "screenzap-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);

            string previousCaptureFolder = screenzap.Properties.Settings.Default.captureFolder;

            try
            {
                screenzap.Properties.Settings.Default.captureFolder = tempRoot;

                StaTest.Run(() =>
                {
                    using var editor = new screenzap.ImageDocumentEditor();
                    using var source = new Bitmap(32, 24);
                    editor.LoadImage(source);

                    Assert.True(editor.ExecuteSaveForDiagnostics());

                    var filesAfterFirstSave = Directory.GetFiles(tempRoot, "*.png");
                    Assert.Single(filesAfterFirstSave);

                    string firstFile = filesAfterFirstSave[0];
                    string fileName = Path.GetFileName(firstFile);
                    Assert.Matches(new Regex(@"^\d{4}-\d{2}-\d{2}T\d{2}-\d{2}-\d{2}(?:_\d+)?\.png$"), fileName);

                    DateTime firstWriteUtc = File.GetLastWriteTimeUtc(firstFile);

                    Assert.True(editor.ExecuteSaveForDiagnostics());

                    var filesAfterSecondSave = Directory.GetFiles(tempRoot, "*.png");
                    Assert.Single(filesAfterSecondSave);
                    Assert.Equal(firstFile, filesAfterSecondSave.Single());
                    Assert.True(File.GetLastWriteTimeUtc(firstFile) >= firstWriteUtc);
                });
            }
            finally
            {
                screenzap.Properties.Settings.Default.captureFolder = previousCaptureFolder;
                try
                {
                    if (Directory.Exists(tempRoot))
                    {
                        Directory.Delete(tempRoot, recursive: true);
                    }
                }
                catch
                {
                }
            }
        }

        [Fact]
        [Trait("Suite", "Core")]
        public void SaveAs_UsesProvidedPath_AndSubsequentSaveWritesSamePath()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "screenzap-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);

            try
            {
                StaTest.Run(() =>
                {
                    using var editor = EditorFixture.WithCanvas(20, 10);
                    using var layer = EditorFixture.Canvas(4, 4, Color.DarkOrange);
                    Assert.True(editor.SurfaceDropImage(layer, editor.TestImagePixelToClient(new Point(8, 5))));

                    string saveAsPath = Path.Combine(tempRoot, "custom-name.png");
                    Assert.True(editor.SurfaceSaveAs(saveAsPath));
                    using (var first = new Bitmap(saveAsPath))
                    {
                        Assert.Equal(new Size(20, 10), first.Size);
                        Assert.Equal(Color.DarkOrange.ToArgb(), first.GetPixel(8, 5).ToArgb());
                        Assert.Equal(Color.White.ToArgb(), first.GetPixel(0, 0).ToArgb());
                    }
                    var presenter = (IClipboardDocumentPresenter)editor;
                    Assert.True(presenter.TryExecute(EditorCommandId.Undo));
                    Assert.True(presenter.TryExecute(EditorCommandId.Save));
                    using var updated = new Bitmap(saveAsPath);
                    Assert.Equal(Color.White.ToArgb(), updated.GetPixel(8, 5).ToArgb());
                    Assert.Single(Directory.GetFiles(tempRoot, "*.png"));
                });
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempRoot))
                    {
                        Directory.Delete(tempRoot, recursive: true);
                    }
                }
                catch
                {
                }
            }
        }
    }
}
