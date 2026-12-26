using System.Net;
using System.Security.Cryptography;
using System.Text;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed class ClipExchangeTests
{
    /// <summary>Protects exactly one literal UTF-8 message and checks the authenticated time window.</summary>
    [Fact]
    public void TransferRejectsChangesAndExpiredOrFutureMessages()
    {
        const string text = "  <strong>雪</strong>\r\nTest 👋\t";
        var password = Guid.NewGuid().ToString();
        var now = DateTimeOffset.FromUnixTimeSeconds(1_750_000_000);
        var envelope = ClipExchange.Pack(text, password, now, default);
        Assert.Equal(-1, envelope.AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)));
        var actual = ClipExchange.Unpack(envelope, password, now, default);
        Assert.Equal(text, actual.Text);
        Assert.NotEqual(Guid.Empty, actual.TransferId);
        Assert.Equal(now, actual.CreatedUtc);
        Assert.True(ClipExchange.IsCurrent(actual, now.AddDays(7).AddSeconds(-1)));
        Assert.False(ClipExchange.IsCurrent(actual, now.AddMinutes(-6)));
        Assert.Throws<ExchangeExpiredException>(() => ClipExchange.Unpack(envelope, password, now.AddDays(7), default));
        Assert.ThrowsAny<CryptographicException>(() => ClipExchange.Unpack(envelope, Guid.NewGuid().ToString(), now, default));
        envelope[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => ClipExchange.Unpack(envelope, password, now, default));
    }

    /// <summary>Stops malformed text and oversized messages without truncating them.</summary>
    [Fact]
    public async Task BoundsApplyBeforeEncryptionAndBeforeDecoding()
    {
        Assert.False(ClipExchange.CanShare(" \t "));
        Assert.False(ClipExchange.CanShare("\ud800"));
        Assert.False(ClipExchange.CanShare("abc\0def"));
        Assert.True(ClipExchange.CanShare(new string('x', 65536)));
        Assert.False(ClipExchange.CanShare(new string('x', 65537)));
        Assert.False(ClipExchange.CanShare(new string('雪', 21846)));
        await using var endless = new MemoryStream(new byte[PasswordProtection.MaxEnvelopeBytes * 2]);
        await Assert.ThrowsAsync<InvalidDataException>(() => ClipExchange.ReadAsync(endless, default));
        Assert.Equal(PasswordProtection.MaxEnvelopeBytes + 1, endless.Position);
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => ClipExchange.Pack("text", string.Empty, default, stopped.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ClipExchange.ReadAsync(endless, stopped.Token));
    }

    /// <summary>Rejects malformed authenticated content without producing a preview or leaking it in an error.</summary>
    [Theory]
    [InlineData(0, 3)]
    [InlineData(25, 0)]
    [InlineData(25, 255)]
    public void UnknownVersionNulAndInvalidUtf8AreRejected(int offset, byte invalid)
    {
        var password = Guid.NewGuid().ToString();
        var now = DateTimeOffset.UtcNow;
        var body = PasswordProtection.Unprotect(ClipExchange.Pack("test", password, now, default), password);
        body[offset] = invalid;
        var input = PasswordProtection.Protect(body, password);
        Assert.Throws<InvalidDataException>(() => ClipExchange.Unpack(input, password, now, default));
    }

    /// <summary>Blocks credentials in the URL, ambiguous base paths and insecure transports before connecting.</summary>
    [Theory]
    [InlineData("http://server.invalid/")]
    [InlineData("https://name@server.invalid/")]
    [InlineData("https://server.invalid/share#object")]
    [InlineData("https://server.invalid/share?value=1")]
    [InlineData("https://server.invalid\\share")]
    [InlineData("ftp://server.invalid/")]
    [InlineData("//server.invalid/")]
    [InlineData("https://server.invalid:0/")]
    public async Task InvalidCollectionsNeverStartARequest(string input)
    {
        Assert.False(WebDavExchange.IsCollection(input));
        var web = new WebDavExchange(() => throw new InvalidOperationException());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            web.PutAsync(input, WebDavExchange.NewCode(), [1], "", "", default));
    }

    /// <summary>Checks method, create-only precondition, status mapping and disposal without calling a live server.</summary>
    [Theory]
    [InlineData(HttpStatusCode.Created, true)]
    [InlineData(HttpStatusCode.OK, false)]
    [InlineData(HttpStatusCode.Accepted, false)]
    [InlineData(HttpStatusCode.Redirect, false)]
    [InlineData(HttpStatusCode.PreconditionFailed, false)]
    public async Task ServerRequiresANewObjectAndSendsOnlyOneRequest(HttpStatusCode status, bool accepted)
    {
        var requests = 0;
        var code = WebDavExchange.NewCode();
        var web = new WebDavExchange(() => new ExchangeHandler(async (request, token) =>
        {
            requests++;
            Assert.Equal(HttpMethod.Put, request.Method);
            Assert.Equal("https://server.invalid/private/" + code + ".clipshare", request.RequestUri!.AbsoluteUri);
            Assert.Equal("*", Assert.Single(request.Headers.IfNoneMatch).Tag);
            Assert.True(request.Headers.CacheControl!.NoStore);
            Assert.Equal("Basic", request.Headers.Authorization?.Scheme);
            Assert.Equal(new byte[] { 1, 7, 3 }, await request.Content!.ReadAsByteArrayAsync(token));
            return new HttpResponseMessage(status);
        }));
        var operation = web.PutAsync("https://server.invalid/private", code, [1, 7, 3],
            "fixture", Guid.NewGuid().ToString(), default);
        if (accepted)
        {
            await operation;
        }
        else
        {
            var failure = await Assert.ThrowsAsync<HttpRequestException>(() => operation);
            Assert.Equal(status, failure.StatusCode);
        }
        Assert.Equal(1, requests);
    }

    /// <summary>Never imports a partial object, reads a second response or follows a redirect.</summary>
    [Theory]
    [InlineData(HttpStatusCode.PartialContent, 1)]
    [InlineData(HttpStatusCode.Found, 1)]
    [InlineData(HttpStatusCode.OK, 0)]
    [InlineData(HttpStatusCode.OK, 2)]
    [InlineData(HttpStatusCode.OK, int.MaxValue)]
    public async Task ServerRequiresACompleteBoundedBody(HttpStatusCode status, int length)
    {
        var requests = 0;
        var web = new WebDavExchange(() => new ExchangeHandler((request, _) =>
        {
            requests++;
            Assert.Null(request.Headers.Authorization);
            var response = new HttpResponseMessage(status) { Content = new ByteArrayContent([1]) };
            response.Content.Headers.ContentLength = length;
            return Task.FromResult(response);
        }));
        var operation = web.GetAsync("https://server.invalid", WebDavExchange.NewCode(), "", "", default);
        if (status == HttpStatusCode.OK)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => operation);
        }
        else
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => operation);
        }
        Assert.Equal(1, requests);
    }

    /// <summary>Cancellation reaches body reads after response headers have been accepted.</summary>
    [Fact]
    public async Task ServerCancellationStopsAnUnfinishedBody()
    {
        using var source = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var stream = new BlockedBody();
        var web = new WebDavExchange(() => new ExchangeHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) })));
        var operation = web.GetAsync("https://server.invalid", WebDavExchange.NewCode(), "", "", source.Token);
        await stream.Entered.Task.WaitAsync(source.Token);
        source.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.True(stream.Disposed);
    }

    private sealed class BlockedBody : MemoryStream
    {
        public override bool CanSeek => false;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Disposed { get; private set; }

        /// <summary>Models a stalled chunked server that supplied successful headers.</summary>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        /// <summary>Records release of the outstanding response body.</summary>
        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}

/// <summary>Routes test requests directly to a synthetic WebDAV origin.</summary>
/// <param name="handle">The in-memory server for one exchange.</param>
internal sealed class ExchangeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handle)
    : HttpMessageHandler
{
    /// <summary>Exposes the final request and cancellation token to the synthetic origin.</summary>
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        handle(request, cancellationToken);
}
