using System.Buffers.Binary;
using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed class LanExchangeTests
{
    private static readonly TimeSpan TestLifetime = TimeSpan.FromSeconds(15);

    /// <summary>Key provider errors cannot erase a transfer receipt or replace a cancellation during teardown.</summary>
    [Fact]
    public void KeyCleanupPreservesTheTransferOutcome()
    {
        var attempts = 0;
        void FailDeletion()
        {
            attempts++;
            throw new CryptographicException();
        }

        LanExchange.ReleaseSigningKey(FailDeletion);
        var cancelled = new OperationCanceledException();
        void CancelTransfer()
        {
            try
            {
                throw cancelled;
            }
            finally
            {
                LanExchange.ReleaseSigningKey(FailDeletion);
            }
        }
        Assert.Same(cancelled, Assert.Throws<OperationCanceledException>(CancelTransfer));
        Assert.Equal(2, attempts);
        Assert.Throws<InvalidOperationException>(() =>
            LanExchange.ReleaseSigningKey(() => throw new InvalidOperationException()));
    }

    /// <summary>
    /// Validates only canonical private IPv4 endpoints and recognizes the code version before any network access
    /// </summary>
    /// <param name="prefix">The synthetic version, address and port without the pairing field</param>
    /// <param name="valid">Whether the endpoint should be accepted by production validation</param>
    [Theory]
    [InlineData("CP1:10.20.30.40:8443", true)]
    [InlineData("CP1:172.16.0.1:1", true)]
    [InlineData("CP1:172.31.0.1:65535", true)]
    [InlineData("CP1:192.168.10.24:55431", true)]
    [InlineData("CP1:172.15.0.1:80", false)]
    [InlineData("CP1:172.32.0.1:80", false)]
    [InlineData("CP1:192.168.1:80", false)]
    [InlineData("CP1:127.0.0.1:80", false)]
    [InlineData("CP1:0.0.0.0:80", false)]
    [InlineData("CP1:8.8.8.8:80", false)]
    [InlineData("CP1:[::ffff:192.168.7.7]:80", false)]
    [InlineData("CP1:localhost:80", false)]
    [InlineData("CP1:192.168.0.1:0", false)]
    [InlineData("CP1:192.168.0.1:65536", false)]
    [InlineData("CP2:192.168.0.1:80", false)]
    public void OnlyVersionedPrivateEndpointsValidate(string prefix, bool valid)
    {
        Assert.Equal(valid, LanExchange.IsValidCode($"  {prefix}:{new string('A', 64)}\n"));
        Assert.False(LanExchange.IsValidCode($"{prefix}:{new string('?', 64)}"));
        Assert.False(LanExchange.IsValidCode(new string('A', 1000)));
        Assert.False(LanExchange.IsValidCode(null));
    }

    /// <summary>
    /// Transfers a maximum-sized synthetic envelope only after approval and consumes the offer once
    /// </summary>
    [Fact]
    public async Task MaximumEnvelopeWaitsForApprovalAndCanBeReceivedOnlyOnce()
    {
        using var lifetime = new CancellationTokenSource(TestLifetime);
        var code = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = new TaskCompletionSource<IPAddress>(TaskCreationOptions.RunContinuationsAsynchronously);
        var approved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var envelope = new byte[PasswordProtection.MaxEnvelopeBytes];
        new Random(7).NextBytes(envelope);
        var send = LanExchange.SendOverLoopbackAsync(
            envelope: envelope,
            showCode: code.SetResult,
            confirm: (address, _) =>
        {
            request.SetResult(address);
            return approved.Task;
        },
            lifetime: TestLifetime,
            cancellationToken: lifetime.Token);

        var connectionCode = await code.Task.WaitAsync(lifetime.Token);
        var receive = LanExchange.ReceiveOverLoopbackAsync(connectionCode, lifetime.Token);
        Assert.Equal(IPAddress.Loopback, await request.Task.WaitAsync(lifetime.Token));
        Assert.False(receive.IsCompleted);
        await Assert.ThrowsAsync<SocketException>(() => LanExchange.ReceiveOverLoopbackAsync(connectionCode, lifetime.Token));
        approved.SetResult(true);
        Assert.Equal(envelope, await receive);
        Assert.True(await send);
    }

    /// <summary>
    /// Checks that declining an authenticated request delivers no payload
    /// </summary>
    [Fact]
    public async Task ExplicitDeclineReturnsNoEnvelope()
    {
        using var lifetime = new CancellationTokenSource(TestLifetime);
        var code = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = LanExchange.SendOverLoopbackAsync(
            envelope: [1, 2, 3],
            showCode: code.SetResult,
            confirm: (_, _) => Task.FromResult(false),
            lifetime: TestLifetime,
            cancellationToken: lifetime.Token);

        Assert.Null(await LanExchange.ReceiveOverLoopbackAsync(await code.Task.WaitAsync(lifetime.Token), lifetime.Token));
        Assert.False(await send);
        await AssertFreshRoundTripAsync(lifetime.Token);
    }

    /// <summary>
    /// Checks that a wrong fingerprint or pairing token cannot reach approval or consume the offer
    /// </summary>
    [Fact]
    public async Task WrongFingerprintAndTokenDoNotPair()
    {
        using var lifetime = new CancellationTokenSource(TestLifetime);
        var code = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = 0;
        var send = LanExchange.SendOverLoopbackAsync(
            envelope: [42],
            showCode: code.SetResult,
            confirm: (_, _) =>
        {
            Interlocked.Increment(ref requests);
            return Task.FromResult(true);
        },
            lifetime: TestLifetime,
            cancellationToken: lifetime.Token);
        var connectionCode = await code.Task.WaitAsync(lifetime.Token);

        await Assert.ThrowsAsync<AuthenticationException>(() =>
            LanExchange.ReceiveOverLoopbackAsync(ChangePairingByte(connectionCode, 16), lifetime.Token));
        var failure = await Record.ExceptionAsync(() =>
            LanExchange.ReceiveOverLoopbackAsync(ChangePairingByte(connectionCode, 0), lifetime.Token));
        Assert.IsAssignableFrom<IOException>(failure);
        Assert.Equal(0, Volatile.Read(ref requests));
        Assert.Equal(new byte[] { 42 }, await LanExchange.ReceiveOverLoopbackAsync(connectionCode, lifetime.Token));
        Assert.True(await send);
        Assert.Equal(1, Volatile.Read(ref requests));
    }

    /// <summary>
    /// Closes a rejected TLS offer on cancellation and completes a fresh transfer afterward
    /// </summary>
    [Fact]
    public async Task CancelAfterRejectedFingerprintClosesOffer()
    {
        using var lifetime = new CancellationTokenSource(TestLifetime);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var code = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = LanExchange.SendOverLoopbackAsync(
            envelope: [42],
            showCode: code.SetResult,
            confirm: (_, _) => Task.FromResult(true),
            lifetime: TestLifetime,
            cancellationToken: stop.Token);
        var connectionCode = await code.Task.WaitAsync(lifetime.Token);

        await Assert.ThrowsAsync<AuthenticationException>(() =>
            LanExchange.ReceiveOverLoopbackAsync(ChangePairingByte(connectionCode, 16), lifetime.Token));
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        await Assert.ThrowsAsync<SocketException>(() => LanExchange.ReceiveOverLoopbackAsync(connectionCode, lifetime.Token));
        await AssertFreshRoundTripAsync(lifetime.Token);
    }

    /// <summary>
    /// Cancels the open listener and prevents a later connection using its code
    /// </summary>
    [Fact]
    public async Task CancelWhileListeningClosesTheListener()
    {
        using var lifetime = new CancellationTokenSource(TestLifetime);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var code = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = LanExchange.SendOverLoopbackAsync(
            envelope: [42],
            showCode: code.SetResult,
            confirm: (_, _) => Task.FromResult(true),
            lifetime: TestLifetime,
            cancellationToken: stop.Token);
        var connectionCode = await code.Task.WaitAsync(lifetime.Token);

        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        await Assert.ThrowsAsync<SocketException>(() => LanExchange.ReceiveOverLoopbackAsync(connectionCode, lifetime.Token));
    }

    /// <summary>
    /// Checks that an offer expires while waiting and closes an in-progress unauthenticated connection
    /// </summary>
    [Fact]
    public async Task TimeoutClosesOfferAndStalledHandshake()
    {
        using var lifetime = new CancellationTokenSource(TestLifetime);
        var code = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = LanExchange.SendOverLoopbackAsync(
            envelope: [42],
            showCode: code.SetResult,
            confirm: (_, _) => Task.FromResult(true),
            lifetime: TimeSpan.FromSeconds(2),
            cancellationToken: lifetime.Token);
        var connectionCode = await code.Task.WaitAsync(lifetime.Token);
        using var client = new TcpClient(AddressFamily.InterNetwork);
        var port = int.Parse(connectionCode.Split(':')[2], CultureInfo.InvariantCulture);
        await client.ConnectAsync(IPAddress.Loopback, port, lifetime.Token);

        await Assert.ThrowsAsync<TimeoutException>(() => send);
        try
        {
            Assert.Equal(0, await client.GetStream().ReadAsync(new byte[1], lifetime.Token));
        }
        catch (IOException error)
        {
            Assert.IsType<SocketException>(error.InnerException);
        }

        await Assert.ThrowsAsync<SocketException>(() => LanExchange.ReceiveOverLoopbackAsync(connectionCode, lifetime.Token));
        await AssertFreshRoundTripAsync(lifetime.Token);
    }

    /// <summary>
    /// Cancels a pending approval and discards a late approval without delivering content
    /// </summary>
    [Fact]
    public async Task CancelWhileAwaitingApprovalDoesNotSend()
    {
        using var lifetime = new CancellationTokenSource(TestLifetime);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var code = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var approved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = LanExchange.SendOverLoopbackAsync(
            envelope: [42],
            showCode: code.SetResult,
            confirm: (_, token) =>
        {
            request.SetResult(token);
            return approved.Task;
        },
            lifetime: TestLifetime,
            cancellationToken: stop.Token);
        var receive = LanExchange.ReceiveOverLoopbackAsync(await code.Task.WaitAsync(lifetime.Token), lifetime.Token);
        var confirmToken = await request.Task.WaitAsync(lifetime.Token);

        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        Assert.True(confirmToken.IsCancellationRequested);
        approved.SetResult(true);
        Assert.IsAssignableFrom<IOException>(await Record.ExceptionAsync(() => receive));
        await AssertFreshRoundTripAsync(lifetime.Token);
    }

    /// <summary>
    /// Closes the listener and any paired stream when a sender callback fails
    /// </summary>
    /// <param name="failWhenShowingCode">Whether the setup callback fails before any client connects</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CallbackFailureClosesOffer(bool failWhenShowingCode)
    {
        using var lifetime = new CancellationTokenSource(TestLifetime);
        var code = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new InvalidOperationException("Synthetic callback failure.");
        var send = LanExchange.SendOverLoopbackAsync(
            envelope: [42],
            showCode: value =>
            {
                code.SetResult(value);
                if (failWhenShowingCode)
                {
                    throw failure;
                }
            },
            confirm: (_, _) => throw failure,
            lifetime: TestLifetime,
            cancellationToken: lifetime.Token);

        var connectionCode = await code.Task.WaitAsync(lifetime.Token);
        var receive = failWhenShowingCode ? null : LanExchange.ReceiveOverLoopbackAsync(connectionCode, lifetime.Token);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => send));
        if (receive is not null)
        {
            Assert.IsAssignableFrom<IOException>(await Record.ExceptionAsync(() => receive));
        }

        await Assert.ThrowsAsync<SocketException>(() => LanExchange.ReceiveOverLoopbackAsync(connectionCode, lifetime.Token));
        await AssertFreshRoundTripAsync(lifetime.Token);
    }

    /// <summary>
    /// Cancels the receiver while it is blocked on the sender's approval
    /// </summary>
    [Fact]
    public async Task ReceiverCanCancelWhileWaitingForApproval()
    {
        using var lifetime = new CancellationTokenSource(TestLifetime);
        using var stopSender = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        using var stopReceiver = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var code = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var approved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = LanExchange.SendOverLoopbackAsync(
            envelope: [42],
            showCode: code.SetResult,
            confirm: (_, token) =>
        {
            request.SetResult(true);
            return approved.Task.WaitAsync(token);
        },
            lifetime: TestLifetime,
            cancellationToken: stopSender.Token);
        var receive = LanExchange.ReceiveOverLoopbackAsync(await code.Task.WaitAsync(lifetime.Token), stopReceiver.Token);
        await request.Task.WaitAsync(lifetime.Token);

        stopReceiver.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => receive);
        stopSender.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
    }

    /// <summary>
    /// Refuses an oversized envelope before publishing a connection code
    /// </summary>
    [Fact]
    public async Task OversizedOutgoingEnvelopeNeverPublishesCode()
    {
        var envelope = new byte[PasswordProtection.MaxEnvelopeBytes + 1];
        var codeWasPublished = false;
        await Assert.ThrowsAsync<ArgumentException>(() => LanExchange.SendOverLoopbackAsync(
            envelope: envelope,
            showCode: _ => codeWasPublished = true,
            confirm: (_, _) => Task.FromResult(true),
            lifetime: TestLifetime,
            cancellationToken: CancellationToken.None));
        Assert.False(codeWasPublished);
    }

    /// <summary>
    /// Rejects frame sizes outside the envelope bound before reading or allocating a body
    /// </summary>
    /// <param name="size">The advertised frame length</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(PasswordProtection.MaxEnvelopeBytes + 1)]
    [InlineData(int.MaxValue)]
    public async Task RejectsInvalidFrameLength(int size)
    {
        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(header, size);
        using var stream = new MemoryStream(header);
        await Assert.ThrowsAsync<InvalidDataException>(() => LanExchange.ReadEnvelopeAsync(stream, CancellationToken.None));
    }

    /// <summary>
    /// Rejects a payload missing part of the declared frame
    /// </summary>
    [Fact]
    public async Task RejectsTruncatedFrame()
    {
        using var stream = new MemoryStream([0, 0, 0, 2, 42]);
        await Assert.ThrowsAsync<EndOfStreamException>(() => LanExchange.ReadEnvelopeAsync(stream, CancellationToken.None));
    }

    /// <summary>
    /// Verifies that a new offer can finish a pinned TLS transfer after an earlier offer closed
    /// </summary>
    /// <param name="cancellationToken">The enclosing test deadline</param>
    private static async Task AssertFreshRoundTripAsync(CancellationToken cancellationToken)
    {
        var code = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var send = LanExchange.SendOverLoopbackAsync(
            envelope: [42],
            showCode: code.SetResult,
            confirm: (_, _) => Task.FromResult(true),
            lifetime: TestLifetime,
            cancellationToken: cancellationToken);

        var received = await LanExchange.ReceiveOverLoopbackAsync(await code.Task.WaitAsync(cancellationToken), cancellationToken);
        Assert.Equal(new byte[] { 42 }, received);
        Assert.True(await send);
    }

    /// <summary>
    /// Alters only one synthetic pairing or fingerprint byte without exposing the original code
    /// </summary>
    /// <param name="code">The ephemeral loopback code</param>
    /// <param name="offset">The position in the combined token and fingerprint field</param>
    /// <returns>A code for the same endpoint with mismatched pairing data</returns>
    private static string ChangePairingByte(string code, int offset)
    {
        var delimiter = code.LastIndexOf(':') + 1;
        var pairing = Base64Url.DecodeFromChars(code.AsSpan(delimiter));
        pairing[offset] ^= 0x80;
        return code[..delimiter] + Base64Url.EncodeToString(pairing);
    }
}
