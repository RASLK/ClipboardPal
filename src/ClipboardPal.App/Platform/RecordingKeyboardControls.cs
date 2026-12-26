using SharpHook.Native;

namespace ClipboardPal.Platform;

internal enum RecordingKeyboardCommand { TogglePause, Discard, Stop }

/// <summary>Defines the temporary commands advertised before a recording without an indicator.</summary>
/// <param name="Pause">The function key used to toggle pause and resume</param>
/// <param name="Discard">The function key used to discard the recording</param>
/// <param name="AlternateStop">The fallback function key for stopping when the configured capture shortcut is unavailable</param>
/// <param name="StopLabel">The display text for the shortcut that stops recording</param>
internal sealed record RecordingKeyboardBindings(KeyCode Pause, KeyCode Discard, KeyCode? AlternateStop, string StopLabel)
{
    internal string PauseLabel => Label(Pause);
    internal string DiscardLabel => Label(Discard);

    /// <summary>Formats the exact modifier chord accepted by the recording hook.</summary>
    /// <param name="key">The function key assigned to the command</param>
    /// <returns>The display text for the Ctrl+Shift chord with that function key</returns>
    internal static string Label(KeyCode key) => $"Ctrl+Shift+{key.ToString()[2..]}";

    /// <summary>Maps only the function keys shown to the user.</summary>
    /// <param name="key">The function key received after modifier checks</param>
    /// <returns>The registered command for the key, or null when it has no recording assignment</returns>
    internal RecordingKeyboardCommand? GetCommand(KeyCode key) => key switch
    {
        _ when key == Pause => RecordingKeyboardCommand.TogglePause,
        _ when key == Discard => RecordingKeyboardCommand.Discard,
        _ when key == AlternateStop => RecordingKeyboardCommand.Stop,
        _ => null
    };
}

/// <summary>Binds keyboard actions to one recording owner so queued input cannot reach its successor.</summary>
/// <param name="Bindings">The shortcut bindings active for this recording</param>
/// <param name="Execute">The callback that executes a command for this recording</param>
internal sealed record RecordingKeyboardSession(RecordingKeyboardBindings Bindings, Action<RecordingKeyboardCommand> Execute);
