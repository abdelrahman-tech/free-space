using System.Text.RegularExpressions;
using System.Xml.Linq;
using FreeSpace.Domain.Qr;
using FreeSpace.TestKit;

namespace FreeSpace.Domain.Tests.Qr;

public sealed class QrSvgRendererTests
{
    private static QrCodeMatrix Sample() => QrEncoder.Encode("https://freespace.college.edu/scan.html?t=abc", QrErrorCorrection.Medium);

    [Fact] public void Render_StartsWithSvgAndEndsWithTheClosingTag() { string svg = QrSvgRenderer.Render(Sample()); Assert.True(svg.StartsWith("<svg ", StringComparison.Ordinal)); Assert.True(svg.EndsWith("</svg>", StringComparison.Ordinal)); }
    [Fact] public void Render_ViewBoxIncludesTheDefaultFourModuleQuietZone() => Assert.Contains("viewBox=\"0 0 " + (Sample().Size + 8) + " " + (Sample().Size + 8) + "\"", QrSvgRenderer.Render(Sample()));
    [Fact] public void Render_QuietZoneZero_FitsTheSymbolExactly() => Assert.Contains($"viewBox=\"0 0 {Sample().Size} {Sample().Size}\"", QrSvgRenderer.Render(Sample(), 0));
    [Fact] public void Render_IsWellFormedXml() => Assert.Equal("svg", XDocument.Parse(QrSvgRenderer.Render(Sample())).Root!.Name.LocalName);
    [Fact] public void Render_ContainsOnlyAscii() => Assert.True(QrSvgRenderer.Render(Sample()).All(character => character < 128));
    [Fact] public void Render_UsesTheRequestedColours() { string svg = QrSvgRenderer.Render(Sample(), 4, "#112233", "#aabbcc"); Assert.Contains("fill=\"#112233\"", svg); Assert.Contains("fill=\"#aabbcc\"", svg); }
    [Fact] public void Render_IsDeterministic() => Assert.Equal(QrSvgRenderer.Render(Sample()), QrSvgRenderer.Render(Sample()));
    [Fact] public void Render_AllLightMatrix_StillProducesValidXml()
        => Assert.NotNull(XDocument.Parse(QrSvgRenderer.Render(new QrCodeMatrix(1, QrErrorCorrection.Low, 0, new bool[21, 21]))).Root);
    [Fact]
    public void Render_PathDescribesExactlyTheDarkModules()
    {
        QrCodeMatrix matrix = Sample();
        const int quiet = 3;
        string path = XDocument.Parse(QrSvgRenderer.Render(matrix, quiet)).Descendants().First(element => element.Name.LocalName == "path").Attribute("d")!.Value;
        HashSet<(int X, int Y)> fromSvg = [];
        foreach (Match run in Regex.Matches(path, @"M(\d+) (\d+)h(\d+)v1h-\3z"))
            for (int offset = 0; offset < int.Parse(run.Groups[3].Value); offset++)
                Assert.True(fromSvg.Add((int.Parse(run.Groups[1].Value) - quiet + offset, int.Parse(run.Groups[2].Value) - quiet)), "a module was drawn twice");
        HashSet<(int X, int Y)> fromMatrix = [];
        for (int row = 0; row < matrix.Size; row++) for (int column = 0; column < matrix.Size; column++) if (matrix.IsDark(column, row)) fromMatrix.Add((column, row));
        Assert.True(fromSvg.SetEquals(fromMatrix), "SVG modules differ from the matrix");
    }

    [Theory]
    [InlineData("#abc")] [InlineData("#ABC")] [InlineData("#aabbcc")] [InlineData("#AABBCC")]
    [InlineData("#aabbccdd")] [InlineData("#000")] [InlineData("#FFFFFF")]
    public void RenderColors_AcceptHexNotation(string color) => Assert.Contains($"fill=\"{color}\"", QrSvgRenderer.Render(Sample(), 4, color, "#ffffff"));

    [Fact] public void RenderValidation_NullMatrix_Throws() => Assert.Equal("matrix", TestData.ValidationParameter(() => QrSvgRenderer.Render(null!)));
    [Theory]
    [InlineData(-1)]
    [InlineData(17)]
    [InlineData(int.MinValue)]
    public void RenderValidation_QuietZoneOutOfRange_Throws(int quietZone) => Assert.Equal("quietZoneModules", TestData.ValidationParameter(() => QrSvgRenderer.Render(Sample(), quietZone)));
    [Theory]
    [InlineData("red")]
    [InlineData("#12345")]
    [InlineData("#fff\"/><script>alert(1)</script>")]
    [InlineData("")]
    [InlineData(null)]
    public void RenderValidation_DarkColourThatIsNotHex_Throws(string? color) => Assert.Equal("darkColor", TestData.ValidationParameter(() => QrSvgRenderer.Render(Sample(), 4, color!, "#fff")));
    [Fact] public void RenderValidation_LightColourThatIsNotHex_Throws() => Assert.Equal("lightColor", TestData.ValidationParameter(() => QrSvgRenderer.Render(Sample(), 4, "#000", "url(#column)")));
}
