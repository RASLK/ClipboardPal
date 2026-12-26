using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using ClipboardPal.Core.Models;
using ClipboardPal.Platform;

namespace ClipboardPal;

public partial class ScreenshotOverlayWindow
{
    private byte[]? _shortcutPng;
    private Task _frameChange = Task.CompletedTask;
    private Button? _requestedSource;
    private CancellationTokenSource? _pendingFrame;
    private bool _frameError;
    private bool _burstInterrupted;
    private bool _showingBurst;
    private Thickness BurstFrameMargin => new(_selection.Left, _selection.Top,
        ViewportSize.Width - _selection.Right, ViewportSize.Height - _selection.Bottom);
    private IReadOnlyList<BurstFrame> _burstFrames = [];
    private CaptureArea? _burstArea;
    private Rect _burstSelection;
    private CancellationTokenSource? _discardBurst;

    internal bool IsTakingBurst => _discardBurst is not null;
    private string BurstHint => string.Format(_l10n["shot.burst.hint"], FrameBurst.Seconds);

    /// <summary>Allow a second shortcut to interrupt a hidden desktop read even without keyboard focus.</summary>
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
        catch (OperationCanceledException) when (!_shutdown.IsCancellationRequested)
        {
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
            await DisplayFrameAsync(ShortcutFrame, _shortcutPng!, _l10n["shot.frozen"]);
        }
    }

    /// <summary>Bound the entire display read, including any platform-specific fallback tools.</summary>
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
            var png = await CaptureArea.FreezeAsync(_screenCapture, _display, _screenCount,
                _desktopWindow is null, read.Token);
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
        MarkSource(frozen ? ShortcutFrame : LiveFrame, _l10n[frozen ? "shot.frozen" : "shot.atSave"]);
    }

    /// <summary>Change the current source without modifying the saved preference.</summary>
    private void Frame_Click(object? sender, RoutedEventArgs args)
    {
        if (sender is Button button)
        {
            RequestFrame(button);
        }
    }

    /// <summary>Step exactly one sample even when the screen is narrow or frames arrived unevenly.</summary>
    private void StepFrame_Click(object? sender, RoutedEventArgs args) =>
        RecentSlider.Value += sender == PreviousFrame ? -1 : 1;

    /// <summary>Use the actual crop as the preview instead of decoding every frame into a thumbnail strip.</summary>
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
    private void RequestFrame(Button source)
    {
        if (_finished || _strip is not null || _gesturePointer is not null || IsTakingBurst)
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
                    await DisplayFrameAsync(source, _shortcutPng, _l10n["shot.frozen"]);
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
                await DisplayFrameAsync(FreezeNow, png, _l10n["shot.still"], area.Viewport);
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
            using var indicator = RecordingIndicator.Show(area, FrameBurst.Seconds, _l10n,
                stop.Cancel, discard.Cancel, burst: true);
            frames = await Task.Run(() => FrameBurst.CaptureAsync(
                ct => ReadLiveAreaAsync(area, null, ct), stop.Token, discard.Token,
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
    private string BurstTime(BurstFrame frame) => string.Format(_l10n["shot.burst.elapsed"], frame.Elapsed.TotalSeconds);

    /// <summary>Use actual sample times and the original selected region, including on scaled displays.</summary>
    private async Task ShowBurstFrameAsync(Size? liveViewport = null)
    {
        var index = Math.Clamp((int)Math.Round(RecentSlider.Value), 0, _burstFrames.Count - 1);
        var frame = _burstFrames[index];
        var label = _burstInterrupted ? _l10n["shot.burst.interrupted"] : BurstTime(frame);
        if (liveViewport is null && _showingBurst && !_frameError && ReferenceEquals(_frozen, frame.Png) &&
            FrozenFrame is { IsVisible: true, Source: Bitmap })
        {
            // The navigation controls already moved to this instant. Its pixels and
            // geometry are still on screen, so no additional bitmap or layout is needed.
            ModeLabel.Text = label;
            return;
        }
        await DisplayFrameAsync(RecentButton, frame.Png, label, liveViewport);
    }

    /// <summary>Drop captured regions when a user changes geometry or leaves the editor.</summary>
    private void ClearBurst()
    {
        _burstFrames = [];
        _burstArea = null;
        RecentBar.IsVisible = false;
        _showingBurst = false;
    }

    /// <summary>Keep full resolution for output, disposing superseded display previews before returning.</summary>
    private async Task DisplayFrameAsync(Button source, byte[] png, string label, Size? liveViewport = null)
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
        FrozenFrame.Margin = source == RecentButton ? BurstFrameMargin : default;
        FrozenFrame.Source = bitmap;
        FrozenFrame.IsVisible = true;
        previous?.Dispose();
        _frozen = png;
        MarkSource(source, label);
    }

    /// <summary>Commit the output source and its visible name together, including after a retry.</summary>
    private void MarkSource(Button source, string label)
    {
        _frameError = false;
        _showingBurst = source == RecentButton;
        UpdateLoupeHelp();
        PrecisionButton.IsEnabled = _activeTool == ScreenshotTool.Select && !_showingBurst;
        Outputs.IsEnabled = true;
        ModeLabel.Text = label;
        foreach (var button in new[] { ShortcutFrame, LiveFrame, FreezeNow, RecentButton })
        {
            button.Classes.Set("active", source == button);
        }
        if (_selection.Width > 0)
        {
            ApplyLayout();
            ShowToolbarIfSettled();
            AutomationProperties.SetHelpText(SelectButton, ToolHelp(ScreenshotTool.Select));
        }
    }
}
