using System.Buffers;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Core.Services;

public sealed class LinkPreviewService : ILinkPreviewService
{
    private const int MaxHtmlLength = 512_000;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(6);
    private static readonly HttpClient Http = CreateClient();
    private readonly HttpClient _client;
    // A request deadline cannot interrupt synchronous text matching on malformed HTML.
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly Regex TitleRegex = new(@"<title[^>]*>(.*?)</title>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled, MatchTimeout);
    private static readonly Regex OgTitleRegex = new(
        @"<meta\s+[^>]*property\s*=\s*[""']og:title[""'][^>]*content\s*=\s*[""'](.*?)[""'][^>]*>|<meta\s+[^>]*content\s*=\s*[""'](.*?)[""'][^>]*property\s*=\s*[""']og:title[""'][^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled, MatchTimeout);
    private static readonly Regex OgDescRegex = new(
        @"<meta\s+[^>]*property\s*=\s*[""']og:description[""'][^>]*content\s*=\s*[""'](.*?)[""'][^>]*>|<meta\s+[^>]*content\s*=\s*[""'](.*?)[""'][^>]*property\s*=\s*[""']og:description[""'][^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled, MatchTimeout);

    /// <summary>Uses the shared client for requests to copied links.</summary>
    public LinkPreviewService() : this(Http) { }

    /// <summary>Uses the supplied HTTP transport without taking ownership of it.</summary>
    internal LinkPreviewService(HttpClient client) => _client = client;

    /// <summary>Creates the shared transport and identifies ClipboardPal in requests.</summary>
    private static HttpClient CreateClient()
    {
        var c = new HttpClient();
        c.DefaultRequestHeaders.UserAgent.ParseAdd("ClipboardPal/2.0 (+https://localhost)");
        return c;
    }

    /// <summary>Reads a bounded response prefix under a request deadline and extracts link metadata.</summary>
    public async Task<LinkPreview?> FetchAsync(string url, CancellationToken cancellationToken = default)
    {
        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                uri.Scheme is not ("http" or "https"))
            {
                return null;
            }

            // ResponseHeadersRead ends HttpClient's own timeout when headers arrive.
            using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            request.CancelAfter(RequestTimeout);
            using var response = await _client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, request.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new LinkPreview(url, uri.Host, null);
            }

            var media = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!media.Contains("html", StringComparison.OrdinalIgnoreCase) &&
                !media.Contains("text", StringComparison.OrdinalIgnoreCase))
            {
                return new LinkPreview(url, uri.Host, null);
            }

            var html = await ReadHtmlPrefixAsync(response.Content, request.Token).ConfigureAwait(false);

            request.Token.ThrowIfCancellationRequested();
            var title = MatchGroup(OgTitleRegex, html) ?? MatchGroup(TitleRegex, html);
            title = System.Net.WebUtility.HtmlDecode(title)?.Trim();
            if (string.IsNullOrWhiteSpace(title))
            {
                title = uri.Host;
            }

            var desc = MatchGroup(OgDescRegex, html);
            desc = System.Net.WebUtility.HtmlDecode(desc)?.Trim();
            if (desc is { Length: > 280 })
            {
                desc = desc[..280] + "…";
            }

            request.Token.ThrowIfCancellationRequested();
            return new LinkPreview(url, title, desc);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Decodes at most the prefix used by the metadata parser, then closes the content stream.</summary>
    private static async Task<string> ReadHtmlPrefixAsync(HttpContent content, CancellationToken cancellationToken)
    {
        var charset = content.Headers.ContentType?.CharSet?.Trim('"');
        var encoding = charset is null ? Encoding.UTF8 : Encoding.GetEncoding(charset);
        using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: charset is null);
        var text = new StringBuilder();
        var buffer = ArrayPool<char>.Shared.Rent(4096);
        try
        {
            while (text.Length < MaxHtmlLength)
            {
                var count = await reader.ReadAsync(buffer.AsMemory(0, Math.Min(4096, MaxHtmlLength - text.Length)),
                    cancellationToken).ConfigureAwait(false);
                if (count == 0)
                {
                    break;
                }

                text.Append(buffer, 0, count);
            }

            return text.ToString();
        }
        finally
        {
            ArrayPool<char>.Shared.Return(buffer, clearArray: true);
        }
    }

    /// <summary>Finds the first nonempty value captured by an accepted metadata tag ordering.</summary>
    private static string? MatchGroup(Regex regex, string html)
    {
        var m = regex.Match(html);
        if (!m.Success)
        {
            return null;
        }
        for (var i = 1; i < m.Groups.Count; i++)
        {
            if (m.Groups[i].Success && !string.IsNullOrWhiteSpace(m.Groups[i].Value))
            {
                return m.Groups[i].Value;
            }
        }
        return null;
    }
}
