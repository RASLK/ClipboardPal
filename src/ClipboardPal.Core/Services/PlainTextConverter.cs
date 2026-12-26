using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ClipboardPal.Core.Services;

public static class PlainTextConverter
{
    private static readonly Regex TagRegex = new("<[^>]+>", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex WsRegex = new(@"[ \t]+\r?\n", RegexOptions.Compiled);
    private static readonly Regex MultiSpace = new(@"[ \t]{2,}", RegexOptions.Compiled);

    /// <summary>
    /// Decodes HTML entities, replaces tags with spaces, and normalizes whitespace for plain-text paste
    /// </summary>
    /// <param name="input">The captured text, which may contain simple HTML markup</param>
    /// <returns>Trimmed plain text, or an empty string when the input contains no text</returns>
    public static string ToPlain(string? input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var text = WebUtility.HtmlDecode(input);
        text = TagRegex.Replace(text, " ");
        text = text.Replace("\u00a0", " ");
        text = WsRegex.Replace(text, "\n");
        text = MultiSpace.Replace(text, " ");
        return text.Trim();
    }

    /// <summary>
    /// Uses common tags and entities to decide whether clipboard text should offer HTML cleanup
    /// </summary>
    /// <param name="text">The clipboard text to inspect</param>
    /// <returns>True when the input contains one of the case-insensitive HTML markers</returns>
    public static bool LooksLikeHtml(string? text) =>
        !string.IsNullOrEmpty(text) &&
        (text.Contains("<html", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("<p>", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("<div", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("<span", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("&nbsp;", StringComparison.OrdinalIgnoreCase));
}

public static class UrlDetector
{
    private static readonly Regex UrlRegex = new(
        @"https?://[^\s<>""']+",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// Finds the first HTTP or HTTPS address in clipboard text and removes common trailing punctuation
    /// </summary>
    /// <param name="text">The unstructured clipboard text to scan</param>
    /// <returns>The matched URL candidate, or null when no address is found</returns>
    public static string? FirstUrl(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = UrlRegex.Match(text.Trim());
        return m.Success ? m.Value.TrimEnd('.', ',', ')', ']', '>', '"') : null;
    }
}
