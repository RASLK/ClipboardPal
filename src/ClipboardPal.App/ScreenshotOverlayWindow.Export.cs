using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal;

/// <summary>Produces one complete MP4 and a still preview from an explicitly configured local encoder.</summary>
internal delegate Task<byte[]> Mp4RecordingWriter(Stream output, Func<CancellationToken, Task<byte[]>> sample,
    RecordingSession session, int quality, CancellationToken stop, CancellationToken shutdown, string ffmpegPath);

internal partial class ScreenshotOverlayWindow
{
    private const int PreparationSeconds = 3;

    /// <summary>Exposes stop and discard in the tray even when every display corner is inside the recording.</summary>
    internal event Action<bool>? RecordingChanged;

    /// <summary>Scopes Escape routing to the explicit preparation phase of a recording.</summary>
    internal event Action<bool>? RecordingPreparationChanged;

    /// <summary>Updates the same pause command in the tray and the recording indicator.</summary>
    internal event Action<bool>? RecordingPauseChanged;

    /// <summary>Owns the additional global chords only while a recording has no on-screen indicator.</summary>
    internal event Action<RecordingKeyboardSession?>? RecordingKeyboardChanged;

    internal RecordingKeyboardBindings? RecordingBindings { get; set; }

    private CancellationTokenSource? _recordingStop;
    private RecordingSession? _recordingSession;
    private RecordingPreparation? _recordingPreparation;
    private RecordingKeyboardSession? _recordingKeyboard;
    internal bool IsRecording => _recordingStop is not null;
    internal bool IsPreparingRecording => _recordingPreparation is not null;
    internal bool IsRecordingPaused => _recordingSession?.Read().Paused == true;
    internal Func<bool>? RecordingPreparationCancellation =>
        _recordingPreparation is { } preparation ? preparation.TryCancel : null;
    private byte[]? _frozen;
    private PixelRect _display;
    private int _screenCount;
    private readonly string? _destination;
    private readonly Func<string?> _mp4Path;
    private readonly Mp4RecordingWriter _writeMp4;
    private bool _syncingRecordingFormat;

    /// <summary>Lets cancellation and sampling compete for one preparation transition without touching UI state.</summary>
    private sealed class RecordingPreparation
    {
        private readonly TaskCompletionSource<bool> _decision = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task Decision => _decision.Task;

        /// <summary>Atomically accepts cancellation only while this preparation still owns input.</summary>
        /// <returns>True when cancellation wins and completes the preparation decision</returns>
        internal bool TryCancel() => _decision.TrySetResult(false);

        /// <summary>Closes this phase so its former input handler cannot cancel a later recording.</summary>
        /// <returns>True when closing wins and completes the preparation decision</returns>
        internal bool TryClose() => _decision.TrySetResult(true);
    }

    /// <summary>Copies file defaults into this editor only. A one-off JPEG never changes future PNG captures.</summary>
    private void ConfigureExportOptions()
    {
        ExportTitle.Text = _l10n["shot.export.once"];
        QualityLabel.Text = _l10n["settings.capture.quality"];
        SaveWithOptions.Content = _l10n["shot.file"];
        SaveWithOptions.IsVisible = _destination is not null;
        SaveAsButton.Content = _l10n["shot.export.as"];
        Avalonia.Automation.AutomationProperties.SetName(ExportQuality, QualityLabel.Text);
        ExportQuality.Value = _settings.ScreenshotQuality;
        ExportQuality.ValueChanged += (_, _) => UpdateExportOptions();
        StillPng.IsCheckedChanged += (_, _) => UpdateExportOptions();
        StillJpeg.IsCheckedChanged += (_, _) => UpdateExportOptions();
        StillWebP.IsCheckedChanged += (_, _) => UpdateExportOptions();
        var initial = _settings.ScreenshotFormat switch
        {
            ScreenshotFormat.Jpeg => StillJpeg,
            ScreenshotFormat.WebP => StillWebP,
            _ => StillPng
        };
        initial.IsChecked = true;
        RecordingTitle.Text = _l10n["shot.options"];
        GifHint.Text = _l10n["shot.gif"];
        FormatHint.Text = _l10n["shot.png"];
        RecordingSaveAs.Content = _l10n["shot.record.destination.once"];
        RecordingSaveAs.IsCheckedChanged += (_, _) => UpdateRecordingDestination();
        RecordingRateLabel.Text = _l10n["shot.record.rate"];
        AutomationProperties.SetName(RecordingRate, RecordingRateLabel.Text);
        RecordingRate.ItemsSource = new[]
        {
            _l10n["shot.record.rate.compact"], _l10n["shot.record.rate.standard"], _l10n["shot.record.rate.smooth"]
        };
        RecordingRate.SelectionChanged += RecordingRateChanged;
        DurationLabel.Text = _l10n["shot.duration"];
        Avalonia.Automation.AutomationProperties.SetName(Duration, DurationLabel.Text);
        StartRecording.Content = _l10n["shot.record.start"];
        PrepareRecording.Content = string.Format(_l10n["shot.record.prepare.start"], PreparationSeconds);
        AutomationProperties.SetName(PrepareRecording,
            string.Format(_l10n["shot.record.prepare.action"], PreparationSeconds));
        RecordingQualityLabel.Text = QualityLabel.Text;
        Avalonia.Automation.AutomationProperties.SetName(RecordingQuality, QualityLabel.Text);
        RecordingQuality.Value = Math.Clamp(_settings.ScreenshotQuality, 1, 100);
        RecordingQuality.ValueChanged += (_, _) => RecordingQualityValue.Text = $"{RecordingQuality.Value:0}%";
        RecordingQualityValue.Text = $"{RecordingQuality.Value:0}%";
        Duration.Value = Math.Clamp(_settings.RecordingSeconds, 2, 30);
        Mp4Unavailable.Text = _l10n["shot.mp4.unavailable"];
        Duration.ValueChanged += (_, _) => UpdateRecordingOptions();
        RecordWebP.IsCheckedChanged += RecordingFormatChanged;
        RecordGif.IsCheckedChanged += RecordingFormatChanged;
        RecordMp4.IsCheckedChanged += RecordingFormatChanged;
        AttachedToVisualTree += (_, _) =>
        {
            _settings.PropertyChanged += RecordingPreferenceChanged;
            SyncRecordingFormat();
        };
        DetachedFromVisualTree += (_, _) => _settings.PropertyChanged -= RecordingPreferenceChanged;
        SyncRecordingFormat();
    }

    private ScreenshotFormat StillFormat => StillWebP.IsChecked == true ? ScreenshotFormat.WebP :
        StillJpeg.IsChecked == true ? ScreenshotFormat.Jpeg : ScreenshotFormat.Png;

    private string RecordingFormat => RecordMp4.IsChecked == true ? "MP4" :
        RecordGif.IsChecked == true ? "GIF" : "WebP";

    /// <summary>Updates the persisted format from a deliberate positive radio selection.</summary>
    /// <param name="sender">Format radio button whose checked state changed</param>
    /// <param name="e">Routed checked-state change event</param>
    private void RecordingFormatChanged(object? sender, RoutedEventArgs e)
    {
        if (_syncingRecordingFormat || _finished || sender is not RadioButton { IsChecked: true } choice)
        {
            return;
        }

        _syncingRecordingFormat = true;
        try
        {
            if (choice == RecordMp4)
            {
                if (_mp4Path() is not null)
                {
                    _settings.RecordMp4 = true;
                }
            }
            else if (choice == RecordGif)
            {
                _settings.RecordGif = true;
            }
            else
            {
                _settings.RecordMp4 = false;
                _settings.RecordGif = false;
            }
        }
        finally
        {
            _syncingRecordingFormat = false;
        }
        SyncRecordingFormat();
    }

    /// <summary>Applies external recording preferences while the editor is still accepting input.</summary>
    /// <param name="sender">Settings object raising the notification</param>
    /// <param name="e">Change notification identifying the updated property</param>
    private void RecordingPreferenceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(AppSettings.RecordMp4) or nameof(AppSettings.RecordGif) or
            nameof(AppSettings.RecordingFramesPerSecond)))
        {
            return;
        }
        if (Dispatcher.UIThread.CheckAccess())
        {
            SyncRecordingFormat();
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (this.IsAttachedToVisualTree())
                {
                    SyncRecordingFormat();
                }
            });
        }
    }

    /// <summary>Preserves the stored MP4 choice even when its local encoder has become unavailable.</summary>
    private void SyncRecordingFormat()
    {
        if (_syncingRecordingFormat || _finished)
        {
            return;
        }
        _syncingRecordingFormat = true;
        try
        {
            var mp4 = _settings.RecordMp4;
            var gif = !mp4 && _settings.RecordGif;
            RecordMp4.IsChecked = mp4;
            RecordGif.IsChecked = gif;
            RecordWebP.IsChecked = !mp4 && !gif;
            RecordingRate.SelectedIndex = _settings.RecordingFramesPerSecond switch { 10 => 1, 15 => 2, _ => 0 };
            UpdateRecordingOptions();
        }
        finally
        {
            _syncingRecordingFormat = false;
        }
    }

    /// <summary>Stores an explicit rate preset without changing the editor-only duration or quality.</summary>
    /// <param name="sender">Control that raised the rate-selection event</param>
    /// <param name="e">Selection change notification for the rate presets</param>
    private void RecordingRateChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingRecordingFormat || _finished || RecordingRate.SelectedIndex < 0)
        {
            return;
        }
        _settings.RecordingFramesPerSecond = RecordingRate.SelectedIndex switch { 1 => 10, 2 => 15, _ => 5 };
        UpdateRecordingOptions();
    }

    /// <summary>Refreshes MP4 availability without running the configured program.</summary>
    /// <param name="sender">Recording options flyout opening its menu</param>
    /// <param name="e">Flyout opening event</param>
    private void RecordingMenu_Opening(object? sender, EventArgs e)
    {
        SyncRecordingFormat();
        var keyboardHelp = RecordingKeyboardHelp();
        RecordingKeyboardHint.IsVisible = keyboardHelp is not null;
        RecordingKeyboardHint.Text = keyboardHelp ?? string.Empty;
        RecordingFnHint.IsVisible = keyboardHelp is not null && OperatingSystem.IsMacOS();
        RecordingFnHint.Text = _l10n["shot.record.keys.fn"];
        RecordingOptionsScroll.MaxHeight = Math.Clamp(ViewportSize.Height - SafeTopInset - 36, 128, 440);
        CaptureMenu_Opening(sender, e);
    }

    /// <summary>Advertises the exact controls for the same placement check that is used when recording starts.</summary>
    /// <returns>Localized pause, stop and discard shortcuts when bindings exist and the indicator has no placement, otherwise null</returns>
    private string? RecordingKeyboardHelp()
    {
        if (RecordingBindings is not { } keys || !this.IsAttachedToVisualTree() ||
            _selection is not { Width: >= 4, Height: >= 4 } ||
            RecordingIndicator.FindPlacement(CurrentArea(), canPause: true) is not null)
        {
            return null;
        }

        return string.Format(
            format: _l10n["shot.record.keys"],
            arg0: keys.PauseLabel,
            arg1: keys.StopLabel,
            arg2: keys.DiscardLabel);
    }

    /// <summary>Keep the one-click recording command and the editor's duration control in sync.</summary>
    private void UpdateRecordingOptions()
    {
        var format = RecordingFormat;
        var gif = format == "GIF";
        var mp4 = format == "MP4";
        var canUseMp4 = _mp4Path() is not null;
        RecordMp4.IsVisible = canUseMp4 || mp4;
        RecordMp4.IsEnabled = canUseMp4;
        RecordingFormats.Columns = RecordMp4.IsVisible ? 3 : 2;
        var unavailable = mp4 && !canUseMp4;
        Mp4Unavailable.IsVisible = unavailable;
        RecordButton.IsEnabled = StartRecording.IsEnabled = PrepareRecording.IsEnabled = !unavailable;
        Mp4Availability.Text = _l10n[canUseMp4 ? "shot.record.codec.configured" : "shot.record.codec.unconfigured"];
        Mp4Availability.IsVisible = !unavailable;
        RecordingQualityControls.IsVisible = !gif;
        var seconds = (int)Duration.Value;
        DurationValue.Text = string.Format(_l10n["shot.record.length"], seconds);
        AnimationInfo.Text = string.Format(_l10n["shot.record.source"], _settings.RecordingFramesPerSecond);
        UpdateRecordingDestination();
        RecordFormat.Text = format;
        var rate = string.Format(_l10n["shot.record.rate.value"], _settings.RecordingFramesPerSecond);
        RecordTime.Text = $"{RecordFormat.Text} · {DurationValue.Text} · {rate}";
        GifHint.IsVisible = gif;
        var label = string.Format(_l10n["shot.record"], seconds, format);
        AutomationProperties.SetName(RecordButton, label);
        AutomationProperties.SetHelpText(RecordButton, AnimationInfo.Text);
        AutomationProperties.SetHelpText(RecordingOptions, unavailable ? Mp4Unavailable.Text : RecordTime.Text);
    }

    /// <summary>Shows the effective destination without changing the configured folder.</summary>
    private void UpdateRecordingDestination()
    {
        RecordingSaveAs.IsVisible = _destination is not null;
        RecordingFolder.IsVisible = RecordingSaveAs.IsChecked != true;
        RecordingFolder.Text = DestinationHint.Text;
        UpdateFileDestinationSummary();
    }

    /// <summary>Names the file or folder decision the current export action will use.</summary>
    /// <param name="destination">Configured folder, empty for first save, or null for a file picker</param>
    /// <returns>Localized destination summary for the toolbar and options</returns>
    private string DescribeFileDestination(string? destination) => destination switch
    {
        null => _l10n["shot.destination.pickFile"],
        _ when string.IsNullOrWhiteSpace(destination) => _l10n["settings.capture.folder.default"],
        _ => string.Format(_l10n["shot.destination.folder"], destination)
    };

    /// <summary>Keeps the visible destination aligned with the selected goal and any one-off recording choice.</summary>
    private void UpdateFileDestinationSummary()
    {
        FileDestination.IsVisible = _goal != CaptureGoal.Text;
        Grid.SetColumnSpan(ModeLabel, FileDestination.IsVisible ? 1 : 2);
        FileDestination.Text = _goal == CaptureGoal.Recording && RecordingSaveAs.IsChecked == true
            ? DescribeFileDestination(null)
            : DestinationHint.Text;
    }

    /// <summary>Show the effective format and hide the lossy-quality slider for PNG.</summary>
    private void UpdateExportOptions()
    {
        var format = StillFormat;
        ExportFormatLabel.Text = format switch { ScreenshotFormat.Jpeg => "JPEG", ScreenshotFormat.WebP => "WebP", _ => "PNG" };
        FormatHint.IsVisible = format == ScreenshotFormat.Png;
        QualityControls.IsVisible = format != ScreenshotFormat.Png;
        QualityValue.Text = $"{ExportQuality.Value:0}%";
    }

    /// <summary>Overrides the default folder just for this file, allowing a custom name and location.</summary>
    /// <param name="sender">Save As button that raised the event</param>
    /// <param name="args">Routed click event</param>
    private async void SaveAs_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        await ConfirmAsync(ConfirmAction.FileAs);
    }

    /// <summary>A second press of the capture chord finishes the current animation instead of opening a new overlay.</summary>
    /// <returns>True when an active recording or burst receives a stop request</returns>
    internal bool FinishRecording()
    {
        if (_recordingStop is null)
        {
            return false;
        }
        _recordingSession?.Stop();
        _recordingStop.Cancel();
        return true;
    }

    /// <summary>Toggles the active recording without affecting preparation, the filmstrip or a later session.</summary>
    /// <returns>True when the active recording changed its paused state</returns>
    internal bool ToggleRecordingPause()
    {
        if (IsPreparingRecording || _recordingSession?.TogglePause() != true)
        {
            return false;
        }
        RecordingPauseChanged?.Invoke(IsRecordingPaused);
        return true;
    }

    /// <summary>Discards only the active recording, leaving any later capture session untouched.</summary>
    internal void DiscardRecording()
    {
        if (_discardBurst is not null)
        {
            _discardBurst.Cancel();
        }
        else if (_recordingStop is not null)
        {
            _shutdown.Cancel();
        }
    }

    /// <summary>Releases native preview pixels before OCR or a long recording can keep them alive.</summary>
    private void ReleasePreview()
    {
        ResetLoupe();
        var bitmap = FrozenFrame.Source as Bitmap;
        FrozenFrame.Source = null;
        bitmap?.Dispose();
        _frozen = null;
        _shortcutPng = null;
        ClearBurst();
    }

    /// <summary>Read the native origin and scale before hiding either host.</summary>
    /// <returns>Current selection, viewport and display geometry for mapping the crop to native pixels</returns>
    private CaptureArea CurrentArea() => new(
        Display: _display,
        ScreenCount: _screenCount,
        NativeRegion: _desktopWindow is null,
        Origin: Surface.PointToScreen(default),
        Scaling: _desktopWindow?.RenderScaling ?? 1,
        Viewport: ViewportSize,
        Selection: _selection);

    /// <summary>Hide all editor pixels before a native read.</summary>
    private void HideCaptureHost()
    {
        ResetLoupe();
        DismissHint();
        if (OperatingSystem.IsMacOS() && _macPanel is not null)
        {
            _macPanel.Hide();
        }
        else
        {
            _desktopWindow!.Hide();
        }
    }

    private enum CaptureDisposition { Completed, Retry, ClipboardUnconfirmed }

    /// <summary>Freezes geometry and vector marks on the dispatcher, then hides all editor surfaces.</summary>
    /// <param name="action">Output command determining how to use the captured pixels</param>
    /// <param name="recognizeText">Whether to recognize text for history when publishing an image</param>
    /// <param name="prepareRecording">Whether recording waits through the preparation countdown</param>
    /// <param name="token">Token that cancels capture and publication</param>
    /// <param name="retain">Session-local recovery target for unmarked live pixels, if the action supports retry</param>
    /// <returns>Whether to close, retain the crop, or warn about an unconfirmed write</returns>
    private async Task<CaptureDisposition> CaptureSelectionAsync(ConfirmAction action, bool recognizeText, bool prepareRecording,
        CancellationToken token, Action<CaptureArea, byte[]>? retain = null)
    {
        var area = CurrentArea();
        RecordingOptions.Flyout?.Hide();
        ExportOptions.Flyout?.Hide();
        using var marks = AnnotationLayer.Children.Count > 0 ? CaptureRenderer.RecordAnnotations(AnnotationLayer) : null;
        HideCaptureHost();

        byte[] png;
        try
        {
            if (action == ConfirmAction.Record)
            {
                ReleasePreview();
                await RecordAsync(
                    area: area,
                    marks: marks,
                    prepare: prepareRecording,
                    token: token);
                return CaptureDisposition.Completed;
            }

            if (!area.NativeRegion && _frozen is null)
            {
                // Let the desktop compositor remove the editor from the next captured frame.
                await Task.Delay(150, token);
            }
            EnsureCaptureDisplay(_frozen is null, area.Viewport);
            if (_displayedCrop is { } crop)
            {
                png = await crop.AnnotateBurstAsync(_frozen!, marks, token);
            }
            else if (retain is not null && _frozen is null)
            {
                // Capture only the selection. Reusing the burst grid keeps fractional redaction edges exact.
                var live = area.ForBurst();
                var original = await live.ReadAsync(_screenCapture, frozen: null, annotations: null, token);
                EnsureCaptureDisplay(usesLivePixels: true, area.Viewport);
                retain(live, original);
                png = await live.AnnotateBurstAsync(original, marks, token);
            }
            else
            {
                png = await area.ReadAsync(_screenCapture, _frozen, marks, token);
            }
            EnsureCaptureDisplay(_frozen is null, area.Viewport);
        }
        finally
        {
            ResumeFeedback();
            if (retain is null)
            {
                ReleasePreview();
            }
        }

        token.ThrowIfCancellationRequested();
        switch (action)
        {
            case ConfirmAction.ReviewRegions:
                await _saveService.ReviewRegionsAsync(
                    png: png,
                    review: (draft, publish, ct) => OcrReviewWindow.ShowAsync(
                        draft: draft,
                        l10n: _l10n,
                        publish: publish,
                        token: ct),
                    anchor: PointerAnchor,
                    cancellationToken: token);
                break;
            case ConfirmAction.ReviewText:
                var opened = false;
                await _saveService.ReviewAndSaveTextAsync(
                    png: png,
                    review: (draft, publish, ct) =>
                    {
                        opened = true;
                        return OcrReviewWindow.ShowAsync(draft, _l10n, publish, ct);
                    },
                    anchor: PointerAnchor,
                    cancellationToken: token);
                // Closing an actual review is a deliberate dismissal. Empty OCR never opened it.
                return opened ? CaptureDisposition.Completed : CaptureDisposition.Retry;
            case ConfirmAction.Text:
                var result = await _saveService.CaptureTextAsync(png, PointerAnchor, cancellationToken: token);
                return result.CopiedText is not null ? CaptureDisposition.Completed
                    : result.ClipboardAttempted ? CaptureDisposition.ClipboardUnconfirmed : CaptureDisposition.Retry;
            case ConfirmAction.Image:
                await _saveService.SaveImageAsync(
                    png: png,
                    anchor: PointerAnchor,
                    cancellationToken: token,
                    recognizeTextForHistory: recognizeText);
                break;
            case ConfirmAction.File:
            case ConfirmAction.FileAs:
                return await ExportStillAsync(png, action == ConfirmAction.FileAs, token)
                    ? CaptureDisposition.Completed : CaptureDisposition.Retry;
        }
        return CaptureDisposition.Completed;
    }

    /// <summary>Allows completion messages only once feedback can no longer contaminate captured pixels.</summary>
    private void ResumeFeedback()
    {
        _feedbackSuspension?.Dispose();
        _feedbackSuspension = null;
    }

    /// <summary>Samples live pixels only, retaining the chosen area and redactions for the entire recording.</summary>
    /// <param name="area">Selection and display geometry to preserve for every sample</param>
    /// <param name="marks">Recorded vector picture of the annotations, or null for a clean crop</param>
    /// <param name="prepare">Whether to wait through the preparation countdown before sampling</param>
    /// <param name="token">Token that cancels the recording and its publication</param>
    private async Task RecordAsync(CaptureArea area, SKPicture? marks, bool prepare, CancellationToken token)
    {
        var seconds = (int)Duration.Value;
        var format = RecordingFormat;
        var mp4 = format == "MP4";
        var mp4Path = mp4 ? _mp4Path() : null;
        if (mp4 && mp4Path is null)
        {
            ResumeFeedback();
            _feedback.Flash(FeedbackKind.Failure, PointerAnchor, _l10n["shot.mp4.unavailable"]);
            return;
        }
        var quality = (int)RecordingQuality.Value;
        var folder = RecordingSaveAs.IsChecked == true ? null : _destination;
        var session = new RecordingSession(seconds, _settings.RecordingFramesPerSecond);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        _recordingStop = stop;
        _recordingSession = session;
        try
        {
            RecordingChanged?.Invoke(true);
            if (prepare)
            {
                await PrepareRecordingAsync(area, stop, format);
            }
            else if (!area.NativeRegion)
            {
                await Task.Delay(150, stop.Token);
            }
            stop.Token.ThrowIfCancellationRequested();
            EnsureCaptureDisplay(true, area.Viewport);
            await using var stream = CaptureDestination.OpenRecording();
            byte[] preview;
            using (var indicator = RecordingIndicator.Show(
                area: area,
                seconds: seconds,
                text: _l10n,
                stop: () => FinishRecording(),
                discard: _shutdown.Cancel,
                format: format,
                session: session,
                togglePause: () => ToggleRecordingPause()))
            {
                if (indicator is null)
                {
                    if (RecordingBindings is not { } keys)
                    {
                        // The native hook can stop during preparation, after the initial placement check.
                        ResumeFeedback();
                        _feedback.Flash(FeedbackKind.Failure, PointerAnchor, _l10n["shot.record.controlsRequired"]);
                        return;
                    }
                    _recordingKeyboard = new RecordingKeyboardSession(keys, ExecuteRecordingKey);
                    RecordingKeyboardChanged?.Invoke(_recordingKeyboard);
                }

                /// <summary>Samples the original selection and annotates it with the same marks for every encoder.</summary>
                Task<byte[]> Sample(CancellationToken ct) => ReadLiveAreaAsync(area, marks, ct);
                preview = await Task.Run(() => mp4Path is { } path
                    ? _writeMp4(stream, Sample, session, quality, stop.Token, token, path)
                    : RegionRecording.WriteAsync(
                        output: stream,
                        sample: Sample,
                        session: session,
                        quality: quality,
                        stop: stop.Token,
                        shutdown: token,
                        gif: format == "GIF"), token);
            }
            // A display change during finalization does not invalidate frames already checked by the sampler.
            EndRecording();
            token.ThrowIfCancellationRequested();
            await PublishAsync(
                source: stream,
                png: preview,
                extension: format.ToLowerInvariant(),
                folder: folder,
                token: token);
        }
        catch (OperationCanceledException) when (_recordingStop is not null && stop.IsCancellationRequested)
        {
            // The user stopped before the first frame or cancelled the whole recording.
        }
        finally
        {
            EndRecording();
        }
    }

    /// <summary>Runs a command posted by the existing hook for this live recording.</summary>
    /// <param name="command">Pause, discard or stop command posted for this session</param>
    private void ExecuteRecordingKey(RecordingKeyboardCommand command)
    {
        switch (command)
        {
            case RecordingKeyboardCommand.TogglePause:
                ToggleRecordingPause();
                break;
            case RecordingKeyboardCommand.Discard:
                DiscardRecording();
                break;
            case RecordingKeyboardCommand.Stop:
                FinishRecording();
                break;
        }
    }

    /// <summary>Removes the tray commands when sampling ends, before any file picker opens.</summary>
    private void EndRecording()
    {
        if (_recordingKeyboard is not null)
        {
            _recordingKeyboard = null;
            RecordingKeyboardChanged?.Invoke(null);
        }
        if (_recordingStop is not null)
        {
            _recordingSession = null;
            _recordingStop = null;
            RecordingChanged?.Invoke(false);
            ResumeFeedback();
        }
    }

    /// <summary>Completes the preparation clock and hides its indicator before creating any animation frames.</summary>
    /// <param name="area">Capture area used to verify the display and place the indicator</param>
    /// <param name="stop">Stop source shared with the pending recording</param>
    /// <param name="format">Recording format shown on the preparation indicator</param>
    private async Task PrepareRecordingAsync(CaptureArea area, CancellationTokenSource stop, string format)
    {
        EnsureCaptureDisplay(true, area.Viewport);
        var preparation = new RecordingPreparation();
        _recordingPreparation = preparation;
        try
        {
            RecordingPreparationChanged?.Invoke(true);
            using (RecordingIndicator.Show(
                area: area,
                seconds: PreparationSeconds,
                text: _l10n,
                stop: () => FinishRecording(),
                discard: () => FinishRecording(),
                preparing: true,
                format: format))
            {
                await WaitForPreparationAsync(preparation, TimeSpan.FromSeconds(PreparationSeconds), stop);
            }

            // The preparation panel can cover a full-screen crop. Let the compositor remove it before reading.
            await WaitForPreparationAsync(preparation, TimeSpan.FromMilliseconds(150), stop);
            if (!preparation.TryClose())
            {
                stop.Cancel();
                stop.Token.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            preparation.TryClose();
            _recordingPreparation = null;
            RecordingPreparationChanged?.Invoke(false);
        }
    }

    /// <summary>Wakes the UI on a hook cancellation and ends the pending delay through its existing stop token.</summary>
    /// <param name="preparation">Preparation whose decision can interrupt the wait</param>
    /// <param name="duration">Time to wait before continuing</param>
    /// <param name="stop">Stop source cancelled if the preparation decision completes first</param>
    private static async Task WaitForPreparationAsync(RecordingPreparation preparation, TimeSpan duration,
        CancellationTokenSource stop)
    {
        var delay = Task.Delay(duration, stop.Token);
        if (await Task.WhenAny(delay, preparation.Decision) == preparation.Decision)
        {
            stop.Cancel();
        }
        await delay;
    }

    /// <summary>Encodes only the exported copy. The clipboard and lossless history never use the file quality.</summary>
    /// <param name="png">Lossless image that supplies the file content and picker preview</param>
    /// <param name="saveAs">Whether to request a file path even when a preferred folder is configured</param>
    /// <param name="token">Token that cancels the export</param>
    /// <returns>True when the encoded file was saved</returns>
    private async Task<bool> ExportStillAsync(byte[] png, bool saveAs, CancellationToken token)
    {
        var format = StillFormat;
        var quality = (int)ExportQuality.Value;
        var bytes = await Task.Run(() => CaptureExport.Encode(png, format, quality), token);
        using var source = new MemoryStream(bytes, writable: false);
        var saved = await SaveExportAsync(
            source: source,
            png: png,
            extension: CaptureExport.Extension(format),
            folder: saveAs ? null : _destination,
            animation: false,
            token: token);
        if (saved && !token.IsCancellationRequested)
        {
            _feedback.Flash(FeedbackKind.Success, PointerAnchor, _l10n["screenshot.saved.file"]);
        }
        return saved;
    }

    /// <summary>Keeps the completed recording available until it is saved, discarded or the session is cancelled.</summary>
    /// <param name="source">Stream containing the encoded output</param>
    /// <param name="png">PNG shown in the picker preview</param>
    /// <param name="extension">File extension without a leading dot</param>
    /// <param name="folder">Preferred destination folder, or null to ask for a file path</param>
    /// <param name="token">Token that cancels the save</param>
    private async Task PublishAsync(Stream source, byte[] png, string extension, string? folder,
        CancellationToken token)
    {
        if (await SaveRecordingWithRecoveryAsync(
            source: source,
            folder: folder,
            save: (recording, destination, ct) => SaveExportAsync(recording, png, extension, destination,
                animation: true, token: ct),
            choose: (problem, ct) => new RecordingRecoveryWindow(_l10n, problem, folder).RunAsync(ct),
            token: token) && !token.IsCancellationRequested)
        {
            _feedback.Flash(FeedbackKind.Success, PointerAnchor, _l10n["shot.record.saved"]);
        }
    }

    /// <summary>Distinguish a committed file from a cancelled picker so an editable burst can be retried.</summary>
    /// <param name="source">Stream containing the encoded output</param>
    /// <param name="png">PNG shown in any destination picker</param>
    /// <param name="extension">File extension without a leading dot</param>
    /// <param name="folder">Preferred destination folder, or null to ask for a file path</param>
    /// <param name="animation">Whether the file picker should use the recording title</param>
    /// <param name="token">Token that cancels destination selection or writing</param>
    /// <returns>True when the output was saved, or false if destination selection was declined</returns>
    private async Task<bool> SaveExportAsync(Stream source, byte[] png, string extension, string? folder, bool animation,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (folder is null)
        {
            using var file = await PickFileAsync(
                png: png,
                extension: extension,
                animation: animation,
                token: token);
            if (file is null)
            {
                return false;
            }
            await CaptureDestination.SavePickedAsync(
                file: file,
                extension: extension,
                source: source,
                token: token);
            return true;
        }
        return await CaptureDestination.SaveToPreferredFolderAsync(
            settings: _settings,
            folder: folder,
            extension: extension,
            source: source,
            chooseFolder: () => PickFolderAsync(png, token),
            token: token);
    }

    /// <summary>Use the captured preview to own a sheet without taking another screenshot after the user picks a path.</summary>
    /// <typeparam name="T">Storage item type returned by the picker</typeparam>
    /// <param name="png">Captured PNG displayed in the picker host</param>
    /// <param name="title">Localized title of the preview window</param>
    /// <param name="pick">Operation that opens a picker using the preview window's storage provider</param>
    /// <param name="token">Token that cancels the picker wait</param>
    /// <returns>The selected storage item, or null when the picker returns no selection</returns>
    private async Task<T?> PickAsync<T>(byte[] png, string title, Func<IStorageProvider, Task<T?>> pick,
        CancellationToken token) where T : class, IStorageItem
    {
        using var preview = await Task.Run(() => DecodePreview(png, 520), token);
        token.ThrowIfCancellationRequested();
        var window = new Window
        {
            Title = title,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Width = Math.Max(360, preview.Size.Width),
            Height = Math.Clamp(preview.Size.Height, 240, 520),
            Content = new Image { Source = preview, Stretch = Stretch.Uniform }
        };
        using var closed = CancellationTokenSource.CreateLinkedTokenSource(token);
        window.Closed += (_, _) => closed.Cancel();
        try
        {
            window.Show();
            return await CaptureDestination.AwaitPickerAsync(pick(window.StorageProvider), closed.Token);
        }
        finally
        {
            if (window.IsVisible)
            {
                window.Close();
            }
        }
    }

    /// <summary>Only a local directory can be reused by subsequent sessions without a new picker.</summary>
    /// <param name="png">Captured PNG displayed while choosing a reusable folder</param>
    /// <param name="token">Token that cancels the picker wait</param>
    /// <returns>The local path of the selected folder, or null when the picker returns no selection</returns>
    private async Task<string?> PickFolderAsync(byte[] png, CancellationToken token)
    {
        var title = _l10n["settings.capture.folder.choose"];
        using var folder = await PickAsync(
            png: png,
            title: title,
            pick: async provider =>
        {
            if (!provider.CanPickFolder)
            {
                throw new IOException("No folder picker is available.");
            }
            var selection = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = title, AllowMultiple = false
            });
            return selection.FirstOrDefault();
        },
            token: token);
        if (folder is null)
        {
            return null;
        }
        return folder.TryGetLocalPath() ?? throw new IOException("Choose a local folder.");
    }

    /// <summary>Explicit Save As and ask-every-time requests always use a file picker.</summary>
    /// <param name="png">Captured PNG displayed while choosing the output file</param>
    /// <param name="extension">Format extension used for the default name and file type filter</param>
    /// <param name="animation">Whether the picker uses the recording title</param>
    /// <param name="token">Token that cancels the picker wait</param>
    /// <returns>The selected output file, or null when the picker returns no selection</returns>
    private Task<IStorageFile?> PickFileAsync(byte[] png, string extension, bool animation, CancellationToken token)
    {
        var title = _l10n[animation ? "shot.record.save" : "viewer.save"];
        return PickAsync(
            png: png,
            title: title,
            pick: provider =>
        {
            if (!provider.CanSave)
            {
                throw new IOException("No file picker is available.");
            }
            var type = new FilePickerFileType(extension.ToUpperInvariant())
            {
                Patterns = extension is "jpg" or "jpeg" ? ["*.jpg", "*.jpeg"] : [$"*.{extension}"],
                MimeTypes = extension == "mp4" ? ["video/mp4"] : null,
                AppleUniformTypeIdentifiers = extension == "mp4" ? ["public.mpeg-4"] : null
            };
            return provider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title,
                SuggestedFileName = CaptureDestination.FileName(extension),
                DefaultExtension = extension,
                FileTypeChoices = [type],
                ShowOverwritePrompt = true
            });
        },
            token: token);
    }

    /// <summary>Bounds either orientation independently of the original PNG retained for a native-resolution crop.</summary>
    /// <param name="png">Full-resolution capture in PNG format</param>
    /// <param name="longestSide">Maximum width or height of the decoded preview in pixels</param>
    /// <returns>A decoded bitmap sized for preview</returns>
    private static Bitmap DecodePreview(byte[] png, int longestSide)
    {
        using var input = new MemoryStream(png, writable: false);
        return ImagePreview.Decode(input, longestSide) ?? throw new InvalidDataException("Invalid screen capture PNG.");
    }
}
