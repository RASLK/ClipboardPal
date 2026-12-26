using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class SettingsStorageUsageTests
{
    /// <summary>Exercises the actual Settings commands and password dialog with a synthetic profile and picker.</summary>
    [Fact]
    public async Task HistoryTransferProtectedPromptVerifiesConfirmationAndAllowsRestoreRetry()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await session.Dispatch(async () =>
        {
            const string sample = "Synthetic history transfer input";
            var fixture = Directory.CreateTempSubdirectory("clipboardpal-protected-ui-");
            try
            {
                var root = fixture.CreateSubdirectory("current").FullName;
                var restored = Path.Combine(fixture.FullName, "restored");
                var archive = Path.Combine(fixture.FullName, "copy.clipboardpal");
                await using var settings = new SettingsService(Path.Combine(root, "settings.json"));
                var loc = new LocalizationService();
                var platform = new SettingsPlatform();
                var model = new SettingsViewModel(
                    settingsService: settings,
                    main: null!,
                    autostart: platform,
                    hotkeys: platform,
                    l10n: loc,
                    updates: null!,
                    ocr: null!);
                var source = Path.Combine(root, "history.json");
                const string history = """[{"Type":"text","Text":"sample"}]""";
                await File.WriteAllTextAsync(source, history);
                var window = new SettingsWindow(model)
                {
                    ChooseTransferPaths = (restore, _) => Task.FromResult<SettingsWindow.HistoryTransferPaths?>(
                        new(restore ? restored : root, archive)),
                    FlushHistoryForArchive = _ => Task.FromResult(true)
                };
                window.Show();
                try
                {
                    window.FindControl<TabControl>("SettingsTabs")!.SelectedItem = window.FindControl<TabItem>("HistoryTab")!;
                    await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                    var export = window.FindControl<Button>("ArchiveExportProtected")!;
                    var restore = window.FindControl<Button>("ArchiveRestore")!;
                    var status = window.FindControl<TextBlock>("ArchiveStatus")!;

                    export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var prompt = await WaitForPasswordPromptAsync(window, timeout.Token);
                    var input = prompt.FindControl<TextBox>("PasswordInput")!;
                    var confirmation = prompt.FindControl<TextBox>("ConfirmationInput")!;
                    var proceed = prompt.FindControl<Button>("ConfirmButton")!;
                    input.Text = sample;
                    confirmation.Text = "different synthetic input";
                    proceed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(loc["password.mismatch"], prompt.FindControl<TextBlock>("PasswordError")!.Text);
                    Assert.False(File.Exists(archive));

                    confirmation.Text = sample;
                    proceed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitUntilAsync(() => export.IsEnabled, timeout.Token);
                    Assert.True(await HistoryArchive.IsPasswordProtectedAsync(archive, timeout.Token));
                    Assert.True(string.IsNullOrEmpty(input.Text));
                    Assert.True(string.IsNullOrEmpty(confirmation.Text));

                    restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    prompt = await WaitForPasswordPromptAsync(window, timeout.Token);
                    Assert.False(prompt.FindControl<StackPanel>("ConfirmationFields")!.IsVisible);
                    prompt.FindControl<Button>("CancelButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitUntilAsync(() => restore.IsEnabled, timeout.Token);
                    Assert.Equal(loc["archive.cancelled"], status.Text);
                    Assert.False(Directory.Exists(restored));

                    restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    prompt = await WaitForPasswordPromptAsync(window, timeout.Token);
                    prompt.FindControl<TextBox>("PasswordInput")!.Text = "different synthetic input";
                    prompt.FindControl<Button>("ConfirmButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitUntilAsync(() => restore.IsEnabled, timeout.Token);
                    Assert.Equal(loc["archive.authenticationFailed"], status.Text);
                    Assert.DoesNotContain(sample, status.Text!);
                    Assert.False(Directory.Exists(restored));

                    restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    prompt = await WaitForPasswordPromptAsync(window, timeout.Token);
                    prompt.FindControl<TextBox>("PasswordInput")!.Text = sample;
                    prompt.FindControl<Button>("ConfirmButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitUntilAsync(() => restore.IsEnabled, timeout.Token);
                    Assert.Equal(string.Format(
                        format: loc["archive.restored"],
                        arg0: "restored",
                        arg1: 1,
                        arg2: 0), status.Text);
                    Assert.Equal("sample", Assert.Single(HistoryStore.Parse(
                        await File.ReadAllBytesAsync(Path.Combine(restored, "history.json"))).Items).Text);
                    Assert.Equal(history, await File.ReadAllTextAsync(source));
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                fixture.Delete(recursive: true);
            }
            return true;
        }, timeout.Token);
    }

    /// <summary>Returns the single owned password prompt once the settings command opens it.</summary>
    /// <param name="owner">Window that owns the expected password prompt</param>
    /// <param name="token">Cancellation token bounding the wait for the prompt</param>
    /// <returns>The only password prompt owned by the settings window</returns>
    private static async Task<PasswordPromptWindow> WaitForPasswordPromptAsync(Window owner, CancellationToken token)
    {
        await WaitUntilAsync(() => owner.OwnedWindows.OfType<PasswordPromptWindow>().Any(), token);
        return Assert.Single(owner.OwnedWindows.OfType<PasswordPromptWindow>());
    }
}
