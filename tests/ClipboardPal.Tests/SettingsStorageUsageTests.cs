using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed partial class SettingsStorageUsageTests
{
    public enum RequestEnd { Completed, Closed, TimedOut }

    /// <summary>Exercises successful, closed and expired requests with a worker that ignores cancellation.</summary>
    [Theory]
    [InlineData(RequestEnd.Completed)]
    [InlineData(RequestEnd.Closed)]
    [InlineData(RequestEnd.TimedOut)]
    public async Task StorageMeasurementStartsOnClickAndBelongsToTheSettingsWindow(RequestEnd end)
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch<bool>(async () =>
        {
            Assert.Equal(Environment.GetEnvironmentVariable("CLIPBOARDPAL_DATA_DIR"), AppDataPaths.Root);
            var settingsPath = AppDataPaths.SettingsFile;
            var previous = File.Exists(settingsPath) ? await File.ReadAllBytesAsync(settingsPath) : null;
            try
            {
                await using var settings = new SettingsService();
                var localization = new LocalizationService();
                var platform = new SettingsPlatform();
                var model = new SettingsViewModel(settings, null!, platform, platform, localization, null!, null!);
                var measurement = new TaskCompletionSource<HistoryStorageUsage>(TaskCreationOptions.RunContinuationsAsynchronously);
                CancellationToken measurementToken = default;
                var requests = 0;
                var window = new SettingsWindow(model, token =>
                {
                    requests++;
                    measurementToken = token;
                    return measurement.Task;
                }, end == RequestEnd.TimedOut ? TimeSpan.FromMilliseconds(100) : null);
                window.Show();
                try
                {
                    var tabs = window.FindControl<TabControl>("SettingsTabs")!;
                    tabs.SelectedItem = window.FindControl<TabItem>("HistoryTab")!;
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    var button = window.FindControl<Button>("StorageMeasureButton")!;
                    var results = window.FindControl<Grid>("StorageUsageResult")!;
                    var status = window.FindControl<TextBlock>("StorageMeasureStatus")!;
                    Assert.Equal(0, requests);
                    Assert.False(results.IsVisible);

                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(1, requests);
                    Assert.False(button.IsEnabled);
                    Assert.True(status.IsVisible);
                    var history = window.FindControl<TextBlock>("StorageHistoryValue")!;
                    if (end == RequestEnd.Closed)
                    {
                        window.Close();
                        Assert.True(measurementToken.IsCancellationRequested);
                    }
                    if (end == RequestEnd.TimedOut)
                    {
                        await WaitUntilAsync(() => results.IsVisible, timeout.Token);
                        Assert.True(measurementToken.IsCancellationRequested);
                        Assert.Equal(localization["settings.storage.waiting"], status.Text);
                        Assert.Equal(localization["settings.storage.unavailable"], history.Text);
                        Assert.False(button.IsEnabled);
                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Equal(1, requests);
                    }

                    measurement.SetResult(new HistoryStorageUsage(0, 2048, null, 31));
                    // SetResult schedules the worker continuation asynchronously. A dispatcher turn can win that race.
                    if (end == RequestEnd.Closed)
                    {
                        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                    }
                    else
                    {
                        await WaitUntilAsync(() => button.IsEnabled, timeout.Token);
                    }
                    Assert.Equal(end != RequestEnd.Closed, results.IsVisible);
                    if (end == RequestEnd.Completed)
                    {
                        Assert.True(button.IsEnabled);
                        Assert.False(status.IsVisible);
                        Assert.Equal("0 B", history.Text);
                        Assert.Equal("2 KiB", window.FindControl<TextBlock>("StorageImagesValue")!.Text);
                        var recovery = window.FindControl<TextBlock>("StorageRecoveryValue")!;
                        Assert.Equal(localization["settings.storage.unavailable"], recovery.Text);

                        localization.SetLanguage(UiLanguage.French);
                        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                        Assert.Equal("0 o", history.Text);
                        Assert.Equal("Indisponible", recovery.Text);
                    }
                    if (end == RequestEnd.TimedOut)
                    {
                        Assert.True(status.IsVisible);
                        Assert.Equal(localization["settings.storage.timeout"], status.Text);
                        Assert.Equal(localization["settings.storage.unavailable"], history.Text);
                        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Equal(2, requests);
                        Assert.False(status.IsVisible);
                        Assert.Equal("0 B", history.Text);
                    }
                }
                finally
                {
                    if (window.IsVisible)
                    {
                        window.Close();
                    }
                }
            }
            finally
            {
                if (previous is null)
                {
                    File.Delete(settingsPath);
                }
                else
                {
                    await File.WriteAllBytesAsync(settingsPath, previous);
                }
            }
            return true;
        }, timeout.Token);
    }

    /// <summary>Waits for the dispatcher to present a result from a worker without blocking the headless UI.</summary>
    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), cancellationToken);
        }
    }

    private sealed class SettingsPlatform : IAutostartService, IGlobalHotkeyService
    {
        public bool IsEnabled { get; private set; }
        public bool IsInstalled => false;
        public bool PanelVisible { get; set; }
        public bool AnyModifierDown => false;
        public long InputSequence => 0;

        public event Action? HotkeyPressed { add { } remove { } }
        public event Action? ScreenshotHotkeyPressed { add { } remove { } }
        public event Action<int>? QuickSlotPressed { add { } remove { } }
        public event Action<bool>? QuickChordChanged { add { } remove { } }
        public event Action? QuickModeCycle { add { } remove { } }
        public event Action? QuickModeCommit { add { } remove { } }
        public event Action<int, int>? MousePressed { add { } remove { } }

        /// <summary>Stores login-start preferences in memory.</summary>
        public void SetEnabled(bool enabled) => IsEnabled = enabled;

        /// <summary>Compares settings shortcuts without access to the operating system.</summary>
        public bool AreEquivalent(HotkeySpec first, HotkeySpec second) => first == second;

        /// <summary>Rejects native key capture in the headless fixture.</summary>
        public void BeginCapture(Action<HotkeySpec?> onCaptured) => throw new NotSupportedException();

        /// <summary>Leaves the host untouched because the fixture owns no capture.</summary>
        public void EndCapture() { }

        /// <summary>Leaves the host untouched because the fixture owns no key hook.</summary>
        public void RecheckChord() { }

        /// <summary>Completes without touching native resources.</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
