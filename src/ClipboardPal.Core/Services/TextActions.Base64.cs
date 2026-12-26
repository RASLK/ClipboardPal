using System.Buffers.Text;
using System.Text;

namespace ClipboardPal.Core.Services;

public static partial class TextActions
{
    private const int MaxBase64Bytes = 1024 * 1024;
    private const int MaxBase64InputLength = 8 * ((MaxBase64Bytes + 2) / 3);
    private const int Base64DetectionLimit = 4096;

    /// <summary>Suggests decoding only for small, recognizable Base64 drafts containing readable UTF-8.</summary>
    private static bool LooksLikeBase64(string input, CancellationToken cancellationToken)
    {
        if (input.Length is < 4 or > Base64DetectionLimit)
        {
            return false;
        }

        var trimmed = input.AsSpan().TrimEnd();
        if (trimmed.IsEmpty || (trimmed[^1] != '=' && (trimmed.Length < 8 || trimmed.IndexOfAny('+', '/') < 0)))
        {
            return false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return DecodeBase64(input, out _) is { Length: > 0 } decoded &&
            !decoded.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t'));
    }

    /// <summary>Encodes the full draft using strict UTF-8 and bounds the result before allocating it.</summary>
    private static string? EncodeBase64(string input, out TextActionFailure failure)
    {
        failure = TextActionFailure.Base64TooLarge;
        if (input.Length > MaxBase64Bytes)
        {
            return null;
        }

        try
        {
            if (StrictUtf8.GetByteCount(input) > MaxBase64Bytes)
            {
                return null;
            }

            return Convert.ToBase64String(StrictUtf8.GetBytes(input));
        }
        catch (EncoderFallbackException)
        {
            failure = TextActionFailure.InvalidUtf8;
            return null;
        }
    }

    /// <summary>Decodes bounded standard Base64 and rejects bytes that cannot be represented as UTF-8 text.</summary>
    private static string? DecodeBase64(string input, out TextActionFailure failure)
    {
        failure = TextActionFailure.Base64TooLarge;
        if (input.Length > MaxBase64InputLength)
        {
            return null;
        }

        failure = TextActionFailure.InvalidBase64;
        if (!Base64.IsValid(input.AsSpan(), out var decodedLength) || decodedLength == 0 && input.Length != 0)
        {
            return null;
        }
        if (decodedLength > MaxBase64Bytes)
        {
            failure = TextActionFailure.Base64TooLarge;
            return null;
        }

        var bytes = new byte[decodedLength];
        if (!Convert.TryFromBase64String(input, bytes, out var written))
        {
            return null;
        }

        try
        {
            return StrictUtf8.GetString(bytes.AsSpan(0, written));
        }
        catch (DecoderFallbackException)
        {
            failure = TextActionFailure.InvalidUtf8;
            return null;
        }
    }
}
