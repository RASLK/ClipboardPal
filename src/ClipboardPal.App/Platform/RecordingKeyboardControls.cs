using SharpHook.Native;

namespace ClipboardPal.Platform;

internal enum RecordingKeyboardCommand { TogglePause, Discard, Stop }

/// <summary>Defines the temporary commands advertised before a recording without an indicator.</summary>
internal sealed record RecordingKeyboardBindings(KeyCode Pause, KeyCode Discard, KeyCode? AlternateStop, string StopLabel)
{
    internal string PauseLabel => Label(Pause);
    internal string DiscardLabel => Label(Discard);

    /// <summary>Formats the exact modifier chord accepted by the recording hook.</summary>
    internal static string Label(KeyCode key) => $"Ctrl+Shift+{key.ToString()[2..]}";

    /// <summary>Maps only the function keys shown to the user.</summary>
    internal RecordingKeyboardCommand? GetCommand(KeyCode key) => key switch
    {
        _ when key == Pause => RecordingKeyboardCommand.TogglePause,
        _ when key == Discard => RecordingKeyboardCommand.Discard,
        _ when key == AlternateStop => RecordingKeyboardCommand.Stop,
        _ => null
    };
}

/// <summary>Binds keyboard actions to one recording owner so queued input cannot reach its successor.</summary>
internal sealed record RecordingKeyboardSession(RecordingKeyboardBindings Bindings, Action<RecordingKeyboardCommand> Execute);
