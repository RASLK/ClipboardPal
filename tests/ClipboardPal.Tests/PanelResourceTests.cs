using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

[Collection("History profile")]
public sealed class PanelResourceTests
{
    /// <summary>Checks the effective local controls without reading or changing the system clipboard.</summary>
    [Fact]
    public async Task ObservationStateExplainsEmptyHistoryAndTheAvailableTrayAction()
    {
        var settings = new AppSettings();
        var text = new LocalizationService();
        var platform = new StubPlatform();
        await using var model = new MainViewModel(new HistoryStore(), settings, new ClipQueueService(),
            platform, platform, platform, platform, platform, text);
        await model.HistoryLoaded.WaitAsync(TimeSpan.FromSeconds(10));
        var changes = new List<string?>();
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        foreach (var language in Enum.GetValues<UiLanguage>())
        {
            text.SetLanguage(language);
            Assert.Equal(text["observe.empty"], model.EmptyMessage);
            Assert.Equal(text["observe.pause"], App.ObservationMenuLabel(model, settings, text));
            settings.CaptureImages = false;
            Assert.Equal(text["observe.empty.text"], model.EmptyMessage);
            settings.Privacy.Pause(TimeSpan.FromMinutes(15));
            try
            {
                Assert.Equal(text["observe.resume"], App.ObservationMenuLabel(model, settings, text));
                Assert.Equal(string.Format(text["observe.paused"], settings.Privacy.Until!.Value.LocalDateTime),
                    model.EmptyMessage);
                changes.Clear();
                settings.PermissionClipboardRead = false;
                Assert.Contains(nameof(model.EmptyMessage), changes);
                Assert.Equal(text["observe.blocked.help"], model.EmptyMessage);
                settings.ClipboardMonitoringEnabled = false;
                Assert.Equal(text["observe.off.help"], model.EmptyMessage);
                Assert.Contains(text["tray.settings"], App.ObservationMenuLabel(model, settings, text));
                settings.PermissionClipboardRead = true;
                Assert.Equal(text["observe.off.help"], model.EmptyMessage);
                settings.ClipboardMonitoringEnabled = true;
                Assert.Equal(text["observe.resume"], App.ObservationMenuLabel(model, settings, text));
            }
            finally
            {
                settings.Privacy.Resume();
            }
            settings.CaptureImages = true;
        }
    }

    /// <summary>Checks that queued cards and localization can outlive a disposed panel without notifying it.</summary>
    [Fact]
    public async Task DisposedPanelUnsubscribesFromItsSharedServices()
    {
        var localization = new LocalizationService();
        var queue = new ClipQueueService();
        var platform = new StubPlatform();
        await using var model = new MainViewModel(new HistoryStore(), new AppSettings(), queue, platform, platform,
            platform, platform, platform, localization);
        var historyLoaded = typeof(MainViewModel).GetProperty("HistoryLoaded", BindingFlags.Instance | BindingFlags.NonPublic);
        await Assert.IsAssignableFrom<Task>(historyLoaded?.GetValue(model)).WaitAsync(TimeSpan.FromSeconds(10));

        var changes = new List<string?>();
        model.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        model.Loc.PropertyChanged += (_, args) => changes.Add(args.PropertyName);
        localization.SetLanguage(UiLanguage.Russian);
        Assert.Contains(nameof(model.EmptyMessage), changes);
        Assert.Contains("Item", changes);

        await model.DisposeAsync();
        changes.Clear();
        localization.SetLanguage(UiLanguage.German);
        queue.Toggle(new ClipItem { Type = ClipItemType.Text, Text = "synthetic queue item" });
        Assert.Empty(changes);
    }

    /// <summary>Updates the exact preview text of a retained card without replacing the results or notifying cards outside them.</summary>
    [Fact]
    public async Task PreviewLengthChangeNotifiesOnlyExistingResults()
    {
        var previousLength = ClipItem.GlobalPreviewLength;
        try
        {
            var settings = new AppSettings { PreviewLength = 12, PopupItemLimit = 1 };
            var platform = new StubPlatform();
            await using var model = new MainViewModel(new HistoryStore(), settings, new ClipQueueService(),
                platform, platform, platform, platform, platform, new LocalizationService());
            var historyLoaded = typeof(MainViewModel).GetProperty("HistoryLoaded", BindingFlags.Instance | BindingFlags.NonPublic);
            await Assert.IsAssignableFrom<Task>(historyLoaded?.GetValue(model)).WaitAsync(TimeSpan.FromSeconds(10));
            var offscreen = new ClipItem { Type = ClipItemType.Text, Text = "panel fixture 42" };
            var visible = new ClipItem { Type = ClipItemType.Text, Text = "panel fixture 77" };
            model.Items.Insert(0, offscreen);
            model.Items.Insert(0, visible);
            model.SearchText = "panel fixture";
            await model.AwaitSearchAsync().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Same(visible, Assert.Single(model.FilteredItems));

            var observedPreviews = new List<string>();
            var offscreenChanged = false;
            var resultsChanged = false;
            visible.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ClipItem.PreviewText))
                {
                    observedPreviews.Add(visible.PreviewText);
                }
            };
            offscreen.PropertyChanged += (_, args) => offscreenChanged |= args.PropertyName == nameof(ClipItem.PreviewText);
            model.FilteredItems.CollectionChanged += (_, _) => resultsChanged = true;

            settings.PreviewLength = 5;

            Assert.Equal("panel", Assert.Single(observedPreviews));
            Assert.False(offscreenChanged);
            Assert.False(resultsChanged);
            Assert.False(model.IsSearching);
            Assert.Same(visible, Assert.Single(model.FilteredItems));
            Assert.Equal("panel", offscreen.PreviewText);
        }
        finally
        {
            ClipItem.GlobalPreviewLength = previousLength;
        }
    }

    /// <summary>Checks that a large response supplies metadata from its prefix and releases the unread body.</summary>
    [Fact]
    public async Task LinkPreviewReadsOnlyTheBoundedPrefixAndDisposesTheBody()
    {
        var header = Encoding.Latin1.GetBytes("<title>café &amp; tea</title><meta property='og:description' content='descr'>");
        var body = new SyntheticBody(header, 64 * 1024 * 1024);
        using var client = CreateClient(body, "text/html; charset=iso-8859-1");

        var preview = await CreateLinkPreviewService(client)
            .FetchAsync("https://example.test/clip");

        Assert.NotNull(preview);
        Assert.Equal("café & tea", preview.Title);
        Assert.Equal("descr", preview.Description);
        Assert.InRange(body.BytesRead, 512_000, 513_024);
        Assert.True(body.WasDisposed);
    }

    /// <summary>Checks that caller cancellation and the service deadline both close a stalled response body.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LinkPreviewCancelsAStalledResponseBody(bool cancelByCaller)
    {
        var body = new SyntheticBody([], 0, stall: true);
        using var client = CreateClient(body, "text/html");
        using var cancellation = new CancellationTokenSource();
        var fetch = CreateLinkPreviewService(client).FetchAsync("https://example.test/slow", cancellation.Token);

        try
        {
            await body.Reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (cancelByCaller)
            {
                cancellation.Cancel();
            }

            Assert.Null(await fetch.WaitAsync(TimeSpan.FromSeconds(cancelByCaller ? 5 : 10)));
            Assert.True(body.WasDisposed);
        }
        finally
        {
            cancellation.Cancel();
        }
    }

    /// <summary>Creates a link preview service with an in-memory transport for isolated tests.</summary>
    private static LinkPreviewService CreateLinkPreviewService(HttpClient client) =>
        (LinkPreviewService)Activator.CreateInstance(typeof(LinkPreviewService), BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null, args: [client], culture: null)!;

    /// <summary>Creates an HTTP client backed by a single synthetic response.</summary>
    private static HttpClient CreateClient(Stream body, string contentType) => new(new SyntheticHttpHandler(body, contentType));

    /// <summary>
    /// Supplies a test-owned streaming response through the HTTP client without using the network
    /// </summary>
    /// <param name="body">The content stream returned by the single synthetic response</param>
    /// <param name="contentType">The media type and optional character encoding advertised by the response</param>
    private sealed class SyntheticHttpHandler(Stream body, string contentType) : HttpMessageHandler
    {
        /// <summary>Returns headers and a streaming body without any network work.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = new StreamContent(body);
            content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    /// <summary>
    /// Generates padded content on demand and records reads and disposal for the assertions
    /// </summary>
    /// <param name="header">The metadata bytes returned at the beginning of the response body</param>
    /// <param name="length">The total generated response length in bytes</param>
    /// <param name="stall">Whether asynchronous reads must wait until cancellation</param>
    private sealed class SyntheticBody(byte[] header, int length, bool stall = false) : Stream
    {
        public int BytesRead { get; private set; }
        public bool WasDisposed { get; private set; }
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        /// <summary>Writes the metadata once followed by synthetic padding without storing the whole response.</summary>
        public override int Read(byte[] buffer, int offset, int count) => ReadInto(buffer.AsSpan(offset, count));

        /// <summary>Provides synthetic bytes or waits for cancellation, according to the test scenario.</summary>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Reading.TrySetResult();
            if (stall)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            return ReadInto(buffer.Span);
        }

        /// <summary>Populates a requested chunk and counts exactly how much the consumer read.</summary>
        private int ReadInto(Span<byte> buffer)
        {
            var count = Math.Min(buffer.Length, length - BytesRead);
            buffer[..count].Fill((byte)' ');
            if (BytesRead < header.Length)
            {
                header.AsSpan(BytesRead, Math.Min(count, header.Length - BytesRead)).CopyTo(buffer);
            }
            BytesRead += count;
            return count;
        }

        /// <summary>Records that the response body was closed.</summary>
        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            base.Dispose(disposing);
        }

        /// <inheritdoc />
        public override void Flush() => throw new NotSupportedException();
        /// <inheritdoc />
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        /// <inheritdoc />
        public override void SetLength(long value) => throw new NotSupportedException();
        /// <inheritdoc />
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StubPlatform : ILinkPreviewService, IOcrService, ISoundService, ITrayFeedbackService, IUiDispatcher
    {
        /// <inheritdoc />
        public Task<LinkPreview?> FetchAsync(string url, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("This test does not capture links.");
        /// <inheritdoc />
        public Task<OcrResult> RecognizeAsync(string path, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("This test does not index images.");
        /// <inheritdoc />
        public Task<IReadOnlyList<OcrEngineStatus>> ProbeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("This test does not probe OCR engines.");
        /// <inheritdoc />
        public void PlayCopySound(CopySoundKind kind) { }
        /// <inheritdoc />
        public void SetVisible(bool visible) { }
        /// <inheritdoc />
        public void AnimateCopy() { }
        /// <inheritdoc />
        public bool CheckAccess() => true;
        /// <inheritdoc />
        public void Post(Action action) => action();

        /// <summary>Runs a model update synchronously under the test-owned dispatcher.</summary>
        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }
}
