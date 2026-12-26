using System.Text.Json;
using Avalonia;
using ClipboardPal.Core.Models;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class PanelToolsTests
{
    /// <summary>
    /// Checks the physical position and logical size of a docked panel on a scaled display with an offset work area
    /// </summary>
    /// <param name="dock">Screen edge selected for docking</param>
    /// <param name="scale">Display pixels per logical unit</param>
    /// <param name="x">Expected horizontal position in desktop pixels</param>
    /// <param name="y">Expected vertical position in desktop pixels</param>
    /// <param name="width">Expected logical width</param>
    /// <param name="height">Expected logical height</param>
    [Theory]
    [InlineData(PanelDock.Bottom, 1.5, -1920, 806, 1280, 296)]
    [InlineData(PanelDock.Top, 2, -1920, 170, 960, 296)]
    [InlineData(PanelDock.Left, 2, -1920, 170, 320, 540)]
    [InlineData(PanelDock.Right, 1.5, -640, 170, 640d / 1.5, 720)]
    [InlineData(PanelDock.Right, 1, -440, 170, 440, 1080)]
    public void DockedPanelFitsOffsetWorkArea(PanelDock dock, double scale, int x, int y, double width, double height)
    {
        var placement = PanelPlacement.Calculate(new PixelRect(-1920, 170, 1920, 1080), scale, dock, 296);
        Assert.Equal(new PixelPoint(x, y), placement.Position);
        Assert.Equal(new Size(width, height), placement.Size);
    }

    /// <summary>
    /// Checks that the corner trigger respects both display bounds and the corner distance threshold
    /// </summary>
    [Fact]
    public void HotCornerBelongsToOnePhysicalScreen()
    {
        var second = new PixelRect(1920, 200, 1920, 1080);
        Assert.True(PanelPlacement.IsHotCorner(second, new PixelPoint(3839, 201), HotEdgeCorner.TopRight));
        Assert.False(PanelPlacement.IsHotCorner(second, new PixelPoint(3839, 1), HotEdgeCorner.TopRight));
        Assert.False(PanelPlacement.IsHotCorner(second, new PixelPoint(3840, 200), HotEdgeCorner.TopRight));
        Assert.False(PanelPlacement.IsHotCorner(second, new PixelPoint(3800, 240), HotEdgeCorner.TopRight));
    }

    /// <summary>
    /// Checks every dock on a small work area using an invalid requested height and verifies the bounds stay inside the work area
    /// </summary>
    [Fact]
    public void TinyWorkAreaClampsDimensionsAndInvalidHeight()
    {
        var screen = new PixelRect(1200, -180, 240, 180);
        foreach (var dock in Enum.GetValues<PanelDock>())
        {
            var placement = PanelPlacement.Calculate(screen, 1, dock, double.NaN);
            Assert.Equal(screen.Position, placement.Position);
            Assert.Equal(new Size(240, 180), placement.Size);
        }
    }

    /// <summary>
    /// Checks case conversion and URL encoding or decoding against exact outputs, including Cyrillic and literal plus signs
    /// </summary>
    /// <param name="input">Synthetic source text</param>
    /// <param name="operation">Identifier of the requested transformation</param>
    /// <param name="expected">Expected transformed text</param>
    [Theory]
    [InlineData("First HTTP Response", "snake", "first_http_response")]
    [InlineData("first_HTTP_response", "camel", "firstHttpResponse")]
    [InlineData("новая строка", "pascal", "НоваяСтрока")]
    [InlineData("a b+c", "encode", "a%20b%2Bc")]
    [InlineData("a%20b%2Bc", "decode", "a b+c")]
    public void TextToolPreservesMeaning(string input, string operation, string expected) =>
        Assert.Equal(expected, TextToolsWindow.Transform(input, operation));

    /// <summary>
    /// Checks that formatting preserves an integer beyond JavaScript's safe range and rejects invalid JSON
    /// </summary>
    [Fact]
    public void FormatJsonPreservesNumbersAndReportsInvalidInput()
    {
        const string input = """{"x":9007199254740993,"y":"Привет"}""";
        var formatted = TextToolsWindow.Transform(input, "json");
        using var actual = JsonDocument.Parse(formatted);
        Assert.Equal(9007199254740993, actual.RootElement.GetProperty("x").GetInt64());
        Assert.Equal("Привет", actual.RootElement.GetProperty("y").GetString());
        Assert.Contains('\n', formatted);
        Assert.ThrowsAny<JsonException>(() => TextToolsWindow.Transform("{", "json"));
    }
}
