using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Platform;

namespace ClipboardPal;

public partial class MainWindow
{
    /// <summary>Keeps the selected pixels available for a deliberate retry after a recognition failure.</summary>
    private sealed record FailedCrop(byte[] Png, ScreenPoint? Anchor);

    private readonly Dictionary<ClipItem, CancellationTokenSource> _ocrRuns = [];
    private readonly ConditionalWeakTable<ClipItem, FailedCrop> _failedCrops = new();
    private readonly SemaphoreSlim _regionDecodeGate = new(1, 1);
    private CancellationTokenSource? _regionLoad;
    internal RegionPickerWindow? RegionPicker { get; private set; }
    private bool _pickingRegion;
    private bool _stoppingOcr;
    internal Func<string, CancellationToken, Task<byte[]>> ReadRegionImageAsync { get; init; } = File.ReadAllBytesAsync;

    /// <summary>Closes OCR admission, revokes unpublished image loads and cancels recognition during shutdown.</summary>
    internal void StopRegionOcr()
    {
        _stoppingOcr = true;
        _regionLoad?.Cancel();
        foreach (var run in _ocrRuns.Values.ToArray())
        {
            run.Cancel();
        }
        RegionPicker?.Close();
    }

    /// <summary>Routes the card's action to its current panel session.</summary>
    private async void Ocr_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Control { Tag: ClipItem item })
        {
            await StartRegionOcrAsync(item, this);
        }
    }

    /// <summary>Starts region selection or retries the failed crop for the explicit request.</summary>
    public Task StartRegionOcrAsync(ClipItem item) => StartRegionOcrAsync(item, IsPanelOnScreen ? this : null);

    /// <summary>Loads the source under the initiating window, then transfers ownership to the selection dialog.</summary>
    private async Task StartRegionOcrAsync(ClipItem item, Window? owner)
    {
        if (_stoppingOcr)
        {
            return;
        }
        if (_ocrRuns.TryGetValue(item, out var running))
        {
            running.Cancel();
            return;
        }
        if (_pickingRegion || _regionLoad is { IsCancellationRequested: false } || item.ImagePath is not { } path)
        {
            return;
        }
        if (item.DisplayOcrStatus == OcrStatus.Failed && _failedCrops.TryGetValue(item, out var retry))
        {
            await RunOcrAsync(item, retry.Png, retry.Anchor);
            return;
        }

        var generation = PanelGeneration;
        var started = PanelDiagnostics?.Timestamp();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var load = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        _regionLoad = load;
        var reason = DiagnosticReason.Cancelled;
        var loaded = false;
        byte[] png;
        ScreenPoint? anchor;
        if (owner is not null)
        {
            owner.Deactivated += OwnerDeactivated;
            owner.Closed += OwnerClosed;
        }

        try
        {
            var read = ReadRegionImageAsync(path, load.Token);
            byte[] original;
            try
            {
                original = await read.WaitAsync(load.Token);
            }
            catch (OperationCanceledException) when (load.IsCancellationRequested)
            {
                _ = read.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                throw;
            }
            using var bitmap = await DecodeRegionImageAsync(original, load.Token);
            load.Token.ThrowIfCancellationRequested();
            if (_stoppingOcr || generation != PanelGeneration || owner is { IsActive: false } ||
                item.ImagePath != path || !CanUseMarkedItem(item))
            {
                return;
            }

            // From here the independent picker owns the selection. Its opening must not revoke itself.
            loaded = true;
            _pickingRegion = true;
            _regionLoad = null;
            PanelDiagnostics?.RecordOperation(DiagnosticStage.RegionLoad, DiagnosticReason.Completed, started);
            HidePanel();
            var picker = new RegionPickerWindow(bitmap, _l10n);
            RegionPicker = picker;
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            picker.Closed += (_, _) => closed.TrySetResult();
            try
            {
                picker.Show();
                picker.Activate();
                await closed.Task;
            }
            finally
            {
                if (picker.IsVisible)
                {
                    picker.Close();
                }
            }
            if (_stoppingOcr || picker.Result is not { Width: > 0, Height: > 0 } region)
            {
                return;
            }

            anchor = picker.PointerAnchor;
            png = region == new PixelRect(bitmap.PixelSize)
                ? original
                : await Task.Run(() => CropToPng(original, region));
        }
        catch (OperationCanceledException) when (load.IsCancellationRequested)
        {
            reason = limit.IsCancellationRequested ? DiagnosticReason.TimedOut : DiagnosticReason.Cancelled;
            if (reason == DiagnosticReason.TimedOut && !_stoppingOcr && generation == PanelGeneration)
            {
                _feedback.Flash(FeedbackKind.Failure, caption: _l10n["ocr.error.failed"]);
            }
            return;
        }
        catch (Exception)
        {
            reason = DiagnosticReason.Failed;
            if (!_stoppingOcr && (loaded || generation == PanelGeneration && !load.IsCancellationRequested))
            {
                _feedback.Flash(FeedbackKind.Failure, caption: _l10n["ocr.error.failed"]);
            }
            return;
        }
        finally
        {
            if (owner is not null)
            {
                owner.Deactivated -= OwnerDeactivated;
                owner.Closed -= OwnerClosed;
            }
            if (ReferenceEquals(_regionLoad, load))
            {
                _regionLoad = null;
            }
            if (loaded)
            {
                RegionPicker = null;
                _pickingRegion = false;
            }
            else
            {
                PanelDiagnostics?.RecordOperation(DiagnosticStage.RegionLoad, reason, started);
            }
        }

        if (!_stoppingOcr && CanUseMarkedItem(item))
        {
            await RunOcrAsync(item, png, anchor);
        }

        /// <summary>Lets a pending panel reactivation settle before treating deactivation as an app switch.</summary>
        void OwnerDeactivated(object? sender, EventArgs args)
        {
            if (ReferenceEquals(owner, this) && _panelActivationPending)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (!IsActive)
                    {
                        CancelCurrentLoad();
                    }
                }, DispatcherPriority.Background);
                return;
            }
            CancelCurrentLoad();
        }

        /// <summary>Revokes the source read when its initiating window closes.</summary>
        void OwnerClosed(object? sender, EventArgs args) => CancelCurrentLoad();

        /// <summary>Cancels only the load that subscribed to the owner.</summary>
        void CancelCurrentLoad()
        {
            if (ReferenceEquals(_regionLoad, load))
            {
                load.Cancel();
            }
        }
    }

    /// <summary>Serializes native decoding even when an abandoned decode is still winding down.</summary>
    private async Task<Bitmap> DecodeRegionImageAsync(byte[] original, CancellationToken cancellationToken)
    {
        await _regionDecodeGate.WaitAsync(cancellationToken);
        try
        {
            using var stream = new MemoryStream(original, writable: false);
            return await Task.Run(() => new Bitmap(stream), cancellationToken);
        }
        finally
        {
            _regionDecodeGate.Release();
        }
    }

    /// <summary>Bounds recognition and retains failed crops intended for explicit retry.</summary>
    private async Task RunOcrAsync(ClipItem item, byte[] croppedPng, ScreenPoint? anchor)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var started = PanelDiagnostics?.Timestamp();
        var reason = DiagnosticReason.Failed;
        _ocrRuns.Add(item, cts);
        _failedCrops.Remove(item);
        try
        {
            var result = await _regionOcr.RecognizeAsync(item, croppedPng, anchor, cts.Token);
            reason = result.Error is null ? DiagnosticReason.Completed : DiagnosticReason.Failed;
            if (result.CanRetrySameRegion && !_stoppingOcr)
            {
                _failedCrops.Add(item, new FailedCrop(croppedPng, anchor));
            }
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            reason = limit.IsCancellationRequested ? DiagnosticReason.TimedOut : DiagnosticReason.Cancelled;
        }
        finally
        {
            _ocrRuns.Remove(item);
            PanelDiagnostics?.RecordOperation(DiagnosticStage.RegionRecognition, reason, started);
        }
    }
}
