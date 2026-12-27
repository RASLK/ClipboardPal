using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class HiddenPanelSoakProfileTests
{
    /// <summary>Loads the exact macOS runner fixture and verifies that the tray is enabled while capture and panel shortcuts are inactive.</summary>
    [Fact]
    public async Task RunnerFixtureLoadsWithCaptureAndPanelShortcutsInactive()
    {
        var fixture = Path.Combine(AppContext.BaseDirectory, "HiddenPanelSoak.settings.json");
        var profile = Directory.CreateTempSubdirectory("clipboardpal-soak-profile-");
        try
        {
            // SettingsService flushes on disposal, so it must own a temporary copy.
            var path = Path.Combine(profile.FullName, "settings.json");
            File.Copy(fixture, path);
            await using var service = new SettingsService(path);
            Assert.False(service.IsReadOnly);

            var settings = service.Settings;
            Assert.Equal(AppDataPaths.CurrentSchemaVersion, settings.SchemaVersion);
            Assert.Equal(UiLanguage.English, settings.Language);
            Assert.False(settings.ClipboardMonitoringEnabled);
            Assert.False(settings.PermissionClipboardRead);
            Assert.False(settings.CaptureImages);
            Assert.False(settings.FetchLinkPreview);
            Assert.False(settings.ScreenshotHotkeyEnabled);
            Assert.False(settings.PermissionScreenRecording);
            Assert.False(settings.LaunchAtLogin);
            Assert.False(settings.QuickModeEnabled);
            Assert.False(settings.QuickSlotsEnabled);
            Assert.True(settings.ShowTrayIcon);
            Assert.True(settings.HidePopupOnOutsideClick);
            Assert.True(settings.KeepWindowOnTop);
            Assert.Equal(296d, settings.PanelHeight);
            Assert.Equal(PanelDock.Bottom, settings.PanelDock);
            Assert.False(settings.OpenAtPointer);
            Assert.False(settings.HotEdgeEnabled);

            using var provider = new PasteHotkeyTests.NativeHook();
            await using var hotkeys = new SharpHookHotkeyService(settings, new InlineDispatcher(), provider);
            Assert.True(settings.Hotkey.IsComplete);
            Assert.False(hotkeys.SupportsShortcut(settings.Hotkey));
        }
        finally
        {
            profile.Delete(recursive: true);
        }
    }

    private sealed class InlineDispatcher : IUiDispatcher
    {
        /// <summary>Delivers posted state notifications without opening a desktop.</summary>
        public void Post(Action action) => action();

        /// <summary>Treats the managed caller as the dispatcher thread.</summary>
        public bool CheckAccess() => true;

        /// <summary>Runs a dispatched action on the managed caller.</summary>
        public Task InvokeAsync(Action action)
        {
            action();
            return Task.CompletedTask;
        }
    }
}
