using System.Security.Cryptography;
using System.Text;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed class PasswordProtectionTests
{
    /// <summary>Checks exact content, independent salts and nonces, and rejection of the wrong password or modified payload.</summary>
    [Fact]
    public void TextEnvelopeRequiresAuthentication()
    {
        const string password = "Synthetic text checker 🔑";
        var sample = Encoding.UTF8.GetBytes("Synthetic selected text 日本語");
        var first = PasswordProtection.Protect(sample, password);
        var second = PasswordProtection.Protect(sample, password);
        Assert.False(first.AsSpan().SequenceEqual(second));
        Assert.Equal(sample, PasswordProtection.Unprotect(first, password));
        Assert.ThrowsAny<CryptographicException>(() => PasswordProtection.Unprotect(first, "different synthetic password"));
        second[^1] ^= 0x10;
        Assert.ThrowsAny<CryptographicException>(() => PasswordProtection.Unprotect(second, password));
        Assert.ThrowsAny<CryptographicException>(() => PasswordProtection.Unprotect(first[..^1], password));
    }

    /// <summary>Enforces payload and password limits and disallows cancellation from returning plaintext.</summary>
    [Fact]
    public void TextEnvelopeHasBoundedInputs()
    {
        const string password = "Synthetic checker";
        Assert.False(PasswordProtection.IsValidPassword(" \t"));
        Assert.False(PasswordProtection.IsValidPassword("\uD800x"));
        Assert.False(PasswordProtection.IsValidPassword(new string('x', PasswordProtection.MaxPasswordLength + 1)));
        Assert.True(PasswordProtection.IsValidPassword(new string('x', PasswordProtection.MaxPasswordLength)));

        var outsideLimit = new byte[PasswordProtection.MaxPayloadBytes + 1];
        Assert.Throws<InvalidDataException>(() => PasswordProtection.Protect(outsideLimit, password));
        var invalidEnvelope = new byte[PasswordProtection.MaxEnvelopeBytes + 1];
        Assert.Throws<InvalidDataException>(() => PasswordProtection.Unprotect(invalidEnvelope, password));

        var maximum = outsideLimit[..^1];
        var envelope = PasswordProtection.Protect(maximum, password);
        Assert.Equal(PasswordProtection.MaxEnvelopeBytes, envelope.Length);
        Assert.Equal(maximum, PasswordProtection.Unprotect(envelope, password));
        Assert.Empty(PasswordProtection.Unprotect(PasswordProtection.Protect([], password), password));
        using var request = new CancellationTokenSource();
        request.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => PasswordProtection.Unprotect(envelope, password, request.Token));
        Assert.ThrowsAny<OperationCanceledException>(() => PasswordProtection.Protect(maximum, password, request.Token));
    }
}
