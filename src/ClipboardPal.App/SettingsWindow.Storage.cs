using System.Globalization;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ClipboardPal.Core.Services;

namespace ClipboardPal;

internal partial class SettingsWindow
{
    private static readonly string[] StorageUnits = ["KiB", "MiB", "GiB", "TiB", "PiB", "EiB"];
    private readonly Func<CancellationToken, Task<HistoryStorageUsage>> _measureStorage;
    private readonly TimeSpan _storageMeasurementTimeout;
    private CancellationTokenSource? _storageMeasurement;
    private Task<HistoryStorageUsage>? _unfinishedStorageWorker;
    private HistoryStorageUsage? _storageUsage;
    private int? _unavailableImagesAtLoad;
    private bool _storageTimedOut;
    private bool _storageClosed;
    private int _storageRevision;

    /// <summary>Hide readings taken before a confirmed clear and discard any late result from that snapshot.</summary>
    private void InvalidateStorageMeasurement()
    {
        _storageRevision++;
        _storageUsage = null;
        _storageTimedOut = false;
        _unavailableImagesAtLoad = null;
        _storageMeasurement?.Cancel();
        RefreshStorageReadout();
    }

    /// <summary>Starts one measurement and suppresses its result if this window closes.</summary>
    private async void MeasureStorage_Click(object? sender, RoutedEventArgs e)
    {
        if (_storageClosed || _storageMeasurement is not null || _unfinishedStorageWorker is not null)
        {
            return;
        }

        var revision = _storageRevision;
        using var request = new CancellationTokenSource(_storageMeasurementTimeout);
        Task<HistoryStorageUsage>? worker = null;
        _storageMeasurement = request;
        _storageTimedOut = false;
        RefreshStorageReadout();
        try
        {
            worker = _measureStorage(request.Token);
            var usage = await worker.WaitAsync(request.Token);
            request.Token.ThrowIfCancellationRequested();
            _storageUsage = usage;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (!_storageClosed)
            {
                if (revision == _storageRevision)
                {
                    _storageTimedOut = true;
                    _storageUsage = new HistoryStorageUsage(null, null, null, null);
                }
                _unfinishedStorageWorker = worker;
            }
            if (worker is not null)
            {
                _ = ReleaseStorageWorkerAsync(worker, new WeakReference<SettingsWindow>(this));
            }
        }
        finally
        {
            _storageMeasurement = null;
            if (!_storageClosed)
            {
                _unavailableImagesAtLoad = _vm.History?.UnavailableImageCountAtLoad;
                RefreshStorageReadout();
            }
        }
    }

    /// <summary>Observes the abandoned worker and unlocks refresh once it exits, even when cancellation could not interrupt its I/O.</summary>
    private static async Task ReleaseStorageWorkerAsync(Task worker, WeakReference<SettingsWindow> owner)
    {
        try
        {
            await worker.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The request already ended. Observe the worker's failure without replacing its reported result.
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (owner.TryGetTarget(out var window) && !window._storageClosed && ReferenceEquals(window._unfinishedStorageWorker, worker))
            {
                window._unfinishedStorageWorker = null;
                window.RefreshStorageReadout();
            }
        });
    }

    /// <summary>Renders the current reading in the active language, including individually unavailable values.</summary>
    private void RefreshStorageReadout()
    {
        var measuring = _storageMeasurement is not null;
        var waitingForWorker = _unfinishedStorageWorker is not null;
        StorageMeasureButton.IsEnabled = !measuring && !waitingForWorker;
        StorageMeasureStatus.IsVisible = measuring || _storageTimedOut || waitingForWorker;
        StorageMeasureStatus.Text = _vm.Loc[measuring ? "settings.storage.measuring" :
            waitingForWorker && !_storageTimedOut ? "settings.storage.measuring" :
            waitingForWorker ? "settings.storage.waiting" : "settings.storage.timeout"];
        StorageUsageResult.IsVisible = !measuring && _storageUsage is not null;
        if (StorageUsageResult.IsVisible && _storageUsage is { } usage)
        {
            StorageHistoryValue.Text = FormatStorageSize(usage.HistoryBytes);
            StorageImagesValue.Text = FormatStorageSize(usage.ImageBytes);
            StorageRecoveryValue.Text = FormatStorageSize(usage.RecoveryBytes);
            StorageArchivesValue.Text = FormatStorageSize(usage.ArchiveBytes);
            StorageUnavailableImagesValue.Text = _unavailableImagesAtLoad?.ToString("N0", CultureInfo.CurrentCulture)
                ?? _vm.Loc["settings.storage.unavailable"];
        }
    }

    /// <summary>Formats logical bytes using localized byte units and standard binary prefixes.</summary>
    private string FormatStorageSize(long? bytes)
    {
        if (bytes is null)
        {
            return _vm.Loc["settings.storage.unavailable"];
        }

        var size = (double)bytes.Value;
        if (size < 1024)
        {
            return string.Format(CultureInfo.CurrentCulture, _vm.Loc["settings.storage.bytes"], bytes.Value);
        }

        var unit = 0;
        size /= 1024;
        while (size >= 1024 && unit < StorageUnits.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:0.#} {StorageUnits[unit]}";
    }
}
