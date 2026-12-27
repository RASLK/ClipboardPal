using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class AppDiagnosticsTests
{
    /// <summary>
    /// Checks that a blocked dispatcher accumulates one pending heartbeat and records its delay when released
    /// </summary>
    [Fact]
    public void ABlockedDispatcherAccumulatesLatencyWithoutQueuingMoreHeartbeats()
    {
        var clock = new ManualClock();
        var dispatcher = new Queue<Action>();
        using var diagnostics = new AppDiagnostics(clock, dispatcher.Enqueue, () => 42_000);
        diagnostics.Start();

        Assert.Equal(TimeSpan.FromSeconds(5), clock.Interval);
        Assert.Equal(0, diagnostics.Snapshot().UiSamples);
        clock.Tick();
        clock.Tick();
        clock.Tick();

        var pending = diagnostics.Snapshot();
        Assert.Equal(0, pending.UiSamples);
        Assert.Equal(TimeSpan.FromSeconds(10), pending.UiPending);
        Assert.Single(dispatcher);

        dispatcher.Dequeue()();
        var delayed = diagnostics.Snapshot();
        Assert.Equal(1, delayed.UiSamples);
        Assert.Equal(1, delayed.UiDelayedSamples);
        Assert.Equal(TimeSpan.FromSeconds(10), delayed.UiLast);
        Assert.Equal(delayed.UiLast, delayed.UiMax);
        Assert.Null(delayed.UiPending);
        Assert.Equal(DiagnosticEventKind.UiDelayed, Assert.Single(delayed.RecentEvents).Kind);

        clock.Tick();
        clock.Advance(TimeSpan.FromMilliseconds(20));
        dispatcher.Dequeue()();
        var recovered = diagnostics.Snapshot();
        Assert.Equal(2, recovered.UiSamples);
        Assert.Equal(1, recovered.UiDelayedSamples);
        Assert.Equal(TimeSpan.FromMilliseconds(20), recovered.UiLast);
        Assert.Equal(TimeSpan.FromSeconds(10), recovered.UiMax);
    }

    /// <summary>
    /// Verifies that disposal stops the timer and a queued callback cannot add a sample afterward
    /// </summary>
    [Fact]
    public void DisposingStopsHeartbeatAndIgnoresTheAlreadyPostedCallback()
    {
        var clock = new ManualClock();
        var dispatcher = new Queue<Action>();
        using var diagnostics = new AppDiagnostics(clock, dispatcher.Enqueue, () => 0);
        diagnostics.Start();
        diagnostics.Start();
        clock.Tick();

        diagnostics.Dispose();
        clock.Tick();

        Assert.Equal(1, clock.CreatedTimers);
        Assert.True(clock.IsDisposed);
        Assert.Single(dispatcher);
        dispatcher.Dequeue()();
        Assert.Equal(0, diagnostics.Snapshot().UiSamples);
        Assert.Null(diagnostics.Snapshot().UiPending);
    }

    /// <summary>
    /// Checks that repeated states produce one event and the journal retains the most recent 24 transitions
    /// </summary>
    [Fact]
    public void EventJournalHasABoundedCapacityAndRecordsOnlyStateChanges()
    {
        var clock = new ManualClock();
        using var diagnostics = new AppDiagnostics(clock, _ => { }, () => 0);

        diagnostics.SetHotkeyStatus(DiagnosticHotkey.Panel, DiagnosticHotkeyStatus.Ready);
        diagnostics.SetHotkeyStatus(DiagnosticHotkey.Panel, DiagnosticHotkeyStatus.Ready);
        Assert.Single(diagnostics.Snapshot().RecentEvents);
        for (var index = 0; index < 40; index++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            diagnostics.StoreOcrReadiness(null);
        }

        var snapshot = diagnostics.Snapshot();
        Assert.Equal(24, snapshot.RecentEvents.Count);
        Assert.All(snapshot.RecentEvents, entry => Assert.Equal(DiagnosticEventKind.OcrProbeFailed, entry.Kind));
        Assert.Equal(TimeSpan.FromSeconds(17), snapshot.RecentEvents[0].SinceStart);
        Assert.Equal(TimeSpan.FromSeconds(40), snapshot.Uptime);
        Assert.Equal(DiagnosticHotkeyStatus.Ready, snapshot.PanelHotkey);
        Assert.Equal(DiagnosticOcrProbe.Failed, snapshot.OcrProbe);
    }

    /// <summary>
    /// Checks that diagnostic JSON includes approved counters and known engines while excluding event details and input strings
    /// </summary>
    [Fact]
    public void ExportContainsOnlyAllowedAggregatesAndKnownEngineStatuses()
    {
        var clock = new ManualClock();
        using var diagnostics = new AppDiagnostics(clock, _ => { }, () => 123_456);
        diagnostics.SetHotkeyStatus(DiagnosticHotkey.Panel, DiagnosticHotkeyStatus.Ready);
        diagnostics.SetHotkeyStatus(DiagnosticHotkey.Screenshot, DiagnosticHotkeyStatus.Disabled);
        diagnostics.RecordOcrOutcome(OcrOutcome.Success);
        diagnostics.RecordOcrOutcome(OcrOutcome.NoText);
        diagnostics.RecordOcrOutcome(OcrOutcome.Failed);
        diagnostics.RecordOcrOutcome(OcrOutcome.EngineUnavailable);
        diagnostics.StoreOcrReadiness([
            new OcrEngineStatus("Windows OCR", false, "SYNTHETIC_DETAIL"),
            new OcrEngineStatus("PP-OCRv5 (built-in)", true, null),
            new OcrEngineStatus("SYNTHETIC_UNKNOWN_ENGINE", true, null)
        ]);
        clock.Advance(TimeSpan.FromSeconds(37));

        using var destination = new MemoryStream();
        diagnostics.WriteReport(destination);
        var report = Encoding.UTF8.GetString(destination.ToArray());
        using var document = JsonDocument.Parse(report);
        var root = document.RootElement;

        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(37, root.GetProperty("uptimeSeconds").GetInt32());
        Assert.Equal(123_456, root.GetProperty("workingSetBytes").GetInt64());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("ui").GetProperty("lastMilliseconds").ValueKind);
        Assert.Equal("Disabled", root.GetProperty("hotkeys").GetProperty("screenshot").GetString());
        var ocr = root.GetProperty("ocr");
        Assert.Equal(1, ocr.GetProperty("succeeded").GetInt32());
        Assert.Equal(1, ocr.GetProperty("noText").GetInt32());
        Assert.Equal(2, ocr.GetProperty("failed").GetInt32());
        Assert.Equal("Completed", ocr.GetProperty("probe").GetString());
        var engines = ocr.GetProperty("engines");
        Assert.False(engines.GetProperty("Windows").GetBoolean());
        Assert.True(engines.GetProperty("BuiltIn").GetBoolean());
        Assert.Equal(2, engines.EnumerateObject().Count());
        Assert.DoesNotContain("SYNTHETIC", report, StringComparison.Ordinal);
        Assert.DoesNotContain("recentEvents", report, StringComparison.Ordinal);
    }

    /// <summary>Verifies eviction order, monotonic timing and the exact operation report fields.</summary>
    [Fact]
    public void OperationReportIsBoundedAndUsesOnlyFixedCategories()
    {
        var clock = new ManualClock();
        using var diagnostics = new AppDiagnostics(clock, _ => { }, () => 0);
        for (var index = 0; index < 32; index++)
        {
            var start = diagnostics.Timestamp();
            clock.Advance(TimeSpan.FromMilliseconds(index + 1));
            diagnostics.RecordOperation(DiagnosticStage.ClipClipboard, DiagnosticReason.TimedOut, start);
        }

        using var destination = new MemoryStream();
        diagnostics.WriteReport(destination);
        using var document = JsonDocument.Parse(destination.ToArray());
        var operations = document.RootElement.GetProperty("recentOperations").EnumerateArray().ToArray();
        Assert.Equal(24, operations.Length);
        Assert.Equal(45, operations[0].GetProperty("sinceStartMilliseconds").GetInt32());
        Assert.Equal(32, operations[^1].GetProperty("durationMilliseconds").GetInt32());
        Assert.All(operations, operation =>
        {
            Assert.Equal(4, operation.EnumerateObject().Count());
            Assert.Equal("ClipClipboard", operation.GetProperty("stage").GetString());
            Assert.Equal("TimedOut", operation.GetProperty("reason").GetString());
        });
    }

    /// <summary>Checks that each journal category has a display value in each supported language.</summary>
    [Fact]
    public void EveryOperationStageAndReasonIsLocalized()
    {
        var localization = new LocalizationService();
        foreach (var language in Enum.GetValues<UiLanguage>())
        {
            localization.SetLanguage(language);
            foreach (var stage in Enum.GetValues<DiagnosticStage>())
            {
                Assert.NotEqual($"diag.stage.{stage}", localization[$"diag.stage.{stage}"]);
            }
            foreach (var reason in Enum.GetValues<DiagnosticReason>())
            {
                Assert.NotEqual($"diag.reason.{reason}", localization[$"diag.reason.{reason}"]);
            }
            Assert.Contains("500", string.Format(localization["diag.operations.item"], "00:00:01", "stage", "reason", 500));
        }
    }

    /// <summary>Expired delays leave the percentile window while the session maximum stays intact.</summary>
    [Fact]
    public void RecentHeartbeatPercentileDropsExpiredSamplesAndExcludesPendingWork()
    {
        var clock = new ManualClock();
        var dispatcher = new Queue<Action>();
        using var diagnostics = new AppDiagnostics(clock, dispatcher.Enqueue, () => 123);
        diagnostics.Start();
        Assert.Null(diagnostics.Snapshot().UiP95);
        for (var index = 0; index < 64; index++)
        {
            clock.Tick();
            clock.Advance(TimeSpan.FromMilliseconds(index < 4 ? 700 : index - 3));
            dispatcher.Dequeue()();
            if (index == 59)
            {
                Assert.Equal(TimeSpan.FromMilliseconds(700), diagnostics.Snapshot().UiP95);
            }
        }
        clock.Tick();
        clock.Advance(TimeSpan.FromSeconds(10));
        var state = diagnostics.Snapshot();
        Assert.Equal(64, state.UiSamples);
        Assert.Equal(60, state.UiWindowSamples);
        Assert.Equal(TimeSpan.FromMilliseconds(57), state.UiP95);
        Assert.Equal(TimeSpan.FromMilliseconds(700), state.UiMax);
        using var stream = new MemoryStream();
        diagnostics.WriteReport(stream);
        using var report = JsonDocument.Parse(stream.ToArray());
        var root = report.RootElement;
        Assert.True(root.GetProperty("managedHeapBytes").GetInt64() > 0);
        Assert.Equal(60, root.GetProperty("ui").GetProperty("recentSamples").GetInt32());
        Assert.Equal(57, root.GetProperty("ui").GetProperty("recentP95Milliseconds").GetInt32());
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _timestamp;
        private ManualTimer? _timer;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        /// <summary>
        /// Reports ticks advanced by the fixture clock
        /// </summary>
        /// <returns>Elapsed fixture time in ticks</returns>
        public override long GetTimestamp() => _timestamp;
        public int CreatedTimers { get; private set; }
        public TimeSpan Interval { get; private set; }
        public bool IsDisposed => _timer?.IsDisposed == true;

        /// <summary>
        /// Records the requested heartbeat interval and installs a timer the test can trigger
        /// </summary>
        /// <param name="callback">Callback that posts a heartbeat</param>
        /// <param name="state">State forwarded to the heartbeat</param>
        /// <param name="dueTime">Initial delay, expected to equal the interval</param>
        /// <param name="period">Interval between heartbeats</param>
        /// <returns>The recorded timer, which the test can fire directly</returns>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(period, dueTime);
            Interval = period;
            CreatedTimers++;
            _timer = new ManualTimer(() => callback(state));
            return _timer;
        }

        /// <summary>
        /// Advances the clock by one scheduled interval and fires the installed timer
        /// </summary>
        public void Tick()
        {
            Advance(Interval);
            _timer!.Fire();
        }

        /// <summary>
        /// Increments elapsed time without firing the timer
        /// </summary>
        /// <param name="interval">Simulated elapsed time</param>
        public void Advance(TimeSpan interval) => _timestamp += interval.Ticks;
    }

    /// <summary>
    /// Represents a periodic callback driven explicitly by the fixture
    /// </summary>
    /// <param name="onTick">Callback to run when the timer fires</param>
    private sealed class ManualTimer(Action onTick) : ITimer
    {
        public bool IsDisposed { get; private set; }
        /// <summary>
        /// Fails if diagnostics tries to reschedule the test timer
        /// </summary>
        /// <param name="dueTime">Requested initial delay</param>
        /// <param name="period">Requested repeat interval</param>
        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

        /// <summary>
        /// Delivers a heartbeat only while the timer is active
        /// </summary>
        public void Fire()
        {
            if (!IsDisposed)
            {
                onTick();
            }
        }

        /// <summary>
        /// Prevents further test-driven heartbeats
        /// </summary>
        public void Dispose() => IsDisposed = true;

        /// <summary>
        /// Disables the timer without waiting for any background work
        /// </summary>
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

[Collection("Feedback rendering")]
public sealed class DiagnosticsWindowTests
{
    /// <summary>Closing a diagnostics window revokes a result even when the probe ignores cancellation.</summary>
    [Fact]
    public async Task ClosingAProbeIgnoresAReadinessResultThatArrivesLater()
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        await session.Dispatch<bool>(async () =>
        {
            using var diagnostics = new AppDiagnostics();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var pending = new TaskCompletionSource<IReadOnlyList<OcrEngineStatus>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var ocr = new StubOcr(completed: false) { Pending = pending.Task };
            var window = new DiagnosticsWindow(diagnostics, new LocalizationService(), ocr);
            window.Show();
            window.GetControl<Button>("ProbeButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Close();
            Assert.True(ocr.Cancellation.IsCancellationRequested);
            while (diagnostics.Snapshot().RecentOperations.Count == 0)
            {
                await Task.Delay(10, deadline.Token);
            }
            pending.SetResult([new OcrEngineStatus("PP-OCRv5 (built-in)", true, null)]);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            var snapshot = diagnostics.Snapshot();
            Assert.Equal(DiagnosticOcrProbe.NotRun, snapshot.OcrProbe);
            var operation = Assert.Single(snapshot.RecentOperations);
            Assert.Equal(DiagnosticStage.OcrProbe, operation.Stage);
            Assert.Equal(DiagnosticReason.Cancelled, operation.Reason);
            return true;
        }, CancellationToken.None);
    }

    /// <summary>
    /// Checks on-demand OCR probing and cancels an outstanding probe when the headless diagnostics window closes
    /// </summary>
    /// <param name="completed">Whether the stub finishes before the window closes</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReadinessIsCheckedOnRequestAndAPendingCheckIsCancelledOnClose(bool completed)
    {
        var session = HeadlessTestHost.For<FeedbackRenderTests.RenderApplication>();
        await session.Dispatch(() =>
        {
            using var diagnostics = new AppDiagnostics();
            var ocr = new StubOcr(completed);
            var window = new DiagnosticsWindow(diagnostics, new LocalizationService(), ocr);
            window.Show();
            try
            {
                Assert.Equal(0, ocr.Checks);
                var button = window.FindControl<Button>("ProbeButton")!;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, ocr.Checks);
                Assert.Equal(completed, button.IsEnabled);
                var snapshot = diagnostics.Snapshot();
                Assert.Equal(completed ? DiagnosticOcrProbe.Completed : DiagnosticOcrProbe.NotRun, snapshot.OcrProbe);
                if (completed)
                {
                    Assert.True(Assert.Single(snapshot.OcrEngines).Ready);
                }
            }
            finally
            {
                window.Close();
            }
            if (!completed)
            {
                Assert.True(ocr.Cancellation.IsCancellationRequested);
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// Models an immediately ready or cancellation-only OCR probe
    /// </summary>
    /// <param name="completed">Whether the readiness response should complete immediately</param>
    private sealed class StubOcr(bool completed) : IOcrService
    {
        public int Checks { get; private set; }
        public CancellationToken Cancellation { get; private set; }
        public Task<IReadOnlyList<OcrEngineStatus>>? Pending { get; init; }

        /// <summary>
        /// Fails on recognition because the diagnostics window only requests engine readiness
        /// </summary>
        /// <param name="imagePath">Image path supplied by an unexpected caller</param>
        /// <param name="cancellationToken">Cancellation token supplied by an unexpected caller</param>
        public Task<OcrResult> RecognizeAsync(string imagePath, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The diagnostics window must not recognize or read an image.");

        /// <summary>
        /// Records the request token and either reports a ready built-in engine or waits for cancellation
        /// </summary>
        /// <param name="cancellationToken">Token observed by the window-close assertion</param>
        /// <returns>The injected statuses or a single ready built-in engine status</returns>
        public async Task<IReadOnlyList<OcrEngineStatus>> ProbeAsync(CancellationToken cancellationToken = default)
        {
            Checks++;
            Cancellation = cancellationToken;
            if (Pending is not null)
            {
                return await Pending;
            }
            if (!completed)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            return [new OcrEngineStatus("PP-OCRv5 (built-in)", true, null)];
        }
    }
}
