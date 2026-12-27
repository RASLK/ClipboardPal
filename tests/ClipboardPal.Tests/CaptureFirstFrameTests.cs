using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed partial class CaptureWorkflowTests
{
    /// <summary>A second shortcut or shutdown during startup must drain the read without ever showing the host.</summary>
    /// <param name="mode">The initially requested source</param>
    /// <param name="shutdown">Use application shutdown instead of the repeated shortcut</param>
    [Theory]
    [InlineData(ScreenshotTiming.Live, false)]
    [InlineData(ScreenshotTiming.Frozen, true)]
    public async Task InitialReadStartsBeforeHostSetupAndNeverReopensAfterCancellation(ScreenshotTiming mode, bool shutdown)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var session = HeadlessTestHost.For<ScreenshotEditorTests.ScreenshotEditorApplication>();
        await session.Dispatch(async () =>
        {
            var source = new Frames { Block = true };
            await using var scenario = new FeedbackCaptureTests.CaptureScenario();
            using var diagnostics = new AppDiagnostics();
            var opens = 0;
            var editor = new ScreenshotOverlayWindow(source, new LocalizationService(), scenario.Capture,
                new AppSettings { ScreenshotTiming = mode }, scenario)
            {
                CaptureDiagnostics = diagnostics,
                HostShown = () => opens++
            };
            var startedBeforeAttach = false;
            editor.AttachedToVisualTree += (_, _) => startedBeforeAttach = source.Started.Task.IsCompleted;
            var running = editor.RunAsync(_ => ValueTask.FromResult<PixelPoint?>(null));
            try
            {
                await source.Started.Task.WaitAsync(token);
                Assert.True(startedBeforeAttach);
                Assert.False(running.IsCompleted);
                Assert.False(Assert.IsType<Window>(TopLevel.GetTopLevel(editor)).IsVisible);
                if (shutdown)
                {
                    await editor.StopAsync().WaitAsync(token);
                }
                else
                {
                    Assert.True(editor.CancelPendingFrame());
                }
                await running.WaitAsync(token);
                Assert.True(source.Aborted);
                Assert.False(editor.CancelPendingFrame());
                Assert.Equal(0, opens);
                Assert.Empty(scenario.Feedback);
                var operation = Assert.Single(diagnostics.Snapshot().RecentOperations);
                Assert.Equal(DiagnosticStage.CaptureInitialRead, operation.Stage);
                Assert.Equal(DiagnosticReason.Cancelled, operation.Reason);
            }
            finally
            {
                await editor.StopAsync().WaitAsync(token);
            }
        }, token);
    }

    /// <summary>Only a live capture can proceed without the original image, with the unavailable choice disabled.</summary>
    [Theory]
    [InlineData(ScreenshotTiming.Live)]
    [InlineData(ScreenshotTiming.Frozen)]
    public async Task InitialReadFailureOnlyOffersAvailableSources(ScreenshotTiming mode)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var session = HeadlessTestHost.For<ScreenshotEditorTests.ScreenshotEditorApplication>();
        await session.Dispatch(async () =>
        {
            var source = new Frames { Missing = true };
            await using var scenario = new FeedbackCaptureTests.CaptureScenario();
            using var diagnostics = new AppDiagnostics();
            var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var failures = 0;
            var editor = new ScreenshotOverlayWindow(source, new LocalizationService(), scenario.Capture,
                new AppSettings { ScreenshotTiming = mode }, scenario)
            {
                CaptureDiagnostics = diagnostics,
                HostShown = () => shown.TrySetResult()
            };
            editor.CaptureFailed += _ => failures++;
            var running = editor.RunAsync(_ => ValueTask.FromResult<PixelPoint?>(null));
            try
            {
                await Task.WhenAny(shown.Task, running).WaitAsync(token);
                var operation = Assert.Single(diagnostics.Snapshot().RecentOperations);
                Assert.Equal(DiagnosticStage.CaptureInitialRead, operation.Stage);
                Assert.Equal(DiagnosticReason.Failed, operation.Reason);
                if (mode == ScreenshotTiming.Live)
                {
                    Assert.True(shown.Task.IsCompletedSuccessfully);
                    var window = Assert.IsType<Window>(TopLevel.GetTopLevel(editor));
                    Select(window);
                    Assert.False(editor.GetControl<Button>("ShortcutFrame").IsEffectivelyEnabled);
                    Assert.True(editor.GetControl<Button>("LiveFrame").IsEffectivelyEnabled);
                    Assert.False(editor.GetControl<Image>("FrozenFrame").IsVisible);
                    Assert.Equal(0, failures);
                }
                else
                {
                    await running.WaitAsync(token);
                    Assert.False(shown.Task.IsCompleted);
                    Assert.Equal(1, failures);
                }
                Assert.Equal(0, source.Count);
            }
            finally
            {
                await editor.StopAsync().WaitAsync(token);
                await running.WaitAsync(token);
            }
        }, token);
    }

    /// <summary>Measures editor construction, the synthetic display read, host presentation and the first rendered frame.</summary>
    /// <param name="useWorker">Also exercise the real desktop capture worker with the same synthetic encoder</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CaptureShowsOneHostAndRendersTheRequestedFrameBeforeInteraction(bool useWorker)
    {
        var output = Environment.GetEnvironmentVariable("CLIPBOARDPAL_CAPTURE_SAMPLE_DIR");
        var pairs = string.IsNullOrEmpty(output) ? 1 : 100;
        var worker = useWorker ? new NativeScreenCaptureWorker(TimeSpan.FromSeconds(10)) : null;
        var samples = new List<string> { "pair,mode,width,height,construction_ms,source_ms,host_ms,frame_ms,selection_ms" };
        var session = HeadlessTestHost.For<ScreenshotEditorTests.ScreenshotEditorApplication>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(pairs == 1 ? 1 : 5));
        var token = deadline.Token;
        await session.Dispatch(async () =>
        {
            var display = new Window();
            var bounds = display.Screens.Primary!.Bounds;
            display.Close();
            var text = new LocalizationService();
            await using var scenario = new FeedbackCaptureTests.CaptureScenario();
            for (var pair = 0; pair < pairs; pair++)
            {
                for (var turn = 0; turn < 2; turn++)
                {
                    token.ThrowIfCancellationRequested();
                    var mode = (pair + turn) % 2 == 0 ? ScreenshotTiming.Live : ScreenshotTiming.Frozen;
                    var source = new Frames { Bounds = () => bounds, Worker = worker };
                    var settings = new AppSettings { ScreenshotTiming = mode };
                    var shown = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using var diagnostics = new AppDiagnostics();
                    var opens = 0;
                    var start = Stopwatch.GetTimestamp();
                    var editor = new ScreenshotOverlayWindow(source, text, scenario.Capture, settings, scenario)
                    {
                        CaptureDiagnostics = diagnostics,
                        HostShown = () =>
                        {
                            opens++;
                            shown.TrySetResult(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                        }
                    };
                    var construction = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    var running = editor.RunAsync(_ => ValueTask.FromResult<PixelPoint?>(null));
                    try
                    {
                        Assert.Same(shown.Task, await Task.WhenAny(shown.Task, running).WaitAsync(token));
                        var host = await shown.Task;
                        var window = Assert.IsType<Window>(TopLevel.GetTopLevel(editor));
                        double elapsed;
                        using (var frame = await FirstEditorFrameAsync(window, token))
                        {
                            elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                            Assert.Equal(bounds.Size, frame.PixelSize);
                            AssertInitialPixels(frame, mode);
                        }
                        Assert.True(window.IsVisible);
                        Assert.Equal(1, opens);
                        Assert.Equal(1, source.Count);
                        Assert.Equal(mode == ScreenshotTiming.Frozen, editor.GetControl<Image>("FrozenFrame").IsVisible);
                        var read = Assert.Single(diagnostics.Snapshot().RecentOperations);
                        Assert.Equal(DiagnosticStage.CaptureInitialRead, read.Stage);
                        Assert.Equal(DiagnosticReason.Completed, read.Reason);
                        Assert.True(elapsed >= host && host >= read.Duration.TotalMilliseconds);
                        var sourceTime = read.Duration.TotalMilliseconds;
                        // Measure the next gesture separately so a faster first frame cannot hide a slower toolbar.
                        var selectionStart = Stopwatch.GetTimestamp();
                        Click(window, editor, "FullScreenButton");
                        using var selected = await FirstEditorFrameAsync(window, token);
                        var selectionTime = Stopwatch.GetElapsedTime(selectionStart).TotalMilliseconds;
                        var copy = editor.GetControl<Button>("CopyButton");
                        Assert.True(copy.IsEffectivelyVisible && copy.IsEffectivelyEnabled && copy.Bounds.Width > 0);
                        Assert.False(editor.GetControl<Border>("StartGuide").IsVisible);
                        Assert.Equal(1, source.Count);
                        samples.Add(FormattableString.Invariant(
                            $"{pair},{mode},{bounds.Width},{bounds.Height},{construction:F3},{sourceTime:F3},{host:F3},{elapsed:F3},{selectionTime:F3}"));
                    }
                    finally
                    {
                        await editor.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
                        await running.WaitAsync(token);
                    }
                }
            }
        }, token);
        if (!string.IsNullOrEmpty(output))
        {
            var file = useWorker ? "capture-worker.csv" : "capture.csv";
            await File.WriteAllLinesAsync(Path.Combine(output, file), samples, token);
        }
    }

    /// <summary>Checks the actual shaded desktop at the center, away from the guide and corner commands.</summary>
    private static void AssertInitialPixels(WriteableBitmap frame, ScreenshotTiming mode)
    {
        using var buffer = frame.Lock();
        Assert.True(buffer.Format == PixelFormat.Bgra8888 || buffer.Format == PixelFormat.Rgba8888);
        var center = buffer.Size.Height / 2 * buffer.RowBytes + buffer.Size.Width / 2 * 4;
        var red = Marshal.ReadByte(buffer.Address, center + (buffer.Format == PixelFormat.Bgra8888 ? 2 : 0));
        var alpha = Marshal.ReadByte(buffer.Address, center + 3);
        if (mode == ScreenshotTiming.Frozen)
        {
            Assert.Equal(255, alpha);
            Assert.InRange(red, 175, 205);
        }
        else
        {
            Assert.InRange(alpha, 65, 75);
            Assert.InRange(red, 0, 12);
        }
    }

    /// <summary>Includes the dispatcher wait when the compositor has not yet produced a surface for the new host.</summary>
    private static async Task<WriteableBitmap> FirstEditorFrameAsync(Window window, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        while (window.IsVisible)
        {
            deadline.Token.ThrowIfCancellationRequested();
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            if (window.CaptureRenderedFrame() is { } frame)
            {
                return frame;
            }
            await Task.Delay(1, deadline.Token);
        }
        throw new InvalidOperationException("The capture host closed before presenting a frame.");
    }
}
