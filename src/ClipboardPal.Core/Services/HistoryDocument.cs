using System.Buffers;
using System.Text.Json;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.Services;

/// <summary>
/// Identifies a history document whose format this version cannot safely load
/// </summary>
/// <param name="message">The unsupported structure, schema version, or clip type</param>
internal sealed class UnsupportedHistoryFormatException(string message) : IOException(message);

internal sealed class HistoryDocument
{
    /// <summary>
    /// Holds an unmodeled JSON property so a subsequent write can preserve it
    /// </summary>
    /// <param name="Name">The field name as it appeared in the input</param>
    /// <param name="Value">The field's JSON value, independent of the parsed document's lifetime</param>
    private readonly record struct ExtraField(string Name, JsonElement Value)
    {
        /// <summary>
        /// Emits the preserved name and value inside the object the caller is writing
        /// </summary>
        /// <param name="writer">The writer positioned at the containing JSON object</param>
        public void WriteTo(Utf8JsonWriter writer)
        {
            writer.WritePropertyName(Name);
            Value.WriteTo(writer);
        }
    }

    private const int LatestEnvelopeVersion = 3;
    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };
    private static readonly StringComparer PropertyNames = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> ItemPropertyNames = AppJson.HistoryItemType.Properties
        .Where(static property => property.Get is not null)
        .Select(static property => property.Name)
        .ToHashSet(PropertyNames);

    private readonly Dictionary<Guid, List<ExtraField>> _extraItemFields = [];
    private List<ExtraField>? _envelopeFields;
    private string _itemsProperty = "items";

    public List<ClipItem> Items { get; } = [];

    /// <summary>
    /// Reads a transcoded legacy history document, keeping unknown properties for round-tripping
    /// </summary>
    /// <param name="json">The stored history document</param>
    /// <returns>The loaded clips and the additional fields needed to rewrite their original structure</returns>
    public static HistoryDocument Parse(string json)
    {
        using var document = JsonDocument.Parse(json, ReadOptions);
        return ReadRoot(document.RootElement);
    }

    /// <summary>Reads validated UTF-8 bytes directly and retains only copied extension fields.</summary>
    public static HistoryDocument Parse(ReadOnlyMemory<byte> utf8Json)
    {
        using var document = JsonDocument.Parse(utf8Json, ReadOptions);
        return ReadRoot(document.RootElement);
    }

    /// <summary>Reads an item array or a supported envelope and checks the clip types and identities.</summary>
    private static HistoryDocument ReadRoot(JsonElement root)
    {
        var history = new HistoryDocument();
        var isEnvelope = root.ValueKind == JsonValueKind.Object;
        if (isEnvelope)
            root = history.ReadEnvelope(root);
        if (root.ValueKind != JsonValueKind.Array)
        {
            if (isEnvelope && root.ValueKind != JsonValueKind.Undefined)
                throw new JsonException("History items must be an array.");
            throw new UnsupportedHistoryFormatException("The history document has an unsupported structure.");
        }

        var ids = new HashSet<Guid>();
        foreach (var element in root.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.Object)
                throw new JsonException("History contains an invalid clip.");
            List<ExtraField>? extra = null;
            foreach (var property in element.EnumerateObject())
            {
                var name = property.Name;
                if (PropertyNames.Equals(name, nameof(ClipItem.Type)) && !IsKnownClipType(property.Value))
                {
                    throw new UnsupportedHistoryFormatException("History contains an unsupported clip type.");
                }
                if (!ItemPropertyNames.Contains(name))
                {
                    (extra ??= []).Add(new ExtraField(name, property.Value.Clone()));
                }
            }
            var item = element.Deserialize(AppJson.HistoryItemType) ?? throw new JsonException("History contains an invalid clip.");
            if (!ids.Add(item.Id))
                throw new JsonException("History contains duplicate clip IDs.");
            history.Items.Add(item);
            if (extra is not null)
                history._extraItemFields.Add(item.Id, extra);
        }

        return history;
    }

    /// <summary>
    /// Validates envelope fields and preserves their names and values outside the editable item array
    /// </summary>
    /// <param name="root">The JSON object wrapping the history items</param>
    /// <returns>The items element, or an undefined element if the envelope does not contain one</returns>
    private JsonElement ReadEnvelope(JsonElement root)
    {
        var items = default(JsonElement);
        var fields = new List<ExtraField>();
        var names = new HashSet<string>(PropertyNames);
        foreach (var property in root.EnumerateObject())
        {
            if (!names.Add(property.Name))
                throw new JsonException("History envelope contains a duplicate field.");
            if (PropertyNames.Equals(property.Name, "items"))
            {
                _itemsProperty = property.Name;
                items = property.Value;
                continue;
            }
            if (PropertyNames.Equals(property.Name, "schemaVersion") &&
                (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out var version) ||
                 version is < 1 or > LatestEnvelopeVersion))
            {
                throw new UnsupportedHistoryFormatException("History schema version is unsupported.");
            }
            fields.Add(new ExtraField(property.Name, property.Value.Clone()));
        }
        _envelopeFields = fields;
        return items;
    }

    /// <summary>
    /// Recognizes the supported numeric and string representations of the clip type
    /// </summary>
    /// <param name="value">The type field as stored in the history file</param>
    /// <returns>True if the value resolves to a defined clip type</returns>
    private static bool IsKnownClipType(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => value.TryGetInt32(out var number) && Enum.IsDefined((ClipItemType)number),
        JsonValueKind.String => Enum.TryParse<ClipItemType>(value.GetString(), ignoreCase: true, out var type) &&
                                Enum.IsDefined(type),
        _ => false
    };

    /// <summary>Writes a captured snapshot in the loaded document shape and merges preserved item fields by ID.</summary>
    /// <param name="stream">The destination stream to receive the history JSON</param>
    /// <param name="items">The current history snapshot to serialize</param>
    /// <param name="cancellationToken">Cancellation checked between items and when flushing the JSON</param>
    public async Task WriteAsync(Stream stream, IEnumerable<ClipPersistenceSnapshot> items, CancellationToken cancellationToken)
    {
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        await WriteDocumentAsync(writer, items, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes through an archive's bounded buffer and optionally rebases each picture as it is written.</summary>
    public async Task WriteAsync(IBufferWriter<byte> destination, IEnumerable<ClipPersistenceSnapshot> items,
        CancellationToken cancellationToken, Func<string, string>? rebaseImage = null)
    {
        using var writer = new Utf8JsonWriter(destination, new JsonWriterOptions { Indented = true });
        await WriteDocumentAsync(writer, items, cancellationToken, rebaseImage).ConfigureAwait(false);
    }

    /// <summary>Serializes the history shape, snapshots and extension fields with the selected writer.</summary>
    private async Task WriteDocumentAsync(Utf8JsonWriter writer, IEnumerable<ClipPersistenceSnapshot> items,
        CancellationToken cancellationToken, Func<string, string>? rebaseImage = null)
    {
        if (_envelopeFields is not null)
        {
            writer.WriteStartObject();
            foreach (var field in _envelopeFields)
                field.WriteTo(writer);
            writer.WritePropertyName(_itemsProperty);
        }

        writer.WriteStartArray();
        var buffer = new ClipItem();
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Both serialization calls finish before the buffer is populated with the next card.
            item.PopulateWriterBuffer(buffer);
            if (rebaseImage is not null && buffer.ImagePath is { } imagePath)
            {
                buffer.ImagePath = rebaseImage(imagePath);
            }
            if (!_extraItemFields.TryGetValue(item.Id, out var extra))
            {
                JsonSerializer.Serialize(writer, buffer, AppJson.HistoryItemType);
                continue;
            }

            writer.WriteStartObject();
            foreach (var field in JsonSerializer.SerializeToElement(buffer, AppJson.HistoryItemType).EnumerateObject())
                field.WriteTo(writer);
            foreach (var field in extra)
                field.WriteTo(writer);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        if (_envelopeFields is not null)
            writer.WriteEndObject();
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Drops preserved fields for clip IDs that no longer belong to history
    /// </summary>
    /// <param name="snapshot">The saved set of clips whose extra fields should remain available</param>
    public void DiscardRemovedItemFields(IEnumerable<ClipPersistenceSnapshot> snapshot)
    {
        if (_extraItemFields.Count == 0)
            return;
        var ids = snapshot.Select(static item => item.Id).ToHashSet();
        foreach (var removed in _extraItemFields.Keys.Where(id => !ids.Contains(id)).ToArray())
            _extraItemFields.Remove(removed);
    }
}
