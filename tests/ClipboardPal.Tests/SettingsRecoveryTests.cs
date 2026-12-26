using System.Text;
using System.Text.Json;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed class SettingsRecoveryTests
{
    /// <summary>Keeps unreadable or unsupported input byte-for-byte, including after an explicit save and shutdown.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(" \n ")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"ClipbordMonitoringEnabled\":false}")]
    [InlineData("[]")]
    [InlineData("{")]
    [InlineData("{\"SchemaVersion\":999,\"ClipboardMonitoringEnabled\":true}")]
    [InlineData("{\"SchemaVersion\":\"unknown\"}")]
    [InlineData("{\"SchemaVersion\":-1}")]
    [InlineData("{\"ClipboardMonitoringEnabled\":\"false\"}")]
    [InlineData("{\"ClipboardMonitoringEnabled\":false,\"clipboardmonitoringenabled\":true}")]
    [InlineData("{\"ExcludedApps\":null}")]
    [InlineData("{\"Hotkey\":null}")]
    [InlineData("{\"HistoryRetention\":999}")]
    [InlineData("{\"PanelHeight\":\"NaN\"}")]
    [InlineData("{\"PanelHeight\":\"Infinity\"}")]
    [InlineData("{\"HotEdgeDelaySeconds\":\"NaN\"}")]
    [InlineData("{\"HotEdgeDelaySeconds\":\"-Infinity\"}")]
    [InlineData("{\"PreviewLength\":-1}")]
    [InlineData("""{"MaxHistoryItems":0,"SkipTrash":true}""")]
    [InlineData("""{"MaxHistoryItems":-1}""")]
    [InlineData("""{"PopupItemLimit":0}""")]
    [InlineData("""{"PopupItemLimit":-1}""")]
    [InlineData("""{"Hotkey":{"Win":false,"Shift":false,"KeyName":"V"}}""")]
    [InlineData("""{"Hotkey":{"Ctrl":true,"KeyName":"   "}}""")]
    [InlineData("""{"ScreenshotHotkeyEnabled":true,"ScreenshotHotkey":{"Win":false,"Shift":false,"KeyName":"D7"}}""")]
    [InlineData("""{"ScreenshotHotkeyEnabled":true,"ScreenshotHotkey":{"Shift":true,"KeyName":""}}""")]
    [InlineData("""{"\uD800":0,"SchemaVersion":3}""")]
    [InlineData("""{"SchemaVersion":3,"FutureSetting":{"\uD800":0}}""")]
    [InlineData("""{"SchemaVersion":3,"FutureSetting":["\uD800"]}""")]
    public async Task ExistingInvalidSettingsStayReadOnly(string raw)
    {
        using var fixture = new Fixture();
        var original = Encoding.UTF8.GetBytes(raw);
        await File.WriteAllBytesAsync(fixture.SettingsFile, original);

        await AssertProtectedAsync(fixture.SettingsFile);

        Assert.Equal(original, await File.ReadAllBytesAsync(fixture.SettingsFile));
        Assert.Single(fixture.Root.EnumerateFileSystemInfos());
    }

    /// <summary>Treats malformed UTF-8 inside a valid JSON string as unreadable input.</summary>
    [Fact]
    public async Task InvalidEncodingDoesNotBecomeAReplacementCharacter()
    {
        using var fixture = new Fixture();
        byte[] raw = [.. "{\"ExcludedApps\":\""u8, 0xff, .. "\"}"u8];
        await File.WriteAllBytesAsync(fixture.SettingsFile, raw);

        await AssertProtectedAsync(fixture.SettingsFile);

        Assert.Equal(raw, await File.ReadAllBytesAsync(fixture.SettingsFile));
    }

    /// <summary>Handles an occupied settings path or profile root without creating replacement data.</summary>
    [Fact]
    public async Task UnavailablePathsDoNotLookLikeFreshProfiles()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.SettingsFile);
        var occupiedRoot = Path.Combine(fixture.Root.FullName, "occupied-root");
        byte[] sentinel = [1, 2, 3];
        await File.WriteAllBytesAsync(occupiedRoot, sentinel);

        await AssertProtectedAsync(fixture.SettingsFile);
        await AssertProtectedAsync(Path.Combine(occupiedRoot, "settings.json"));

        Assert.True(Directory.Exists(fixture.SettingsFile));
        Assert.Equal(sentinel, await File.ReadAllBytesAsync(occupiedRoot));
    }

    /// <summary>Opens a missing profile normally and writes the preexisting defaults on demand.</summary>
    [Fact]
    public async Task MissingSettingsStartWithWritableDefaults()
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root.FullName, "new", "settings.json");
        await using var service = Open(path);
        Assert.False(service.IsReadOnly);
        Assert.True(service.Settings.ClipboardMonitoringEnabled);
        Assert.True(service.Settings.ScreenshotHotkeyEnabled);
        Assert.False(service.Settings.FetchLinkPreview);
        Assert.False(File.Exists(path));

        await service.SaveAsync();

        var restored = JsonSerializer.Deserialize(await File.ReadAllBytesAsync(path), AppJson.SettingsType)!;
        Assert.Equal(AppDataPaths.CurrentSchemaVersion, restored.SchemaVersion);
        Assert.True(restored.ClipboardMonitoringEnabled);
    }

    /// <summary>Migrates obsolete language values before enum parsing while preserving stored privacy and unknown fields.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("\"SchemaVersion\":1,")]
    [InlineData("\"schemaVersion\":\"2\",")]
    public async Task LegacyLanguageAndUnknownFieldsSurviveRoundTrip(string version)
    {
        using var fixture = new Fixture();
        await File.WriteAllTextAsync(fixture.SettingsFile, $$$"""
            { {{{version}}}
              "LANGUAGE":"sYsTeM",
              "ClipboardMonitoringEnabled":false,
              "FetchLinkPreview":false,
              "ExcludedApps":"fixture.exe",
              "HidePopupOnOutsideClick":false,
              "Privacy":{"dummy":true},
              "FutureSetting":{"items":[13,null]},
              "futureSetting":{"items":[16]},
              "hotkey":{"Ctrl":true,"KeyName":"D9","FutureHook":{"mode":2}},
              "ScreenshotHotkey":{"KeyName":"D7","FutureCapture":false}
            }
            """);
        await using (var service = Open(fixture.SettingsFile))
        {
            Assert.False(service.IsReadOnly);
            Assert.Equal(UiLanguage.English, service.Settings.Language);
            Assert.False(service.Settings.ClipboardMonitoringEnabled);
            Assert.False(service.Settings.FetchLinkPreview);
            Assert.True(service.Settings.IsAppExcluded("fixture"));
            Assert.False(service.Settings.HidePopupOnOutsideClick);
            service.Settings.PanelHeight = 420;
            service.Settings.Hotkey = new HotkeySpec { Ctrl = true, KeyName = "F2" };
            await service.SaveAsync();
        }

        using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(fixture.SettingsFile));
        var root = document.RootElement;
        Assert.Equal(AppDataPaths.CurrentSchemaVersion, root.GetProperty("SchemaVersion").GetInt32());
        Assert.Equal("english", root.GetProperty("Language").GetString());
        Assert.Equal(420, root.GetProperty("PanelHeight").GetDouble());
        Assert.False(root.GetProperty("ClipboardMonitoringEnabled").GetBoolean());
        Assert.Equal(13, root.GetProperty("FutureSetting").GetProperty("items")[0].GetInt32());
        Assert.Equal(16, root.GetProperty("futureSetting").GetProperty("items")[0].GetInt32());
        Assert.Equal("F2", root.GetProperty("Hotkey").GetProperty("KeyName").GetString());
        Assert.Equal(2, root.GetProperty("Hotkey").GetProperty("FutureHook").GetProperty("mode").GetInt32());
        Assert.False(root.GetProperty("ScreenshotHotkey").GetProperty("FutureCapture").GetBoolean());
        Assert.False(root.TryGetProperty("Privacy", out _));
        var reloaded = root.Deserialize(AppJson.SettingsType)!;
        Assert.False(reloaded.ClipboardMonitoringEnabled);
        Assert.False(reloaded.FetchLinkPreview);
        Assert.True(reloaded.IsAppExcluded("fixture"));
    }

    /// <summary>Retains a file added or replaced by another process after an initially writable load.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedSettingsFileIsNotOverwritten(bool existsAtStartup)
    {
        using var fixture = new Fixture();
        if (existsAtStartup)
        {
            await File.WriteAllTextAsync(fixture.SettingsFile, "{\"SchemaVersion\":3}");
        }
        const string replacement = "{\"SchemaVersion\":999}";
        await using (var service = Open(fixture.SettingsFile))
        {
            Assert.False(service.IsReadOnly);
            await File.WriteAllTextAsync(fixture.SettingsFile, replacement);
            service.Settings.ClipboardMonitoringEnabled = false;
            await service.SaveAsync();
        }

        Assert.Equal(replacement, await File.ReadAllTextAsync(fixture.SettingsFile));
        Assert.Single(fixture.Root.EnumerateFileSystemInfos());
    }

    /// <summary>Checks safe in-memory defaults and exercises explicit save before the await-using shutdown.</summary>
    private static async Task AssertProtectedAsync(string path)
    {
        await using var service = Open(path);
        Assert.True(service.IsReadOnly);
        var settings = service.Settings;
        Assert.False(settings.ClipboardMonitoringEnabled);
        Assert.False(settings.CaptureImages);
        Assert.False(settings.FetchLinkPreview);
        Assert.False(settings.QuickSlotsEnabled);
        Assert.False(settings.HotEdgeEnabled);
        Assert.False(settings.ScreenshotHotkeyEnabled);
        Assert.False(settings.Hotkey.HasModifier);
        Assert.Empty(settings.Hotkey.KeyName);
        Assert.Equal(HistoryRetention.Forever, settings.HistoryRetention);
        Assert.Equal(int.MaxValue, settings.MaxHistoryItems);
        settings.PanelHeight = 401;
        await service.SaveAsync();
    }

    /// <summary>Uses the core's local path seam to isolate each case from the rest of the test profile.</summary>
    private static SettingsService Open(string path) => new(path);

    private sealed class Fixture : IDisposable
    {
        public DirectoryInfo Root { get; } = Directory.CreateTempSubdirectory("clipboardpal-settings-recovery-");
        public string SettingsFile => Path.Combine(Root.FullName, "settings.json");

        /// <summary>Removes the synthetic profile once the settings service has been disposed.</summary>
        public void Dispose() => Root.Delete(recursive: true);
    }
}
