using System.Collections.ObjectModel;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("History profile")]
public sealed class FeedbackCaptureTests
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVR42mMAAQAABQABoIJXOQAAAABJRU5ErkJggg==");

    /// <summary>
    /// Injects an image clipboard write failure and checks for anchored error feedback with no extra image file
    /// </summary>
    [Fact]
    public async Task ImageWriteFailureShowsAnErrorAndLeavesNoHistoryFile()
    {
        await using var scenario = new CaptureScenario();
        scenario.Clipboard.ImageWrite = _ => Task.FromException(new InvalidOperationException("Synthetic failure"));
        var existingImages = Directory.GetFiles(scenario.Store.ImagesDirectory);
        var anchor = new ScreenPoint(80, 120);

        await scenario.Capture.SaveImageAsync(Png, anchor);

        var flash = Assert.Single(scenario.Feedback);
        Assert.Equal(FeedbackKind.Failure, flash.Kind);
        Assert.Equal(anchor, flash.Anchor);
        Assert.False(string.IsNullOrWhiteSpace(flash.Caption));
        Assert.Equal(existingImages, Directory.GetFiles(scenario.Store.ImagesDirectory));
    }

    /// <summary>
    /// Holds an image clipboard write open to verify confirmation waits for completion and never invokes OCR
    /// </summary>
    [Fact]
    public async Task ImageConfirmationWaitsForClipboardWriteAndDoesNotRunOcr()
    {
        await using var scenario = new CaptureScenario();
        var writeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Clipboard.ImageWrite = async bytes =>
        {
            Assert.Equal(Png, bytes);
            writeStarted.SetResult();
            await releaseWrite.Task;
        };
        var anchor = new ScreenPoint(100, 140);
        var save = scenario.Capture.SaveImageAsync(Png, anchor);

        await writeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(scenario.Feedback);
        releaseWrite.SetResult();
        await save;

        var flash = Assert.Single(scenario.Feedback);
        Assert.Equal(FeedbackKind.Success, flash.Kind);
        Assert.Equal(anchor, flash.Anchor);
        Assert.Equal(0, scenario.OcrCalls);
    }

    /// <summary>
    /// Holds a text clipboard write open to verify that trimmed OCR text is published before success appears
    /// </summary>
    [Fact]
    public async Task RecognizedTextIsConfirmedOnlyAfterItReachesTheClipboard()
    {
        await using var scenario = new CaptureScenario();
        scenario.Recognize = _ => Task.FromResult(OcrResult.Success("  synthetic label  ", "test"));
        var writeStarted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Clipboard.TextWrite = async text =>
        {
            writeStarted.SetResult(text);
            await releaseWrite.Task;
        };
        var save = scenario.Capture.RecognizeAndSaveTextAsync(Png);

        Assert.Equal("synthetic label", await writeStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Empty(scenario.Feedback);
        releaseWrite.SetResult();
        Assert.Equal("synthetic label", await save);
        Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
    }

    /// <summary>
    /// Checks that successful recognition followed by a failed clipboard write produces a copy error
    /// </summary>
    [Fact]
    public async Task TextClipboardFailureIsReportedAsCopyFailure()
    {
        await using var scenario = new CaptureScenario();
        scenario.Recognize = _ => Task.FromResult(OcrResult.Success("synthetic text", "test"));
        scenario.Clipboard.TextWrite = _ => Task.FromException(new InvalidOperationException("Synthetic failure"));

        Assert.Null(await scenario.Capture.RecognizeAndSaveTextAsync(Png));

        var flash = Assert.Single(scenario.Feedback);
        Assert.Equal(FeedbackKind.Failure, flash.Kind);
        Assert.Contains("clipboard", flash.Caption);
    }

    /// <summary>
    /// Blocks background OCR and checks that copy success comes first and archiving text never replaces the image on the clipboard
    /// </summary>
    [Fact]
    public async Task ImageIsConfirmedBeforeOptionalOcrAndRemainsOnTheClipboard()
    {
        await using var scenario = new CaptureScenario(captureHistory: true);
        var ocrStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOcr = new TaskCompletionSource<OcrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        object? current = null;
        scenario.Clipboard.ImageWrite = bytes =>
        {
            current = bytes;
            return Task.CompletedTask;
        };
        scenario.Clipboard.TextWrite = text =>
        {
            current = text;
            return Task.CompletedTask;
        };
        scenario.Recognize = _ =>
        {
            ocrStarted.SetResult();
            return releaseOcr.Task;
        };

        await scenario.Capture.SaveImageAsync(Png, recognizeTextForHistory: true).WaitAsync(TimeSpan.FromSeconds(5));
        await ocrStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var image = Assert.Single(scenario.Items);
        Assert.Equal(ClipItemType.Image, image.Type);
        var archived = new TaskCompletionSource<ClipItem>(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Items.CollectionChanged += (_, e) =>
        {
            if (e.NewItems?.OfType<ClipItem>().SingleOrDefault(item => item.Type == ClipItemType.Text) is { } clip)
            {
                archived.TrySetResult(clip);
            }
        };

        Assert.Equal(Png, Assert.IsType<byte[]>(current));
        Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
        releaseOcr.SetResult(OcrResult.Success("synthetic caption", "test"));

        Assert.Equal("synthetic caption", (await archived.Task.WaitAsync(TimeSpan.FromSeconds(5))).Text);
        Assert.Equal(Png, Assert.IsType<byte[]>(current));
        Assert.Single(scenario.Feedback);
        Assert.Equal(1, scenario.OcrCalls);
    }

    /// <summary>
    /// Verifies that an empty OCR result preserves the clipboard and shows the no-text feedback
    /// </summary>
    [Fact]
    public async Task OcrWithNoTextLeavesTheClipboardAloneAndReportsAnEmptyResult()
    {
        await using var scenario = new CaptureScenario();
        var writeCount = 0;
        scenario.Clipboard.TextWrite = _ =>
        {
            writeCount++;
            return Task.CompletedTask;
        };

        Assert.Null(await scenario.Capture.RecognizeAndSaveTextAsync(Png));

        Assert.Equal(0, writeCount);
        var flash = Assert.Single(scenario.Feedback);
        Assert.Equal(FeedbackKind.Failure, flash.Kind);
        Assert.Equal("No text found in the selected area", flash.Caption);
    }

    /// <summary>
    /// Repeats the image copy after OCR failure and checks that retry updates the same image and archives recovered text
    /// </summary>
    [Fact]
    public async Task RepeatedEscAfterAnOcrFailureRetriesTheImageAndArchivesRecoveredText()
    {
        await using var scenario = new CaptureScenario(captureHistory: true);
        scenario.Recognize = _ => Task.FromResult(scenario.OcrCalls == 1
            ? OcrResult.Unavailable("Synthetic failure")
            : OcrResult.Success("synthetic caption", "test"));

        await scenario.Capture.SaveImageAsync(Png, recognizeTextForHistory: true);
        var image = Assert.Single(scenario.Items);
        Assert.Equal(OcrStatus.Failed, image.OcrStatus);

        await scenario.Capture.SaveImageAsync(Png, recognizeTextForHistory: true);

        Assert.Equal(2, scenario.OcrCalls);
        Assert.Equal(OcrStatus.Done, image.OcrStatus);
        Assert.Equal("synthetic caption", Assert.Single(scenario.Items, item => item.Type == ClipItemType.Text).Text);
        Assert.Equal(2, scenario.Feedback.Count);
        Assert.All(scenario.Feedback, flash => Assert.Equal(FeedbackKind.Success, flash.Kind));
    }

    /// <summary>
    /// Runs local OCR on a synthetic PNG and checks that cropping publishes only the selected digits and removes temporary input files
    /// </summary>
    [Fact]
    public async Task ScreenshotAndRegionRecognizeRealPngAndPublishOnlyTheSelectedText()
    {
        await using var scenario = new CaptureScenario();
        await using var service = new PlatformOcrService(new LocalizationService());
        var saved = new List<string>();
        scenario.Clipboard.TextWrite = text =>
        {
            saved.Add(text);
            return Task.CompletedTask;
        };
        scenario.Recognize = token => service.RecognizeAsync(scenario.OcrPath!, token);
        using var bitmap = new SKBitmap(800, 200);
        using var canvas = new SKCanvas(bitmap);
        using var font = new SKFont(SKTypeface.Default, 56);
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        canvas.Clear(SKColors.White);
        canvas.DrawText("ClipboardPal 12345", 20, 75, SKTextAlign.Left, font, paint);
        canvas.DrawText("Second 98765", 20, 175, SKTextAlign.Left, font, paint);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var png = encoded.ToArray();
        var full = await scenario.Capture.RecognizeAndSaveTextAsync(png);
        Assert.Contains("12345", full);
        Assert.Contains("98765", full);
        Assert.False(File.Exists(scenario.OcrPath));

        var item = new ClipItem { Type = ClipItemType.Image };
        var crop = MainWindow.CropToPng(png, new Avalonia.PixelRect(0, 0, 800, 100));
        var region = await scenario.Region.RecognizeAsync(item, crop);
        Assert.Contains("12345", region.Text);
        Assert.DoesNotContain("98765", region.Text);
        Assert.Equal(region.Text, item.OcrText);
        Assert.Equal(new[] { full, region.Text }, saved);
        Assert.False(File.Exists(scenario.OcrPath));
    }

    /// <summary>
    /// Simulates a reloaded image with persisted OCR text and checks that copying uses it without a second OCR pass
    /// </summary>
    [Fact]
    public async Task EscOnReloadedImageUsesItsStoredTextWithoutAnotherOcrPass()
    {
        await using var scenario = new CaptureScenario(captureHistory: true);
        scenario.Recognize = _ => Task.FromResult(OcrResult.Success("saved caption", "test"));
        await scenario.Capture.SaveImageAsync(Png);
        var image = Assert.Single(scenario.Items);
        image.OcrStatus = OcrStatus.None; // Only OcrText survives serialization.

        await scenario.Capture.SaveImageAsync(Png, recognizeTextForHistory: true);

        Assert.Equal("saved caption", Assert.Single(scenario.Items, i => i.Type == ClipItemType.Text).Text);
        Assert.Equal(1, scenario.OcrCalls);
    }

    /// <summary>
    /// Checks that cancellation originating inside the OCR engine leaves the image in a failed state
    /// </summary>
    [Fact]
    public async Task UnexpectedEngineCancellationDoesNotLeaveAnImagePermanentlyRunning()
    {
        await using var scenario = new CaptureScenario(captureHistory: true);
        scenario.Recognize = _ => Task.FromException<OcrResult>(new OperationCanceledException());
        await scenario.Capture.SaveImageAsync(Png, recognizeTextForHistory: true);
        Assert.Equal(OcrStatus.Failed, Assert.Single(scenario.Items).OcrStatus);
    }

    /// <summary>
    /// Completes full-image indexing after a manual crop and checks that both text sources retain their separate values
    /// </summary>
    [Fact]
    public async Task SlowIndexingCannotOverwriteTheUsersRegionOnTheSameImage()
    {
        await using var scenario = new CaptureScenario(captureHistory: true);
        var index = new TaskCompletionSource<OcrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Recognize = _ => scenario.OcrCalls == 1
            ? index.Task
            : Task.FromResult(OcrResult.Success("selected region", "test"));
        await scenario.Capture.SaveImageAsync(Png, recognizeTextForHistory: true);
        var image = Assert.Single(scenario.Items);
        var result = await scenario.Region.RecognizeAsync(image, Png);
        Assert.Equal("selected region", result.Text);
        var archived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Wait for the archive publication to know the blocked indexing result has been applied
        scenario.Items.CollectionChanged += (_, e) =>
        {
            if (e.NewItems?.OfType<ClipItem>().Any(item => item.Text == "whole image") == true)
                archived.TrySetResult();
        };
        index.SetResult(OcrResult.Success("whole image", "test"));
        await archived.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal("selected region", image.OcrText);
        Assert.Equal("whole image", image.FullImageOcrText);
        Assert.Equal(OcrStatus.Done, image.OcrStatus);
    }

    /// <summary>
    /// Cancels during recognition and checks that the late result produces no clipboard write, feedback, or successful OCR state
    /// </summary>
    [Fact]
    public async Task CancelledRegionDoesNotPublishALateResult()
    {
        await using var scenario = new CaptureScenario();
        using var cancellation = new CancellationTokenSource();
        scenario.Recognize = _ =>
        {
            cancellation.Cancel();
            return Task.FromResult(OcrResult.Success("late", "test"));
        };
        var writes = 0;
        scenario.Clipboard.TextWrite = _ => { writes++; return Task.CompletedTask; };
        var item = new ClipItem { Type = ClipItemType.Image };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            scenario.Region.RecognizeAsync(item, Png, cancellationToken: cancellation.Token));
        Assert.Equal(0, writes);
        Assert.Empty(scenario.Feedback);
        Assert.Equal(OcrStatus.None, item.OcrStatus);
    }

    /// <summary>
    /// Checks that a new crop replaces previous crop text in search while preserving full-image search terms
    /// </summary>
    [Fact]
    public async Task RepeatedCropKeepsAllOriginalSearchTermsAndInvalidatesPreviousResults()
    {
        await using var scenario = new CaptureScenario(captureHistory: true);
        scenario.Recognize = _ => Task.FromResult(OcrResult.Success("full picture", "test"));
        await scenario.Capture.SaveImageAsync(Png);
        var image = Assert.Single(scenario.Items);
        await scenario.Search("missing");
        await scenario.Search("");
        foreach (var term in new[] { "crop one", "crop two" })
        {
            scenario.Recognize = _ => Task.FromResult(OcrResult.Success(term, "test"));
            await scenario.Region.RecognizeAsync(image, Png);
            Assert.Equal(term, image.OcrText);
            Assert.Equal("full picture", image.FullImageOcrText);
        }
        Assert.Contains(image, await scenario.Search("full picture"));
        Assert.Contains(image, await scenario.Search("crop two"));
        Assert.DoesNotContain(image, await scenario.Search("crop one"));
    }

    internal sealed class CaptureScenario : IAsyncDisposable, IOcrService, ISoundService, ITrayFeedbackService,
        IUiDispatcher, IFeedbackOverlay, ILinkPreviewService
    {
        private readonly MainViewModel _main;
        private readonly bool _captureHistory;
        public readonly TestClipboard Clipboard = new();
        public readonly HistoryStore Store = new();
        public readonly List<(FeedbackKind Kind, ScreenPoint? Anchor, string? Caption)> Feedback = [];
        public readonly ScreenshotCaptureService Capture;
        public readonly RegionOcrService Region;
        public Func<CancellationToken, Task<OcrResult>> Recognize = _ => Task.FromResult(OcrResult.NoText("test"));
        public int OcrCalls { get; private set; }
        public string? OcrPath { get; private set; }

        public ObservableCollection<ClipItem> Items => _main.Items;

        /// <summary>
        /// Sets the search query and waits for the current results before returning a snapshot
        /// </summary>
        /// <param name="text">Query to apply to history</param>
        public async Task<ClipItem[]> Search(string text)
        {
            _main.SearchText = text;
            await _main.AwaitSearchAsync().WaitAsync(TimeSpan.FromSeconds(5));
            return _main.FilteredItems.ToArray();
        }

        /// <summary>
        /// Wires the screenshot and region OCR services to controllable clipboard, feedback, and recognition fakes
        /// </summary>
        /// <param name="captureHistory">Whether the view model should archive captured items</param>
        /// <param name="autoPlainText">Applies normal automatic formatting removal to unreviewed clipboard input.</param>
        /// <param name="clipboardClock">Time source for deterministic clipboard confirmation deadlines.</param>
        public CaptureScenario(bool captureHistory = false, bool autoPlainText = false, TimeProvider? clipboardClock = null)
        {
            _captureHistory = captureHistory;
            var l10n = new LocalizationService();
            var settings = new AppSettings
            {
                ClipboardMonitoringEnabled = captureHistory,
                SkipTrash = true,
                AutoPlainText = autoPlainText
            };
            _main = new MainViewModel(Store, settings, new ClipQueueService(), this, this, this, this, this, l10n);
            Capture = new ScreenshotCaptureService(this, Clipboard, Store, _main, this, l10n, this)
                { ClipboardClock = clipboardClock ?? TimeProvider.System };
            Region = new RegionOcrService(this, Clipboard, Store, _main, this, l10n, this)
                { ClipboardClock = clipboardClock ?? TimeProvider.System };
        }

        /// <summary>
        /// Clears captured test items when archiving is enabled and releases the view model
        /// </summary>
        public ValueTask DisposeAsync()
        {
            if (_captureHistory)
            {
                _main.ClearHistoryUnpinned();
            }
            return _main.DisposeAsync();
        }

        /// <summary>
        /// Records the file path and call count before delegating to the test's OCR response
        /// </summary>
        /// <param name="imagePath">Image file supplied by the service under test</param>
        /// <param name="cancellationToken">Token forwarded to the configured response</param>
        public Task<OcrResult> RecognizeAsync(string imagePath, CancellationToken cancellationToken = default)
        {
            OcrCalls++;
            OcrPath = imagePath;
            return Recognize(cancellationToken);
        }

        /// <summary>
        /// Reports an empty engine list so scenarios do not probe installed backends
        /// </summary>
        /// <param name="cancellationToken">Cancellation token unused by the immediate stub</param>
        public Task<IReadOnlyList<OcrEngineStatus>> ProbeAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OcrEngineStatus>>([]);

        /// <summary>
        /// Records visible feedback for later assertions
        /// </summary>
        /// <param name="kind">Outcome shown to the user</param>
        /// <param name="anchor">Optional desktop point where feedback appears</param>
        /// <param name="caption">Optional caption rendered with the outcome</param>
        public void Flash(FeedbackKind kind, ScreenPoint? anchor, string? caption) => Feedback.Add((kind, anchor, caption));
        /// <summary>
        /// Supplies a disposable stand-in without opening a pending overlay
        /// </summary>
        /// <param name="anchor">Requested desktop anchor</param>
        /// <param name="caption">Requested progress caption</param>
        public IDisposable ShowWhileWaiting(ScreenPoint? anchor, string caption) => new EmptyScope();
        /// <summary>
        /// Supplies a no-op scope because this scenario has no visible overlay to hide before capture
        /// </summary>
        public IDisposable SuspendForCapture() => new EmptyScope();
        /// <summary>
        /// Runs posted dispatcher callbacks inline to make scenario updates observable immediately
        /// </summary>
        /// <param name="action">Work posted by a service</param>
        public void Post(Action action) => action();
        /// <summary>
        /// Runs dispatcher work on the calling thread and returns a completed task
        /// </summary>
        /// <param name="action">Action that would normally run on the UI thread</param>
        public Task InvokeAsync(Action action) { action(); return Task.CompletedTask; }
        /// <summary>
        /// Models a dispatcher that always grants immediate access
        /// </summary>
        public bool CheckAccess() => true;
        /// <summary>
        /// Suppresses audio playback in the fixture
        /// </summary>
        /// <param name="kind">Sound category requested by the service</param>
        public void PlayCopySound(CopySoundKind kind) { }
        /// <summary>
        /// Accepts tray visibility requests without creating a native icon
        /// </summary>
        /// <param name="visible">Requested tray icon visibility</param>
        public void SetVisible(bool visible) { }
        /// <summary>
        /// Absorbs tray animation requests without creating a native icon
        /// </summary>
        public void AnimateCopy() { }
        /// <summary>
        /// Disables link previews so adding test history never contacts the network
        /// </summary>
        /// <param name="url">URL submitted for preview</param>
        /// <param name="cancellationToken">Cancellation token unused by the immediate stub</param>
        public Task<LinkPreview?> FetchAsync(string url, CancellationToken cancellationToken = default) =>
            Task.FromResult<LinkPreview?>(null);
    }

    private sealed class EmptyScope : IDisposable
    {
        /// <summary>
        /// Ends a fake feedback scope that acquired no visual resources
        /// </summary>
        public void Dispose() { }
    }

    internal sealed class TestClipboard : IClipboardWatcher
    {
        public Func<byte[], Task> ImageWrite = _ => Task.CompletedTask;
        public Func<string, Task> TextWrite = _ => Task.CompletedTask;
        public CancellationToken LastWriteToken { get; private set; }

        public event Action<ClipItem>? ItemCaptured { add { } remove { } }
        /// <summary>
        /// Ignores watcher suppression because this fake never raises capture events
        /// </summary>
        /// <param name="duration">Requested suppression interval</param>
        public void SuppressFor(TimeSpan duration) { }
        /// <summary>
        /// Delegates text publication to the scenario and reports an unknown clipboard revision
        /// </summary>
        /// <param name="text">Payload the service wants copied</param>
        /// <param name="cancellationToken">Recorded separately so the delegate can simulate an uncooperative OS.</param>
        public async Task<long> SetTextAsync(string text, CancellationToken cancellationToken = default)
        {
            LastWriteToken = cancellationToken;
            await TextWrite(text);
            return -1;
        }

        /// <summary>
        /// Delegates image publication to the scenario and reports an unknown clipboard revision
        /// </summary>
        /// <param name="pngBytes">Exact PNG payload to publish</param>
        /// <param name="cancellationToken">Token unused by the delegate</param>
        public async Task<long> SetImageAsync(byte[] pngBytes, CancellationToken cancellationToken = default)
        {
            await ImageWrite(pngBytes);
            return -1;
        }
        /// <summary>
        /// Completes immediately because the fake has no native clipboard subscription
        /// </summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
