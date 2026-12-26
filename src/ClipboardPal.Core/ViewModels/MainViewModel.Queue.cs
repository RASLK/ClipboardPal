using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>Checks whether a card can occupy the first visible queue position.</summary>
    public bool CanMoveQueueToFront(ClipItem? item) => QueueResultIndex(item) > 0;

    /// <summary>Checks whether a card has a visible queue neighbor above it.</summary>
    public bool CanMoveQueueUp(ClipItem? item) => QueueResultIndex(item) > 0;

    /// <summary>Checks whether a card has a visible queue neighbor below it.</summary>
    public bool CanMoveQueueDown(ClipItem? item)
    {
        var index = QueueResultIndex(item);
        return index >= 0 && index < FilteredItems.Count - 1;
    }

    /// <summary>Moves a card to the first visible queue position.</summary>
    public bool MoveQueueToFront(ClipItem? item) => MoveQueueItem(item, QueueResultIndex(item), 0);

    /// <summary>Moves a card to the previous visible queue position.</summary>
    public bool MoveQueueUp(ClipItem? item)
    {
        var index = QueueResultIndex(item);
        return MoveQueueItem(item, index, index - 1);
    }

    /// <summary>Moves a card to the next visible queue position.</summary>
    public bool MoveQueueDown(ClipItem? item)
    {
        var index = QueueResultIndex(item);
        return MoveQueueItem(item, index, index + 1);
    }

    /// <summary>Returns the index of a live card in the current, settled queue results.</summary>
    private int QueueResultIndex(ClipItem? item) =>
        Space == PanelSpace.Queue && !_searchSuspended && !_searchStopped && !IsSearching &&
            !NamedQueueBusy && !NamedQueueNeedsReload && item is { IsInTrash: false }
            ? FilteredItems.IndexOf(item)
            : -1;

    /// <summary>Applies a visible queue move and keeps the moved card selected.</summary>
    private bool MoveQueueItem(ClipItem? item, int sourceIndex, int destinationIndex)
    {
        if (IsNamedQueueSpace || item is null || sourceIndex < 0 || destinationIndex < 0 || destinationIndex >= FilteredItems.Count ||
            sourceIndex == destinationIndex || !_queue.MoveInProjection(FilteredItems, sourceIndex, destinationIndex))
        {
            return false;
        }

        SelectItem(item);
        return true;
    }
}
