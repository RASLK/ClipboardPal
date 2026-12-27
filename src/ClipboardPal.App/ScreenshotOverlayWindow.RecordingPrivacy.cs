using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using ClipboardPal.Platform;

namespace ClipboardPal;

internal partial class ScreenshotOverlayWindow
{
    private sealed class RecordingWindowVisibleException : Exception;

    /// <summary>
    /// Discards an active recording if the keyboard listener was its only confirmed control surface
    /// </summary>
    internal void RevokeRecordingKeyboard()
    {
        RecordingBindings = null;
        if (_recordingKeyboard is not null)
        {
            DiscardRecording();
        }
    }

    /// <summary>Reads open Avalonia windows from the current desktop on the UI thread.</summary>
    internal Func<IEnumerable<Window>> RecordingWindows { get; init; } = static () =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows ?? Array.Empty<Window>();

    /// <summary>Preserves the editor when an already open app window blocks a new recording or burst.</summary>
    /// <returns>True when no other visible application window blocks recording or burst capture</returns>
    private bool CanStartPrivateRecording()
    {
        if (RecordingWindows().Any(IsOtherVisibleAppWindow))
        {
            ShowRecordingWindowNotice();
            return false;
        }

        if (RecordingPrivacyNotice.IsVisible)
        {
            RecordingPrivacyNotice.IsVisible = false;
            ShowToolbarIfSettled();
        }
        return true;
    }

    /// <summary>
    /// Checks that at least one set of controls is available independently of desktop tray support
    /// </summary>
    /// <returns>True when the editor can provide a keyboard session or a visible indicator outside the crop</returns>
    private bool HasRecordingControls()
    {
        if (RecordingBindings is not null || RecordingIndicator.FindPlacement(CurrentArea(), canPause: true) is not null)
        {
            return true;
        }

        // A configured tray icon does not establish that the current desktop actually displays it.
        ShowRecordingWindowNotice("shot.record.controlsRequired");
        return false;
    }

    /// <summary>Shows an in-editor instruction without creating another window or changing the selection.</summary>
    /// <param name="messageKey">Localized instruction for the blocked recording attempt</param>
    private void ShowRecordingWindowNotice(string messageKey = "shot.record.privateWindow")
    {
        RecordingOptions.Flyout?.Hide();
        RecordingPrivacyNotice.Text = _l10n[messageKey];
        RecordingPrivacyNotice.IsVisible = true;
        ShowToolbarIfSettled();
    }

    /// <summary>Excludes the editor host and the session controls that are placed outside the recorded pixels.</summary>
    /// <param name="window">Application window being checked for possible exposure</param>
    /// <returns>True when the window is visible, is not minimized and is neither this editor's desktop host nor a recording indicator</returns>
    private bool IsOtherVisibleAppWindow(Window window) =>
        !ReferenceEquals(window, _desktopWindow) && window.Content is not RecordingCountdownView &&
        window.IsVisible && window.WindowState != WindowState.Minimized;

    /// <summary>Checks privacy and display identity before pixels are read or accepted by the encoder.</summary>
    /// <param name="area">Capture area whose display geometry must still match</param>
    /// <param name="windowAppeared">Whether another application window became visible during the sample</param>
    private void EnsurePrivateLiveRead(CaptureArea area, bool windowAppeared = false)
    {
        if (windowAppeared || RecordingWindows().Any(IsOtherVisibleAppWindow))
        {
            throw new RecordingWindowVisibleException();
        }
        EnsureCaptureDisplay(true, area.Viewport);
    }

    /// <summary>Notices app windows that become visible during a read even if they close again before it returns.</summary>
    private sealed class RecordingWindowObservation : IDisposable
    {
        private readonly IDisposable _opened;
        private readonly IDisposable _visible;
        private readonly IDisposable _state;

        /// <summary>Subscribes on the dispatcher before a frame can reach the desktop capture service.</summary>
        /// <param name="isVisible">Predicate that identifies other application windows whose visibility makes the sample unsafe</param>
        internal RecordingWindowObservation(Func<Window, bool> isVisible)
        {
            _opened = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => Observe(window));
            _visible = Visual.IsVisibleProperty.Changed.AddClassHandler<Window>((window, _) => Observe(window));
            _state = Window.WindowStateProperty.Changed.AddClassHandler<Window>((window, _) => Observe(window));

            /// <summary>Remembers any exposure for the lifetime of the in-flight sample.</summary>
            void Observe(Window window) => WindowAppeared |= isVisible(window);
        }

        internal bool WindowAppeared { get; private set; }

        /// <summary>Releases event subscriptions on the dispatcher even if sampling was cancelled.</summary>
        public void Dispose()
        {
            _state.Dispose();
            _visible.Dispose();
            _opened.Dispose();
        }
    }
}
