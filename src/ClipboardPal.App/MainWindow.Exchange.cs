using System.Collections.Specialized;
using System.ComponentModel;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal;

internal partial class MainWindow
{
    internal ClipExchangeWindow? ExchangeWindow { get; private set; }
    internal Task PendingExchange { get; private set; } = Task.CompletedTask;

    /// <summary>Freezes just the visible text or OCR selection, then retires the panel's native paste target.</summary>
    /// <param name="item">Visible card selected for sending, or <c>null</c> to open the exchange window for receiving</param>
    private void OpenClipExchange(ClipItem? item)
    {
        if (_clipActionsStopped || !IsPanelOnScreen || _toolsOpen || !PendingExchange.IsCompleted)
        {
            return;
        }
        var text = ContextText(item);
        if (item is not null && (!ClipExchange.CanShare(text) || _viewModel.IsPendingHistoryRemoval(item)))
        {
            return;
        }
        PendingExchange = RunExchangeAsync(item, text);
    }

    /// <summary>Owns one window, revokes stale source access, and joins transport cleanup before shutdown.</summary>
    /// <param name="item">Source card monitored for revocation, or <c>null</c> for receiving</param>
    /// <param name="text">Text snapshot supplied for sending, or <c>null</c> for receiving</param>
    private async Task RunExchangeAsync(ClipItem? item, string? text)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var history = _viewModel.Items;
        ClipExchangeWindow? window = null;
        try
        {
            window = new ClipExchangeWindow(
                loc: _l10n,
                text: text,
                current: IsCurrent,
                import: _viewModel.ImportSharedTextAsync,
                clipboard: _clipboard);
            ExchangeWindow = window;
            window.Closed += Closed;
            history.CollectionChanged += HistoryChanged;
            _settings.PropertyChanged += SourceChanged;
            if (item is not null)
            {
                item.PropertyChanged += SourceChanged;
            }
            HidePanel();
            window.Show();
            window.Activate();
            await closed.Task;
        }
        catch (Exception)
        {
            if (!_clipActionsStopped)
            {
                _feedback.Flash(FeedbackKind.Failure, caption: _l10n["exchange.failed"]);
            }
        }
        finally
        {
            history.CollectionChanged -= HistoryChanged;
            _settings.PropertyChanged -= SourceChanged;
            if (item is not null)
            {
                item.PropertyChanged -= SourceChanged;
            }
            ExchangeWindow = null;
            if (window is not null)
            {
                window.Closed -= Closed;
                if (window.IsVisible)
                {
                    window.Close();
                }
                await Task.WhenAll(window.Pending, window.PendingCodeCopy);
            }
        }

        /// <summary>Does not depend on the filter that was released when the panel hid.</summary>
        bool IsCurrent() => !_clipActionsStopped && (item is null ||
            (CanUseMarkedItem(item) && !_viewModel.IsPendingHistoryRemoval(item) &&
             (item.IsImage ? item.OcrText : item.Text) == text));

        /// <summary>Stops a transfer as soon as the source leaves history.</summary>
        void HistoryChanged(object? sender, NotifyCollectionChangedEventArgs args)
        {
            if (!IsCurrent())
            {
                window?.Close();
            }
        }

        /// <summary>Rechecks exclusions and changes to the OCR or plain-text source.</summary>
        void SourceChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(AppSettings.ExcludedApps) or nameof(AppSettings.HideExcludedAppHistory)
                or nameof(ClipItem.OcrText) && !IsCurrent())
            {
                window?.Close();
            }
        }

        /// <summary>Resumes the owner after the window cancels active work.</summary>
        void Closed(object? sender, EventArgs args) => closed.TrySetResult();
    }
}
