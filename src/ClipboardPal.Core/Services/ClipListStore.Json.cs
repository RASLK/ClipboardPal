using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClipboardPal.Core.Services;

public sealed partial class ClipListStore
{
    /// <summary>The maximum encoded size shared with the archive reader.</summary>
    internal const int MaxFileLength = 8 * 1024 * 1024;

    private const int Version = 1;
    private const int MaxLists = 128;
    private const int MaxItemReferences = 200_000;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Accepts a nonblank, already-trimmed label that can round-trip through UTF-8.</summary>
    public static bool IsValidName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength || name != name.Trim() || name.Any(char.IsControl))
        {
            return false;
        }
        try
        {
            StrictUtf8.GetByteCount(name);
            return true;
        }
        catch (EncoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>Decodes a complete list file and rejects any unsupported or invalid data.</summary>
    internal static IReadOnlyList<ClipList> Decode(ReadOnlyMemory<byte> data)
    {
        if (data.Length > MaxFileLength)
        {
            throw new InvalidDataException("The list file exceeds its size limit.");
        }
        try
        {
            StrictUtf8.GetCharCount(data.Span);
            var document = JsonSerializer.Deserialize(data.Span, ClipListJsonContext.Default.ClipListDocument);
            if (document is not { Version: Version, Lists: not null } || document.Lists.Count > MaxLists)
            {
                throw new InvalidDataException("The list document is unsupported or invalid.");
            }

            var lists = new List<ClipList>(document.Lists.Count);
            var references = 0;
            foreach (var entry in document.Lists)
            {
                if (entry?.ItemIds is null || entry.ItemIds.Count > MaxItemReferences - references)
                {
                    throw new InvalidDataException("The list membership is unsupported or invalid.");
                }
                var kind = entry.Kind switch
                {
                    nameof(ClipListKind.Collection) => ClipListKind.Collection,
                    nameof(ClipListKind.Queue) => ClipListKind.Queue,
                    _ => throw new InvalidDataException("The list kind is unsupported.")
                };
                references += entry.ItemIds.Count;
                lists.Add(new ClipList(entry.Id, entry.Name, kind, Array.AsReadOnly(entry.ItemIds.ToArray())));
            }
            if (ValidateLibrary(lists) != ClipListStatus.Success)
            {
                throw new InvalidDataException("The list document contains invalid definitions.");
            }
            return lists.AsReadOnly();
        }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or InvalidOperationException)
        {
            throw new InvalidDataException("The list document cannot be decoded.");
        }
    }

    /// <summary>Encodes a complete validated list file for transfer without using the local profile.</summary>
    internal static byte[] Encode(IReadOnlyList<ClipList> lists)
    {
        if (ValidateLibrary(lists) != ClipListStatus.Success)
        {
            throw new InvalidDataException("The list document contains invalid definitions.");
        }
        var bytes = Serialize(lists);
        if (bytes.Length > MaxFileLength)
        {
            throw new InvalidDataException("The list file exceeds its size limit.");
        }
        return bytes;
    }

    /// <summary>Serializes lists that have already passed validation.</summary>
    private static byte[] Serialize(IReadOnlyList<ClipList> lists)
    {
        var entries = lists.Select(list => new ClipListJsonItem(list.Id, list.Name, list.Kind.ToString(), list.ItemIds)).ToArray();
        return JsonSerializer.SerializeToUtf8Bytes(new ClipListDocument(Version, entries), ClipListJsonContext.Default.ClipListDocument);
    }

    /// <summary>Checks identities, unique names and library capacity across all list kinds.</summary>
    private static ClipListStatus ValidateLibrary(IReadOnlyList<ClipList>? lists)
    {
        if (lists is null)
        {
            return ClipListStatus.Invalid;
        }
        if (lists.Count > MaxLists)
        {
            return ClipListStatus.Full;
        }
        var ids = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var references = 0;
        foreach (var list in lists)
        {
            var status = ValidateList(list);
            if (status != ClipListStatus.Success)
            {
                return status;
            }
            if (!ids.Add(list.Id))
            {
                return ClipListStatus.Invalid;
            }
            if (!names.Add(list.Name))
            {
                return ClipListStatus.DuplicateName;
            }
            references += list.ItemIds.Count;
            if (references > MaxItemReferences)
            {
                return ClipListStatus.Full;
            }
        }
        return ClipListStatus.Success;
    }

    /// <summary>Checks a list and rejects duplicate or empty item identifiers within it.</summary>
    private static ClipListStatus ValidateList(ClipList? list)
    {
        if (list is null || list.Id == Guid.Empty || !IsValidName(list.Name) || !Enum.IsDefined(list.Kind) || list.ItemIds is null)
        {
            return ClipListStatus.Invalid;
        }
        if (list.ItemIds.Count > MaxItemReferences)
        {
            return ClipListStatus.Full;
        }
        var ids = new HashSet<Guid>();
        foreach (var itemId in list.ItemIds)
        {
            if (itemId == Guid.Empty || !ids.Add(itemId))
            {
                return ClipListStatus.Invalid;
            }
        }
        return ClipListStatus.Success;
    }
}

/// <summary>Versions the complete file independently of the history schema.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ClipListDocument(int Version, IReadOnlyList<ClipListJsonItem> Lists);

/// <summary>Uses fixed string tokens for list kinds on disk.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record ClipListJsonItem(Guid Id, string Name, string Kind, IReadOnlyList<Guid> ItemIds);

[JsonSourceGenerationOptions(AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(ClipListDocument))]
internal sealed partial class ClipListJsonContext : JsonSerializerContext;
