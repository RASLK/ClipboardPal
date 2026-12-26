using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class CaptureWorkflowTests
{
    /// <summary>Recognizes the annotated crops in sequence and archives only the confirmed text.</summary>
    /// <param name="timing">Whether OCR starts from live desktop pixels or the frozen shortcut frame</param>
    [Theory]
    [InlineData(ScreenshotTiming.Live)]
    [InlineData(ScreenshotTiming.Frozen)]
    public Task OcrRegionsUsesAnnotatedPixelsAndCopiesTheReorderedDraftOnConfirmation(ScreenshotTiming timing) =>
        InEditorAsync(timing, async (window, editor, source, scenario, _, token) =>
        {
            var firstCrop = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondCrop = new TaskCompletionSource<(byte[] Bytes, bool FirstReleased)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var firstResult = new TaskCompletionSource<OcrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var writes = new List<string>();
            var imageWrites = 0;
            scenario.Clipboard.TextWrite = text => { writes.Add(text); return Task.CompletedTask; };
            scenario.Clipboard.ImageWrite = _ => { Interlocked.Increment(ref imageWrites); return Task.CompletedTask; };
            scenario.Recognize = cancellation =>
            {
                var bytes = File.ReadAllBytes(scenario.OcrPath!);
                if (scenario.OcrCalls == 1)
                {
                    firstCrop.SetResult(bytes);
                    return firstResult.Task.WaitAsync(cancellation);
                }

                secondCrop.TrySetResult((bytes, firstResult.Task.IsCompletedSuccessfully));
                return Task.FromResult(OcrResult.Success("second", "fixture"));
            };

            source.Color = SKColors.Green;
            Select(window);
            ClickOcrControl(editor.GetControl<Button>("MarkupGoal"));
            ClickOcrControl(editor.GetControl<Button>("RedactButton"));
            window.MouseDown(new Point(65, 80), MouseButton.Left);
            window.MouseMove(new Point(94, 114), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(94, 114), MouseButton.Left);
            ClickOcrControl(editor.GetControl<Button>("EditMarkButton"));
            window.MouseDown(new Point(80, 95), MouseButton.Left);
            window.MouseMove(new Point(90, 100), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(90, 100), MouseButton.Left);

            var review = await OpenRegionsReviewAsync(window, editor, token);
            var regions = Assert.IsType<OcrRegionsView>(review.RegionsView);
            var reads = timing == ScreenshotTiming.Live ? 2 : 1;
            Assert.Equal(reads, source.Count);
            Assert.Equal(0, scenario.OcrCalls);
            source.Color = SKColors.Blue;

            var canvas = regions.GetControl<OcrRegionCanvas>("RegionCanvas");
            var list = regions.GetControl<ListBox>("RegionsList");
            DragOcrRegion(review, canvas, new PixelRect(
                x: 40,
                y: 30,
                width: 40,
                height: 44));
            DragOcrRegion(review, canvas, new PixelRect(
                x: 12,
                y: 12,
                width: 24,
                height: 16));
            Assert.Equal(2, list.ItemCount);
            Assert.Equal(0, scenario.OcrCalls);

            ClickOcrControl(regions.GetControl<Button>("RecognizeButton"));
            using var redacted = SKBitmap.Decode(await firstCrop.Task.WaitAsync(token));
            var sourceColor = timing == ScreenshotTiming.Live ? SKColors.Green : SKColors.Red;
            Assert.Equal(new SKSizeI(40, 44), redacted.Info.Size);
            Assert.Equal(sourceColor, redacted.GetPixel(4, 5));
            Assert.Equal(sourceColor, redacted.GetPixel(5, 4));
            Assert.Equal(SKColors.Black, redacted.GetPixel(5, 5));
            Assert.Equal(SKColors.Black, redacted.GetPixel(33, 38));
            Assert.Equal(sourceColor, redacted.GetPixel(34, 38));
            Assert.Equal(sourceColor, redacted.GetPixel(33, 39));
            Assert.Equal(1, scenario.OcrCalls);
            var use = regions.GetControl<Button>("UseButton");
            Assert.False(use.IsEffectivelyVisible && use.IsEffectivelyEnabled);
            Assert.Empty(writes);
            Assert.Equal(0, imageWrites);
            Assert.Empty(scenario.Items);

            firstResult.SetResult(OcrResult.Success("first", "fixture"));
            var second = await secondCrop.Task.WaitAsync(token);
            Assert.True(second.FirstReleased);
            using var plain = SKBitmap.Decode(second.Bytes);
            Assert.Equal(new SKSizeI(24, 16), plain.Info.Size);
            Assert.All(plain.Pixels, pixel => Assert.Equal(sourceColor, pixel));

            await WaitForOcrRegionUiAsync(() => use.IsEffectivelyVisible && use.IsEffectivelyEnabled, token);
            review.UpdateLayout();
            ClickOcrControl(Assert.IsType<ListBoxItem>(list.ContainerFromIndex(1)));
            ClickOcrControl(regions.GetControl<Button>("UpButton"));

            var separator = regions.GetControl<ComboBox>("Separator");
            ClickOcrControl(separator);
            Assert.True(separator.IsDropDownOpen);
            await WaitForOcrRegionUiAsync(() => separator.ContainerFromIndex(2) is { IsEffectivelyVisible: true }, token);
            ClickOcrControl(Assert.IsType<ComboBoxItem>(separator.ContainerFromIndex(2)));
            Assert.Equal(2, separator.SelectedIndex);
            ClickOcrControl(use);

            var draft = review.GetControl<TextBox>("Editor");
            await WaitForOcrRegionUiAsync(() => draft.IsEffectivelyVisible, token);
            Assert.Equal("second\tfirst", draft.Text);
            Assert.True(draft.Focus());
            draft.CaretIndex = draft.Text!.Length;
            review.KeyTextInput("!");
            Assert.Equal("second\tfirst!", draft.Text);
            Assert.Equal("second\tfirst", review.GetControl<TextBlock>("OriginalText").Text);
            Assert.Empty(writes);
            Assert.Equal(0, imageWrites);
            Assert.Empty(scenario.Items);

            ClickOcrControl(review.GetControl<Button>("CopyButton"));
            await source.Finished.WaitAsync(token);
            Assert.Equal("second\tfirst!", Assert.Single(writes));
            Assert.Equal(0, imageWrites);
            var item = Assert.Single(scenario.Items);
            Assert.Equal(ClipItemType.Text, item.Type);
            Assert.Equal(writes[0], item.Text);
            Assert.Equal(2, scenario.OcrCalls);
            Assert.Equal(reads, source.Count);
        }, captureHistory: true);

    /// <summary>Closing the review cancels a pending crop and ignores its late success.</summary>
    [Fact]
    public Task ClosingOcrRegionsCancelsThePendingBatchWithoutPublishing() =>
        InEditorAsync(ScreenshotTiming.Frozen, async (window, editor, source, scenario, _, token) =>
        {
            var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            var lateResult = new TaskCompletionSource<OcrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var writes = 0;
            scenario.Clipboard.TextWrite = _ => { Interlocked.Increment(ref writes); return Task.CompletedTask; };
            scenario.Clipboard.ImageWrite = _ => { Interlocked.Increment(ref writes); return Task.CompletedTask; };
            scenario.Recognize = cancellation =>
            {
                started.TrySetResult(cancellation);
                return lateResult.Task;
            };

            Select(window);
            var review = await OpenRegionsReviewAsync(window, editor, token);
            var regions = Assert.IsType<OcrRegionsView>(review.RegionsView);
            var canvas = regions.GetControl<OcrRegionCanvas>("RegionCanvas");
            DragOcrRegion(review, canvas, new PixelRect(
                x: 12,
                y: 12,
                width: 24,
                height: 16));
            DragOcrRegion(review, canvas, new PixelRect(
                x: 40,
                y: 30,
                width: 40,
                height: 44));
            ClickOcrControl(regions.GetControl<Button>("RecognizeButton"));

            try
            {
                var request = await started.Task.WaitAsync(token);
                var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var registration = request.Register(() => cancelled.TrySetResult());
                Assert.False(request.IsCancellationRequested);
                Assert.Equal(1, scenario.OcrCalls);
                review.Close();
                await cancelled.Task.WaitAsync(token);
                Assert.False(review.IsVisible);
            }
            finally
            {
                lateResult.TrySetResult(OcrResult.Success("late result", "fixture"));
            }

            await source.Finished.WaitAsync(token);
            Assert.False(review.IsVisible);
            Assert.Equal(1, scenario.OcrCalls);
            Assert.Equal(1, source.Count);
            Assert.Equal(0, writes);
            Assert.Empty(scenario.Items);
            Assert.Empty(scenario.Feedback);
        }, captureHistory: true);

    /// <summary>Waits for the actual review window and the source image to become available.</summary>
    /// <param name="window">Headless window hosting the screenshot editor</param>
    /// <param name="editor">Editor whose Text goal opens the region review</param>
    /// <param name="token">Cancellation token for waiting on the review window and canvas</param>
    /// <returns>The opened OCR review window with an enabled region canvas</returns>
    private static async Task<OcrReviewWindow> OpenRegionsReviewAsync(Window window, ScreenshotOverlayWindow editor,
        CancellationToken token)
    {
        var opened = new TaskCompletionSource<OcrReviewWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = Window.WindowOpenedEvent.AddClassHandler<OcrReviewWindow>((review, _) =>
            opened.TrySetResult(review));
        window.UpdateLayout();
        ClickOcrControl(editor.GetControl<Button>("TextGoal"));
        ClickOcrControl(editor.GetControl<Button>("ReviewRegionsButton"));
        var review = await opened.Task.WaitAsync(token);
        await WaitForOcrRegionUiAsync(() => review.RegionsView is { IsEffectivelyVisible: true } view &&
            view.GetControl<OcrRegionCanvas>("RegionCanvas").IsEffectivelyEnabled, token);
        review.UpdateLayout();
        return review;
    }

    /// <summary>Maps the known 120 by 80 selection through the canvas's centered fit and drags inside its pixel edges.</summary>
    /// <param name="review">Review window receiving the synthetic pointer events</param>
    /// <param name="canvas">Canvas displaying the fitted OCR source image</param>
    /// <param name="bounds">Region to select in source image pixels</param>
    private static void DragOcrRegion(Window review, Control canvas, PixelRect bounds)
    {
        review.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        var size = canvas.Bounds.Size;
        var scale = Math.Min(size.Width / 120, size.Height / 80);
        Assert.True(scale > 0);
        var inset = new Point((size.Width - 120 * scale) / 2, (size.Height - 80 * scale) / 2);
        var start = canvas.TranslatePoint(inset + new Vector((bounds.X + 0.5) * scale, (bounds.Y + 0.5) * scale),
            review)!.Value;
        var end = canvas.TranslatePoint(inset + new Vector((bounds.Right - 0.5) * scale,
            (bounds.Bottom - 0.5) * scale), review)!.Value;
        review.MouseDown(start, MouseButton.Left);
        review.MouseMove(end, RawInputModifiers.LeftMouseButton);
        review.MouseUp(end, MouseButton.Left);
    }

    /// <summary>Clicks the laid-out control using the top level that receives input, including a dropdown popup.</summary>
    /// <param name="control">Enabled control whose own top level receives the pointer events</param>
    private static void ClickOcrControl(Control control)
    {
        var host = Assert.IsAssignableFrom<TopLevel>(TopLevel.GetTopLevel(control));
        host.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        Assert.True(control.IsEffectivelyEnabled && control.IsEffectivelyVisible, control.Name);
        var center = new Point(control.Bounds.Width / 2, control.Bounds.Height / 2);
        var point = control.TranslatePoint(center, host)!.Value;
        host.MouseDown(point, MouseButton.Left);
        host.MouseUp(point, MouseButton.Left);
    }

    /// <summary>Waits for the requested UI transition within the editor fixture's deadline.</summary>
    /// <param name="ready">Condition identifying the expected review state</param>
    /// <param name="token">Cancellation token for polling the review state</param>
    private static async Task WaitForOcrRegionUiAsync(Func<bool> ready, CancellationToken token)
    {
        while (!ready())
        {
            await Task.Delay(10, token);
        }
    }
}
