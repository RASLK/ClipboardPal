using System.Text.Json;

namespace ClipboardPal.Platform;

internal enum DiagnosticStage
{
    DesktopStartup,
    DesktopDispatch,
    PanelShow,
    PanelHide,
    PanelClose,
    ClipWait,
    ClipClipboard,
    ClipFocus,
    ClipQueueCommit,
    RegionLoad,
    RegionRecognition,
    OcrProbe,
    ShutdownHandoff,
    ShutdownHistory
}

internal enum DiagnosticReason
{
    Completed,
    Cancelled,
    TimedOut,
    Rejected,
    Failed,
    Busy,
    ManualPaste,
    Background,
    Hotkey,
    Tray,
    Terminal,
    DesktopEdge,
    Dismissed,
    FocusLost,
    OutsideClick,
    Handoff,
    Stopping
}

/// <summary>Contains fixed categories and relative timings, with no arbitrary strings or identifiers.</summary>
internal readonly record struct DiagnosticOperation(DiagnosticStage Stage, DiagnosticReason Reason,
    TimeSpan SinceStart, TimeSpan Duration);

internal sealed partial class AppDiagnostics
{
    private readonly Queue<DiagnosticOperation> _operations = new(EventCapacity);

    /// <summary>Samples the monotonic clock for an operation's elapsed time.</summary>
    internal long Timestamp() => _clock.GetTimestamp();

    /// <summary>Records a completed, expired or revoked stage in the bounded local journal.</summary>
    internal void RecordOperation(DiagnosticStage stage, DiagnosticReason reason, long? started = null)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            var finished = _clock.GetTimestamp();
            if (_operations.Count == EventCapacity)
            {
                _operations.Dequeue();
            }
            _operations.Enqueue(new DiagnosticOperation(stage, reason, _clock.GetElapsedTime(_startedAt, finished),
                started.HasValue ? _clock.GetElapsedTime(started.Value, finished) : TimeSpan.Zero));
        }
    }

    /// <summary>Serializes only predefined stage, reason and duration fields.</summary>
    private static void WriteOperations(Utf8JsonWriter json, IReadOnlyList<DiagnosticOperation> operations)
    {
        json.WriteStartArray("recentOperations");
        foreach (var operation in operations)
        {
            json.WriteStartObject();
            json.WriteString("stage", operation.Stage.ToString());
            json.WriteString("reason", operation.Reason.ToString());
            WriteDuration(json, "sinceStartMilliseconds", operation.SinceStart);
            WriteDuration(json, "durationMilliseconds", operation.Duration);
            json.WriteEndObject();
        }
        json.WriteEndArray();
    }
}
