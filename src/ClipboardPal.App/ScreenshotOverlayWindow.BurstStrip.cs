using Avalonia;
using Avalonia.Interactivity;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Platform;

namespace ClipboardPal;

public partial class ScreenshotOverlayWindow
{
    private BurstStripSession? _strip;
    private Task _stripCleanup = Task.CompletedTask;

    /// <summary>Open the completed series in the current host without taking focus from a different application.</summary>
    private void OpenBurstStrip_Click(object? sender, RoutedEventArgs e)
    {
        if (_finished || _strip is not null || !_stripCleanup.IsCompleted || !_frameChange.IsCompleted ||
            _gesturePointer is not null || _burstArea is not { } area || _selection != _burstSelection)
        {
            return;
        }

        DismissHint();
        ResetLoupe();
        var view = BurstStripHost.Child as BurstStripView ?? CreateStripView();
        try
        {
            if (!PrepareAnnotationLayout())
            {
                return;
            }
            var marks = AnnotationLayer.Children.Count > 0 ? CaptureRenderer.RecordAnnotations(AnnotationLayer) : null;
            var session = new BurstStripSession(view, _burstFrames, area, marks, _shutdown.Token);
            _strip = session;
            var selected = (int)Math.Round(RecentSlider.Value);
            BurstStripHost.Margin = BurstProgressCard.Margin = new Thickness(12, SafeTopInset + 12, 12, 12);
            Surface.IsEnabled = false;
            BurstStripLayer.IsVisible = true;
            view.Begin(_l10n, _burstFrames, selected, RecordingFormat, _mp4Path() is not null,
                (int)RecordingQuality.Value, _burstInterrupted, askDestination: string.IsNullOrWhiteSpace(_destination));
            view.FocusCurrent();
            session.RequestPreview(selected);
        }
        catch (Exception)
        {
            CloseBurstStrip();
            ModeLabel.Text = _l10n["shot.strip.error"];
        }
    }

    /// <summary>Defer construction of the range picker until the first explicit request for thumbnails.</summary>
    private BurstStripView CreateStripView()
    {
        var view = new BurstStripView();
        view.SelectionChanged += index => _strip?.RequestPreview(index);
        view.UseFrameRequested += UseStripFrame;
        view.BackRequested += DismissBurstStrip;
        view.ExportRequested += ExportStrip;
        view.FormatChanged += ChooseStripFormat;
        BurstStripHost.Child = view;
        return view;
    }

    /// <summary>Use the same preference and availability checks as the recording menu.</summary>
    private void ChooseStripFormat(string format)
    {
        var button = format switch
        {
            "GIF" => RecordGif,
            "WebP" => RecordWebP,
            "MP4" => RecordMp4,
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
        button.IsChecked = true;
    }

    /// <summary>Switch back from any source, including live mode with an unchanged slider position.</summary>
    private void UseStripFrame()
    {
        if (_strip is not { Saving: null } session || _finished)
        {
            return;
        }
        var index = session.View.SelectedIndex;
        CloseBurstStrip();
        if (RecentSlider.Value == index)
        {
            RequestFrame(RecentButton);
        }
        else
        {
            RecentSlider.Value = index;
        }
    }

    /// <summary>Cancel just the pending export, or leave the viewer without changing the original selection.</summary>
    private void DismissBurstStrip()
    {
        if (_strip?.Saving is { } saving)
        {
            saving.Cancel();
            return;
        }
        CloseBurstStrip();
    }

    /// <summary>Remove all UI references before releasing bitmaps and the shared annotation picture.</summary>
    private void CloseBurstStrip()
    {
        if (_strip is not { } session)
        {
            return;
        }
        _strip = null;
        session.View.End();
        session.View.IsEnabled = true;
        BurstStripLayer.IsVisible = BurstExportProgress.IsVisible = BurstProgressBar.IsIndeterminate = false;
        Surface.IsEnabled = true;
        OpenBurstStrip.IsEnabled = false;
        _stripCleanup = ReleaseStripAsync(session);
        if (!_finished && !_shutdown.IsCancellationRequested)
        {
            Focus();
        }
    }

    /// <summary>Do not allow another strip to queue more full-size work while a cancelled decode drains.</summary>
    private async Task ReleaseStripAsync(BurstStripSession session)
    {
        await session.DisposeAsync();
        OpenBurstStrip.IsEnabled = true;
    }

    /// <summary>Keep frames, marks and range available after a cancelled file operation.</summary>
    private void CancelBurstExport_Click(object? sender, RoutedEventArgs e) => _strip?.Saving?.Cancel();

    /// <summary>Reserve one writer before the first asynchronous boundary, including keyboard repeats.</summary>
    private void ExportStrip()
    {
        if (_finished || _strip is not { Saving: null } session || session.View.FirstIndex >= session.View.LastIndex)
        {
            return;
        }
        var saving = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        session.Saving = saving;
        session.View.IsEnabled = false;
        BurstProgressBar.IsVisible = BurstProgressBar.IsIndeterminate = !_settings.ReducePanelMotion;
        BurstExportProgress.IsVisible = true;
        CancelBurstExport.Focus();
        session.Export = ExportStripAsync(session, saving);
    }

    /// <summary>Encode the in-memory range serially with previews. Only a committed file ends editing.</summary>
    private async Task ExportStripAsync(BurstStripSession session, CancellationTokenSource saving)
    {
        var view = session.View;
        var first = view.FirstIndex;
        var last = view.LastIndex;
        var quality = view.Quality;
        var format = view.Format;
        var token = saving.Token;
        var hidden = false;
        var published = false;
        try
        {
            await Task.Yield();
            await session.Worker;
            token.ThrowIfCancellationRequested();
            var path = format == "MP4" ? _mp4Path() : null;
            await using var stream = CaptureDestination.OpenRecording();
            var preview = await Task.Run(() => BurstExport.WriteAsync(stream, session.Frames, first, last,
                session.Render, quality, format, path, token), token);
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(_destination))
            {
                HideCaptureHost();
                hidden = true;
            }
            published = await SaveExportAsync(stream, preview, format.ToLowerInvariant(), _destination, true, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The picker, Escape or shutdown cancelled before publication.
        }
        catch (Exception)
        {
            if (!published && !_finished && !token.IsCancellationRequested)
            {
                view.SetExportFailure();
            }
        }
        finally
        {
            session.Saving = null;
            saving.Dispose();
            if (!_finished && !_shutdown.IsCancellationRequested)
            {
                if (published)
                {
                    CompleteStripExport(hidden);
                }
                else
                {
                    if (hidden)
                    {
                        RestoreCaptureHost();
                    }
                    BurstExportProgress.IsVisible = BurstProgressBar.IsIndeterminate = false;
                    view.IsEnabled = true;
                    view.FocusCurrent();
                    session.ResumePreviews();
                }
            }
        }
    }

    /// <summary>Finish only after publication, so dismissal of the picker never discards the captured series.</summary>
    private void CompleteStripExport(bool hidden)
    {
        _finished = true;
        try
        {
            RememberConfirmedSelection();
            InteractionEnded?.Invoke();
            if (!hidden)
            {
                HideCaptureHost();
            }
            ResumeFeedback();
            _feedback.Flash(FeedbackKind.Success, PointerAnchor, _l10n["shot.record.saved"]);
        }
        finally
        {
            _completion.TrySetResult();
        }
    }
}
