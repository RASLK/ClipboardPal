using System.Buffers.Binary;
using System.Buffers.Text;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace ClipboardPal.Core.Services;

/// <summary>
/// Transfers one already encrypted envelope after explicit pairing on a private IPv4 network
/// </summary>
public static class LanExchange
{
    private const string CodePrefix = "CP1";
    private const int TokenSize = 16;
    private const int FingerprintSize = 32;
    private const int PairingSize = TokenSize + FingerprintSize;
    private const int EncodedPairingSize = 64;
    private const int MaxCodeLength = 90;
    private const byte Receipt = 1;
    private const SslProtocols Protocols = SslProtocols.Tls12 | SslProtocols.Tls13;
    private static readonly TimeSpan ExchangeLifetime = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan HandshakeLifetime = TimeSpan.FromSeconds(8);

    /// <summary>
    /// Lists the private IPv4 addresses of active interfaces for selection by the sender
    /// </summary>
    /// <returns>The distinct addresses to offer for an explicit bind</returns>
    public static IReadOnlyList<IPAddress> GetLocalAddresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(nic => nic.OperationalStatus == OperationalStatus.Up)
            .SelectMany(nic => nic.GetIPProperties().UnicastAddresses)
            .Select(unicast => unicast.Address)
            .Where(address => IsAllowedAddress(address, allowLoopback: false))
            .Distinct()
            .OrderBy(address => address.ToString(), StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// Checks the version, address and structure of a connection code without accessing the network
    /// </summary>
    /// <param name="code">The code shown by the sender</param>
    /// <returns>Whether the code describes a supported private endpoint</returns>
    public static bool IsValidCode(string? code)
    {
        Span<byte> pairing = stackalloc byte[PairingSize];
        var valid = TryParseCode(
            code: code,
            allowLoopback: false,
            pairing: pairing,
            endpoint: out _);
        CryptographicOperations.ZeroMemory(pairing);
        return valid;
    }

    /// <summary>
    /// Serves one envelope on the selected address after the user approves an authenticated request
    /// </summary>
    /// <param name="localAddress">The selected private IPv4 address</param>
    /// <param name="envelope">The encrypted bytes to keep intact until the exchange completes</param>
    /// <param name="showCode">Displays the short-lived code once the listener is available</param>
    /// <param name="confirm">Asynchronously asks the sender to approve the paired peer and closes on cancellation</param>
    /// <param name="cancellationToken">Cancels listening, confirmation and transfer</param>
    /// <returns>True when the peer acknowledged receipt, or false when the sender declined</returns>
    public static Task<bool> SendAsync(
        IPAddress localAddress,
        byte[] envelope,
        Action<string> showCode,
        Func<IPAddress, CancellationToken, Task<bool>> confirm,
        CancellationToken cancellationToken) =>
        SendCoreAsync(
            localAddress: localAddress,
            envelope: envelope,
            showCode: showCode,
            confirm: confirm,
            allowLoopback: false,
            lifetime: ExchangeLifetime,
            cancellationToken: cancellationToken);

    /// <summary>
    /// Requests the envelope over TLS and checks the certificate fingerprint carried by the code
    /// </summary>
    /// <param name="code">The connection code obtained from the sender</param>
    /// <param name="cancellationToken">Cancels connection, pairing and receipt</param>
    /// <returns>The encrypted envelope or null when the sender declined</returns>
    public static Task<byte[]?> ReceiveAsync(string? code, CancellationToken cancellationToken) =>
        ReceiveCoreAsync(code, allowLoopback: false, cancellationToken: cancellationToken);

    /// <summary>
    /// Exercises the sender on loopback with isolated test data
    /// </summary>
    /// <param name="envelope">The synthetic payload</param>
    /// <param name="showCode">Captures the code created for the loopback listener</param>
    /// <param name="confirm">Controls the approval step in the test</param>
    /// <param name="lifetime">Bounds the test offer</param>
    /// <param name="cancellationToken">Cancels the test exchange</param>
    /// <returns>Whether the peer acknowledged receipt</returns>
    internal static Task<bool> SendOverLoopbackAsync(
        byte[] envelope,
        Action<string> showCode,
        Func<IPAddress, CancellationToken, Task<bool>> confirm,
        TimeSpan lifetime,
        CancellationToken cancellationToken) =>
        SendCoreAsync(
            localAddress: IPAddress.Loopback,
            envelope: envelope,
            showCode: showCode,
            confirm: confirm,
            allowLoopback: true,
            lifetime: lifetime,
            cancellationToken: cancellationToken);

    /// <summary>
    /// Exercises the receiver against an isolated loopback listener
    /// </summary>
    /// <param name="code">The synthetic loopback connection code</param>
    /// <param name="cancellationToken">Cancels the test exchange</param>
    /// <returns>The synthetic payload or null for a declined exchange</returns>
    internal static Task<byte[]?> ReceiveOverLoopbackAsync(string code, CancellationToken cancellationToken) =>
        ReceiveCoreAsync(code, allowLoopback: true, cancellationToken: cancellationToken);

    /// <summary>
    /// Owns the listener and credentials for the duration of a single offer
    /// </summary>
    /// <param name="localAddress">The precise bind address</param>
    /// <param name="envelope">The encrypted bytes to transfer</param>
    /// <param name="showCode">Receives the generated connection code</param>
    /// <param name="confirm">Controls whether payload bytes may be sent to the paired peer</param>
    /// <param name="allowLoopback">Selects the isolated loopback path instead of the private address policy</param>
    /// <param name="lifetime">The total deadline for the offer, including approval</param>
    /// <param name="cancellationToken">Cancels the offer</param>
    /// <returns>True for an acknowledged transfer or false for an explicit rejection</returns>
    private static async Task<bool> SendCoreAsync(
        IPAddress localAddress,
        byte[] envelope,
        Action<string> showCode,
        Func<IPAddress, CancellationToken, Task<bool>> confirm,
        bool allowLoopback,
        TimeSpan lifetime,
        CancellationToken cancellationToken)
    {
        if (!IsAllowedAddress(localAddress, allowLoopback))
        {
            throw new ArgumentException("Select a private IPv4 address.", nameof(localAddress));
        }

        if (envelope.Length is 0 or > PasswordProtection.MaxEnvelopeBytes)
        {
            throw new ArgumentException("The encrypted envelope has an invalid size.", nameof(envelope));
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pairing = new byte[PairingSize];
        using var windowsKey = OperatingSystem.IsWindows() ? CreateWindowsSigningKey() : null;
        try
        {
            using var key = OperatingSystem.IsWindows() && windowsKey is not null
                ? new ECDsaCng(windowsKey)
                : ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=ClipboardPal", key, HashAlgorithmName.SHA256);
            var now = DateTimeOffset.UtcNow;
            using var certificate = request.CreateSelfSigned(now.AddMinutes(-1), now.AddMinutes(5));
            var options = new SslServerAuthenticationOptions
            {
                ServerCertificateContext = SslStreamCertificateContext.Create(certificate, additionalCertificates: null, offline: true),
                EnabledSslProtocols = Protocols,
                AllowTlsResume = false,
            };
            RandomNumberGenerator.Fill(pairing.AsSpan(0, TokenSize));
            certificate.GetCertHash(HashAlgorithmName.SHA256).CopyTo(pairing, TokenSize);
            deadline.Token.ThrowIfCancellationRequested();
            using var listener = new TcpListener(localAddress, 0);
            listener.ExclusiveAddressUse = true;
            listener.Start(backlog: 1);
            deadline.CancelAfter(lifetime);
            deadline.Token.ThrowIfCancellationRequested();
            var endpoint = (IPEndPoint)listener.LocalEndpoint;
            showCode(FormattableString.Invariant($"{CodePrefix}:{endpoint.Address}:{endpoint.Port}:{Base64Url.EncodeToString(pairing)}"));
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(deadline.Token).ConfigureAwait(false);
                if (client.Client.RemoteEndPoint is not IPEndPoint peer || !IsAllowedAddress(peer.Address, allowLoopback))
                {
                    continue;
                }

                using var tls = new SslStream(client.GetStream());
                if (!await IsPairedPeerAsync(
                    tls: tls,
                    options: options,
                    token: pairing.AsMemory(0, TokenSize),
                    cancellationToken: deadline.Token).ConfigureAwait(false))
                {
                    continue;
                }

                // Only the paired request owns the offer from here on.
                listener.Stop();
                deadline.Token.ThrowIfCancellationRequested();
                var approved = await confirm(peer.Address, deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                var header = new byte[sizeof(int)];
                BinaryPrimitives.WriteInt32BigEndian(header, approved ? envelope.Length : 0);
                await tls.WriteAsync(header, deadline.Token).ConfigureAwait(false);
                if (!approved)
                {
                    return false;
                }

                await tls.WriteAsync(envelope, deadline.Token).ConfigureAwait(false);
                var receipt = new byte[1];
                await tls.ReadExactlyAsync(receipt, deadline.Token).ConfigureAwait(false);
                if (receipt[0] != Receipt)
                {
                    throw new InvalidDataException("The peer returned an invalid transfer receipt.");
                }

                return true;
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The connection code expired.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pairing);
            if (OperatingSystem.IsWindows() && windowsKey is not null)
            {
                ReleaseSigningKey(windowsKey.Delete);
            }
        }
    }

    /// <summary>Preserves the peer receipt or original failure when the key provider rejects deletion.</summary>
    /// <param name="delete">Deletes just the signing key created for this offer</param>
    internal static void ReleaseSigningKey(Action delete)
    {
        try
        {
            delete();
        }
        catch (CryptographicException)
        {
            // A delivered envelope cannot be recalled. Reporting a send failure could trigger a duplicate.
            Trace.TraceWarning("Windows could not remove a one-time ClipboardPal LAN signing key.");
        }
    }

    /// <summary>
    /// Creates a named signing key that Schannel can reopen outside the application process
    /// </summary>
    /// <returns>A non-exportable current-user CNG key that the offer deletes after closing TLS</returns>
    [SupportedOSPlatform("windows")]
    private static CngKey CreateWindowsSigningKey() =>
        CngKey.Create(
            algorithm: CngAlgorithm.ECDsaP256,
            keyName: $"ClipboardPal-LAN-{Guid.NewGuid():N}",
            creationParameters: new CngKeyCreationParameters
            {
                Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider,
                KeyCreationOptions = CngKeyCreationOptions.None,
                KeyUsage = CngKeyUsages.Signing,
                ExportPolicy = CngExportPolicies.None
            });

    /// <summary>
    /// Gives one incoming connection a short window to complete TLS and prove knowledge of the token
    /// </summary>
    /// <param name="tls">The incoming TLS stream</param>
    /// <param name="options">The offer's one-time certificate and TLS protocol options</param>
    /// <param name="token">The in-memory pairing token</param>
    /// <param name="cancellationToken">The deadline of the entire offer</param>
    /// <returns>Whether the peer can proceed to explicit approval</returns>
    private static async Task<bool> IsPairedPeerAsync(
        SslStream tls,
        SslServerAuthenticationOptions options,
        ReadOnlyMemory<byte> token,
        CancellationToken cancellationToken)
    {
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshake.CancelAfter(HandshakeLifetime);
        var received = new byte[TokenSize];
        try
        {
            await tls.AuthenticateAsServerAsync(options, handshake.Token).ConfigureAwait(false);
            await tls.ReadExactlyAsync(received, handshake.Token).ConfigureAwait(false);
            return CryptographicOperations.FixedTimeEquals(received, token.Span);
        }
        catch (Exception error) when (error is IOException or AuthenticationException or SocketException or OperationCanceledException)
        {
            // Failed or stalled handshakes do not consume the code.
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(received);
        }
    }

    /// <summary>
    /// Connects directly by IP, proves knowledge of the token and reads the bounded response
    /// </summary>
    /// <param name="code">The sender's connection code</param>
    /// <param name="allowLoopback">Selects the isolated loopback path instead of the private address policy</param>
    /// <param name="cancellationToken">Cancels the exchange</param>
    /// <returns>The encrypted envelope or null for a declined request</returns>
    private static async Task<byte[]?> ReceiveCoreAsync(string? code, bool allowLoopback, CancellationToken cancellationToken)
    {
        var pairing = new byte[PairingSize];
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(ExchangeLifetime);
        try
        {
            if (!TryParseCode(
                code: code,
                allowLoopback: allowLoopback,
                pairing: pairing,
                endpoint: out var endPoint))
            {
                throw new ArgumentException("Enter a valid connection code.", nameof(code));
            }

            using var client = new TcpClient(AddressFamily.InterNetwork);
            await client.ConnectAsync(endPoint.Address, endPoint.Port, deadline.Token).ConfigureAwait(false);
            if (client.Client.LocalEndPoint is not IPEndPoint local || !IsAllowedAddress(local.Address, allowLoopback))
            {
                throw new IOException("The connection requires a private IPv4 interface.");
            }

            using var tls = new SslStream(client.GetStream());
            var options = new SslClientAuthenticationOptions
            {
                TargetHost = endPoint.Address.ToString(),
                EnabledSslProtocols = Protocols,
                AllowTlsResume = false,
                CertificateChainPolicy = new X509ChainPolicy
                {
                    DisableCertificateDownloads = true,
                    RevocationMode = X509RevocationMode.NoCheck,
                },
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    certificate is not null && CryptographicOperations.FixedTimeEquals(
                        certificate.GetCertHash(HashAlgorithmName.SHA256), pairing.AsSpan(TokenSize, FingerprintSize)),
            };
            await tls.AuthenticateAsClientAsync(options, deadline.Token).ConfigureAwait(false);
            await tls.WriteAsync(pairing.AsMemory(0, TokenSize), deadline.Token).ConfigureAwait(false);
            var envelope = await ReadEnvelopeAsync(tls, deadline.Token).ConfigureAwait(false);
            if (envelope is not null)
            {
                // This confirms transport receipt only. Envelope validation and import happen later.
                await tls.WriteAsync(new byte[] { Receipt }, deadline.Token).ConfigureAwait(false);
            }

            deadline.Token.ThrowIfCancellationRequested();
            return envelope;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The exchange expired.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pairing);
        }
    }

    /// <summary>
    /// Checks the wire length before allocating an envelope and requires every declared byte
    /// </summary>
    /// <param name="stream">The stream positioned at the start of the response frame</param>
    /// <param name="cancellationToken">Cancels frame reads</param>
    /// <returns>The bounded envelope or null if the frame signals a decline</returns>
    internal static async Task<byte[]?> ReadEnvelopeAsync(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length == 0)
        {
            return null;
        }

        if (length is < 0 or > PasswordProtection.MaxEnvelopeBytes)
        {
            throw new InvalidDataException("The peer returned an invalid envelope size.");
        }

        var envelope = new byte[length];
        await stream.ReadExactlyAsync(envelope, cancellationToken).ConfigureAwait(false);
        return envelope;
    }

    /// <summary>
    /// Decodes the bounded versioned code into a permitted IP endpoint and the pairing bytes
    /// </summary>
    /// <param name="code">The pasted or manually entered code</param>
    /// <param name="allowLoopback">Selects the isolated loopback address policy</param>
    /// <param name="pairing">The destination span for the token and fingerprint</param>
    /// <param name="endpoint">The IP endpoint when parsing succeeds</param>
    /// <returns>Whether all code fields were valid</returns>
    private static bool TryParseCode(
        string? code,
        bool allowLoopback,
        Span<byte> pairing,
        [NotNullWhen(true)] out IPEndPoint? endpoint)
    {
        endpoint = null;
        if (code is null || code.Length > MaxCodeLength + 16)
        {
            return false;
        }

        var parts = code.Trim().Split(':');
        if (parts.Length != 4 || parts[0] != CodePrefix ||
            !IPAddress.TryParse(parts[1], out var address) || !IsAllowedAddress(address, allowLoopback) ||
            parts[1] != address.ToString() ||
            !int.TryParse(
                s: parts[2],
                style: NumberStyles.None,
                provider: CultureInfo.InvariantCulture,
                result: out var port) ||
            port is < 1 or > IPEndPoint.MaxPort ||
            parts[3].Length != EncodedPairingSize || !Base64Url.IsValid(parts[3]) ||
            !Base64Url.TryDecodeFromChars(parts[3], pairing, out var written) || written != PairingSize)
        {
            return false;
        }

        endpoint = new IPEndPoint(address, port);
        return true;
    }

    /// <summary>
    /// Applies the RFC 1918 IPv4 policy to production connections and confines fixture sockets to loopback
    /// </summary>
    /// <param name="address">The address to check</param>
    /// <param name="allowLoopback">Selects the isolated loopback path</param>
    /// <returns>Whether the address is permitted for the current path</returns>
    private static bool IsAllowedAddress(IPAddress address, bool allowLoopback)
    {
        if (allowLoopback)
        {
            return address.Equals(IPAddress.Loopback);
        }

        Span<byte> bytes = stackalloc byte[4];
        return address.AddressFamily == AddressFamily.InterNetwork && address.TryWriteBytes(bytes, out _) &&
            (bytes[0] == 10 || bytes[0] == 172 && bytes[1] is >= 16 and <= 31 || bytes[0] == 192 && bytes[1] == 168);
    }
}
