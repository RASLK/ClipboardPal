using ClipboardPal.Core.Models;
using CommunityToolkit.Mvvm.Input;

namespace ClipboardPal.Core.ViewModels;

public sealed partial class SettingsViewModel
{
    private int? _historyLimitDraft;
    private HistoryRetention? _retentionPeriodDraft;
    private string? _retentionFeedbackKey;
    private bool _retentionFeedbackForReset;

    /// <summary>Asks the settings owner to display and confirm the current proposed consequence.</summary>
    public Func<HistoryRetentionPreview, Task<bool>>? ConfirmHistoryRetentionAsync { get; set; }

    /// <summary>Edits the maximum card count without applying eviction while the number is being entered.</summary>
    public int HistoryLimitDraft
    {
        get => _historyLimitDraft ?? Settings.MaxHistoryItems;
        set
        {
            if (value > 0 && value != HistoryLimitDraft)
            {
                _historyLimitDraft = value == Settings.MaxHistoryItems ? null : value;
                SetRetentionFeedback(null);
                RefreshRetentionDraft();
            }
        }
    }

    /// <summary>Edits the age limit independently of the policy in use by history.</summary>
    public HistoryRetention HistoryRetentionDraft
    {
        get => _retentionPeriodDraft ?? Settings.HistoryRetention;
        set
        {
            if (Enum.IsDefined(value) && value != HistoryRetentionDraft)
            {
                _retentionPeriodDraft = value == Settings.HistoryRetention ? null : value;
                SetRetentionFeedback(null);
                RefreshRetentionDraft();
            }
        }
    }

    private HistoryRetentionPolicy DraftRetention => new(HistoryLimitDraft, HistoryRetentionDraft, Settings.SkipTrash);
    public bool HasRetentionDraft => DraftRetention != HistoryRetentionPolicy.Read(Settings);
    public string? HistoryRetentionFeedback => !_retentionFeedbackForReset && _retentionFeedbackKey is { } key ? _l10n[key] : null;
    public string? ResetRetentionFeedback => _retentionFeedbackForReset && _retentionFeedbackKey is { } key ? _l10n[key] : null;

    /// <summary>Refreshes controls bound to edited or externally updated retention values.</summary>
    private void RefreshRetentionDraft()
    {
        OnPropertyChanged(nameof(HistoryLimitDraft));
        OnPropertyChanged(nameof(HistoryRetentionDraft));
        OnPropertyChanged(nameof(HasRetentionDraft));
    }

    /// <summary>Shows the disposition of the draft without including sensitive card data.</summary>
    private void SetRetentionFeedback(string? key, bool reset = false)
    {
        _retentionFeedbackKey = key;
        _retentionFeedbackForReset = reset;
        OnPropertyChanged(nameof(HistoryRetentionFeedback));
        OnPropertyChanged(nameof(ResetRetentionFeedback));
    }

    /// <summary>Restores the fields to the policy in effect without changing history.</summary>
    [RelayCommand]
    private void DiscardRetentionDraft()
    {
        ApplyRetentionDraftCommand.Cancel();
        ClearRetentionDraft();
    }

    /// <summary>Clears the draft after its settings operation finishes.</summary>
    private void ClearRetentionDraft()
    {
        _historyLimitDraft = null;
        _retentionPeriodDraft = null;
        SetRetentionFeedback(null);
        RefreshRetentionDraft();
    }

    /// <summary>Reviews both fields as one draft so overlapping age and count rules are applied once.</summary>
    [RelayCommand]
    private async Task ApplyRetentionDraftAsync(CancellationToken cancellationToken)
    {
        if (!HasRetentionDraft)
        {
            return;
        }

        var proposed = DraftRetention;
        var outcome = await ReviewAndApplyRetentionAsync(proposed, reset: false, cancellationToken);
        if (outcome == RetentionReviewOutcome.Cancelled)
        {
            ClearRetentionDraft();
        }
        else if (outcome == RetentionReviewOutcome.Applied)
        {
            ClearRetentionDraft();
            SetRetentionFeedback("history.retention.applied");
        }
    }

    private enum RetentionReviewOutcome { Applied, Cancelled, Rejected }

    /// <summary>Obtains consent if needed and rejects a changed draft, owner, or live selection before applying.</summary>
    private async Task<RetentionReviewOutcome> ReviewAndApplyRetentionAsync(HistoryRetentionPolicy proposed, bool reset,
        CancellationToken cancellationToken)
    {
        SetRetentionFeedback(null);
        try
        {
            var selection = await _main.PreviewHistoryRetentionAsync(proposed, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (selection is null)
            {
                SetRetentionFeedback("history.retention.blocked", reset);
                return RetentionReviewOutcome.Rejected;
            }
            if (selection.BlockedByUnavailableCards)
            {
                SetRetentionFeedback("history.retention.unavailableCards", reset);
                return RetentionReviewOutcome.Rejected;
            }

            if (selection.RequiresConfirmation)
            {
                if (ConfirmHistoryRetentionAsync is not { } confirm)
                {
                    return RetentionReviewOutcome.Rejected;
                }
                var accepted = await confirm(selection.Preview);
                cancellationToken.ThrowIfCancellationRequested();
                if (ConfirmHistoryRetentionAsync != confirm)
                {
                    return RetentionReviewOutcome.Rejected;
                }
                if (!accepted)
                {
                    return RetentionReviewOutcome.Cancelled;
                }
                SetRetentionFeedback("history.retention.saving", reset);
            }

            var outcome = await _main.ApplyReviewedHistoryRetentionAsync(selection, cancellationToken,
                () => reset || DraftRetention == proposed);
            if (outcome == HistoryRetentionApplyOutcome.Applied)
            {
                return RetentionReviewOutcome.Applied;
            }

            SetRetentionFeedback(outcome switch
            {
                HistoryRetentionApplyOutcome.Stale => "history.retention.stale",
                HistoryRetentionApplyOutcome.SaveFailed => "history.retention.saveFailed",
                HistoryRetentionApplyOutcome.UnavailableCards => "history.retention.unavailableCards",
                _ => "history.retention.blocked"
            }, reset);
            return RetentionReviewOutcome.Rejected;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return RetentionReviewOutcome.Rejected;
        }
    }
}
