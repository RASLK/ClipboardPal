using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using ClipboardPal.Core.Models;
using ClipboardPal.Platform;

namespace ClipboardPal;

internal partial class ScreenshotOverlayWindow
{
    internal AppDiagnostics? CaptureDiagnostics { get; init; }
    private byte[]? _shortcutPng;
    private Task _frameChange = Task.CompletedTask;
    private Button? _requestedSource;
    private CancellationTokenSource? _pendingFrame;
    private bool _frameError;
    private bool _burstInterrupted;
    // A sampled crop and a burst frame both own an exact source grid. Only whole-display frames can be resized.
    private CaptureArea? _displayedCrop;
    private bool IsCroppedFrame => _displayedCrop is not null;
    private Thickness BurstFrameMargin => new(
        left: _selection.Left,
        top: _selection.Top,
        right: ViewportSize.Width - _selection.Right,
        bottom: ViewportSize.Height - _selection.Bottom);
    private IReadOnlyList<BurstFrame> _burstFrames = [];
    private CaptureArea? _burstArea;
    private Rect _burstSelection;
    private CancellationTokenSource? _discardBurst;

    internal bool IsTakingBurst => _discardBurst is not null;
    private string BurstHint => string.Format(_l10n["shot.burst.hint"], FrameBurst.Seconds);

    /// <summary>Allow a second shortcut to interrupt a hidden desktop read even without keyboard focus.</summary>
    /// <returns>True when a pending display read receives a cancellation request</returns>
    internal bool CancelPendingFrame()
    {
        if (_pendingFrame is null)
        {
            return false;
        }
        _pendingFrame.Cancel();
        return true;
    }

    /// <summary>Capture one display frame on invocation. A burst requires a separate click after selection.</summary>
    private async Task PrepareFramesAsync()
    {
        try
        {
            _shortcutPng = await ReadDisplayAsync(waitForCompositor: false);
        }
        catch (OperationCanceledException)
        {
            if (_shutdown.IsCancellationRequested)
            {
                throw;
            }
            CancelCapture();
            return;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnmappedDesktopCaptureException &&
                                   _settings.ScreenshotTiming == ScreenshotTiming.Live)
        {
            // A live region capture can still succeed when full-display acquisition is unavailable.
            ShortcutFrame.IsEnabled = false;
        }
        _shutdown.Token.ThrowIfCancellationRequested();
        ConfigureFrameBar();
        if (_settings.ScreenshotTiming == ScreenshotTiming.Frozen)
        {
            await DisplayFrameAsync(ShortcutFrame, _shortcutPng!, _l10n["shot.atStart"]);
        }
    }

    /// <summary>Bound the entire display read, including any platform-specific fallback tools.</summary>
    /// <param name="waitForCompositor">Whether to give the desktop compositor time to remove the editor before capture</param>
    /// <param name="liveViewport">Expected viewport for a new live read, or null for the initial frame</param>
    /// <returns>PNG bytes for the captured display</returns>
    private async Task<byte[]> ReadDisplayAsync(bool waitForCompositor, Size? liveViewport = null)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        using var read = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
        _pendingFrame = cancel;
        try
        {
            if (waitForCompositor && _desktopWindow is not null)
            {
                await Task.Delay(150, read.Token);
            }
            EnsureCaptureDisplay(liveViewport.HasValue, liveViewport);
            read.CancelAfter(TimeSpan.FromSeconds(10));
            // Start the macOS tool immediately. Windows and Linux already own their worker dispatch.
            var started = waitForCompositor ? null : CaptureDiagnostics?.Timestamp();
            var pending = CaptureArea.FreezeAsync(
                source: _screenCapture,
                display: _display,
                screenCount: _screenCount,
                nativeRegion: _desktopWindow is null,
                token: read.Token);
            var png = started is { } timestamp
                ? await ObserveInitialReadAsync(pending, timestamp, cancel.Token)
                : await pending;
            read.Token.ThrowIfCancellationRequested();
            EnsureCaptureDisplay(liveViewport.HasValue, liveViewport);
            return png;
        }
        catch (OperationCanceledException ex) when (!cancel.IsCancellationRequested)
        {
            throw new IOException("The display read did not complete.", ex);
        }
        finally
        {
            _pendingFrame = null;
        }
    }

    /// <summary>Ends the read measurement before awaiting the dispatcher that is preparing the hidden host.</summary>
    /// <param name="pending">The single display acquisition, including any required desktop crop</param>
    /// <param name="started">Monotonic timestamp before the provider was invoked</param>
    /// <param name="cancel">User and session cancellation, independent of the read deadline</param>
    private async Task<byte[]> ObserveInitialReadAsync(Task<byte[]> pending, long started, CancellationToken cancel)
    {
        var outcome = DiagnosticReason.Failed;
        try
        {
            var pixels = await pending.ConfigureAwait(false);
            outcome = DiagnosticReason.Completed;
            return pixels;
        }
        catch (OperationCanceledException)
        {
            outcome = cancel.IsCancellationRequested ? DiagnosticReason.Cancelled : DiagnosticReason.TimedOut;
            throw;
        }
        finally
        {
            CaptureDiagnostics?.RecordOperation(DiagnosticStage.CaptureInitialRead, outcome, started);
        }
    }

    /// <summary>Bind the available sources and describe the selected timing in the crop badge.</summary>
    internal void ConfigureFrameBar()
    {
        FrameTitle.Text = _l10n["shot.frame"];
        ShortcutFrame.Content = _l10n["shot.atStart"];
        LiveFrame.Content = _l10n["shot.atSave"];
        FreezeLabel.Text = _l10n["shot.freeze"];
        BurstLabel.Text = $"{_l10n["shot.burst"]} · {string.Format(_l10n["shot.record.length"], FrameBurst.Seconds)}";
        SetCommandLabel(ShortcutFrame, "shot.atStart");
        AutomationProperties.SetHelpText(ShortcutFrame, _l10n["settings.capture.frozen.hint"]);
        SetCommandLabel(LiveFrame, "shot.atSave");
        AutomationProperties.SetHelpText(LiveFrame, _l10n["settings.capture.live.hint"]);
        SetCommandLabel(FreezeNow, "shot.freeze");
        SetCommandLabel(BurstButton, "shot.burst");
        AutomationProperties.SetHelpText(FreezeNow, _l10n["shot.tip.freeze"]);
        AutomationProperties.SetHelpText(BurstButton, BurstHint);
        SetCommandLabel(PreviousFrame, "shot.burst.prev");
        SetCommandLabel(NextFrame, "shot.burst.next");
        SetCommandLabel(RecentButton, "shot.burst.pick");
        SetCommandLabel(OpenBurstStrip, "shot.strip.title");
        OpenBurstStripLabel.Text = _l10n["shot.strip.open"];
        BurstExportStatus.Text = _l10n["shot.strip.exporting"];
        CancelBurstExport.Content = _l10n["dialog.cancel"];
        AutomationProperties.SetName(RecentSlider, _l10n["shot.burst.pick"]);
        FrameBar.IsVisible = true;
        var frozen = _settings.ScreenshotTiming == ScreenshotTiming.Frozen;
        MarkSource(frozen ? ShortcutFrame : LiveFrame, _l10n[frozen ? "shot.atStart" : "shot.atSave"]);
    }

    /// <summary>Change the current source without modifying the saved preference.</summary>
    /// <param name="sender">Button identifying the requested capture source</param>
    /// <param name="args">Routed click event</param>
    private void Frame_Click(object? sender, RoutedEventArgs args)
    {
        if (sender is Button button)
        {
            RequestFrame(button);
        }
    }

    /// <summary>Step exactly one sample even when the screen is narrow or frames arrived unevenly.</summary>
    /// <param name="sender">Previous or next button that determines the step direction</param>
    /// <param name="args">Routed click event</param>
    private void StepFrame_Click(object? sender, RoutedEventArgs args) =>
        RecentSlider.Value += sender == PreviousFrame ? -1 : 1;

    /// <summary>Use the actual crop as the preview instead of decoding every frame into a thumbnail strip.</summary>
    /// <param name="sender">Slider that raised the change notification</param>
    /// <param name="args">Slider value change notification</param>
    private void RecentSlider_Changed(object? sender, RangeBaseValueChangedEventArgs args)
    {
        if (RecentBar.IsVisible && _burstFrames.Count > 0)
        {
            // The previous preview can still be decoding. Navigation always follows the thumb,
            // otherwise scrubbing away from an endpoint can leave the next click disabled.
            UpdateBurstNavigation();
            RequestFrame(RecentButton);
        }
    }

    /// <summary>A fast slider replaces the pending request while the current decoder finishes.</summary>
    /// <param name="source">Button identifying the desired capture source</param>
    private void RequestFrame(Button source)
    {
        if (_finished || _retryableSavePending || _strip is not null || _gesturePointer is not null || IsTakingBurst)
        {
            return;
        }
        if (source == BurstButton && !CanStartPrivateRecording())
        {
            return;
        }
        ResetLoupe();
        _requestedSource = source;
        if (_frameChange.IsCompleted)
        {
            _frameChange = ChangeFrameAsync();
        }
    }

    /// <summary>Serialize preview replacement. A failed request must never export stale pixels.</summary>
    private async Task ChangeFrameAsync()
    {
        while (_requestedSource is { } source && !_finished)
        {
            _requestedSource = null;
            var previousLabel = ModeLabel.Text!;
            try
            {
                EnsureCaptureDisplay(usesLivePixels: source == FreezeNow || source == BurstButton);
                if (source == LiveFrame)
                {
                    var previous = FrozenFrame.Source as Bitmap;
                    FrozenFrame.Source = null;
                    FrozenFrame.IsVisible = false;
                    previous?.Dispose();
                    _frozen = null;
                    MarkSource(source, _l10n["shot.atSave"]);
                }
                else if (source == RecentButton)
                {
                    await ShowBurstFrameAsync();
                }
                else if (source == ShortcutFrame && _shortcutPng is not null)
                {
                    await DisplayFrameAsync(source, _shortcutPng, _l10n["shot.atStart"]);
                }
                else if (source == FreezeNow || source == BurstButton)
                {
                    await SampleWithoutOverlayAsync(source == BurstButton);
                }
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
            {
                return;
            }
            catch (OperationCanceledException)
            {
                ModeLabel.Text = previousLabel;
            }
            catch (CaptureDisplayChangedException)
            {
                AbortChangedDisplay();
                return;
            }
            catch (RecordingWindowVisibleException)
            {
                ModeLabel.Text = previousLabel;
                ShowRecordingWindowNotice();
            }
            catch (Exception)
            {
                _frameError = true;
                UpdateLoupeHelp();
                ModeLabel.Text = _l10n["shot.retry"];
                Outputs.IsEnabled = false;
                ApplyLayout();
                AvoidLabelOverlap();
            }
        }
    }

    /// <summary>Freeze geometry before hiding the host. Never restore an editor closed during a native read.</summary>
    /// <param name="burst">Whether to sample a timed burst of the crop or freeze one full-display frame</param>
    private async Task SampleWithoutOverlayAsync(bool burst)
    {
        var area = CurrentArea();
        HideCaptureHost();
        try
        {
            if (burst)
            {
                await TakeBurstAsync(area);
            }
            else
            {
                var png = await ReadDisplayAsync(waitForCompositor: true, liveViewport: area.Viewport);
                await DisplayFrameAsync(
                    source: FreezeNow,
                    png: png,
                    label: _l10n["shot.still"],
                    liveViewport: area.Viewport);
            }
        }
        catch (CaptureDisplayChangedException)
        {
            AbortChangedDisplay();
        }
        finally
        {
            RestoreCaptureHost();
        }
    }

    /// <summary>Resume only the same active session after a hidden read or a dismissed save picker.</summary>
    private void RestoreCaptureHost()
    {
        if (_finished || _shutdown.IsCancellationRequested)
        {
            return;
        }
        if (OperatingSystem.IsMacOS() && _macPanel is not null)
        {
            _macPanel.Show();
        }
        else
        {
            _desktopWindow!.Show();
            Focus();
        }
    }

    /// <summary>Acquire only the selected rectangle. Keep marks editable so they are composited just once on export.</summary>
    /// <param name="area">Capture area saved before hiding the editor</param>
    private async Task TakeBurstAsync(CaptureArea area)
    {
        area = area.ForBurst();
        using var discard = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(discard.Token);
        _discardBurst = discard;
        _recordingStop = stop;
        IReadOnlyList<BurstFrame> frames;
        var interrupted = false;
        try
        {
            RecordingChanged?.Invoke(true);
            if (!area.NativeRegion)
            {
                await Task.Delay(150, stop.Token);
            }
            EnsureCaptureDisplay(true, area.Viewport);
            using var indicator = RecordingIndicator.Show(
                area: area,
                seconds: FrameBurst.Seconds,
                text: _l10n,
                stop: stop.Cancel,
                discard: discard.Cancel,
                burst: true);
            frames = await Task.Run(() => FrameBurst.CaptureAsync(
                sample: ct => ReadLiveAreaAsync(area, null, ct),
                stop: stop.Token,
                shutdown: discard.Token,
                onInterrupted: () => interrupted = true), discard.Token);
            discard.Token.ThrowIfCancellationRequested();
            EnsureCaptureDisplay(true, area.Viewport);
        }
        finally
        {
            _recordingStop = null;
            _discardBurst = null;
            RecordingChanged?.Invoke(false);
        }
        if (frames.Count == 0)
        {
            return;
        }
        _burstInterrupted = interrupted;
        RecentBar.IsVisible = false;
        _burstFrames = frames;
        _burstArea = area;
        _burstSelection = area.Selection;
        RecentSlider.Maximum = Math.Max(1, frames.Count - 1);
        RecentSlider.Value = frames.Count - 1;
        RecentSlider.IsEnabled = frames.Count > 1;
        RecentBar.IsVisible = true;
        UpdateBurstNavigation();
        await ShowBurstFrameAsync(area.Viewport);
    }

    /// <summary>Moves the controls and sample time synchronously, including while older decodes are in flight.</summary>
    private void UpdateBurstNavigation()
    {
        var index = Math.Clamp((int)Math.Round(RecentSlider.Value), 0, _burstFrames.Count - 1);
        PreviousFrame.IsEnabled = index > 0;
        NextFrame.IsEnabled = index < _burstFrames.Count - 1;
        RecentButton.Content = $"{index + 1} / {_burstFrames.Count}";
        RecentTime.Text = BurstTime(_burstFrames[index]);
    }

    /// <summary>Formats the selected sample's timestamp without consulting a potentially stale UI label.</summary>
    /// <param name="frame">Sample whose actual elapsed capture time is displayed</param>
    /// <returns>Localized elapsed time for the sample</returns>
    private string BurstTime(BurstFrame frame) => string.Format(_l10n["shot.burst.elapsed"], frame.Elapsed.TotalSeconds);

    /// <summary>Use actual sample times and the original selected region, including on scaled displays.</summary>
    /// <param name="liveViewport">Viewport to revalidate when first displaying a newly captured burst</param>
    private async Task ShowBurstFrameAsync(Size? liveViewport = null)
    {
        var index = Math.Clamp((int)Math.Round(RecentSlider.Value), 0, _burstFrames.Count - 1);
        var frame = _burstFrames[index];
        var label = _burstInterrupted ? _l10n["shot.burst.interrupted"] : BurstTime(frame);
        if (liveViewport is null && IsCroppedFrame && !_frameError && ReferenceEquals(_frozen, frame.Png) &&
            FrozenFrame is { IsVisible: true, Source: Bitmap })
        {
            // The navigation controls already moved to this instant. Its pixels and
            // geometry are still on screen, so no additional bitmap or layout is needed.
            ModeLabel.Text = label;
            return;
        }
        await DisplayFrameAsync(
            source: RecentButton,
            png: frame.Png,
            label: label,
            liveViewport: liveViewport);
    }

    /// <summary>Drop captured regions when a user changes geometry or leaves the editor.</summary>
    private void ClearBurst()
    {
        _burstFrames = [];
        _burstArea = null;
        RecentBar.IsVisible = false;
        _displayedCrop = null;
    }

    /// <summary>Keep full resolution for output, disposing superseded display previews before returning.</summary>
    /// <param name="source">Button representing the frame source</param>
    /// <param name="png">Lossless frame bytes retained for output</param>
    /// <param name="label">Localized label to display for this frame</param>
    /// <param name="liveViewport">Expected viewport to revalidate before publishing a new live preview</param>
    /// <param name="retainedCrop">The original pixel grid when retrying a captured region instead of a whole display</param>
    private async Task DisplayFrameAsync(Button source, byte[] png, string label, Size? liveViewport = null,
        CaptureArea? retainedCrop = null)
    {
        var bitmap = await Task.Run(() => DecodePreview(png, 2560), _shutdown.Token);
        if (_finished || _shutdown.IsCancellationRequested || _requestedSource is not null)
        {
            bitmap.Dispose();
            return;
        }
        try
        {
            EnsureCaptureDisplay(liveViewport.HasValue, liveViewport);
        }
        catch (CaptureDisplayChangedException)
        {
            bitmap.Dispose();
            throw;
        }
        var previous = FrozenFrame.Source as Bitmap;
        FrozenFrame.Margin = source == RecentButton || retainedCrop is not null ? BurstFrameMargin : default;
        FrozenFrame.Source = bitmap;
        FrozenFrame.IsVisible = true;
        previous?.Dispose();
        _frozen = png;
        MarkSource(source, label, retainedCrop);
    }

    /// <summary>Commit the output source and its visible name together, including after a retry.</summary>
    /// <param name="source">Button to mark as the active source</param>
    /// <param name="label">Localized label for the committed source</param>
    /// <param name="retainedCrop">Pixel mapping retained only until the user chooses another source</param>
    private void MarkSource(Button source, string label, CaptureArea? retainedCrop = null)
    {
        _frameError = false;
        _displayedCrop = source == RecentButton ? _burstArea : retainedCrop;
        UpdateLoupeHelp();
        PrecisionButton.IsEnabled = _activeTool == ScreenshotTool.Select && !IsCroppedFrame;
        Outputs.IsEnabled = true;
        ModeLabel.Text = label;
        foreach (var button in new[] { ShortcutFrame, LiveFrame, FreezeNow, RecentButton })
        {
            var active = source == button;
            button.Classes.Set("active", active);
            AutomationProperties.SetItemStatus(button, active ? _l10n["shot.source.active"] : string.Empty);
        }
        if (_selection.Width > 0)
        {
            ApplyLayout();
            ShowToolbarIfSettled();
            AutomationProperties.SetHelpText(SelectButton, ToolHelp(ScreenshotTool.Select));
        }
    }
}
