using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class TextComparisonInteractionTests
{
    /// <summary>Updates the same read-only comparison window when switching between lines and JSON structure.</summary>
    [Fact]
    public async Task SwitchingModesUsesOriginalSourcesInSelectionOrder()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch(async () =>
        {
            const string first = """{"v":1,"a":[0,1]}""";
            const string second = """{ "a":[0,1], "v":1.0 }""";
            var localization = new LocalizationService();
            localization.SetLanguage(UiLanguage.Russian);
            var window = new TextComparisonWindow(first, second, localization);
            window.Show();
            try
            {
                var mode = window.FindControl<ComboBox>("ModeChoice")!;
                var list = window.FindControl<ListBox>("Differences")!;
                var status = window.FindControl<TextBlock>("Status")!;
                var different = string.Format(localization["tools.compare.different"], 1);
                Assert.Equal(localization["tools.compare.title"], window.Title);
                await WaitUntilAsync(() => status.Text == different, timeout.Token);
                Assert.Equal(new TextDifference("1", first, "1", second), Assert.IsType<TextDifference>(Assert.Single(list.Items)));

                mode.SelectedIndex = 1;
                await WaitUntilAsync(() => status.Text == localization["tools.compare.equal"], timeout.Token);
                Assert.Empty(list.Items);

                mode.SelectedIndex = 0;
                await WaitUntilAsync(() => status.Text == different, timeout.Token);
                Assert.Equal(new TextDifference("1", first, "1", second), Assert.IsType<TextDifference>(Assert.Single(list.Items)));
                window.FindControl<Button>("CloseButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(window.IsVisible);
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.Close();
                }
            }
            return true;
        }, timeout.Token);
    }

    /// <summary>Cancels a pending JSON comparison and allows a new comparison of the same selected sources.</summary>
    [Fact]
    public async Task CancellationDiscardsResultsAndAllowsRetry()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch(async () =>
        {
            var input = "[" + string.Concat(Enumerable.Repeat("0,", 180_000)) + "0]";
            var localization = new LocalizationService();
            var window = new TextComparisonWindow(input, input, localization);
            window.Show();
            try
            {
                var mode = window.FindControl<ComboBox>("ModeChoice")!;
                var list = window.FindControl<ListBox>("Differences")!;
                var status = window.FindControl<TextBlock>("Status")!;
                var run = window.FindControl<Button>("RunButton")!;
                await WaitUntilAsync(() => status.Text == localization["tools.compare.equal"], timeout.Token);
                mode.SelectedIndex = 1;
                Assert.Equal(localization["tools.compare.working"], status.Text);
                run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitUntilAsync(() => status.Text == localization["tools.compare.cancelled"], timeout.Token);
                Assert.Empty(list.Items);
                Assert.Equal(localization["tools.compare.retry"], run.Content);
                run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitUntilAsync(() => status.Text == localization["tools.compare.equal"], timeout.Token);
                Assert.False(run.IsVisible);
            }
            finally
            {
                window.Close();
            }
            return true;
        }, timeout.Token);
    }

    /// <summary>Lets async comparison results reach the dispatcher while waiting for an expected UI state.</summary>
    private static async Task WaitUntilAsync(Func<bool> ready, CancellationToken cancellationToken)
    {
        while (!ready())
        {
            await Task.Delay(10, cancellationToken);
        }
    }
}
