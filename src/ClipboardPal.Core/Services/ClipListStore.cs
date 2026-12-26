namespace ClipboardPal.Core.Services;

/// <summary>Stores manually managed lists in one versioned file beside the history.</summary>
public sealed partial class ClipListStore : IClipListStore
{
    /// <summary>The longest list name in UTF-16 code units.</summary>
    public const int MaxNameLength = 80;

    /// <summary>The profile file that holds the list definitions.</summary>
    public const string FileName = "clip-lists.json";

    private static readonly SemaphoreSlim FileGate = new(1, 1);
    private readonly string _path;

    /// <summary>Uses the active profile unless a caller supplies a file in an isolated profile.</summary>
    public ClipListStore(string? path = null) =>
        _path = Path.GetFullPath(path ?? Path.Combine(AppDataPaths.Root, FileName));

    /// <inheritdoc />
    public Task<ClipListResult> LoadAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => AccessAsync(null, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<ClipListResult> SaveAsync(ClipList? expected, ClipList replacement, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<ClipListResult>(cancellationToken);
        }
        var original = Capture(expected);
        var draft = Capture(replacement);
        return Task.Run(() => AccessAsync(lists => SaveList(lists, original, draft), cancellationToken), cancellationToken);
    }

    /// <inheritdoc />
    public Task<ClipListResult> DeleteAsync(ClipList expected, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<ClipListResult>(cancellationToken);
        }
        var original = Capture(expected);
        return Task.Run(() => AccessAsync(lists => DeleteList(lists, original), cancellationToken), cancellationToken);
    }

    /// <summary>Detaches the bounded identifier sequence before the operation leaves the caller's thread.</summary>
    private static ClipList? Capture(ClipList? list) =>
        list is { ItemIds: { Count: <= MaxItemReferences } ids }
            ? list with { ItemIds = Array.AsReadOnly(ids.ToArray()) }
            : list;

    /// <summary>Identifies the same saved revision by its values and ordered membership.</summary>
    private static bool SameContent(ClipList current, ClipList expected) =>
        current.Id == expected.Id && current.Name == expected.Name && current.Kind == expected.Kind &&
        current.ItemIds.SequenceEqual(expected.ItemIds);

    /// <summary>Applies an explicit creation or edit if the previous definition still matches.</summary>
    private static ClipListStatus SaveList(List<ClipList> lists, ClipList? expected, ClipList? replacement)
    {
        if (replacement is null || (expected is not null && (expected.Id != replacement.Id || expected.ItemIds is null)))
        {
            return ClipListStatus.Invalid;
        }

        var index = lists.FindIndex(list => list.Id == replacement.Id);
        if (expected is null)
        {
            if (index >= 0)
            {
                return ClipListStatus.Conflict;
            }
            lists.Add(replacement);
        }
        else
        {
            if (index < 0 || !SameContent(lists[index], expected))
            {
                return ClipListStatus.Conflict;
            }
            lists[index] = replacement;
        }
        return ClipListStatus.Success;
    }

    /// <summary>Removes the selected definition if all its saved values still match.</summary>
    private static ClipListStatus DeleteList(List<ClipList> lists, ClipList? expected)
    {
        if (expected?.ItemIds is null || expected.Id == Guid.Empty)
        {
            return ClipListStatus.Invalid;
        }
        var index = lists.FindIndex(list => SameContent(list, expected));
        if (index < 0)
        {
            return ClipListStatus.Conflict;
        }
        lists.RemoveAt(index);
        return ClipListStatus.Success;
    }

    /// <summary>Reads a validated snapshot and serializes changes within the process that owns the profile.</summary>
    private async Task<ClipListResult> AccessAsync(Func<List<ClipList>, ClipListStatus>? change,
        CancellationToken cancellationToken)
    {
        await FileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var baseline = await ReadFileAsync(cancellationToken).ConfigureAwait(false);
            List<ClipList> lists = baseline is null ? [] : Decode(baseline).ToList();
            cancellationToken.ThrowIfCancellationRequested();
            var status = change?.Invoke(lists) ?? ClipListStatus.Success;
            if (change is not null && status == ClipListStatus.Success)
            {
                status = ValidateLibrary(lists);
                if (status == ClipListStatus.Success)
                {
                    status = await WriteFileAsync(lists, baseline, cancellationToken).ConfigureAwait(false);
                }
            }
            return new ClipListResult(status, status == ClipListStatus.Success ? lists.AsReadOnly() : []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new ClipListResult(ClipListStatus.Unavailable, []);
        }
        finally
        {
            FileGate.Release();
        }
    }

    /// <summary>Reads a bounded plain file and distinguishes a missing library from an unreadable one.</summary>
    private async Task<byte[]?> ReadFileAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RejectLink();
        FileStream stream;
        try
        {
            stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            RejectLink();
            return null;
        }
        await using (stream.ConfigureAwait(false))
        {
            var length = stream.Length;
            if (length > MaxFileLength)
            {
                throw new InvalidDataException("The list file exceeds its size limit.");
            }
            var bytes = new byte[(int)length];
            await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            if (await stream.ReadAsync(new byte[1], cancellationToken).ConfigureAwait(false) != 0)
            {
                throw new IOException("The list file changed during reading.");
            }
            RejectLink();
            return bytes;
        }
    }

    /// <summary>Rejects a redirected list file, including a symbolic link to a missing target.</summary>
    private void RejectLink()
    {
        var file = new FileInfo(_path);
        if (file.LinkTarget is not null || (file.Exists && (file.Attributes & FileAttributes.ReparsePoint) != 0))
        {
            throw new IOException("The list file cannot be a symbolic link.");
        }
    }

    /// <summary>Flushes a private sibling file before rechecking the baseline and atomically publishing the change.</summary>
    private async Task<ClipListStatus> WriteFileAsync(IReadOnlyList<ClipList> lists, byte[]? baseline,
        CancellationToken cancellationToken)
    {
        var bytes = Serialize(lists);
        if (bytes.Length > MaxFileLength)
        {
            return ClipListStatus.Full;
        }

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = $"{_path}.{Guid.NewGuid():N}.tmp";
        var owned = false;
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Options = FileOptions.Asynchronous
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            await using (var stream = new FileStream(temporary, options))
            {
                owned = true;
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            var current = await ReadFileAsync(cancellationToken).ConfigureAwait(false);
            if ((baseline is null) != (current is null) || !baseline.AsSpan().SequenceEqual(current))
            {
                return ClipListStatus.Conflict;
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, _path, overwrite: baseline is not null);
            owned = false;
            return ClipListStatus.Success;
        }
        finally
        {
            if (owned)
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
    }
}
