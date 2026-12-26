using System.Text;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed class TextActionsBase64AndPathsTests
{
    /// <summary>Round-trips exact Unicode text including a BOM, mixed line endings, spaces, and a NUL.</summary>
    [Fact]
    public void Base64RoundTripKeepsEveryCharacter()
    {
        const string input = "\uFEFF café 😀\r\n日本語\n中文\r\0 ";
        Assert.True(TextActions.TryApply(input, TextAction.EncodeBase64, out var encoded));
        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes(input)), encoded);

        var wrapped = encoded[..4] + " \t\r\n" + encoded[4..];
        Assert.True(TextActions.TryApply(wrapped, TextAction.DecodeBase64, out var result));
        Assert.Equal(input, result);
    }

    /// <summary>Distinguishes malformed standard Base64 from valid Base64 containing invalid UTF-8 bytes.</summary>
    [Theory]
    [InlineData("YQ", TextActionFailure.InvalidBase64)]
    [InlineData("YQ==A", TextActionFailure.InvalidBase64)]
    [InlineData("   \r\n", TextActionFailure.InvalidBase64)]
    [InlineData("YQ==\u00A0", TextActionFailure.InvalidBase64)]
    [InlineData("_w==", TextActionFailure.InvalidBase64)]
    [InlineData("/w==", TextActionFailure.InvalidUtf8)]
    [InlineData("4oI=", TextActionFailure.InvalidUtf8)]
    [InlineData("7aCA", TextActionFailure.InvalidUtf8)]
    public void Base64FailuresHaveNoOutput(string input, TextActionFailure expected)
    {
        Assert.False(TextActions.TryApply(input, TextAction.DecodeBase64, out var output, out var failure));
        Assert.Empty(output);
        Assert.Equal(expected, failure);
    }

    /// <summary>Refuses unpaired UTF-16 and enforces the byte cap before returning any result.</summary>
    [Fact]
    public void Base64RejectsIllFormedTextAndRespectsTheUtf8ByteLimit()
    {
        const int maxBytes = 1024 * 1024;
        var limit = new string('é', maxBytes / 2);
        Assert.True(TextActions.TryApply(limit, TextAction.EncodeBase64, out var encoded));
        Assert.True(TextActions.TryApply(encoded, TextAction.DecodeBase64, out var restored));
        Assert.Equal(limit, restored);

        Assert.False(TextActions.TryApply(limit + "x", TextAction.EncodeBase64, out var rejected, out var failure));
        Assert.Empty(rejected);
        Assert.Equal(TextActionFailure.Base64TooLarge, failure);
        var overLimit = Convert.ToBase64String(Encoding.ASCII.GetBytes(new string('x', maxBytes + 1)));
        Assert.False(TextActions.TryApply(overLimit, TextAction.DecodeBase64, out rejected, out failure));
        Assert.Empty(rejected);
        Assert.Equal(TextActionFailure.Base64TooLarge, failure);

        Assert.False(TextActions.TryApply(new string(' ', 3 * maxBytes), TextAction.DecodeBase64, out rejected, out failure));
        Assert.Empty(rejected);
        Assert.Equal(TextActionFailure.Base64TooLarge, failure);
        Assert.False(TextActions.TryApply("\uD800", TextAction.EncodeBase64, out rejected, out failure));
        Assert.Empty(rejected);
        Assert.Equal(TextActionFailure.InvalidUtf8, failure);
    }

    /// <summary>Suggests clear Base64 and path actions while leaving ordinary words and relative text alone.</summary>
    [Fact]
    public void SuggestionsAreSpecificToTheDraft()
    {
        Assert.Equal(TextAction.DecodeBase64, Assert.Single(TextActions.Detect("aGVsbG8=")));
        Assert.DoesNotContain(TextAction.DecodeBase64, TextActions.Detect("test"));
        Assert.DoesNotContain(TextAction.DecodeBase64, TextActions.Detect("1234"));
        Assert.DoesNotContain(TextAction.PathName, TextActions.Detect("team/notes"));
        Assert.Equal(TextAction.PathName, TextActions.Detect(@"C:\work\notes.txt")[0]);
        Assert.Equal(TextAction.PathToFileUrl, Assert.Single(TextActions.Detect("/")));
        Assert.Equal(TextAction.FileUrlToPath, Assert.Single(TextActions.Detect("file:///tmp/hello%20world")));
    }

    /// <summary>Preserves the path spelling when returning an individual name or its parent.</summary>
    [Theory]
    [InlineData("/tmp/some notes.txt", "some notes.txt", "/tmp")]
    [InlineData("/name ", "name ", "/")]
    [InlineData("/tmp/folder/", "folder", "/tmp")]
    [InlineData(@"c:\name.txt", "name.txt", @"c:\")]
    [InlineData(@"C:/one\two.txt", "two.txt", "C:/one")]
    [InlineData(@"\\server\share\name.txt", "name.txt", @"\\server\share")]
    public void NameAndDirectoryAreLexical(string input, string name, string directory)
    {
        Assert.True(TextActions.TryApply(input, TextAction.PathName, out var actualName));
        Assert.Equal(name, actualName);
        Assert.True(TextActions.TryApply(input, TextAction.PathDirectory, out var actualDirectory));
        Assert.Equal(directory, actualDirectory);
    }

    /// <summary>Produces host-independent file URLs and restores the path with one decoding pass.</summary>
    [Theory]
    [InlineData("/", "file:///", "/")]
    [InlineData("/tmp/a #?%é😀", "file:///tmp/a%20%23%3F%25%C3%A9%F0%9F%98%80", "/tmp/a #?%é😀")]
    [InlineData(@"/C:/a\b", "file:///C%3A/a%5Cb", @"/C:/a\b")]
    [InlineData("/C:relative", "file:///C%3Arelative", "/C:relative")]
    [InlineData("/tmp/%2F", "file:///tmp/%252F", "/tmp/%2F")]
    [InlineData("C:/A B/name#1.txt", "file:///C:/A%20B/name%231.txt", @"C:\A B\name#1.txt")]
    [InlineData(@"c:\", "file:///c:/", @"c:\")]
    [InlineData(@"\\server.test\share", "file://server.test/share", @"\\server.test\share")]
    [InlineData(@"\\server.test\share\a b\", "file://server.test/share/a%20b/", @"\\server.test\share\a b\")]
    public void FileUrlsRoundTripSupportedPaths(string input, string url, string path)
    {
        Assert.True(TextActions.TryApply(input, TextAction.PathToFileUrl, out var encoded));
        Assert.Equal(url, encoded);
        Assert.True(TextActions.TryApply(url, TextAction.FileUrlToPath, out var decoded));
        Assert.Equal(path, decoded);
    }

    /// <summary>Refuses roots with no parent or final name.</summary>
    [Theory]
    [InlineData("/")]
    [InlineData(@"c:\")]
    [InlineData(@"\\server\share\")]
    public void RootsHaveNoNameOrParent(string input)
    {
        Assert.False(TextActions.TryApply(input, TextAction.PathName, out _));
        Assert.False(TextActions.TryApply(input, TextAction.PathDirectory, out _));
    }

    /// <summary>Rejects paths that would require ambiguous interpretation or normalization.</summary>
    [Theory]
    [InlineData("team/file")]
    [InlineData("C:relative")]
    [InlineData(@"\\?\C:\path")]
    [InlineData(@"\\.\COM1")]
    [InlineData(@"\\server")]
    [InlineData(@"\\localhost\share")]
    [InlineData(@"C:\temp\NUL.txt")]
    [InlineData(@"C:\temp\name. ")]
    [InlineData("//server/share")]
    [InlineData("/tmp/../other")]
    [InlineData("/tmp/x\ny")]
    public void InvalidPathsCannotBecomeFileUrls(string input)
    {
        Assert.False(TextActions.TryApply(input, TextAction.PathToFileUrl, out var output, out var failure));
        Assert.Empty(output);
        Assert.Equal(TextActionFailure.InvalidPath, failure);
    }

    /// <summary>Rejects malformed URIs, traversal, special authorities and encoded separators.</summary>
    [Theory]
    [InlineData("https://example.test/a")]
    [InlineData("file:///tmp/has space")]
    [InlineData("file:///tmp/a?query")]
    [InlineData("file:///tmp/a#fragment")]
    [InlineData("file:///tmp/a%")]
    [InlineData("file:///tmp/%C3%28")]
    [InlineData("file:///tmp/a%2Fb")]
    [InlineData("file:///C:/a%5Cb")]
    [InlineData("file:///C:/a%3Ab")]
    [InlineData("file:///C:relative")]
    [InlineData("file:///C:")]
    [InlineData("file:///tmp/%2e%2E/a")]
    [InlineData("file:///tmp/%00")]
    [InlineData("file://server.test/")]
    [InlineData("file://user@server.test/share")]
    [InlineData("file://server.test:42/share")]
    [InlineData("file://localhost/share")]
    public void UnsafeFileUrlsProduceNothing(string input)
    {
        Assert.False(TextActions.TryApply(input, TextAction.FileUrlToPath, out var output, out var failure));
        Assert.Empty(output);
        Assert.Equal(TextActionFailure.InvalidPath, failure);
    }

    /// <summary>Bounds both path directions and honors cancellation before a transformation begins.</summary>
    [Fact]
    public void PathsAreBoundedAndCancellable()
    {
        var largestPath = "/" + new string('界', 8191);
        Assert.True(TextActions.TryApply(largestPath, TextAction.PathToFileUrl, out var url));
        Assert.True(TextActions.TryApply(url, TextAction.FileUrlToPath, out var path));
        Assert.Equal(largestPath, path);
        Assert.False(TextActions.TryApply(largestPath + "x", TextAction.PathToFileUrl, out _));
        Assert.False(TextActions.TryApply(url + "%E7%95%8C", TextAction.FileUrlToPath, out _));

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            TextActions.TryApply(url, TextAction.FileUrlToPath, out _, cancellation.Token));
    }
}
