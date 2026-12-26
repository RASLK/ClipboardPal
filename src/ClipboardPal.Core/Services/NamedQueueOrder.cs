using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.Services;

/// <summary>Resolves and reorders the stored references of a named queue.</summary>
internal static class NamedQueueOrder
{
    /// <summary>Returns the live history cards in queue order, omitting unresolved or ambiguous references.</summary>
    internal static IReadOnlyList<ClipItem> Project(ClipList queue, IReadOnlyList<ClipItem> history)
    {
        if (queue.ItemIds.Count == 0 || history.Count == 0)
        {
            return [];
        }

        var byId = new Dictionary<Guid, ClipItem?>(history.Count);
        foreach (var item in history)
        {
            // A duplicate ID cannot identify a card, even when only one copy is live.
            if (!byId.TryAdd(item.Id, item))
            {
                byId[item.Id] = null;
            }
        }

        var projected = new List<ClipItem>();
        foreach (var id in queue.ItemIds)
        {
            if (id != Guid.Empty && byId.Remove(id, out var item) && item is { IsInTrash: false })
            {
                projected.Add(item);
            }
        }
        return projected;
    }

    /// <summary>Returns a reordered definition using the existing visible slots, or null for a stale or ineffective move.</summary>
    internal static ClipList? Move(ClipList queue, IReadOnlyList<ClipItem> visibleItems, int sourceIndex, int destinationIndex)
    {
        if (sourceIndex < 0 || sourceIndex >= visibleItems.Count || destinationIndex < 0 ||
            destinationIndex >= visibleItems.Count || sourceIndex == destinationIndex ||
            visibleItems.Count > queue.ItemIds.Count)
        {
            return null;
        }

        var visibleIndices = new Dictionary<Guid, int>(visibleItems.Count);
        for (var index = 0; index < visibleItems.Count; index++)
        {
            var item = visibleItems[index];
            if (item.IsInTrash || item.Id == Guid.Empty || !visibleIndices.TryAdd(item.Id, index))
            {
                return null;
            }
        }

        var slots = new int[visibleItems.Count];
        var next = 0;
        for (var slot = 0; slot < queue.ItemIds.Count; slot++)
        {
            if (!visibleIndices.TryGetValue(queue.ItemIds[slot], out var index))
            {
                continue;
            }
            if (index != next)
            {
                return null;
            }
            slots[next++] = slot;
        }
        if (next != visibleItems.Count)
        {
            return null;
        }

        var reordered = queue.ItemIds.ToArray();
        var moved = reordered[slots[sourceIndex]];
        var step = sourceIndex < destinationIndex ? 1 : -1;
        for (var index = sourceIndex; index != destinationIndex; index += step)
        {
            reordered[slots[index]] = reordered[slots[index + step]];
        }
        reordered[slots[destinationIndex]] = moved;
        return queue with { ItemIds = Array.AsReadOnly(reordered) };
    }
}
