using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.Services;

/// <summary>
/// The queue is a second clipboard space next to history: clips are staged here explicitly
/// from a card and leave when pasted or removed. The panel switches between its spaces,
/// so the queue never intercepts anything — it is just another list to look at.
/// </summary>
public sealed class ClipQueueService
{
    private readonly List<ClipItem> _items = [];

    public IReadOnlyList<ClipItem> Items => _items;

    public event Action? Changed;

    /// <summary>
    /// Checks the live staging list for an item instead of reading its stored queue flag
    /// </summary>
    /// <param name="item">The clip instance displayed in the panel</param>
    /// <returns>True when the clipboard clip is staged in the current queue</returns>
    public bool Contains(ClipItem item) => _items.Contains(item);

    /// <summary>Stages the clip, or takes it back out when it is already staged.</summary>
    public void Toggle(ClipItem item) => Toggle(item, []);

    /// <summary>Stages the clip after both available and temporarily unavailable queue entries.</summary>
    internal void Toggle(ClipItem item, IReadOnlyList<ClipItem> unavailableImages)
    {
        if (Remove(item))
            return;
        var tailPosition = _items.Count == 0 ? -1 : _items[^1].QueuePosition.GetValueOrDefault(-1);
        foreach (var unavailable in unavailableImages)
        {
            if (IsStaged(unavailable) && unavailable.QueuePosition is { } position)
            {
                tailPosition = Math.Max(tailPosition, position);
            }
        }
        if (tailPosition == long.MaxValue)
        {
            var fullOrder = InStoredOrder(_items.Concat(unavailableImages)).ToArray();
            ResetPositions(fullOrder);
            tailPosition = fullOrder.Length - 1;
        }
        _items.Add(item);
        item.QueuedAt = DateTime.Now;
        item.QueuePosition = tailPosition + 1;
        item.IsQueued = true;
        Changed?.Invoke();
    }

    /// <summary>
    /// Removes a staged clip and clears the markers used to restore it after restart
    /// </summary>
    /// <param name="item">The staged clip to remove</param>
    /// <returns>True if the clip was present and removed</returns>
    public bool Remove(ClipItem item)
    {
        if (!_items.Remove(item))
            return false;
        ClearQueueMarkers(item);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Unstages a history batch in one pass, leaving surviving and unavailable positions intact.</summary>
    internal void RemoveMany(IReadOnlySet<ClipItem> removed)
    {
        if (_items.RemoveAll(item =>
            {
                if (!removed.Contains(item))
                {
                    return false;
                }
                ClearQueueMarkers(item);
                return true;
            }) > 0)
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Reinstates the saved slots from a deletion only while the surviving queue has not been edited.</summary>
    internal void Reinstate(IReadOnlyList<ClipItem> restored)
    {
        if (restored.Count == 0)
        {
            return;
        }
        // The deleted cards left their original ranks vacant, including gaps for unavailable PNGs.
        _items.AddRange(restored);
        _items.Sort(static (left, right) => Nullable.Compare(left.QueuePosition, right.QueuePosition));
        Changed?.Invoke();
    }

    /// <summary>Refills the queue and assigns positions to any staged clips from legacy history.</summary>
    /// <param name="items">The clips selected by the caller in their restored queue order</param>
    public void Restore(IEnumerable<ClipItem> items)
    {
        foreach (var item in items)
        {
            if (_items.Contains(item))
                continue;
            _items.Add(item);
            item.IsQueued = true;
        }
        if (_items.Count > 0)
        {
            EnsurePositions(_items);
            Changed?.Invoke();
        }
    }

    /// <summary>Identifies a live or retained clip that belongs to the saved queue.</summary>
    internal static bool IsStaged(ClipItem item) => item.IsQueued && !item.IsInTrash;

    /// <summary>Orders ranked entries before legacy entries, preserving saved order when both keys tie.</summary>
    internal static IOrderedEnumerable<ClipItem> InStoredOrder(IEnumerable<ClipItem> items) => items
        .Where(IsStaged)
        .OrderBy(static item => item.QueuePosition is null or < 0)
        .ThenBy(static item => item.QueuePosition is >= 0 ? item.QueuePosition : null)
        .ThenBy(static item => item.QueuedAt ?? item.CreatedAt);

    /// <summary>Rotates the affected visible cards through their existing queue slots.</summary>
    internal bool MoveInProjection(IReadOnlyList<ClipItem> visibleItems, int sourceIndex, int destinationIndex)
    {
        var first = Math.Min(sourceIndex, destinationIndex);
        var last = Math.Max(sourceIndex, destinationIndex);
        var slots = new List<(int Index, long? Position)>(last - first + 1);
        var visibleIndex = first;
        for (var index = 0; index < _items.Count && visibleIndex <= last; index++)
        {
            var item = _items[index];
            if (ReferenceEquals(item, visibleItems[visibleIndex]))
            {
                slots.Add((index, item.QueuePosition));
                visibleIndex++;
            }
        }
        if (visibleIndex <= last)
        {
            // A stale projection must not move part of the range.
            return false;
        }

        var source = sourceIndex - first;
        var destination = destinationIndex - first;
        var moved = visibleItems[sourceIndex];
        var step = source < destination ? 1 : -1;
        for (var slot = source; slot != destination; slot += step)
        {
            var replacement = _items[slots[slot + step].Index];
            replacement.QueuePosition = slots[slot].Position;
            _items[slots[slot].Index] = replacement;
        }
        moved.QueuePosition = slots[destination].Position;
        _items[slots[destination].Index] = moved;

        Changed?.Invoke();
        return true;
    }

    /// <summary>Assigns increasing positions while preserving valid gaps left by unavailable cards.</summary>
    internal static void EnsurePositions(IReadOnlyList<ClipItem> items)
    {
        var previous = -1L;
        foreach (var item in items)
        {
            if (item.QueuePosition is { } position && position > previous)
            {
                previous = position;
            }
            else if (previous < long.MaxValue)
            {
                item.QueuePosition = ++previous;
            }
            else
            {
                ResetPositions(items);
                return;
            }
        }
    }

    /// <summary>Reassigns serial positions after the loaded positions exhaust the numeric range.</summary>
    private static void ResetPositions(IReadOnlyList<ClipItem> items)
    {
        for (var index = 0; index < items.Count; index++)
        {
            items[index].QueuePosition = index;
        }
    }

    /// <summary>
    /// Clears the queue and each staged clip's persisted queue markers before notifying observers
    /// </summary>
    public void Clear() => Clear([]);

    /// <summary>Clears staging from available cards and retained images without removing history records.</summary>
    internal void Clear(IReadOnlyList<ClipItem> unavailableImages)
    {
        var changed = _items.Count != 0;
        foreach (var item in _items)
        {
            ClearQueueMarkers(item);
        }
        foreach (var unavailable in unavailableImages)
        {
            if (IsStaged(unavailable))
            {
                ClearQueueMarkers(unavailable);
                changed = true;
            }
        }
        if (changed)
        {
            _items.Clear();
            Changed?.Invoke();
        }
    }

    /// <summary>Removes persisted queue membership and position from one history record.</summary>
    private static void ClearQueueMarkers(ClipItem item)
    {
        item.QueuedAt = null;
        item.QueuePosition = null;
        item.IsQueued = false;
    }
}
