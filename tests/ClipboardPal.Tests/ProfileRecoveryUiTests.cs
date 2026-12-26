using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using Microsoft.Extensions.DependencyInjection;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class ProfileRecoveryUiTests
{
    /// <summary>Fail the test if startup asks for history, clipboard, keyboard or capture services in recovery.</summary>
    [Theory]
    [InlineData("""{"SchemaVersion":999}""")]
    [InlineData("""{"MaxHistoryItems":0,"SkipTrash":true}""")]
    public async Task DesktopStartupStopsBeforeResolvingAnyDataOrDeviceServices(string damaged)
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var root = Directory.CreateTempSubdirectory("clipboardpal-profile-check-");
        try
        {
            var path = Path.Combine(root.FullName, "settings.json");
            await File.WriteAllTextAsync(path, damaged, timeout.Token);
            await using (var services = new ServiceCollection()
                .AddSingleton(_ => new SettingsService(path))
                .AddSingleton<ILocalizationService, LocalizationService>()
                .BuildServiceProvider())
            {
                await session.Dispatch(() =>
                {
                    var app = Assert.IsAssignableFrom<App>(Application.Current);
                    var opened = 0;
                    using var subscription = Window.WindowOpenedEvent.AddClassHandler<Window>((_, _) => ++opened);
                    app.StartDesktop(services);
                    foreach (var command in new[] { DesktopCommand.Background, DesktopCommand.Status, DesktopCommand.Screenshot })
                    {
                        Assert.Equal(ActivationResult.ProfileUnavailable, app.HandleLaunch(command).Result);
                    }
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(0, opened);
                }, timeout.Token);
            }
            Assert.Equal(damaged, await File.ReadAllTextAsync(path, timeout.Token));
            Assert.Single(root.EnumerateFileSystemInfos());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    /// <summary>A refused probe never activates a window. Both explicit UI commands reuse one safe notice.</summary>
    [Fact]
    public async Task RecoveryReplacesDestructiveTrayActionsAndOpensOnlyOnExplicitRequest()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await session.Dispatch(() =>
        {
            var opened = new List<Window>();
            using var subscription = Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => opened.Add(window));
            var quit = 0;
            var text = new LocalizationService();
            var recovery = new ProfileRecovery(text, () => ++quit);
            using var tray = new TrayIcon { Menu = new NativeMenu { Items = { new NativeMenuItem { Header = "Clear" } } } };
            recovery.Attach(tray);
            Assert.True(tray.IsVisible);
            Assert.Equal(new[] { text["settings.unavailable"], text["tray.exit"] },
                tray.Menu!.Items.OfType<NativeMenuItem>().Where(i => i is not NativeMenuItemSeparator)
                    .Select(i => i.Header));

            foreach (var command in new[] { DesktopCommand.Background, DesktopCommand.Status, DesktopCommand.Screenshot })
            {
                var response = recovery.Handle(command);
                Assert.Equal(ActivationResult.ProfileUnavailable, response.Result);
                Assert.Contains("settings.json", response.Describe(command));
            }
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(opened);
            Assert.Equal(ActivationResult.ProfileUnavailable, recovery.Handle(DesktopCommand.Settings).Result);
            recovery.Handle(DesktopCommand.Panel);
            Dispatcher.UIThread.RunJobs();
            var notice = Assert.Single(opened);
            Assert.Equal(0, quit);
            var contents = Assert.IsType<StackPanel>(notice.Content);
            Assert.Contains(contents.Children.OfType<TextBlock>(), block => block.Text == text["settings.unavailable.help"]);
            Assert.Single(contents.Children.OfType<Button>()).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(notice.IsVisible);
            Assert.Equal(1, quit);
        }, timeout.Token);
    }

    /// <summary>The OS locale can differ from the last successful profile language.</summary>
    [Fact]
    public void RecoveryHelpIsAvailableAcrossAllLanguages()
    {
        var text = new LocalizationService();
        var titles = new HashSet<string>();
        var instructions = new HashSet<string>();
        foreach (var language in Enum.GetValues<UiLanguage>())
        {
            text.SetLanguage(language);
            Assert.True(titles.Add(text["settings.unavailable"]));
            Assert.True(instructions.Add(text["settings.unavailable.help"]));
            Assert.Contains("settings.json", text["settings.unavailable.help"]);
        }
    }
}
