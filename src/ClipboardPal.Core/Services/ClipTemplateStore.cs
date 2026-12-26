using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClipboardPal.Core.Services;

/// <summary>Contains the only user content written to the template library.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ClipTemplateEntry(string Name, string Body);

/// <summary>Identifies a template library operation outcome without exposing file or template contents.</summary>
public enum ClipTemplateStoreStatus
{
    Success,
    Unavailable,
    Conflict,
    DuplicateName,
    InvalidTemplate,
    Full
}

/// <summary>Returns the current library after a successful operation, or an actionable status.</summary>
public sealed record ClipTemplateStoreResult(ClipTemplateStoreStatus Status, IReadOnlyList<ClipTemplateEntry> Entries);

/// <summary>Reads or updates saved definitions and observes cancellation before publishing changes.</summary>
public interface IClipTemplateStore
{
    /// <summary>Reads the current definitions.</summary>
    ClipTemplateStoreResult Load(CancellationToken cancellationToken);

    /// <summary>Saves a definition, checking the original definition from the editor when updating.</summary>
    ClipTemplateStoreResult Save(ClipTemplateEntry draft, ClipTemplateEntry? original, CancellationToken cancellationToken);

    /// <summary>Removes the unchanged definition selected by the editor.</summary>
    ClipTemplateStoreResult Delete(ClipTemplateEntry original, CancellationToken cancellationToken);
}

/// <summary>Stores an independent library of reusable template definitions in the local profile.</summary>
public sealed class ClipTemplateStore : IClipTemplateStore
{
    public const int MaxNameLength = 80;

    private const int MaxEntries = 100;
    private const int MaxFileLength = 2 * 1024 * 1024;
    private static readonly SemaphoreSlim FileGate = new(1, 1);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly string _path;

    /// <summary>Uses the active profile unless a caller provides an isolated file.</summary>
    public ClipTemplateStore(string? path = null) => _path = Path.GetFullPath(path ?? Path.Combine(AppDataPaths.Root, "templates.json"));

    /// <summary>Reads definitions without creating or changing any profile file.</summary>
    public ClipTemplateStoreResult Load(CancellationToken cancellationToken = default) => Access(null, cancellationToken);

    /// <summary>Saves a valid draft, requiring an unchanged original when editing an existing template.</summary>
    public ClipTemplateStoreResult Save(ClipTemplateEntry draft, ClipTemplateEntry? original = null,
        CancellationToken cancellationToken = default) => Access(entries =>
    {
        var index = original is null ? -1 : entries.IndexOf(original);
        if (original is not null && index < 0)
        {
            return ClipTemplateStoreStatus.Conflict;
        }
        if (!IsValid(draft))
        {
            return ClipTemplateStoreStatus.InvalidTemplate;
        }
        try
        {
            StrictUtf8.GetByteCount(draft.Name);
            StrictUtf8.GetByteCount(draft.Body);
        }
        catch (EncoderFallbackException)
        {
            return ClipTemplateStoreStatus.InvalidTemplate;
        }
        if (entries.Where((_, position) => position != index)
            .Any(entry => string.Equals(entry.Name, draft.Name, StringComparison.OrdinalIgnoreCase)))
        {
            return ClipTemplateStoreStatus.DuplicateName;
        }
        if (index >= 0)
        {
            entries[index] = draft;
        }
        else if (entries.Count < MaxEntries)
        {
            entries.Add(draft);
        }
        else
        {
            return ClipTemplateStoreStatus.Full;
        }
        return ClipTemplateStoreStatus.Success;
    }, cancellationToken);

    /// <summary>Deletes the unchanged definition selected by the caller.</summary>
    public ClipTemplateStoreResult Delete(ClipTemplateEntry original, CancellationToken cancellationToken = default) =>
        Access(entries => entries.Remove(original) ? ClipTemplateStoreStatus.Success : ClipTemplateStoreStatus.Conflict, cancellationToken);

    /// <summary>Accepts a visible, already-trimmed label with no control characters.</summary>
    public static bool IsValidName(string? name) => !string.IsNullOrWhiteSpace(name) &&
        name.Length <= MaxNameLength && name == name.Trim() && !name.Any(char.IsControl);

    /// <summary>Validates an entire definition before accepting it from the editor or disk.</summary>
    private static bool IsValid(ClipTemplateEntry? entry) => entry is not null && IsValidName(entry.Name) &&
        ClipTemplate.Parse(entry.Body, out _) == ClipTemplateIssue.None;

    /// <summary>Serializes access across windows and leaves unknown or unreadable files untouched.</summary>
    private ClipTemplateStoreResult Access(Func<List<ClipTemplateEntry>, ClipTemplateStoreStatus>? change, CancellationToken cancellationToken)
    {
        FileGate.Wait(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var baseline = ReadFile();
            cancellationToken.ThrowIfCancellationRequested();
            var entries = ReadEntries(baseline);
            if (entries is null || entries.Count > MaxEntries || entries.Any(entry => !IsValid(entry)) ||
                entries.Select(entry => entry.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Count)
            {
                return new ClipTemplateStoreResult(ClipTemplateStoreStatus.Unavailable, []);
            }
            var status = change?.Invoke(entries) ?? ClipTemplateStoreStatus.Success;
            if (change is not null && status == ClipTemplateStoreStatus.Success)
            {
                status = WriteFile(entries, baseline, cancellationToken);
            }
            return new ClipTemplateStoreResult(status, status == ClipTemplateStoreStatus.Success ? entries.AsReadOnly() : []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            return new ClipTemplateStoreResult(ClipTemplateStoreStatus.Unavailable, []);
        }
        finally
        {
            FileGate.Release();
        }
    }

    /// <summary>Rejects malformed UTF-8 before JSON decoding can replace or hide invalid characters.</summary>
    private static List<ClipTemplateEntry>? ReadEntries(byte[]? bytes)
    {
        if (bytes is null)
        {
            return [];
        }
        try
        {
            StrictUtf8.GetCharCount(bytes);
            return JsonSerializer.Deserialize(bytes, ClipTemplateJsonContext.Default.Templates);
        }
        catch (Exception ex) when (ex is DecoderFallbackException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Distinguishes a missing library from an unreadable or oversized one.</summary>
    private byte[]? ReadFile()
    {
        FileStream stream;
        try
        {
            stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        using (stream)
        {
            if (stream.Length > MaxFileLength)
            {
                throw new InvalidDataException();
            }
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1)
            {
                throw new InvalidDataException();
            }
            return bytes;
        }
    }

    /// <summary>Flushes a private sibling file and replaces the library only if the loaded bytes still match.</summary>
    private ClipTemplateStoreStatus WriteFile(List<ClipTemplateEntry> entries, byte[]? baseline, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(entries, ClipTemplateJsonContext.Default.Templates);
        if (bytes.Length > MaxFileLength)
        {
            return ClipTemplateStoreStatus.Full;
        }

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = $"{_path}.{Guid.NewGuid():N}.tmp";
        var owned = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            using (var stream = new FileStream(temporary, options))
            {
                owned = true;
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var current = ReadFile();
            if ((baseline is null) != (current is null) || !baseline.AsSpan().SequenceEqual(current))
            {
                return ClipTemplateStoreStatus.Conflict;
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, _path, overwrite: baseline is not null);
            owned = false;
            return ClipTemplateStoreStatus.Success;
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

[JsonSourceGenerationOptions(WriteIndented = true, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(List<ClipTemplateEntry>), TypeInfoPropertyName = "Templates")]
internal sealed partial class ClipTemplateJsonContext : JsonSerializerContext;
