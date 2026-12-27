using System.Collections.Specialized;
using System.ComponentModel;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;

namespace ClipboardPal;

internal partial class MainWindow
{
    internal Func<string, string, CancellationToken, Task<ImageComparisonOutput>> LoadComparison { get; init; }
        = ImageComparisonLoader.LoadAsync;
    internal ImageComparisonWindow? ComparisonWindow { get; private set; }
    internal Task PendingComparison { get; private set; } = Task.CompletedTask;
    private bool HasImagePair => _combined is [{ IsImage: true }, { IsImage: true }];

    /// <summary>Freezes the pair in mark order before hiding the panel clears its selection and paste target.</summary>
    private void StartImageComparison()
    {
        if (_clipActionsStopped || _toolsOpen || !IsPanelOnScreen || _viewModel.IsSearching ||
            _viewModel.IsTrashSpace || !HasImagePair)
        {
            return;
        }

        if (!PendingComparison.IsCompleted)
        {
            _viewModel.ShowToast(_l10n["imageCompare.working"], null, null, TimeSpan.FromSeconds(3));
            return;
        }

        var first = _combined[0];
        var second = _combined[1];
        if (first.ImagePath is not { Length: > 0 } firstPath || second.ImagePath is not { Length: > 0 } secondPath ||
            !CanUseMarkedItem(first) || !CanUseMarkedItem(second))
        {
            _viewModel.ShowToast(_l10n["imageCompare.unavailable"], null, null, TimeSpan.FromSeconds(4));
            return;
        }

        PendingComparison = ShowImageComparisonAsync(first, second, firstPath, secondPath);
    }

    /// <summary>Owns the comparison window, privacy notifications and any native decode still draining on close.</summary>
    private async Task ShowImageComparisonAsync(ClipItem first, ClipItem second, string firstPath, string secondPath)
    {
        var history = _viewModel.Items;
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ImageComparisonWindow? window = null;
        try
        {
            window = new ImageComparisonWindow(_l10n, token => LoadComparison(firstPath, secondPath, token), IsCurrent);
            ComparisonWindow = window;
            history.CollectionChanged += HistoryChanged;
            _settings.PropertyChanged += PrivacyChanged;
            window.Closed += WindowClosed;
            HidePanel();
            window.Show();
            window.Activate();
            await closed.Task;
        }
        catch (Exception)
        {
            if (!_clipActionsStopped)
            {
                _feedback.Flash(FeedbackKind.Failure, caption: _l10n["imageCompare.error"]);
            }
        }
        finally
        {
            history.CollectionChanged -= HistoryChanged;
            _settings.PropertyChanged -= PrivacyChanged;
            ComparisonWindow = null;
            if (window is not null)
            {
                window.Closed -= WindowClosed;
                if (window.IsVisible)
                {
                    window.Close();
                }
                await window.Loading;
            }
        }

        /// <summary>Revalidates identity, managed source paths and history visibility before publishing either image.</summary>
        bool IsCurrent() => !_clipActionsStopped && first.ImagePath == firstPath && second.ImagePath == secondPath &&
            first.IsImage && second.IsImage && CanUseMarkedItem(first) && CanUseMarkedItem(second);

        /// <summary>Forgets decoded previews as soon as history drops either card.</summary>
        void HistoryChanged(object? sender, NotifyCollectionChangedEventArgs args)
        {
            if (!IsCurrent())
            {
                window?.InvalidateSource();
            }
        }

        /// <summary>Clears the comparison when an exclusion starts hiding either source application.</summary>
        void PrivacyChanged(object? sender, PropertyChangedEventArgs args)
        {
            if (args.PropertyName is nameof(AppSettings.ExcludedApps) or nameof(AppSettings.HideExcludedAppHistory) &&
                !IsCurrent())
            {
                window?.InvalidateSource();
            }
        }

        /// <summary>Releases the owner once Avalonia has closed the comparison and canceled its request.</summary>
        void WindowClosed(object? sender, EventArgs args) => closed.TrySetResult();
    }
}
