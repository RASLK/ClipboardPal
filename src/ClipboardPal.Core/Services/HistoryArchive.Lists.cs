namespace ClipboardPal.Core.Services;

public static partial class HistoryArchive
{
    /// <summary>Reads the optional list sidecar without following links or allocating beyond the list limit.</summary>
    private static async Task<byte[]?> ReadProfileClipListsAsync(string root, CancellationToken cancellationToken)
    {
        CheckPlainDirectory(root);
        var path = Path.Combine(root, ClipListStore.FileName);
        if (FindAttributes(path) is null)
        {
            return null;
        }

        await using var input = OpenFile(path, 2, ClipListStore.MaxFileLength);
        var bytes = new byte[(int)input.Length];
        await input.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        if (input.Length != bytes.Length)
        {
            throw new IOException("Saved clip lists changed while being read.");
        }
        return bytes;
    }

    /// <summary>Preserves list definitions and order while keeping only references to saved clips.</summary>
    private static (byte[]? Record, int OmittedMemberships) PrepareExportLists(byte[]? original,
        HistoryDocument history, bool hasPrimary, CancellationToken cancellationToken)
    {
        if (original is null)
        {
            return (null, 0);
        }
        var lists = ClipListStore.Decode(original);
        if (lists.Count == 0)
        {
            return (null, 0);
        }
        if (!hasPrimary && lists.Any(static list => list.ItemIds.Count != 0))
        {
            throw new IOException("The primary history is missing from a profile with saved list memberships.");
        }

        // The persisted history includes trashed clips and cards with unavailable pictures.
        // Picture validation still decides whether that full history can be exported.
        var savedIds = history.Items.Select(static item => item.Id).ToHashSet();
        var filtered = new ClipList[lists.Count];
        var omitted = 0;
        for (var index = 0; index < lists.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var list = lists[index];
            var retained = list.ItemIds.Where(savedIds.Contains).ToArray();
            filtered[index] = list with { ItemIds = retained };
            omitted += list.ItemIds.Count - retained.Length;
        }
        return (omitted == 0 ? original : ClipListStore.Encode(filtered), omitted);
    }

    /// <summary>Rejects list records with no definitions or memberships without a matching archived clip.</summary>
    private static void ValidateRestoredLists(byte[] record, HistoryDocument history, CancellationToken cancellationToken)
    {
        var lists = ClipListStore.Decode(record);
        if (lists.Count == 0)
        {
            throw new InvalidDataException("A version 2 history archive must contain at least one clip list.");
        }

        var savedIds = history.Items.Select(static item => item.Id).ToHashSet();
        foreach (var list in lists)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (list.ItemIds.Any(id => !savedIds.Contains(id)))
            {
                throw new InvalidDataException("The archive contains a list membership without a matching clip.");
            }
        }
    }
}
