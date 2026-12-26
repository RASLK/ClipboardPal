using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ClipboardPal.Core.Services;

/// <summary>Keeps a small independent collection library in the active local profile.</summary>
public sealed class SavedSearchStore : ISavedSearchStore
{
    public const int MaxNameLength = 80;

    private const int MaxTextLength = 4096;
    private const int MaxSourceLength = 256;
    private const int MaxEntries = 64;
    private const int MaxFileLength = 512 * 1024;
    private const int Version = 1;
    private static readonly SemaphoreSlim FileGate = new(1, 1);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly string _path;

    /// <summary>Uses the active profile unless a caller supplies a file in an isolated profile.</summary>
    public SavedSearchStore(string? path = null) =>
        _path = Path.GetFullPath(path ?? Path.Combine(AppDataPaths.Root, "saved-searches.json"));

    /// <inheritdoc />
    public Task<SavedSearchResult> LoadAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => AccessAsync(null, cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<SavedSearchResult> SaveAsync(SavedSearchEntry entry, CancellationToken cancellationToken = default) =>
        Task.Run(() => AccessAsync(entries => AddEntry(entries, entry), cancellationToken), cancellationToken);

    /// <inheritdoc />
    public Task<SavedSearchResult> DeleteAsync(SavedSearchEntry entry, CancellationToken cancellationToken = default) =>
        Task.Run(() => AccessAsync(entries => entries.Remove(entry) ? SavedSearchStatus.Success : SavedSearchStatus.Conflict,
            cancellationToken), cancellationToken);

    /// <summary>Checks that a name fits in the editor and can serve as a unique library label.</summary>
    public static bool IsValidName(string? name) => !string.IsNullOrWhiteSpace(name) &&
        name.Length <= MaxNameLength && name == name.Trim() && !name.Any(char.IsControl);

    /// <summary>Checks whether a search has a supported space and bounded, nonempty conditions.</summary>
    public static bool CanSaveCriteria(SavedSearchCriteria? criteria) => criteria is { HasConditions: true } &&
        Enum.IsDefined(criteria.Space) && criteria.Text is { Length: <= MaxTextLength } &&
        (criteria.Source is null || criteria.Source is { Length: <= MaxSourceLength }) &&
        (!criteria.Type.HasValue || Enum.IsDefined(criteria.Type.Value));

    /// <summary>Validates data from disk or an explicit save before it can enter the library.</summary>
    private static bool IsValid(SavedSearchEntry? entry)
    {
        if (entry is null || !IsValidName(entry.Name) || !CanSaveCriteria(entry.Criteria))
        {
            return false;
        }
        try
        {
            StrictUtf8.GetByteCount(entry.Name);
            StrictUtf8.GetByteCount(entry.Criteria.Text);
            if (entry.Criteria.Source is { } source)
            {
                StrictUtf8.GetByteCount(source);
            }
            if (entry.Criteria.UseRegex && !string.IsNullOrWhiteSpace(entry.Criteria.Text))
            {
                _ = new Regex(entry.Criteria.Text, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
            }
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Checks available capacity and preserves any entry that already uses the chosen name.</summary>
    private static SavedSearchStatus AddEntry(List<SavedSearchEntry> entries, SavedSearchEntry entry)
    {
        if (!IsValid(entry))
        {
            return SavedSearchStatus.InvalidRule;
        }
        if (entries.Any(saved => string.Equals(saved.Name, entry.Name, StringComparison.OrdinalIgnoreCase)))
        {
            return SavedSearchStatus.DuplicateName;
        }
        if (entries.Count == MaxEntries)
        {
            return SavedSearchStatus.Full;
        }
        entries.Add(entry);
        return SavedSearchStatus.Success;
    }

    /// <summary>Reads and validates the whole library before a change can create a replacement.</summary>
    private async Task<SavedSearchResult> AccessAsync(Func<List<SavedSearchEntry>, SavedSearchStatus>? change,
        CancellationToken cancellationToken)
    {
        await FileGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var baseline = await ReadFileAsync(cancellationToken).ConfigureAwait(false);
            var entries = ReadEntries(baseline);
            if (entries is null || entries.Count > MaxEntries || entries.Any(entry => !IsValid(entry)) ||
                entries.Select(entry => entry.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Count)
            {
                return new SavedSearchResult(SavedSearchStatus.Unavailable, []);
            }
            cancellationToken.ThrowIfCancellationRequested();
            var status = change?.Invoke(entries) ?? SavedSearchStatus.Success;
            if (change is not null && status == SavedSearchStatus.Success)
            {
                status = await WriteFileAsync(entries, baseline, cancellationToken).ConfigureAwait(false);
            }
            return new SavedSearchResult(status, status == SavedSearchStatus.Success ? entries.AsReadOnly() : []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or DecoderFallbackException)
        {
            return new SavedSearchResult(SavedSearchStatus.Unavailable, []);
        }
        finally
        {
            FileGate.Release();
        }
    }

    /// <summary>Accepts a missing library or a supported UTF-8 document with an explicit version.</summary>
    private static List<SavedSearchEntry>? ReadEntries(byte[]? bytes)
    {
        if (bytes is null)
        {
            return [];
        }
        StrictUtf8.GetCharCount(bytes);
        var saved = JsonSerializer.Deserialize(bytes, SavedSearchJsonContext.Default.SavedSearchDocument);
        return saved?.Version == Version ? saved.Entries : null;
    }

    /// <summary>Reads a bounded plain file and distinguishes a missing library from an unreadable one.</summary>
    private async Task<byte[]?> ReadFileAsync(CancellationToken cancellationToken)
    {
        if (new FileInfo(_path).LinkTarget is not null)
        {
            throw new IOException("A collection library cannot be a symbolic link.");
        }
        FileStream stream;
        try
        {
            stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        await using (stream.ConfigureAwait(false))
        {
            if (stream.Length > MaxFileLength)
            {
                throw new IOException("The collection library exceeds its size limit.");
            }
            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            if (await stream.ReadAsync(new byte[1], cancellationToken).ConfigureAwait(false) != 0)
            {
                throw new IOException("The collection library changed during reading.");
            }
            return bytes;
        }
    }

    /// <summary>Flushes a private sibling file and compares the baseline again before replacing it.</summary>
    private async Task<SavedSearchStatus> WriteFileAsync(List<SavedSearchEntry> entries, byte[]? baseline,
        CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new SavedSearchDocument(Version, entries),
            SavedSearchJsonContext.Default.SavedSearchDocument);
        if (bytes.Length > MaxFileLength)
        {
            return SavedSearchStatus.Full;
        }

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = $"{_path}.{Guid.NewGuid():N}.tmp";
        var owned = false;
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous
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
                return SavedSearchStatus.Conflict;
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, _path, overwrite: baseline is not null);
            owned = false;
            return SavedSearchStatus.Success;
        }
        finally
        {
            if (owned)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}

/// <summary>Versions the independent collection file so future data is never rewritten by this build.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SavedSearchDocument(int Version, List<SavedSearchEntry> Entries);

[JsonSourceGenerationOptions(WriteIndented = true, AllowDuplicateProperties = false,
    RespectRequiredConstructorParameters = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(SavedSearchDocument))]
internal sealed partial class SavedSearchJsonContext : JsonSerializerContext;
