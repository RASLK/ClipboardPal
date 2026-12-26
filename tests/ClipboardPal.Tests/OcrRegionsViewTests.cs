using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class CaptureWorkflowTests
{
    /// <summary>Run the platform OCR chain on a generated screenshot and read two regions in reverse order.</summary>
    [Fact]
    public Task OcrRegionsRecognizesBothCropsWithTheLocalPlatformEngine() =>
        WithRegionReviewAsync(true, UiLanguage.English, async (window, scenario, token) =>
        {
            await using var service = new PlatformOcrService(new LocalizationService());
            var paths = new List<string>();
            scenario.Recognize = cancellation =>
            {
                var path = Assert.IsType<string>(scenario.OcrPath);
                paths.Add(path);
                return service.RecognizeAsync(path, cancellation);
            };
            var view = await PrepareRegionsAsync(window, token);
            ClickOcrControl(view.GetControl<Button>("RecognizeButton"));
            var use = view.GetControl<Button>("UseButton");
            await WaitForOcrRegionUiAsync(() => !view.GetControl<Button>("StopButton").IsEffectivelyVisible, token);
            Assert.Equal(2, scenario.OcrCalls);
            Assert.Equal(2, paths.Count);
            Assert.All(paths, path => Assert.False(File.Exists(path)));
            Assert.True(use.IsEffectivelyVisible);
            ClickOcrControl(view.GetControl<Button>("UpButton"));
            ClickOcrControl(use);
            var combined = Assert.IsType<string>(window.GetControl<TextBox>("Editor").Text);
            Assert.Contains("12345", combined);
            Assert.Contains("98765", combined);
            Assert.DoesNotContain("54321", combined);
            Assert.True(combined.IndexOf("98765", StringComparison.Ordinal) < combined.IndexOf("12345", StringComparison.Ordinal));
        }, source: RecognitionSource);

    /// <summary>Use the known high-contrast typeface fixture to distinguish requested text from an unrelated field.</summary>
    private static byte[] RecognitionSource()
    {
        using var bitmap = new SKBitmap(1200, 800);
        using var canvas = new SKCanvas(bitmap);
        using var font = new SKFont(SKTypeface.Default, 56);
        using var ink = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        canvas.Clear(SKColors.White);
        canvas.DrawText("12345", 140, 370, SKTextAlign.Left, font, ink);
        canvas.DrawText("98765", 710, 370, SKTextAlign.Left, font, ink);
        canvas.DrawText("54321", 140, 650, SKTextAlign.Left, font, ink);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    /// <summary>Retry only a failed part and keep both the original and the user's edits until explicitly replaced.</summary>
    [Fact]
    public Task OcrRegionsEditCanBeDiscardedAppendedAndReplaced() =>
        WithRegionReviewAsync(false, UiLanguage.English, async (window, scenario, token) =>
        {
            var editor = window.GetControl<TextBox>("Editor");
            var original = window.GetControl<TextBlock>("OriginalText");
            Assert.Equal("Full draft", original.Text);
            Assert.Null(window.RegionsView);
            const string note = "manual edit  ";
            editor.Text = note;
            ClickOcrControl(window.GetControl<Button>("RegionsButton"));
            var view = await PrepareRegionsAsync(window, token);
            scenario.Recognize = _ => Task.FromResult(scenario.OcrCalls switch
            {
                2 => OcrResult.Success("Orion", "test"),
                3 => OcrResult.Failed("synthetic backend detail"),
                4 => OcrResult.Success("21:45", "test"),
                _ => OcrResult.NoText("test")
            });
            var recognize = view.GetControl<Button>("RecognizeButton");
            var use = view.GetControl<Button>("UseButton");
            ClickOcrControl(recognize);
            await WaitForOcrRegionUiAsync(() => scenario.OcrCalls == 3 && recognize.IsEffectivelyEnabled, token);
            Assert.False(use.IsEffectivelyVisible);
            Assert.DoesNotContain("synthetic", view.GetControl<TextBlock>("StatusText").Text);
            use.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(view.IsEffectivelyVisible);
            ClickOcrControl(recognize);
            await WaitForOcrRegionUiAsync(() => use.IsEffectivelyVisible, token);
            Assert.Equal(4, scenario.OcrCalls);
            var copy = window.GetControl<Button>("CopyButton");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ClickOcrControl(use);
            const string combined = "Orion\n21:45";
            Assert.Equal(combined, window.GetControl<TextBox>("PreviewText").Text);
            Assert.Equal(note, editor.Text);
            Assert.False(copy.IsEffectivelyEnabled);
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Empty(scenario.Items);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Assert.True(window.IsVisible);
            Assert.True(editor.IsEffectivelyVisible);
            Assert.Equal(note, editor.Text);

            ClickOcrControl(window.GetControl<Button>("RegionsButton"));
            ClickOcrControl(view.GetControl<Button>("BackButton"));
            Assert.Equal(note, editor.Text);
            ClickOcrControl(window.GetControl<Button>("RegionsButton"));
            ClickOcrControl(use);
            ClickOcrControl(window.GetControl<Button>("AppendRegionsButton"));
            Assert.Equal(note + "\n" + combined, editor.Text);

            editor.Text = "prefix\r\n";
            ClickOcrControl(window.GetControl<Button>("RegionsButton"));
            ClickOcrControl(use);
            ClickOcrControl(window.GetControl<Button>("AppendRegionsButton"));
            Assert.Equal("prefix\r\n" + combined, editor.Text);
            ClickOcrControl(window.GetControl<Button>("RegionsButton"));
            ClickOcrControl(use);
            editor.Text = "a newer edit";
            ClickOcrControl(window.GetControl<Button>("ApplyPreviewButton"));
            Assert.Equal("a newer edit", editor.Text);
            ClickOcrControl(window.GetControl<Button>("RegionsButton"));
            ClickOcrControl(use);
            ClickOcrControl(window.GetControl<Button>("ApplyPreviewButton"));
            Assert.Equal(combined, editor.Text);
            Assert.Equal("Full draft", original.Text);
            Assert.Equal(4, scenario.OcrCalls);
            Assert.True(copy.IsEffectivelyEnabled);
            Assert.Empty(scenario.Items);
        });

    /// <summary>An oversized response is never copied, and resizing just that frame makes it eligible again.</summary>
    [Fact]
    public Task OcrRegionsKeyboardRecoversFromExcessiveResultWithoutAcceptingPartialText() =>
        WithRegionReviewAsync(true, UiLanguage.English, async (window, scenario, token) =>
        {
            var view = Assert.IsType<OcrRegionsView>(window.RegionsView);
            var canvas = view.GetControl<OcrRegionCanvas>("RegionCanvas");
            await WaitForOcrRegionUiAsync(() => canvas.IsEffectivelyEnabled, token);
            ClickOcrControl(view.GetControl<Button>("AddFrameButton"));
            Assert.True(canvas.IsFocused);
            Assert.Equal(1, view.GetControl<ListBox>("RegionsList").ItemCount);
            scenario.Recognize = _ => Task.FromResult(OcrResult.Success(scenario.OcrCalls == 1
                ? new string('w', OcrRegionPlan.TextLimit + 1) : "short", "test"));
            var recognize = view.GetControl<Button>("RecognizeButton");
            ClickOcrControl(recognize);
            await WaitForOcrRegionUiAsync(() => scenario.OcrCalls == 1 && canvas.IsEffectivelyEnabled, token);
            Assert.False(recognize.IsEffectivelyVisible);
            var use = view.GetControl<Button>("UseButton");
            Assert.False(use.IsEffectivelyVisible);
            Assert.Equal(new LocalizationService()["shot.ocr.zones.reduce"], view.GetControl<TextBlock>("StatusText").Text);
            Assert.True(canvas.Focus());
            window.KeyPress(Key.Left, RawInputModifiers.Shift, PhysicalKey.ArrowLeft, null);
            window.KeyRelease(Key.Left, RawInputModifiers.Shift, PhysicalKey.ArrowLeft, null);
            Assert.True(recognize.IsEffectivelyEnabled);
            ClickOcrControl(recognize);
            await WaitForOcrRegionUiAsync(() => use.IsEffectivelyVisible, token);
            ClickOcrControl(use);
            Assert.Equal("short", window.GetControl<TextBox>("Editor").Text);
            Assert.Equal(2, scenario.OcrCalls);
        });

    /// <summary>Exercise the real cancellation token and a late backend result without using the system clock.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task OcrRegionsCancelKeepsCompletedRowsAndRejectsLateSuccess(bool expire)
    {
        var clock = new RegionClock();
        return WithRegionReviewAsync(true, UiLanguage.English, async (window, scenario, token) =>
        {
            var view = await PrepareRegionsAsync(window, token);
            var interrupted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            scenario.Recognize = async cancellation =>
            {
                if (scenario.OcrCalls == 2)
                {
                    using var registration = cancellation.Register(() => interrupted.TrySetResult());
                    started.SetResult();
                    await release.Task.WaitAsync(token);
                    return OcrResult.Success("stale", "test");
                }
                return OcrResult.Success(scenario.OcrCalls == 1 ? "first" : "new", "test");
            };
            var recognize = view.GetControl<Button>("RecognizeButton");
            var stop = view.GetControl<Button>("StopButton");
            try
            {
                ClickOcrControl(recognize);
                await started.Task.WaitAsync(token);
                Assert.Equal(TimeSpan.FromMinutes(1), clock.Due);
                Assert.Equal(1, clock.Created);
                Assert.False(view.GetControl<Button>("BackButton").IsEffectivelyEnabled);
                if (expire)
                {
                    clock.Expire();
                }
                else
                {
                    ClickOcrControl(stop);
                }
                await interrupted.Task.WaitAsync(token);
                recognize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(2, scenario.OcrCalls);
                Assert.True(stop.IsEffectivelyVisible);
            }
            finally
            {
                release.TrySetResult();
            }
            await WaitForOcrRegionUiAsync(() => recognize.IsEffectivelyEnabled && recognize.IsEffectivelyVisible, token);
            Assert.Equal(new LocalizationService()[expire ? "shot.ocr.zones.timeout" : "shot.ocr.zones.stopped"],
                view.GetControl<TextBlock>("StatusText").Text);
            Assert.False(view.GetControl<Button>("UseButton").IsEffectivelyVisible);
            ClickOcrControl(recognize);
            var use = view.GetControl<Button>("UseButton");
            await WaitForOcrRegionUiAsync(() => use.IsEffectivelyVisible, token);
            ClickOcrControl(use);
            Assert.Equal("first\nnew", window.GetControl<TextBox>("Editor").Text);
            Assert.Equal(3, scenario.OcrCalls);
            Assert.Equal(2, clock.Created);
        }, clock);
    }

    /// <summary>Check hit targets in every language and capture only synthetic content for visual inspection.</summary>
    [Theory]
    [InlineData(UiLanguage.English)]
    [InlineData(UiLanguage.Russian)]
    [InlineData(UiLanguage.German)]
    [InlineData(UiLanguage.French)]
    [InlineData(UiLanguage.Chinese)]
    [InlineData(UiLanguage.Japanese)]
    public Task OcrRegionsActionsFitNarrowAndRegularReviews(UiLanguage language) =>
        WithRegionReviewAsync(true, language, async (window, scenario, token) =>
        {
            var view = await PrepareRegionsAsync(window, token);
            scenario.Recognize = _ => Task.FromResult(OcrResult.Success(scenario.OcrCalls == 1 ? "Orion" : "21:45", "test"));
            var recognize = view.GetControl<Button>("RecognizeButton");
            var use = view.GetControl<Button>("UseButton");
            await CaptureLayout.ResizeAsync(window, 460, 330, token);
            CheckRegionButtons(window, view, "BackButton", "FitButton", "ZoomOutButton", "ZoomInButton",
                "AddFrameButton", "UpButton", "RemoveButton", "RecognizeButton");
            Assert.True(view.GetControl<ListBox>("RegionsList").Bounds.Height >= 42, $"{language} list too small");
            ClickOcrControl(recognize);
            await WaitForOcrRegionUiAsync(() => use.IsEffectivelyVisible, token);
            foreach (var (width, height) in new[] { (460, 330), (680, 425), (900, 575) })
            {
                await CaptureLayout.ResizeAsync(window, width, height, token);
                CheckRegionButtons(window, view, "BackButton", "FitButton", "ZoomOutButton", "ZoomInButton",
                    "AddFrameButton", "UpButton", "RemoveButton", "UseButton");
                if (language == UiLanguage.Russian)
                {
                    SaveRegionsFrame(window, $"ocr-regions-{width}.ru.png");
                }
            }

            ClickOcrControl(use);
            var draft = window.GetControl<TextBox>("Editor");
            Assert.Equal("Orion\n21:45", draft.Text);
            draft.Text = "keep";
            await CaptureLayout.ResizeAsync(window, 460, 330, token);
            CheckRegionButtons(window, window, "RegionsButton", "PreviewButton", "CopyButton", "CancelButton");
            ClickOcrControl(window.GetControl<Button>("RegionsButton"));
            ClickOcrControl(use);
            CheckRegionButtons(window, window, "DiscardPreviewButton", "AppendRegionsButton", "ApplyPreviewButton");
            Assert.True(window.GetControl<TextBox>("PreviewText").Bounds.Height >= 40);
            ClickOcrControl(window.GetControl<Button>("DiscardPreviewButton"));
            Assert.Equal("keep", draft.Text);
            Assert.Equal(2, scenario.OcrCalls);
        });

    /// <summary>Wait for the decoded source and select the target and time on a synthetic observation card.</summary>
    private static async Task<OcrRegionsView> PrepareRegionsAsync(OcrReviewWindow window, CancellationToken token)
    {
        var view = Assert.IsType<OcrRegionsView>(window.RegionsView);
        var canvas = view.GetControl<OcrRegionCanvas>("RegionCanvas");
        await WaitForOcrRegionUiAsync(() => canvas.IsEffectivelyEnabled, token);
        DragOcrRegion(window, canvas, new PixelRect(9, 29, 34, 13));
        DragOcrRegion(window, canvas, new PixelRect(67, 29, 31, 13));
        Assert.Equal(2, view.GetControl<ListBox>("RegionsList").ItemCount);
        return view;
    }

    /// <summary>Ensure the action at the pointer belongs to the intended control, with its label inside the client.</summary>
    private static void CheckRegionButtons(Window window, Control root, params string[] names)
    {
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
        foreach (var name in names)
        {
            var button = root.GetControl<Button>(name);
            var point = button.TranslatePoint(default, window)!.Value;
            var bounds = new Rect(point, button.Bounds.Size);
            var hit = window.InputHitTest(bounds.Center) as Visual;
            Assert.True(button.IsEffectivelyEnabled && button.IsEffectivelyVisible &&
                hit?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault() == button &&
                new Rect(window.ClientSize).Contains(bounds), $"{name} at {bounds} in {window.ClientSize} enabled={button.IsEffectivelyEnabled} visible={button.IsEffectivelyVisible} hit={hit?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault()?.Name ?? hit?.GetType().Name ?? "none"}");
            foreach (var text in button.GetVisualDescendants().OfType<TextBlock>().Where(item => item.IsEffectivelyVisible))
            {
                var left = text.TranslatePoint(default, button)!.Value.X;
                Assert.True(left >= -1 && left + text.TextLayout.Width <= bounds.Width + 1, $"{name} label overflow");
            }
        }
    }

    /// <summary>Run a real review owner and assert that abandoned drafts have no application side effects.</summary>
    private static async Task WithRegionReviewAsync(bool direct, UiLanguage language,
        Func<OcrReviewWindow, FeedbackCaptureTests.CaptureScenario, CancellationToken, Task> exercise,
        TimeProvider? clock = null, Func<byte[]>? source = null)
    {
        var session = HeadlessTestHost.For<ScreenshotEditorTests.ScreenshotEditorApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(source is null ? 15 : 70));
        await session.Dispatch<bool>(async () =>
        {
            await using var scenario = new FeedbackCaptureTests.CaptureScenario(captureHistory: true);
            var writes = 0;
            scenario.Clipboard.TextWrite = _ => { writes++; return Task.CompletedTask; };
            scenario.Recognize = _ => Task.FromResult(OcrResult.Success("Full draft", "test"));
            var loc = new LocalizationService();
            loc.SetLanguage(language);
            var png = source?.Invoke() ?? RegionsSource();
            var shown = false;

            // Initialize the ordinary entry with its original preview and exercise the real close path.
            async Task Present(OcrReviewDraft draft, Func<string, CancellationToken, Task<bool>> publish,
                CancellationToken token)
            {
                shown = true;
                using var stream = new MemoryStream(png, false);
                using var preview = direct ? null : new Bitmap(stream);
                var window = new OcrReviewWindow(draft, preview, loc, publish) { BatchClock = clock ?? TimeProvider.System };
                var running = window.RunAsync(token);
                try
                {
                    await exercise(window, scenario, token);
                }
                finally
                {
                    if (window.IsVisible)
                    {
                        window.Close();
                    }
                    await running;
                }
                Assert.Null(window.RegionsView?.Preview);
            }

            var result = direct ? await scenario.Capture.ReviewRegionsAsync(png, Present, cancellationToken: timeout.Token)
                : await scenario.Capture.ReviewAndSaveTextAsync(png, Present, cancellationToken: timeout.Token);
            Assert.True(shown);
            Assert.Null(result);
            Assert.Equal(0, writes);
            Assert.Empty(scenario.Items);
            return true;
        }, timeout.Token);
    }

    /// <summary>Write an opt-in frame from the headless renderer without reading a native desktop.</summary>
    private static void SaveRegionsFrame(Window window, string name)
    {
        var directory = Environment.GetEnvironmentVariable("CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR");
        if (!string.IsNullOrEmpty(directory))
        {
            using var frame = window.CaptureRenderedFrame()!;
            using var output = File.Open(Path.Combine(directory, name), FileMode.CreateNew);
            frame.Save(output);
        }
    }

    /// <summary>Generate a fictional observation schedule with unambiguous fields for the two selections.</summary>
    private static byte[] RegionsSource()
    {
        using var image = new SKBitmap(1200, 800);
        using var canvas = new SKCanvas(image);
        using var paint = new SKPaint { IsAntialias = true };
        using var header = new SKFont(SKTypeface.Default, 39);
        using var text = new SKFont(SKTypeface.Default, 32);
        using var value = new SKFont(SKTypeface.Default, 72);
        canvas.Clear(new SKColor(237, 241, 247));
        paint.Color = SKColors.White;
        canvas.DrawRoundRect(new SKRect(48, 52, 1152, 748), 34, 34, paint);
        paint.Color = new SKColor(39, 62, 94);
        canvas.DrawText("Skyline Observatory", 126, 158, SKTextAlign.Left, header, paint);
        canvas.DrawText("NIGHT SCHEDULE", 1074, 158, SKTextAlign.Right, text, paint);
        paint.Color = new SKColor(78, 105, 142);
        canvas.DrawText("TARGET", 126, 267, SKTextAlign.Left, text, paint);
        canvas.DrawText("LOCAL TIME", 708, 267, SKTextAlign.Left, text, paint);
        paint.Color = new SKColor(16, 41, 81);
        canvas.DrawText("Orion", 126, 383, SKTextAlign.Left, value, paint);
        canvas.DrawText("21:45", 708, 383, SKTextAlign.Left, value, paint);
        paint.Color = new SKColor(229, 235, 243);
        canvas.DrawRoundRect(new SKRect(114, 530, 1086, 682), 20, 20, paint);
        paint.Color = new SKColor(48, 86, 126);
        canvas.DrawText("North terrace", 155, 595, SKTextAlign.Left, header, paint);
        canvas.DrawText("VISIBILITY   /   CLEAR", 155, 650, SKTextAlign.Left, text, paint);
        canvas.DrawCircle(1008, 601, 27, paint);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// <summary>Expose only the active one-shot callback so the test can advance the shared batch deadline.</summary>
    private sealed class RegionClock : TimeProvider
    {
        private Action? _expire;
        internal TimeSpan Due { get; private set; }
        internal int Created { get; private set; }

        /// <summary>A disabled system timer provides a disposable registration without real-time expiration.</summary>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Created++;
            Due = dueTime;
            _expire = () => callback(state);
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }

        /// <summary>Run the active callback on demand.</summary>
        internal void Expire() => Assert.IsType<Action>(_expire).Invoke();
    }
}
