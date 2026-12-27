namespace ClipboardPal.Tests;

public sealed class ClipContentPreviewTests
{
    /// <summary>Exact short and long hex values preserve their RGB channels at full opacity.</summary>
    [Theory]
    [InlineData("#aF0", 0xAA, 0xFF, 0x00)]
    [InlineData("#D89c74", 0xD8, 0x9C, 0x74)]
    [InlineData("#000", 0, 0, 0)]
    [InlineData("#FFFFFF", 255, 255, 255)]
    public void ExpandsExactHexTokens(string text, int red, int green, int blue)
    {
        Assert.True(ClipContentPreview.TryGetColor(text, out var color));
        Assert.Equal(255, color.A);
        Assert.Equal(red, color.R);
        Assert.Equal(green, color.G);
        Assert.Equal(blue, color.B);
    }

    /// <summary>Uses the whole source and rejects other CSS or hashtag forms.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("#f00 ")]
    [InlineData("\n#fff")]
    [InlineData("#abc\0")]
    [InlineData("#ab\0")]
    [InlineData("#ffff")]
    [InlineData("#D89C74FF")]
    [InlineData("#abcdex")]
    [InlineData("#１２３")]
    [InlineData("color: #f00;")]
    public void RejectsNonExactColors(string text) => Assert.False(ClipContentPreview.TryGetColor(text, out _));

    /// <summary>Recognizes CLI, programming and structured data examples with clear syntax.</summary>
    [Theory]
    [InlineData("dotnet test\n-c Release")]
    [InlineData("\r\n  const width = 12;")]
    [InlineData("class Swatch\n{\n}")]
    [InlineData("#include <stdio.h>")]
    [InlineData("def greet(name):\n    return name")]
    [InlineData("{\n  \"palette\": \"winter\"\n}")]
    public void RecognizesCommonCodeSnippets(string text) => Assert.True(ClipContentPreview.LooksLikeCode(text));

    /// <summary>Leaves natural language and late code outside the fixed-size lookahead alone.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("#fff")]
    [InlineData("dotnet testing is on the agenda.")]
    [InlineData("const is a reserved word.")]
    [InlineData("class reunion on the weekend")]
    [InlineData("https://docs.example.org/design/colors")]
    public void LeavesPlainTextAlone(string text) => Assert.False(ClipContentPreview.LooksLikeCode(text));

    /// <summary>Caps inspection even when the clipboard begins with many whitespace characters.</summary>
    [Fact]
    public void DoesNotScanPastTheLeadingCodeProbe() =>
        Assert.False(ClipContentPreview.LooksLikeCode(new string(' ', 512) + "dotnet test"));
}
