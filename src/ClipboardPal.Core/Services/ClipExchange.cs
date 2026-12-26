using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Core.Services;

/// <summary>A single reviewed text. Its exchange ID is independent of every local profile identifier.</summary>
public sealed record SharedText(Guid TransferId, string Text, DateTimeOffset CreatedUtc);

/// <summary>Encodes only the explicitly selected text inside the password-protected envelope.</summary>
public static class ClipExchange
{
    // One byte of schema, a fresh transfer ID, an issuance time in seconds and the remaining UTF-8 bytes.
    private const int HeaderSize = 1 + 16 + 8;
    private const int MaxTextBytes = 64 * 1024;
    private const int Version = 1;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);
    private static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    /// <summary>Copies an invitation through the watcher so it recognizes its own publication.</summary>
    public static Task<bool> CopyCodeAsync(IClipboardWatcher clipboard, string code, CancellationToken token)
    {
        if (!WebDavExchange.IsCode(code) && !LanExchange.IsValidCode(code))
        {
            throw new ArgumentException("Expected a transfer code.", nameof(code));
        }
        return CaptureClipboardWrite.ConfirmAsync(ct => clipboard.SetTextAsync(code, ct), token, TimeProvider.System);
    }

    /// <summary>Rejects blank, invalid and oversized selections before requesting a destination or password.</summary>
    public static bool CanShare(string? text)
    {
        if (text is null || text.Length > MaxTextBytes || string.IsNullOrWhiteSpace(text) || text.Contains('\0'))
        {
            return false;
        }
        try
        {
            return StrictUtf8.GetByteCount(text) <= MaxTextBytes;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>Encrypts a fresh transfer and clears the mutable plaintext buffer even if encryption fails.</summary>
    public static byte[] Pack(string text, string password, DateTimeOffset now, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!CanShare(text))
        {
            throw new InvalidDataException("This text cannot be exchanged.");
        }
        var body = new byte[HeaderSize + StrictUtf8.GetByteCount(text)];
        try
        {
            body[0] = Version;
            Guid.NewGuid().TryWriteBytes(body.AsSpan(1), bigEndian: true, out _);
            BinaryPrimitives.WriteInt64BigEndian(body.AsSpan(17), now.ToUnixTimeSeconds());
            StrictUtf8.GetBytes(text, body.AsSpan(HeaderSize));
            return PasswordProtection.Protect(body, password, token);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(body);
        }
    }

    /// <summary>Authenticates before decoding. The caller must still obtain explicit consent before import.</summary>
    public static SharedText Unpack(byte[] envelope, string password, DateTimeOffset now, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var body = PasswordProtection.Unprotect(envelope, password, token);
        try
        {
            if (body.Length <= HeaderSize || body.Length > HeaderSize + MaxTextBytes || body[0] != Version)
            {
                throw new InvalidDataException("Unsupported exchange message.");
            }
            var id = new Guid(body.AsSpan(1, 16), bigEndian: true);
            var seconds = BinaryPrimitives.ReadInt64BigEndian(body.AsSpan(17));
            if (id == Guid.Empty || seconds < DateTimeOffset.MinValue.ToUnixTimeSeconds() ||
                seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            {
                throw new InvalidDataException("Invalid exchange message.");
            }
            var message = new SharedText(id, StrictUtf8.GetString(body, HeaderSize, body.Length - HeaderSize),
                DateTimeOffset.FromUnixTimeSeconds(seconds));
            if (!CanShare(message.Text))
            {
                throw new InvalidDataException("Invalid exchange text.");
            }
            if (!IsCurrent(message, now))
            {
                throw new ExchangeExpiredException();
            }
            token.ThrowIfCancellationRequested();
            return message;
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidDataException("Invalid exchange encoding.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(body);
        }
    }

    /// <summary>Revalidates the time window when a previously previewed message is confirmed.</summary>
    public static bool IsCurrent(SharedText message, DateTimeOffset now) =>
        now - message.CreatedUtc < Lifetime && message.CreatedUtc - now <= ClockTolerance;

    /// <summary>Reads one bounded envelope even from a server or file provider without a declared length.</summary>
    public static async Task<byte[]> ReadAsync(Stream source, CancellationToken token)
    {
        var bytes = new byte[PasswordProtection.MaxEnvelopeBytes + 1];
        var count = await source.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, token)
            .ConfigureAwait(false);
        if (count is 0 or > PasswordProtection.MaxEnvelopeBytes)
        {
            throw new InvalidDataException("Invalid exchange size.");
        }
        return bytes[..count];
    }
}

/// <summary>Signals a verified message whose issuance time falls outside the permitted window.</summary>
public sealed class ExchangeExpiredException : IOException;
