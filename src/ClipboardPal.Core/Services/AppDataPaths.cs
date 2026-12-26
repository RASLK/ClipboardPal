using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.Services;

/// <summary>Stable LocalAppData root shared across app versions.</summary>
public static class AppDataPaths
{
    public const int CurrentSchemaVersion = 3;

    /// <summary>
    /// Where history, settings and captured images live. Defaults to LocalApplicationData and is
    /// stable across app versions; set CLIPBOARDPAL_DATA_DIR to relocate it — a portable install
    /// on a USB stick, a throwaway profile for a demo, or a second instance for testing.
    /// </summary>
    public static string Root { get; } = ResolveRoot();

    /// <summary>
    /// Resolves the optional profile override, falling back when it cannot be converted to an absolute path
    /// </summary>
    /// <returns>The absolute override path or ClipboardPal's default local app data path</returns>
    private static string ResolveRoot()
    {
        var custom = Environment.GetEnvironmentVariable("CLIPBOARDPAL_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(custom))
        {
            try
            {
                return Path.GetFullPath(custom);
            }
            catch
            {
                // An unusable override falls back to the default rather than failing to start.
            }
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ClipboardPal");
    }

    public static string SettingsFile => Path.Combine(Root, "settings.json");
    public static string HistoryFile => Path.Combine(Root, "history.json");
    public static string ImagesDirectory => Path.Combine(Root, "images");
    public static string BackupsDirectory => Path.Combine(Root, "backups");
    internal static string HistoryRecoveryFile => Path.Combine(BackupsDirectory, "history-last-good.json");
    internal static string PendingHistoryClearFile => HistoryRecoveryFile + ".clearing";

    /// <summary>
    /// Creates the profile directories needed before saving data, images, or backups
    /// </summary>
    public static void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(ImagesDirectory);
        Directory.CreateDirectory(BackupsDirectory);
    }

    /// <summary>Copy file to backups/ before risky rewrite. Keeps last few copies.</summary>
    /// <param name="sourcePath">The existing profile file to copy, if present</param>
    /// <param name="label">The backup filename prefix used to group copies for retention</param>
    /// <remarks>Backup and cleanup failures are ignored so they do not prevent the calling operation</remarks>
    public static void BackupFile(string sourcePath, string label)
    {
        try
        {
            if (!File.Exists(sourcePath))
                return;

            EnsureCreated();
            var name = $"{label}-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json";
            File.Copy(sourcePath, Path.Combine(BackupsDirectory, name), overwrite: false);

            var old = Directory.GetFiles(BackupsDirectory, $"{label}-*.json")
                .OrderDescending()
                .Skip(8);
            foreach (var f in old)
            {
                try { File.Delete(f); } catch { /* ignore */ }
            }
        }
        catch
        {
            // Backups must never block the app.
        }
    }
}

/// <summary>
/// Forward-compatible JSON: unknown fields ignored, enums as strings.
///
/// Serialization goes through a source-generated context rather than reflection. That keeps the
/// shapes of <see cref="AppSettings"/> and <see cref="ClipItem"/> statically reachable, which is
/// what makes the published app trimmable at all — and it removes the per-type reflection warm-up
/// from startup, where history is parsed before the panel can be used.
/// </summary>
public static class AppJson
{
    /// <summary>
    /// The generated context, plus the camelCase enum converter the files on disk were written
    /// with. Reading is case-insensitive either way, but writing "bottom" rather than "Bottom"
    /// keeps existing settings.json and history.json byte-comparable across an upgrade.
    /// </summary>
    private static readonly JsonSerializerOptions Options = CreateOptions();

    /// <summary>
    /// Freezes a copy of the generated JSON options with the on-disk enum naming policy
    /// </summary>
    /// <returns>The shared serializer options for settings and clipboard history</returns>
    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(AppJsonContext.Default.Options);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: true));
        options.MakeReadOnly();
        return options;
    }

    public static JsonTypeInfo<AppSettings> SettingsType { get; } =
        (JsonTypeInfo<AppSettings>)Options.GetTypeInfo(typeof(AppSettings));

    public static JsonTypeInfo<List<ClipItem>> HistoryType { get; } =
        (JsonTypeInfo<List<ClipItem>>)Options.GetTypeInfo(typeof(List<ClipItem>));

    internal static JsonTypeInfo<ClipItem> HistoryItemType { get; } =
        (JsonTypeInfo<ClipItem>)Options.GetTypeInfo(typeof(ClipItem));
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    NumberHandling = JsonNumberHandling.AllowReadingFromString,
    UseStringEnumConverter = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.Unspecified)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(List<ClipItem>))]
[JsonSerializable(typeof(ClipItem))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
