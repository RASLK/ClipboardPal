using System.Buffers;
using System.Text;

namespace ClipboardPal.Core.Services;

public static partial class TextActions
{
    private static readonly HashSet<string> TrackingParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        "utm_source", "utm_medium", "utm_campaign", "utm_id", "utm_term", "utm_content",
        "utm_source_platform", "utm_creative_format", "utm_marketing_tactic",
        "dclid", "fbclid", "gbraid", "gclid", "igshid", "mc_cid", "mc_eid", "msclkid", "ttclid", "wbraid", "yclid"
    };

    private static readonly HashSet<string> SignedUrlParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        "signature", "sig", "token", "access_token", "auth", "hmac", "x-amz-signature", "x-goog-signature",
        "x-amz-credential", "x-goog-credential", "key-pair-id", "awsaccesskeyid", "googleaccessid"
    };

    /// <summary>Decodes percent-escaped UTF-8 once and returns no output if any escape is malformed.</summary>
    private static string? DecodeUrl(string input, CancellationToken cancellationToken)
    {
        var remaining = input.AsSpan();
        var escape = remaining.IndexOf('%');
        if (escape < 0)
        {
            return input;
        }

        var output = new StringBuilder();
        Span<char> utf16 = stackalloc char[2];
        while (escape >= 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            output.Append(remaining[..escape]);
            remaining = remaining[escape..];
            var consumed = DecodeEscapedRune(remaining, out var rune);
            if (consumed == 0)
            {
                return null;
            }
            output.Append(utf16[..rune.EncodeToUtf16(utf16)]);
            remaining = remaining[consumed..];
            escape = remaining.IndexOf('%');
        }
        return output.Append(remaining).ToString();
    }

    /// <summary>Reads one UTF-8 scalar from adjacent percent triplets, using at most four bytes of scratch space.</summary>
    private static int DecodeEscapedRune(ReadOnlySpan<char> input, out Rune rune)
    {
        Span<byte> utf8 = stackalloc byte[4];
        rune = default;
        for (var i = 0; i < utf8.Length; i++)
        {
            var offset = i * 3;
            if (input.Length - offset < 3 || input[offset] != '%' ||
                !char.IsAsciiHexDigit(input[offset + 1]) || !char.IsAsciiHexDigit(input[offset + 2]))
            {
                return 0;
            }

            utf8[i] = (byte)((Uri.FromHex(input[offset + 1]) << 4) | Uri.FromHex(input[offset + 2]));
            var status = Rune.DecodeFromUtf8(utf8[..(i + 1)], out rune, out _);
            if (status == OperationStatus.Done)
            {
                return offset + 3;
            }
            if (status != OperationStatus.NeedMoreData)
            {
                return 0;
            }
        }
        return 0;
    }

    /// <summary>Removes only known tracking keys from a standalone unsigned HTTP URL and preserves all other raw URL text.</summary>
    private static string? CleanTrackingUrl(string input, CancellationToken cancellationToken)
    {
        var afterLeadingSpace = input.AsSpan().TrimStart();
        var urlSpan = afterLeadingSpace.TrimEnd();
        if (!urlSpan.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !urlSpan.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var queryStart = urlSpan.IndexOf('?');
        var fragment = urlSpan.IndexOf('#');
        if (fragment < 0)
        {
            fragment = urlSpan.Length;
        }
        if (queryStart < 0 || queryStart >= fragment)
        {
            return null;
        }

        var authorityStart = urlSpan.IndexOf(':') + 3;
        var authority = urlSpan[authorityStart..queryStart];
        var path = authority.IndexOf('/');
        if (path >= 0)
        {
            authority = authority[..path];
        }
        var url = urlSpan.ToString();
        if (authority.IsEmpty || authority.Contains('@') || !HasValidUrlCharacters(url) ||
            !Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Host.Length == 0)
        {
            return null;
        }

        var query = url[(queryStart + 1)..fragment];
        // A raw semicolon can be a separator on some servers, making the key boundaries ambiguous.
        if (query.Contains(';'))
        {
            return null;
        }

        var fields = query.Split('&');
        var kept = new List<string>(fields.Length);
        foreach (var field in fields)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var equals = field.IndexOf('=');
            var key = Uri.UnescapeDataString(equals < 0 ? field.AsSpan() : field.AsSpan(0, equals));
            if (SignedUrlParameters.Contains(key))
            {
                return null;
            }
            if (!TrackingParameters.Contains(key))
            {
                kept.Add(field);
            }
        }

        if (kept.Count == fields.Length)
        {
            return null;
        }

        var leadingSpace = input.Length - afterLeadingSpace.Length;
        var filteredQuery = kept.Count > 0 ? "?" + string.Join('&', kept) : string.Empty;
        return string.Concat(input.AsSpan(0, leadingSpace + queryStart), filteredQuery, input.AsSpan(leadingSpace + fragment));
    }

    /// <summary>Validates raw characters without requiring .NET's canonical spelling of permitted escapes.</summary>
    private static bool HasValidUrlCharacters(string url)
    {
        for (var i = 0; i < url.Length; i++)
        {
            var value = url[i];
            if (char.IsWhiteSpace(value) || char.IsControl(value) || value is '\\' or '"' or '<' or '>' or '^' or '`' or '{' or '|' or '}')
            {
                return false;
            }
            if (value == '%' && (i + 2 >= url.Length || !char.IsAsciiHexDigit(url[i + 1]) || !char.IsAsciiHexDigit(url[i + 2])))
            {
                return false;
            }
        }
        return IsWellFormedText(url);
    }
}
