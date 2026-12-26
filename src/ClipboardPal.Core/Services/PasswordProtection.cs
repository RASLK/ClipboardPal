using System.Security.Cryptography;

namespace ClipboardPal.Core.Services;

/// <summary>Protects a bounded byte payload with a password and an authenticated, versioned envelope.</summary>
public static class PasswordProtection
{
    private static ReadOnlySpan<byte> Header => "CPALTEXT\x01"u8;

    internal const int SaltSize = 16;
    // .NET AES-GCM uses 96-bit nonces and Apple CryptoKit requires the full 128-bit tag.
    internal const int NonceSize = 12;
    internal const int TagSize = 16;
    private const int HeaderSize = 9 + SaltSize + NonceSize;
    private const int Iterations = 600_000;

    /// <summary>Maximum unencrypted byte count in a single payload.</summary>
    public const int MaxPayloadBytes = 1024 * 1024;

    /// <summary>Maximum encrypted byte count, including envelope metadata and tag.</summary>
    public const int MaxEnvelopeBytes = HeaderSize + MaxPayloadBytes + TagSize;

    /// <summary>Maximum password length in UTF-16 code units.</summary>
    public const int MaxPasswordLength = 1024;

    /// <summary>Checks whether the runtime can perform the envelope's AES-GCM operation.</summary>
    public static bool IsSupported => AesGcm.IsSupported;

    /// <summary>Accepts a nonblank, bounded Unicode password without silently replacing invalid characters.</summary>
    public static bool IsValidPassword(string? password)
    {
        if (password is null || password.Length > MaxPasswordLength || string.IsNullOrWhiteSpace(password))
        {
            return false;
        }
        for (var i = 0; i < password.Length; i++)
        {
            if (char.IsSurrogate(password[i]))
            {
                if (!char.IsSurrogatePair(password, i))
                {
                    return false;
                }
                i++;
            }
        }
        return true;
    }

    /// <summary>Creates an envelope with a fresh salt and nonce. Call off the UI thread.</summary>
    public static byte[] Protect(ReadOnlySpan<byte> plaintext, string password, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (plaintext.Length > MaxPayloadBytes)
        {
            throw new InvalidDataException("The protected payload exceeds its maximum size.");
        }

        var envelope = new byte[HeaderSize + plaintext.Length + TagSize];
        Header.CopyTo(envelope);
        RandomNumberGenerator.Fill(envelope.AsSpan(Header.Length, SaltSize + NonceSize));
        var header = envelope.AsSpan(0, HeaderSize);
        using var cipher = CreateCipher(password, header[..(Header.Length + SaltSize)], cancellationToken);
        cipher.Encrypt(header[^NonceSize..], plaintext, envelope.AsSpan(HeaderSize, plaintext.Length),
            envelope.AsSpan(envelope.Length - TagSize), header);
        cancellationToken.ThrowIfCancellationRequested();
        return envelope;
    }

    /// <summary>Releases plaintext only after authentication. Call off the UI thread.</summary>
    public static byte[] Unprotect(ReadOnlySpan<byte> envelope, string password, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (envelope.Length is < HeaderSize + TagSize or > MaxEnvelopeBytes || !envelope.StartsWith(Header))
        {
            throw new InvalidDataException("The protected payload format or length is invalid.");
        }

        var header = envelope[..HeaderSize];
        using var cipher = CreateCipher(password, header[..(Header.Length + SaltSize)], cancellationToken);
        var plaintext = new byte[envelope.Length - HeaderSize - TagSize];
        try
        {
            cipher.Decrypt(header[^NonceSize..], envelope[HeaderSize..^TagSize], envelope[^TagSize..], plaintext, header);
            cancellationToken.ThrowIfCancellationRequested();
            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
    }

    /// <summary>Derives one AES-256 key for a random salt prefixed by the format and version.</summary>
    internal static AesGcm CreateCipher(string password, ReadOnlySpan<byte> salt, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsSupported)
        {
            throw new PlatformNotSupportedException("AES-GCM is unavailable on this system.");
        }
        if (!IsValidPassword(password))
        {
            throw new ArgumentException("The password is blank, too long, or invalid Unicode.", nameof(password));
        }

        // The format version fixes the work factor. No untrusted field controls the KDF cost.
        Span<byte> key = stackalloc byte[32];
        try
        {
            Rfc2898DeriveBytes.Pbkdf2(password.AsSpan(), salt, key, Iterations, HashAlgorithmName.SHA256);
            cancellationToken.ThrowIfCancellationRequested();
            return new AesGcm(key, TagSize);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
