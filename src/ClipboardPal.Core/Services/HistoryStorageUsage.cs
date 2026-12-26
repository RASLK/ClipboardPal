namespace ClipboardPal.Core.Services;

/// <summary>Logical file sizes for one measurement. Null marks a category that could not be measured.</summary>
public sealed record HistoryStorageUsage(long? HistoryBytes, long? ImageBytes, long? RecoveryBytes, long? ArchiveBytes)
{
    private const FileAttributes MissingAttributes = (FileAttributes)(-1);
    private const FileAttributes NonRegularFile = FileAttributes.Directory | FileAttributes.ReparsePoint;
    private static readonly SemaphoreSlim MeasurementGate = new(1, 1);
    private static readonly EnumerationOptions ProfileEntries = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        MatchCasing = MatchCasing.CaseSensitive
    };

    /// <summary>Measures the current profile on a worker using file metadata only.</summary>
    public static async Task<HistoryStorageUsage> MeasureAsync(string profileRoot, CancellationToken cancellationToken = default)
    {
        // Keep a stalled filesystem call in the same slot even if its settings window has been closed.
        await MeasurementGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Measure(profileRoot, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            MeasurementGate.Release();
        }
    }

    /// <summary>Measures the primary history and the known, immediate profile locations.</summary>
    private static HistoryStorageUsage Measure(string profileRoot, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // A trailing separator can make the OS resolve a directory link before reporting its attributes.
        profileRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileRoot));
        try
        {
            if (!IsPlainDirectoryPresent(profileRoot))
            {
                return new HistoryStorageUsage(null, null, null, null);
            }
        }
        catch (Exception error) when (IsMetadataFailure(error))
        {
            return new HistoryStorageUsage(null, null, null, null);
        }

        var images = Path.Combine(profileRoot, Path.GetFileName(AppDataPaths.ImagesDirectory));
        var backups = Path.Combine(profileRoot, Path.GetFileName(AppDataPaths.BackupsDirectory));
        return new HistoryStorageUsage(
            MeasureFile(profileRoot, Path.GetFileName(AppDataPaths.HistoryFile), cancellationToken),
            MeasureFiles(images, "*.png", cancellationToken),
            MeasureRecovery(backups, cancellationToken),
            MeasureFiles(backups, "history-*.json", cancellationToken, IsHistoryArchive));
    }

    /// <summary>Include an interrupted clear even though its copy is ineligible for automatic recovery.</summary>
    private static long? MeasureRecovery(string backups, CancellationToken cancellationToken)
    {
        var current = MeasureFile(backups, Path.GetFileName(AppDataPaths.HistoryRecoveryFile), cancellationToken);
        var pending = MeasureFile(backups, Path.GetFileName(AppDataPaths.PendingHistoryClearFile), cancellationToken);
        if (current is null || pending is null || long.MaxValue - current.Value < pending.Value)
        {
            return null;
        }
        return current.Value + pending.Value;
    }

    /// <summary>Looks up a fixed file name with the profile volume's casing rules and measures its metadata.</summary>
    private static long? MeasureFile(string directory, string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (!IsPlainDirectoryPresent(directory))
            {
                return 0;
            }

            // Direct lookup uses the same path resolution as HistoryStore. FileInfo caches the attributes and length together.
            var file = new FileInfo(Path.Combine(directory, name));
            var attributes = file.Attributes;
            if (attributes == MissingAttributes)
            {
                return 0;
            }

            return (attributes & NonRegularFile) == 0 ? file.Length : null;
        }
        catch (Exception error) when (IsMetadataFailure(error))
        {
            return null;
        }
    }

    /// <summary>Sums direct file entries, leaving an incomplete category unknown.</summary>
    private static long? MeasureFiles(string directory, string pattern, CancellationToken cancellationToken,
        Predicate<string>? include = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (!IsPlainDirectoryPresent(directory))
            {
                return 0;
            }

            long bytes = 0;
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos(pattern, ProfileEntries))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (include?.Invoke(entry.Name) == false)
                {
                    continue;
                }

                // Use the enumerated entry's metadata. A link is never a measured file or directory.
                var attributes = entry.Attributes;
                if (entry is not FileInfo file || (attributes & NonRegularFile) != 0)
                {
                    return null;
                }

                bytes = checked(bytes + file.Length);
            }
            cancellationToken.ThrowIfCancellationRequested();
            return bytes;
        }
        catch (Exception error) when (IsMetadataFailure(error))
        {
            return null;
        }
    }

    /// <summary>Distinguishes an absent directory from a linked, inaccessible or incompatible entry.</summary>
    private static bool IsPlainDirectoryPresent(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & NonRegularFile) != FileAttributes.Directory)
            {
                throw new IOException("A profile directory is not a plain directory.");
            }
            return true;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary>Recognizes damaged-history archives and backups created by older versions.</summary>
    private static bool IsHistoryArchive(string name) =>
        name.StartsWith("history-damaged-", StringComparison.Ordinal) ||
        name.StartsWith("history-corrupt-", StringComparison.Ordinal);

    /// <summary>Recognizes incomplete measurements while allowing cancellation to reach the caller.</summary>
    private static bool IsMetadataFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or OverflowException;
}
