using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Platform;

internal enum DiagnosticHotkey
{
    Panel,
    Screenshot
}

internal enum DiagnosticHotkeyStatus
{
    Unknown,
    Disabled,
    Ready,
    Unavailable
}

internal enum DiagnosticEventKind
{
    UiDelayed,
    HotkeysChanged,
    OcrProbeCompleted,
    OcrProbeFailed
}

internal enum DiagnosticOcrEngine
{
    AppleVision,
    BuiltIn,
    Windows
}

internal enum DiagnosticOcrProbe
{
    NotRun,
    Completed,
    Failed
}

/// <summary>
/// Records a predefined diagnostic event without retaining user input
/// </summary>
/// <param name="Kind">The event category</param>
/// <param name="SinceStart">The elapsed time since the monitor was created</param>
internal sealed record DiagnosticEvent(DiagnosticEventKind Kind, TimeSpan SinceStart);
/// <summary>
/// Carries readiness for an allowlisted recognition engine
/// </summary>
/// <param name="Engine">The engine identifier</param>
/// <param name="Ready">Whether the last probe reported it ready</param>
internal sealed record DiagnosticEngineStatus(DiagnosticOcrEngine Engine, bool Ready);

/// <summary>
/// Holds a point-in-time copy of the process diagnostics displayed by the app
/// </summary>
/// <param name="Uptime">The elapsed time since monitor creation</param>
/// <param name="WorkingSetBytes">The sampled process working set</param>
/// <param name="ManagedBytes">Approximate bytes in the managed heap without forcing collection</param>
/// <param name="UiWindowSamples">Number of completed callbacks in the current latency window</param>
/// <param name="UiP95">Nearest-rank p95 of the most recent completed callbacks</param>
/// <param name="UiSamples">The count of completed heartbeat callbacks</param>
/// <param name="UiDelayedSamples">The count of callbacks at or above the delay threshold</param>
/// <param name="UiLast">The most recent completed heartbeat latency</param>
/// <param name="UiMax">The largest completed heartbeat latency</param>
/// <param name="UiPending">The age of the pending callback, if any</param>
/// <param name="PanelHotkey">The panel hotkey state</param>
/// <param name="ScreenshotHotkey">The screenshot hotkey state</param>
/// <param name="OcrSucceeded">The number of successful OCR operations</param>
/// <param name="OcrNoText">The number of OCR operations that found no text</param>
/// <param name="OcrFailed">The number of failed or unavailable OCR operations</param>
/// <param name="OcrProbe">The last readiness probe state</param>
/// <param name="OcrEngines">The readiness state of recognized engines</param>
/// <param name="RecentEvents">The bounded in-memory event history</param>
/// <param name="History">The current history persistence status and elapsed time since the last successful save</param>
/// <param name="RecentOperations">Recent fixed-category outcomes and their elapsed times</param>
internal sealed record DiagnosticsSnapshot(
    TimeSpan Uptime,
    long WorkingSetBytes,
    long ManagedBytes,
    int UiWindowSamples,
    TimeSpan? UiP95,
    int UiSamples,
    int UiDelayedSamples,
    TimeSpan? UiLast,
    TimeSpan? UiMax,
    TimeSpan? UiPending,
    DiagnosticHotkeyStatus PanelHotkey,
    DiagnosticHotkeyStatus ScreenshotHotkey,
    int OcrSucceeded,
    int OcrNoText,
    int OcrFailed,
    DiagnosticOcrProbe OcrProbe,
    IReadOnlyList<DiagnosticEngineStatus> OcrEngines,
    IReadOnlyList<DiagnosticEvent> RecentEvents,
    HistoryPersistenceDiagnostics History,
    IReadOnlyList<DiagnosticOperation> RecentOperations);

/// <summary>Collects bounded, process-local diagnostics using elapsed times and predefined states.</summary>
internal sealed partial class AppDiagnostics : IDisposable
{
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(5);
    internal static readonly TimeSpan DelayThreshold = TimeSpan.FromMilliseconds(250);
    private const int EventCapacity = 24;
    private readonly Lock _gate = new();
    private readonly Queue<DiagnosticEvent> _events = new(EventCapacity);
    private readonly TimeProvider _clock;
    private readonly Func<long> _workingSet;
    private readonly Action<Action> _postToUi;
    private readonly long _startedAt;
    private ITimer? _timer;
    private bool _disposed;
    private long? _heartbeatPostedAt;
    // At one check per five seconds, retain at most five minutes of completed callbacks.
    private const int LatencyCapacity = 60;
    private readonly TimeSpan[] _recentLatency = new TimeSpan[LatencyCapacity];
    private int _uiSamples;
    private int _uiDelayedSamples;
    private TimeSpan? _uiLast;
    private TimeSpan? _uiMax;
    private DiagnosticHotkeyStatus _panelHotkey;
    private DiagnosticHotkeyStatus _screenshotHotkey;
    private int _ocrSucceeded;
    private int _ocrNoText;
    private int _ocrFailed;
    private DiagnosticOcrProbe _ocrProbe;
    private DiagnosticEngineStatus[] _ocrEngines = [];
    private Func<HistoryPersistenceDiagnostics>? _readHistory;

    /// <summary>
    /// Creates a monitor that samples process memory and posts background-priority heartbeats to Avalonia
    /// </summary>
    public AppDiagnostics()
        : this(TimeProvider.System, action => Dispatcher.UIThread.Post(action, DispatcherPriority.Background),
            () => Environment.WorkingSet)
    {
    }

    /// <summary>
    /// Initializes diagnostics with replaceable time, dispatch, and memory providers
    /// </summary>
    /// <param name="clock">The clock for elapsed measurements and timer scheduling</param>
    /// <param name="postToUi">Enqueues the heartbeat callback on the UI thread</param>
    /// <param name="workingSet">Samples the process working set in bytes</param>
    internal AppDiagnostics(TimeProvider clock, Action<Action> postToUi, Func<long> workingSet)
    {
        _clock = clock;
        _postToUi = postToUi;
        _workingSet = workingSet;
        _startedAt = clock.GetTimestamp();
    }

    /// <summary>
    /// Starts one recurring heartbeat timer for the monitor
    /// </summary>
    /// <param name="onSample">Optional background maintenance sharing this session's existing timer</param>
    public void Start(Action? onSample = null)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _timer ??= _clock.CreateTimer(
                callback: _ =>
                {
                    PostHeartbeat();
                    onSample?.Invoke();
                },
                state: null,
                dueTime: HeartbeatInterval,
                period: HeartbeatInterval);
        }
    }

    /// <summary>Connects a non-blocking source of predefined history diagnostics from the active session.</summary>
    /// <param name="readHistory">A callback that supplies the current history persistence diagnostics snapshot</param>
    public void SetHistorySource(Func<HistoryPersistenceDiagnostics> readHistory) =>
        Volatile.Write(ref _readHistory, readHistory);

    // The timer runs off the UI thread, so a blocked dispatcher cannot delay when the measurement starts.
    // Keep at most one outstanding callback through a stall.
    /// <summary>
    /// Timestamps a heartbeat off the UI thread and queues it only if no callback is outstanding
    /// </summary>
    private void PostHeartbeat()
    {
        lock (_gate)
        {
            if (_disposed || _heartbeatPostedAt.HasValue)
            {
                return;
            }
            _heartbeatPostedAt = _clock.GetTimestamp();
        }

        try
        {
            _postToUi(RecordHeartbeat);
        }
        catch (InvalidOperationException)
        {
            // The dispatcher may already be shutting down.
            lock (_gate)
            {
                _heartbeatPostedAt = null;
            }
        }
    }

    /// <summary>
    /// Updates the latency counters when the posted heartbeat reaches the dispatcher
    /// </summary>
    private void RecordHeartbeat()
    {
        lock (_gate)
        {
            if (_disposed || _heartbeatPostedAt is not { } postedAt)
            {
                return;
            }
            _heartbeatPostedAt = null;
            var latency = _clock.GetElapsedTime(postedAt);
            _recentLatency[_uiSamples % LatencyCapacity] = latency;
            _uiSamples++;
            _uiLast = latency;
            if (!_uiMax.HasValue || latency > _uiMax)
            {
                _uiMax = latency;
            }
            if (latency >= DelayThreshold)
            {
                _uiDelayedSamples++;
                AddEvent(DiagnosticEventKind.UiDelayed);
            }
        }
    }

    /// <summary>
    /// Records a hotkey status transition without retaining the chord itself
    /// </summary>
    /// <param name="hotkey">The panel or screenshot hotkey being monitored</param>
    /// <param name="status">The new availability state</param>
    public void SetHotkeyStatus(DiagnosticHotkey hotkey, DiagnosticHotkeyStatus status)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            ref var current = ref (hotkey == DiagnosticHotkey.Panel ? ref _panelHotkey : ref _screenshotHotkey);
            if (current != status)
            {
                current = status;
                AddEvent(DiagnosticEventKind.HotkeysChanged);
            }
        }
    }

    /// <summary>
    /// Updates the aggregate OCR counters while discarding recognition output
    /// </summary>
    /// <param name="outcome">The final recognition outcome</param>
    public void RecordOcrOutcome(OcrOutcome outcome)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            switch (outcome)
            {
                case OcrOutcome.Success:
                    _ocrSucceeded++;
                    break;
                case OcrOutcome.NoText:
                    _ocrNoText++;
                    break;
                case OcrOutcome.Failed:
                case OcrOutcome.EngineUnavailable:
                    _ocrFailed++;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null);
            }
        }
    }

    /// <summary>
    /// Stores readiness only for allowlisted engines and records completion or failure
    /// </summary>
    /// <param name="results">The engine probe results, or null when the probe failed</param>
    public void StoreOcrReadiness(IReadOnlyList<OcrEngineStatus>? results)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var engines = new Dictionary<DiagnosticOcrEngine, bool>(3);
            foreach (var result in results ?? [])
            {
                DiagnosticOcrEngine? engine = result.Name switch
                {
                    "Apple Vision" => DiagnosticOcrEngine.AppleVision,
                    "PP-OCRv5 (built-in)" => DiagnosticOcrEngine.BuiltIn,
                    "Windows OCR" => DiagnosticOcrEngine.Windows,
                    _ => null
                };
                if (engine.HasValue)
                {
                    engines[engine.Value] = result.Ready;
                }
            }

            _ocrEngines = engines.Select(engine => new DiagnosticEngineStatus(engine.Key, engine.Value)).ToArray();
            _ocrProbe = results is null ? DiagnosticOcrProbe.Failed : DiagnosticOcrProbe.Completed;
            AddEvent(results is null ? DiagnosticEventKind.OcrProbeFailed : DiagnosticEventKind.OcrProbeCompleted);
        }
    }

    /// <summary>
    /// Appends an elapsed-time event to the bounded history while the caller holds the lock
    /// </summary>
    /// <param name="kind">The predefined event category</param>
    private void AddEvent(DiagnosticEventKind kind)
    {
        if (_events.Count == EventCapacity)
        {
            _events.Dequeue();
        }
        _events.Enqueue(new DiagnosticEvent(kind, _clock.GetElapsedTime(_startedAt)));
    }

    /// <summary>Sorts a bounded copy only on request, preserving the ring's eviction order.</summary>
    private TimeSpan? RecentP95(int count)
    {
        if (count == 0)
        {
            return null;
        }
        Span<TimeSpan> samples = stackalloc TimeSpan[count];
        _recentLatency.AsSpan(0, count).CopyTo(samples);
        samples.Sort();
        return samples[(95 * count - 1) / 100];
    }

    /// <summary>
    /// Copies the timers, counters, and event history for a diagnostics reader
    /// </summary>
    /// <returns>The current snapshot including the age of any outstanding heartbeat</returns>
    public DiagnosticsSnapshot Snapshot()
    {
        var memory = _workingSet();
        var managed = GC.GetTotalMemory(forceFullCollection: false);
        var history = Volatile.Read(ref _readHistory)?.Invoke() ?? default;
        lock (_gate)
        {
            var count = Math.Min(LatencyCapacity, _uiSamples);
            return new DiagnosticsSnapshot(
                Uptime: _clock.GetElapsedTime(_startedAt),
                WorkingSetBytes: memory,
                ManagedBytes: managed,
                UiWindowSamples: count,
                UiP95: RecentP95(count),
                UiSamples: _uiSamples,
                UiDelayedSamples: _uiDelayedSamples,
                UiLast: _uiLast,
                UiMax: _uiMax,
                UiPending: _heartbeatPostedAt is { } postedAt ? _clock.GetElapsedTime(postedAt) : null,
                PanelHotkey: _panelHotkey,
                ScreenshotHotkey: _screenshotHotkey,
                OcrSucceeded: _ocrSucceeded,
                OcrNoText: _ocrNoText,
                OcrFailed: _ocrFailed,
                OcrProbe: _ocrProbe,
                OcrEngines: _ocrEngines.ToArray(),
                RecentEvents: _events.ToArray(),
                History: history,
                RecentOperations: _operations.ToArray());
        }
    }

    /// <summary>Writes allowlisted aggregates and recent operation stages to the local report.</summary>
    /// <param name="destination">The stream that receives the JSON report</param>
    public void WriteReport(Stream destination)
    {
        var snapshot = Snapshot();
        using var json = new Utf8JsonWriter(destination, new JsonWriterOptions { Indented = true });
        json.WriteStartObject();
        json.WriteNumber("schemaVersion", 1);
        json.WriteString("platform", OperatingSystem.IsWindows() ? "Windows" :
            OperatingSystem.IsMacOS() ? "macOS" : OperatingSystem.IsLinux() ? "Linux" : "Other");
        json.WriteString("processArchitecture", RuntimeInformation.ProcessArchitecture.ToString());
        json.WriteString("appVersion", typeof(AppDiagnostics).Assembly.GetName().Version?.ToString());
        json.WriteNumber("uptimeSeconds", (long)snapshot.Uptime.TotalSeconds);
        json.WriteNumber("workingSetBytes", snapshot.WorkingSetBytes);
        json.WriteNumber("managedHeapBytes", snapshot.ManagedBytes);
        json.WriteStartObject("ui");
        json.WriteNumber("recentSamples", snapshot.UiWindowSamples);
        WriteDuration(json, "recentP95Milliseconds", snapshot.UiP95);
        json.WriteNumber("sampleIntervalMilliseconds", HeartbeatInterval.TotalMilliseconds);
        json.WriteNumber("delayThresholdMilliseconds", DelayThreshold.TotalMilliseconds);
        json.WriteNumber("samples", snapshot.UiSamples);
        json.WriteNumber("delayedSamples", snapshot.UiDelayedSamples);
        WriteDuration(json, "lastMilliseconds", snapshot.UiLast);
        WriteDuration(json, "maxMilliseconds", snapshot.UiMax);
        WriteDuration(json, "pendingMilliseconds", snapshot.UiPending);
        json.WriteEndObject();
        json.WriteStartObject("hotkeys");
        json.WriteString("panel", snapshot.PanelHotkey.ToString());
        json.WriteString("screenshot", snapshot.ScreenshotHotkey.ToString());
        json.WriteEndObject();
        json.WriteStartObject("ocr");
        json.WriteNumber("succeeded", snapshot.OcrSucceeded);
        json.WriteNumber("noText", snapshot.OcrNoText);
        json.WriteNumber("failed", snapshot.OcrFailed);
        json.WriteString("probe", snapshot.OcrProbe.ToString());
        json.WriteStartObject("engines");
        foreach (var engine in snapshot.OcrEngines)
        {
            json.WriteBoolean(engine.Engine.ToString(), engine.Ready);
        }
        json.WriteEndObject();
        json.WriteEndObject();
        json.WriteStartObject("history");
        json.WriteString("status", snapshot.History.Status.ToString());
        if (snapshot.History.LastSuccessfulSaveAge is { } saveAge)
        {
            json.WriteNumber("lastSuccessfulSaveSecondsAgo", (long)saveAge.TotalSeconds);
        }
        else
        {
            json.WriteNull("lastSuccessfulSaveSecondsAgo");
        }
        json.WriteEndObject();
        WriteOperations(json, snapshot.RecentOperations);
        json.WriteEndObject();
    }

    /// <summary>
    /// Writes an elapsed duration as whole milliseconds or JSON null
    /// </summary>
    /// <param name="json">The active diagnostic JSON writer</param>
    /// <param name="name">The property name</param>
    /// <param name="duration">The duration, if measured</param>
    private static void WriteDuration(Utf8JsonWriter json, string name, TimeSpan? duration)
    {
        if (duration.HasValue)
        {
            json.WriteNumber(name, (long)duration.Value.TotalMilliseconds);
        }
        else
        {
            json.WriteNull(name);
        }
    }

    /// <summary>
    /// Stops heartbeat sampling and invalidates any callback already queued
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            _heartbeatPostedAt = null;
            Volatile.Write(ref _readHistory, null);
        }
    }
}
