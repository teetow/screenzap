using System;
using System.Drawing;
using System.Linq;
using System.Xml.Linq;
using screenzap;
using Xunit;
namespace Screenzap.ViewportTests;
public class SvgExportTests {

        [Fact]
        public void SvgExport_TracesDistinctBitmapColorsIntoVectorPaths()
        {
            StaTest.Run(() =>
            {
                using var source = EditorFixture.Canvas(40, 24, Color.White);
                using (var graphics = Graphics.FromImage(source))
                {
                    graphics.FillRectangle(Brushes.Red, 2, 2, 16, 20);
                    graphics.FillEllipse(Brushes.Blue, 20, 3, 17, 17);
                }

                Assert.True(screenzap.lib.ImageTracer.IsAvailable());
                var svg = screenzap.lib.ImageTracer.TraceToSvgAsync(source,
                    screenzap.lib.ImageTracer.TracingPreset.Poster).GetAwaiter().GetResult();
                Assert.NotNull(svg);

                var document = XDocument.Parse(svg!);
                var root = document.Root;
                Assert.NotNull(root);
                Assert.Equal("svg", root!.Name.LocalName);
                Assert.Equal("40", root.Attribute("width")?.Value);
                Assert.Equal("24", root.Attribute("height")?.Value);

                var paths = root.Descendants(root.Name.Namespace + "path").ToArray();
                Assert.True(paths.Length >= 3);
                var fills = paths
                    .Select(path => path.Attribute("fill")?.Value)
                    .Where(fill => fill != null)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                Assert.Contains("#FFFFFF", fills);
                Assert.Contains("#FF0000", fills);
                Assert.Contains("#0000FF", fills);
                Assert.All(paths, path => Assert.False(string.IsNullOrWhiteSpace(path.Attribute("d")?.Value)));
            });
        }

}
