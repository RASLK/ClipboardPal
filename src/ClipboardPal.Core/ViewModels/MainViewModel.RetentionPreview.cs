namespace ClipboardPal.Core.ViewModels;

public sealed partial class MainViewModel
{
    private bool _applyingReviewedRetention;

    private bool CanReviewHistoryRetention => CanStartHistoryClear && !_trimAfterClear &&
        _activeRestore is not { IsCompleted: false };

    /// <summary>Builds the impact of the draft against the full live history on its owner dispatcher.</summary>
    internal async Task<HistoryRetentionSelection?> PreviewHistoryRetentionAsync(HistoryRetentionPolicy proposed,
        CancellationToken cancellationToken)
    {
        await HistoryLoaded.WaitAsync(cancellationToken).ConfigureAwait(false);
        HistoryRetentionSelection? selection = null;
        await OnPersistenceUiAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (CanReviewHistoryRetention)
            {
                var current = HistoryRetentionPolicy.Read(_settings);
                var blocked = HasUnavailableRetentionCards(current, proposed);
                selection = new HistoryRetentionSelection(current, proposed,
                    blocked ? [] : HistoryRetentionSelection.Select(Items, current, proposed, DateTime.Now), blocked);
            }
        }).ConfigureAwait(false);
        return selection;
    }

    /// <summary>Safely saves the current history before publishing a policy that could delete cards on restart.</summary>
    internal async Task<HistoryRetentionApplyOutcome> ApplyReviewedHistoryRetentionAsync(HistoryRetentionSelection selection,
        CancellationToken cancellationToken, Func<bool>? stillCurrent = null)
    {
        long? persistedRevision = null;
        var outcome = HistoryRetentionApplyOutcome.Blocked;
        if (selection.RequiresConfirmation)
        {
            await OnPersistenceUiAsync(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ValidateRetentionSelection(selection) is { } refusal)
                {
                    outcome = refusal;
                    return;
                }
                persistedRevision = Interlocked.Read(ref _historyRevision);
            }).ConfigureAwait(false);

            if (persistedRevision is null)
            {
                return outcome;
            }

            // A restart uses settings and history from separate files. Protect surviving pins and timestamps
            // with a completed write before settings can publish a shorter policy.
            var write = await WriteLatestHistoryAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (write is not (SaveOutcome.Saved or SaveOutcome.CleanupPending))
            {
                return write is null ? HistoryRetentionApplyOutcome.Blocked : HistoryRetentionApplyOutcome.SaveFailed;
            }
        }

        await OnPersistenceUiAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (stillCurrent?.Invoke() == false)
            {
                outcome = HistoryRetentionApplyOutcome.Stale;
                return;
            }
            if (ValidateRetentionSelection(selection, persistedRevision) is { } refusal)
            {
                outcome = refusal;
                return;
            }
            ApplyRetentionSelection(selection);
            outcome = HistoryRetentionApplyOutcome.Applied;
        }).ConfigureAwait(false);
        return outcome;
    }

    /// <summary>Rejects changed policies, card identities, or edits newer than the completed source write.</summary>
    private HistoryRetentionApplyOutcome? ValidateRetentionSelection(HistoryRetentionSelection selection,
        long? persistedRevision = null)
    {
        if (!CanReviewHistoryRetention)
        {
            return HistoryRetentionApplyOutcome.Blocked;
        }
        var current = HistoryRetentionPolicy.Read(_settings);
        if (selection.BlockedByUnavailableCards || HasUnavailableRetentionCards(current, selection.Proposed))
        {
            return HistoryRetentionApplyOutcome.UnavailableCards;
        }
        return (persistedRevision is { } revision && revision != Interlocked.Read(ref _historyRevision)) ||
            current != selection.Current || !selection.Victims.SequenceEqual(
                HistoryRetentionSelection.Select(Items, current, selection.Proposed, DateTime.Now))
            ? HistoryRetentionApplyOutcome.Stale : null;
    }

    /// <summary>Keeps shortened retention from affecting cards that become visible only after a reload.</summary>
    private bool HasUnavailableRetentionCards(HistoryRetentionPolicy current, HistoryRetentionPolicy proposed)
    {
        var limitsMoreCards = proposed.Limit < current.Limit;
        return proposed.Shortens(current) && _store.UnavailableImagesForQueue.Any(item =>
            !item.IsInTrash && (limitsMoreCards || !item.IsPinned));
    }

    /// <summary>Applies exactly the reviewed removals after the dispatcher validates the policy and history.</summary>
    private void ApplyRetentionSelection(HistoryRetentionSelection selection)
    {
        var current = selection.Current;
        var proposed = selection.Proposed;
        _applyingReviewedRetention = true;
        try
        {
            _settings.SkipTrash = proposed.SkipTrash;
            _settings.HistoryRetention = proposed.Period;
            _settings.MaxHistoryItems = proposed.Limit;
            foreach (var item in selection.Victims)
            {
                DeleteCore(item);
            }
        }
        finally
        {
            _applyingReviewedRetention = false;
        }

        // The periodic schedule still owns aging trash during a reviewed shortening.
        var purgedTrash = current.Period != proposed.Period && !proposed.Shortens(current) && PurgeExpiredTrash();
        if (purgedTrash || selection.Victims.Length > 0 || current.Limit != proposed.Limit)
        {
            ScheduleSave();
            RefreshFilter();
        }
    }
}
