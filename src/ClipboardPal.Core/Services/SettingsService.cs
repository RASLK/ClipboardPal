using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.Services;

public sealed class SettingsService : IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);
    private static readonly Encoding[] PreambleEncodings =
    [
        new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true),
        new UTF32Encoding(bigEndian: true, byteOrderMark: true, throwOnInvalidCharacters: true),
        new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true),
        Utf8
    ];
    private static readonly JsonDocumentOptions ProfileJson = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly string _path;
    private readonly Task _saves;
    private readonly JsonElement? _originalFields;
    private byte[]? _knownContents;
    private int _disposed;
    private int _saveRequested;

    public AppSettings Settings { get; }
    public bool IsReadOnly { get; }

    /// <summary>Loads one settings instance and coalesces changes until this service is disposed.</summary>
    public SettingsService() : this(AppDataPaths.SettingsFile)
    {
    }

    /// <summary>Loads the selected profile path and starts saving only when its initial state is readable.</summary>
    /// <param name="path">Settings file path for the selected profile</param>
    internal SettingsService(string path)
    {
        _path = path;
        try
        {
            _knownContents = ReadFile(_path);
            if (_knownContents is null)
            {
                Settings = new AppSettings();
            }
            else
            {
                Settings = LoadAndMigrate(_knownContents, out var fields);
                _originalFields = fields;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or DecoderFallbackException)
        {
            Settings = AppSettings.CreateReadOnlyFallback();
            IsReadOnly = true;
            _saves = Task.CompletedTask;
            return;
        }

        Settings.PropertyChanged += ScheduleSave;
        _saves = DebounceLoopAsync(_cts.Token);
    }

    /// <summary>Reads an ordinary settings file and returns null only for an absent path.</summary>
    /// <param name="path">Path of the settings file to read</param>
    /// <returns>File contents, or null when the file or its parent is absent</returns>
    private static byte[]? ReadFile(string path)
    {
        try
        {
            if (new FileInfo(path).LinkTarget is not null)
            {
                throw new IOException("Settings are in a linked file.");
            }
            return File.ReadAllBytes(path);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Decodes the BOM encodings supported by older readers without substituting invalid bytes.</summary>
    /// <param name="contents">Serialized settings bytes, with an optional supported encoding preamble</param>
    /// <returns>Decoded JSON text with the preamble removed when present</returns>
    private static string Decode(ReadOnlySpan<byte> contents)
    {
        foreach (var encoding in PreambleEncodings)
        {
            if (contents.StartsWith(encoding.Preamble))
            {
                return encoding.GetString(contents[encoding.Preamble.Length..]);
            }
        }
        return Utf8.GetString(contents);
    }

    /// <summary>Validates the profile and migrates legacy preferences before enabling any automation.</summary>
    /// <param name="contents">Original serialized settings bytes</param>
    /// <param name="original">Detached clone of the input JSON object for preserving unknown fields during saves</param>
    /// <returns>Validated preferences migrated to the current settings schema</returns>
    private static AppSettings LoadAndMigrate(byte[] contents, out JsonElement original)
    {
        using var document = JsonDocument.Parse(Decode(contents), ProfileJson);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Settings must be an object.");
        }
        try
        {
            ReadJsonText(root);
        }
        catch (InvalidOperationException failure)
        {
            throw new JsonException("Settings contain invalid Unicode.", failure);
        }
        CheckUniqueFields(root, AppJson.SettingsType);
        if (!AppJson.SettingsType.Properties.Any(property =>
                property.Get is not null && property.Set is not null && FindField(root, property.Name) is not null))
        {
            throw new JsonException("Settings contain no recognized preferences.");
        }

        var from = ReadSchemaVersion(FindField(root, nameof(AppSettings.SchemaVersion))?.Value);
        var language = FindField(root, nameof(AppSettings.Language));
        AppSettings? settings;
        if (from < 3 && language is { Value.ValueKind: JsonValueKind.String } legacy &&
            string.Equals(legacy.Value.GetString(), "System", StringComparison.OrdinalIgnoreCase))
        {
            // The current enum cannot deserialize the old choice, so rewrite that token before deserializing.
            var migrated = JsonNode.Parse(root.GetRawText(), documentOptions: ProfileJson)!.AsObject();
            migrated[legacy.Name] = nameof(UiLanguage.English);
            settings = migrated.Deserialize(AppJson.SettingsType);
        }
        else
        {
            settings = root.Deserialize(AppJson.SettingsType);
        }
        if (settings is null)
        {
            throw new JsonException("Settings could not be deserialized.");
        }

        ValidateSettings(settings);
        settings.ScreenshotQuality = Math.Clamp(settings.ScreenshotQuality, 1, 100);
        settings.RecordingSeconds = Math.Clamp(settings.RecordingSeconds, 2, 30);
        settings.ScreenshotFolder ??= string.Empty;
        settings.SchemaVersion = AppDataPaths.CurrentSchemaVersion;
        original = root.Clone();
        return settings;
    }

    /// <summary>Uses the case-insensitive property matching applied by the generated settings converter.</summary>
    /// <param name="root">JSON object containing the candidate properties</param>
    /// <param name="name">Name to match using ordinal case-insensitive comparison</param>
    /// <returns>First matching property, or null when absent</returns>
    private static JsonProperty? FindField(JsonElement root, string name)
    {
        foreach (var field in root.EnumerateObject())
        {
            if (string.Equals(field.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return field;
            }
        }
        return null;
    }

    /// <summary>Decodes every property name and string, including extensions the settings converter skips.</summary>
    /// <param name="value">JSON value whose strings and property names must be readable throughout its subtree</param>
    private static void ReadJsonText(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var field in value.EnumerateObject())
                {
                    _ = field.Name;
                    ReadJsonText(field.Value);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                {
                    ReadJsonText(item);
                }
                break;
            case JsonValueKind.String:
                _ = value.GetString();
                break;
        }
    }

    /// <summary>Rejects duplicate settings properties while keeping distinct case-sensitive extension names.</summary>
    /// <param name="root">JSON object to check for duplicate fields</param>
    /// <param name="shape">Generated metadata describing known preferences and nested objects</param>
    private static void CheckUniqueFields(JsonElement root, JsonTypeInfo shape)
    {
        var knownNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknownNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in root.EnumerateObject())
        {
            var name = field.Name;
            var known = FindKnownProperty(shape, name);
            if (!(known is null ? unknownNames : knownNames).Add(name))
            {
                throw new JsonException("Settings contain duplicate properties.");
            }
            if (field.Value.ValueKind == JsonValueKind.Object && known?.Set is not null &&
                shape.Options.GetTypeInfo(known.PropertyType) is { Kind: JsonTypeInfoKind.Object } childShape)
            {
                CheckUniqueFields(field.Value, childShape);
            }
        }
    }

    /// <summary>Finds a serialized preference by case-insensitive name in the generated metadata.</summary>
    /// <param name="shape">Generated JSON type metadata to search</param>
    /// <param name="name">Serialized property name to match, independent of case</param>
    /// <returns>Matching preference metadata, or null for an unknown field</returns>
    private static JsonPropertyInfo? FindKnownProperty(JsonTypeInfo shape, string name) =>
        shape.Properties.FirstOrDefault(property => string.Equals(name, property.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Recognizes unversioned legacy profiles and rejects unknown or malformed schema versions.</summary>
    /// <param name="value">Optional JSON number or string containing the schema version</param>
    /// <returns>Supported schema version, with absent and zero versions treated as version one</returns>
    private static int ReadSchemaVersion(JsonElement? value)
    {
        if (value is null)
        {
            return 1;
        }

        var version = -1;
        var parsed = value.Value.ValueKind switch
        {
            JsonValueKind.Number => value.Value.TryGetInt32(out version),
            JsonValueKind.String => int.TryParse(
                s: value.Value.GetString(),
                style: NumberStyles.Integer,
                provider: CultureInfo.InvariantCulture,
                result: out version),
            _ => false
        };
        if (!parsed || version < 0 || version > AppDataPaths.CurrentSchemaVersion)
        {
            throw new JsonException("Settings schema version is unsupported.");
        }
        return Math.Max(1, version);
    }

    /// <summary>Rejects parsed values that would disable safety checks or break consumers.</summary>
    /// <param name="settings">Deserialized preferences before clamping and normalizing migratable values</param>
    private static void ValidateSettings(AppSettings settings)
    {
        if (settings.ExcludedApps is null || settings.Hotkey?.KeyName is null || settings.ScreenshotHotkey?.KeyName is null ||
            !settings.Hotkey.IsComplete ||
            (settings.ScreenshotHotkeyEnabled && !settings.ScreenshotHotkey.IsComplete) ||
            // A zero history limit evicts every unpinned clip on the next capture, including with SkipTrash.
            settings.MaxHistoryItems <= 0 || settings.PopupItemLimit <= 0 || settings.PreviewLength < 0 ||
            !double.IsFinite(settings.PanelHeight) || !double.IsFinite(settings.HotEdgeDelaySeconds) ||
            !Enum.IsDefined(settings.Theme) || !Enum.IsDefined(settings.Language) || !Enum.IsDefined(settings.PanelDock) ||
            !Enum.IsDefined(settings.CardDensity) || !Enum.IsDefined(settings.PanelEffects) ||
            !Enum.IsDefined(settings.PanelViewMode) || !Enum.IsDefined(settings.CopySound) || !Enum.IsDefined(settings.DoubleClickAction) ||
            !Enum.IsDefined(settings.QuickSlotAction) || !Enum.IsDefined(settings.HistoryRetention) || !Enum.IsDefined(settings.HotEdgeCorner) ||
            !Enum.IsDefined(settings.ScreenshotFormat) || !Enum.IsDefined(settings.ScreenshotTiming))
        {
            throw new JsonException("Settings contain invalid preferences.");
        }
    }

    /// <summary>Writes current preferences and keeps case-sensitive extension fields at every known object level.</summary>
    /// <param name="writer">JSON writer for the merged settings object</param>
    /// <param name="current">Serialized current values of known preferences</param>
    /// <param name="original">Original object that supplies unknown fields at this level</param>
    /// <param name="shape">Generated metadata that identifies known and nested object fields</param>
    private static void WritePreservingUnknownFields(Utf8JsonWriter writer, JsonElement current, JsonElement original, JsonTypeInfo shape)
    {
        writer.WriteStartObject();
        foreach (var field in current.EnumerateObject())
        {
            if (field.Value.ValueKind == JsonValueKind.Object && FindField(original, field.Name) is { Value.ValueKind: JsonValueKind.Object } previous &&
                FindKnownProperty(shape, field.Name) is { } known &&
                shape.Options.GetTypeInfo(known.PropertyType) is { Kind: JsonTypeInfoKind.Object } childShape)
            {
                writer.WritePropertyName(field.Name);
                WritePreservingUnknownFields(
                    writer: writer,
                    current: field.Value,
                    original: previous.Value,
                    shape: childShape);
            }
            else
            {
                field.WriteTo(writer);
            }
        }
        foreach (var field in original.EnumerateObject())
        {
            if (FindKnownProperty(shape, field.Name) is null)
            {
                field.WriteTo(writer);
            }
        }
        writer.WriteEndObject();
    }

    /// <summary>Serializes normal settings and merges preserved metadata without reflection-based converters.</summary>
    /// <returns>UTF-8 JSON bytes for current preferences, including preserved unknown fields when available</returns>
    private byte[] SerializeSettings()
    {
        if (_originalFields is not { } original)
        {
            return JsonSerializer.SerializeToUtf8Bytes(Settings, AppJson.SettingsType);
        }

        var current = JsonSerializer.SerializeToElement(Settings, AppJson.SettingsType);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            WritePreservingUnknownFields(
                writer: writer,
                current: current,
                original: original,
                shape: AppJson.SettingsType);
        }
        return buffer.ToArray();
    }

    /// <summary>Marks a pending change without queueing one write for every slider movement.</summary>
    /// <param name="sender">Object that raised the settings change notification</param>
    /// <param name="args">Property change notification that marks settings for a later save</param>
    private void ScheduleSave(object? sender, PropertyChangedEventArgs args) => Interlocked.Exchange(ref _saveRequested, 1);

    /// <summary>Checks for pending changes twice a second and never overlaps two writes.</summary>
    /// <param name="cancellationToken">Cancellation token that stops the timer and cancels outstanding saves</param>
    private async Task DebounceLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            if (Interlocked.Exchange(ref _saveRequested, 0) == 1)
            {
                await SaveAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Serializes to a sibling file so interrupted writes leave the previous preferences intact.</summary>
    /// <param name="cancellationToken">Cancellation token for entering the save gate, writing the staging file and checking before replacement</param>
    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        if (IsReadOnly)
        {
            return;
        }

        await _saveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var temporary = _path + $".{Guid.NewGuid():N}.tmp";
        var ownsTemporary = false;
        try
        {
            Settings.SchemaVersion = AppDataPaths.CurrentSchemaVersion;
            var bytes = SerializeSettings();
            await using (var stream = new FileStream(
                path: temporary,
                mode: FileMode.CreateNew,
                access: FileAccess.Write,
                share: FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                ownsTemporary = true;
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            }

            var onDisk = ReadFile(_path);
            if (_knownContents is null ? onDisk is not null : onDisk is null || !onDisk.AsSpan().SequenceEqual(_knownContents))
            {
                return;
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, _path, overwrite: _knownContents is not null);
            ownsTemporary = false;
            _knownContents = bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Retry the latest values on the next change or normal shutdown.
        }
        finally
        {
            if (ownsTemporary)
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            _saveGate.Release();
        }
    }

    /// <summary>Detaches the shared settings object and joins the timer before flushing the last edit.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }
        if (IsReadOnly)
        {
            _cts.Dispose();
            return;
        }
        Settings.PropertyChanged -= ScheduleSave;
        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await _saves.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            // The timer or an unfinished temporary file write was interrupted by shutdown.
        }
        _cts.Dispose();
        await SaveAsync().ConfigureAwait(false);
    }
}
