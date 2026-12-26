using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed partial class OcrReviewTests
{
    /// <summary>Retains the edits after a failed copy and publishes and archives them once the retry succeeds.</summary>
    [Theory]
    [InlineData(false, "  synthetic\n文字  ")]
    [InlineData(true, "<div>synthetic code</div>")]
    public async Task FailedCopyKeepsEditedTextForOneSuccessfulRetry(bool autoPlainText, string corrected)
    {
        const string original = "  synth3tic  ";
        var png = CreatePng();
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch(async () =>
        {
            await using var scenario = new FeedbackCaptureTests.CaptureScenario(captureHistory: true, autoPlainText);
            var writes = new List<string>();
            var attempts = 0;
            var allowWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            scenario.Recognize = _ => Task.FromResult(OcrResult.Success(original, "test"));
            scenario.Clipboard.TextWrite = async text =>
            {
                if (++attempts == 1)
                {
                    throw new IOException("Synthetic clipboard failure.");
                }
                await allowWrite.Task.WaitAsync(timeout.Token);
                writes.Add(text);
            };

            var result = await scenario.Capture.ReviewAndSaveTextAsync(png, async (draft, publish, token) =>
            {
                Assert.Equal(original, draft.OriginalText);
                using var crop = draft.OpenImage();
                Assert.False(crop.CanWrite);
                using var bitmap = new Bitmap(crop);
                var window = new OcrReviewWindow(draft, bitmap, new LocalizationService(), publish);
                var pending = window.RunAsync(token);
                try
                {
                    var editor = window.FindControl<TextBox>("Editor")!;
                    var source = window.FindControl<TextBlock>("OriginalText")!;
                    var preview = window.FindControl<Image>("RegionPreview")!;
                    var copy = window.FindControl<Button>("CopyButton")!;
                    Assert.Same(bitmap, preview.Source);
                    Assert.Equal((24, 16), (bitmap.PixelSize.Width, bitmap.PixelSize.Height));
                    Assert.Equal(original, editor.Text);
                    Assert.Equal(original, source.Text);

                    editor.Text = " \n ";
                    Assert.False(copy.IsEnabled);
                    copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.False(pending.IsCompleted);

                    editor.Text = corrected;
                    Assert.Equal(original, source.Text);
                    var copying = new RoutedEventArgs(TextBox.CopyingToClipboardEvent);
                    var cutting = new RoutedEventArgs(TextBox.CuttingToClipboardEvent);
                    editor.RaiseEvent(copying);
                    editor.RaiseEvent(cutting);
                    Assert.True(copying.Handled);
                    Assert.True(cutting.Handled);
                    Assert.Empty(writes);
                    Assert.Empty(scenario.Items);

                    Assert.True(copy.IsEnabled);
                    copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(window.IsVisible);
                    Assert.False(pending.IsCompleted);
                    Assert.True(window.FindControl<TextBlock>("CopyError")!.IsVisible);
                    Assert.Equal(corrected, editor.Text);
                    Assert.True(copy.IsEnabled);
                    Assert.True(window.FindControl<Button>("CancelButton")!.IsEnabled);
                    Assert.Empty(writes);
                    Assert.Empty(scenario.Items);

                    copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.False(copy.IsEnabled);
                    Assert.False(window.FindControl<Button>("CancelButton")!.IsEnabled);
                    window.Close();
                    Assert.True(window.IsVisible);
                    copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(2, attempts);
                    allowWrite.SetResult();
                    await pending;
                    Assert.Null(preview.Source);
                }
                finally
                {
                    if (window.IsVisible)
                    {
                        window.Close();
                    }
                }
            }, cancellationToken: timeout.Token);

            Assert.Equal(corrected, result);
            Assert.Equal(corrected, Assert.Single(writes));
            var clip = Assert.Single(scenario.Items);
            Assert.Equal(ClipItemType.Text, clip.Type);
            Assert.Equal(corrected, clip.Text);
            Assert.Equal(HistoryStore.Sha256Text(corrected), clip.Hash);
            Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
            return true;
        }, timeout.Token);
    }

    /// <summary>Closes an edited draft through normal dismissal or owner cancellation with no publication.</summary>
    [Theory]
    [InlineData("cancel")]
    [InlineData("escape")]
    [InlineData("close")]
    [InlineData("supersede")]
    public async Task DismissedReviewLeavesClipboardAndHistoryAlone(string dismissal)
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch(async () =>
        {
            await using var scenario = new FeedbackCaptureTests.CaptureScenario(captureHistory: true);
            scenario.Recognize = _ => Task.FromResult(OcrResult.Success("synthetic original", "test"));
            scenario.Clipboard.TextWrite = _ => throw new InvalidOperationException("Unexpected test clipboard write.");
            using var capture = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var result = scenario.Capture.ReviewAndSaveTextAsync(CreatePng(), async (draft, publish, token) =>
            {
                using var image = draft.OpenImage();
                using var bitmap = new Bitmap(image);
                var window = new OcrReviewWindow(draft, bitmap, new LocalizationService(), publish);
                var review = window.RunAsync(token);
                try
                {
                    window.FindControl<TextBox>("Editor")!.Text = "synthetic draft";
                    switch (dismissal)
                    {
                        case "cancel":
                            window.FindControl<Button>("CancelButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            break;
                        case "escape":
                            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                            break;
                        case "close":
                            window.Close();
                            break;
                        case "supersede":
                            capture.Cancel();
                            break;
                        default:
                            throw new ArgumentOutOfRangeException(nameof(dismissal));
                    }
                    await review.WaitAsync(timeout.Token);
                }
                finally
                {
                    var wasVisible = window.IsVisible;
                    if (wasVisible)
                    {
                        window.Close();
                    }
                    Assert.False(wasVisible);
                    Assert.Null(window.FindControl<Image>("RegionPreview")!.Source);
                }
            }, cancellationToken: capture.Token);

            if (dismissal == "supersede")
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => result);
            }
            else
            {
                Assert.Null(await result);
            }
            Assert.Empty(scenario.Items);
            Assert.Empty(scenario.Feedback);
            return true;
        }, timeout.Token);
    }

    /// <summary>Rejects late recognition before a superseded capture can open a review window.</summary>
    [Fact]
    public async Task SupersededRecognitionCannotOpenReview()
    {
        await using var scenario = new FeedbackCaptureTests.CaptureScenario(captureHistory: true);
        using var capture = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recognized = new TaskCompletionSource<OcrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Recognize = _ =>
        {
            started.SetResult();
            return recognized.Task;
        };
        var publication = scenario.Capture.ReviewAndSaveTextAsync(CreatePng(),
            (_, _, _) => throw new InvalidOperationException("Unexpected test review."), cancellationToken: capture.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        capture.Cancel();
        recognized.SetResult(OcrResult.Success("late synthetic output", "test"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publication);
        Assert.Empty(scenario.Items);
        Assert.Empty(scenario.Feedback);
    }

    /// <summary>Rejects an old presenter's late confirmation after another capture has taken ownership.</summary>
    [Fact]
    public async Task SupersededReviewCannotPublishLateConfirmation()
    {
        await using var scenario = new FeedbackCaptureTests.CaptureScenario(captureHistory: true);
        using var capture = new CancellationTokenSource();
        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        scenario.Recognize = _ => Task.FromResult(OcrResult.Success("synthetic original", "test"));
        scenario.Clipboard.TextWrite = _ => throw new InvalidOperationException("Unexpected test clipboard write.");
        var publication = scenario.Capture.ReviewAndSaveTextAsync(CreatePng(), async (_, publish, token) =>
        {
            opened.SetResult();
            await confirmed.Task;
            await publish("obsolete synthetic draft", token);
        }, cancellationToken: capture.Token);
        await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
        capture.Cancel();
        confirmed.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publication);
        Assert.Empty(scenario.Items);
        Assert.Empty(scenario.Feedback);
    }

    /// <summary>Reports no-text and backend failures without opening or publishing a draft.</summary>
    [Theory]
    [InlineData(OcrOutcome.NoText, "shot.ocr.review.empty")]
    [InlineData(OcrOutcome.Success, "shot.ocr.review.empty")]
    [InlineData(OcrOutcome.EngineUnavailable, "shot.ocr.review.unavailable")]
    [InlineData(OcrOutcome.Failed, "shot.ocr.review.failed")]
    public async Task UnusableRecognitionIsReportedWithoutReview(OcrOutcome outcome, string message)
    {
        await using var scenario = new FeedbackCaptureTests.CaptureScenario(captureHistory: true);
        scenario.Recognize = _ => Task.FromResult(new OcrResult(outcome, " ", "test", "synthetic backend detail"));
        scenario.Clipboard.TextWrite = _ => throw new InvalidOperationException("Unexpected test clipboard write.");

        Assert.Null(await scenario.Capture.ReviewAndSaveTextAsync(CreatePng(),
            (_, _, _) => throw new InvalidOperationException("Unexpected test review.")));

        var flash = Assert.Single(scenario.Feedback);
        Assert.Equal(FeedbackKind.Failure, flash.Kind);
        Assert.Equal(new LocalizationService()[message], flash.Caption);
        Assert.Empty(scenario.Items);
    }

    /// <summary>Reports a failed write without archiving a confirmed draft.</summary>
    [Fact]
    public async Task RejectedClipboardWriteDoesNotReachHistory()
    {
        await using var scenario = new FeedbackCaptureTests.CaptureScenario(captureHistory: true);
        scenario.Recognize = _ => Task.FromResult(OcrResult.Success("synthetic original", "test"));
        var writes = new List<string>();
        scenario.Clipboard.TextWrite = text =>
        {
            writes.Add(text);
            return Task.FromException(new IOException("Synthetic clipboard failure."));
        };

        Assert.Null(await scenario.Capture.ReviewAndSaveTextAsync(CreatePng(),
            async (_, publish, token) => Assert.False(await publish("synthetic correction", token))));

        Assert.Equal("synthetic correction", Assert.Single(writes));
        Assert.Empty(scenario.Feedback);
        Assert.Empty(scenario.Items);
    }

    /// <summary>Checks that each newly exposed key has a distinct translation in every supported language.</summary>
    [Theory]
    [InlineData("shot.ocr.review")]
    [InlineData("shot.copy.unconfirmed")]
    [InlineData("shot.ocr.review.unconfirmed")]
    [InlineData("shot.ocr.review.region")]
    [InlineData("shot.ocr.review.original")]
    [InlineData("shot.ocr.review.edit")]
    [InlineData("shot.ocr.review.empty")]
    [InlineData("shot.ocr.review.unavailable")]
    [InlineData("shot.ocr.review.failed")]
    public void ReviewStringsAreTranslatedInEveryLanguage(string key)
    {
        var localization = new LocalizationService();
        var languages = Enum.GetValues<UiLanguage>();
        var translations = new HashSet<string>();
        foreach (var language in languages)
        {
            localization.SetLanguage(language);
            var label = localization[key];
            Assert.NotEqual(key, label);
            Assert.False(string.IsNullOrWhiteSpace(label));
            Assert.True(translations.Add(label));
        }
    }

    /// <summary>Encodes a small synthetic screenshot crop with no screen or profile access.</summary>
    private static byte[] CreatePng()
    {
        using var image = new SKBitmap(24, 16);
        image.Erase(SKColors.CornflowerBlue);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }
}
