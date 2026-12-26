using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Styling;
using Avalonia.Threading;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class HistoryClearWindowTests
{
    private static readonly HistoryClearPreview Preview = new(148, 17, 3, 7, 5);

    /// <summary>Keeps the localized breakdown readable and the actions available in the smallest window.</summary>
    [Fact]
    public Task LocalizedPreviewFitsCompactWindow() => RunOnUiAsync(async token =>
    {
        foreach (var language in new[]
                 {
                     UiLanguage.English, UiLanguage.Russian, UiLanguage.German,
                     UiLanguage.French, UiLanguage.Chinese, UiLanguage.Japanese
                 })
        {
            await WithPreviewAsync(language, async (owner, window, result, loc) =>
            {
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                await SettleLayoutAsync(window);

                Assert.Equal(loc["history.purge.title"], window.Title);
                AssertLabel(window, "Heading", loc["history.purge.title"]);
                AssertLabel(window, "Consequence", loc["history.purge.consequence"]);
                AssertLabel(window, "Retained", loc["history.purge.retained"]);
                AssertCount(window, loc, "Total", "total", 168);
                AssertCount(window, loc, "Active", "active", 148);
                AssertCount(window, loc, "Trash", "trash", 17);
                AssertCount(window, loc, "Unavailable", "unavailable", 3);
                AssertCount(window, loc, "Pinned", "pinned", 7);
                AssertCount(window, loc, "Queued", "queued", 5);

                var scroll = window.GetControl<ScrollViewer>("PreviewScroll");
                Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
                Assert.True(scroll.Extent.Width <= scroll.Viewport.Width + 1);
                scroll.ScrollToEnd();
                await SettleLayoutAsync(window);

                var viewport = BoundsInWindow(window, scroll);
                var retained = BoundsInWindow(window, window.GetControl<TextBlock>("Retained"));
                var cancel = AssertAction(window, "Cancel", loc["dialog.cancel"]);
                var confirm = AssertAction(window, "Confirm", loc["history.purge.confirm"]);
                Assert.True(retained.Top >= viewport.Top - 1 && retained.Bottom <= viewport.Bottom + 1);
                Assert.True(cancel.Top >= viewport.Bottom && confirm.Top >= viewport.Bottom);
                Assert.False(cancel.Intersects(confirm));

                Click(window, window.GetControl<Button>("CancelButton"));
                Assert.False(await result.WaitAsync(token));
            });
        }
    });

    /// <summary>Allows a positive result only after the destructive action is explicitly activated.</summary>
    [Fact]
    public Task ExplicitConfirmationReturnsTrue() => RunOnUiAsync(token =>
        WithPreviewAsync(UiLanguage.English, async (owner, window, result, loc) =>
        {
            Assert.False(result.IsCompleted);
            Assert.True(window.GetControl<Button>("CancelButton").IsFocused);
            var confirm = window.GetControl<Button>("ConfirmButton");
            Assert.False(confirm.IsDefault);
            Click(window, confirm);
            Assert.True(await result.WaitAsync(token));
        }));

    /// <summary>Checks that Escape, Enter on initial focus and closing either window safely dismiss the preview.</summary>
    [Theory]
    [InlineData("escape")]
    [InlineData("enter")]
    [InlineData("dialog close")]
    [InlineData("owner close")]
    public Task DismissalReturnsFalse(string action) => RunOnUiAsync(token =>
        WithPreviewAsync(UiLanguage.English, async (owner, window, result, loc) =>
        {
            switch (action)
            {
                case "escape":
                    Press(window, Key.Escape, PhysicalKey.Escape);
                    break;
                case "enter":
                    Assert.True(window.GetControl<Button>("CancelButton").IsFocused);
                    Press(window, Key.Enter, PhysicalKey.Enter);
                    if (window.IsVisible)
                    {
                        Press(window, Key.Escape, PhysicalKey.Escape);
                    }
                    break;
                case "dialog close":
                    window.Close();
                    break;
                case "owner close":
                    owner.Close();
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(action));
            }

            Assert.False(await result.WaitAsync(token));
            Assert.False(window.IsVisible);
        }));

    /// <summary>Writes an opt-in documentation frame containing only synthetic counts.</summary>
    [Fact]
    public Task RenderHistoryClearDocumentation()
    {
        var directory = Environment.GetEnvironmentVariable("CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR");
        if (string.IsNullOrEmpty(directory))
        {
            return Task.CompletedTask;
        }

        return RunOnUiAsync(_ => WithPreviewAsync(UiLanguage.Russian, (owner, window, result, loc) =>
        {
            var scroll = window.GetControl<ScrollViewer>("PreviewScroll");
            Assert.True(scroll.Extent.Height <= scroll.Viewport.Height + 1);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            using var file = new FileStream(Path.Combine(directory, "history-clear.ru.png"), FileMode.CreateNew, FileAccess.Write);
            frame.Save(file);
            return Task.CompletedTask;
        }, ThemeVariant.Dark));
    }

    /// <summary>Checks the measured text layout as well as the localized string.</summary>
    private static void AssertLabel(Window window, string name, string expected)
    {
        var text = window.GetControl<TextBlock>(name);
        Assert.Equal(expected, text.Text);
        Assert.True(text.TextLayout.Height <= text.Bounds.Height + 1, $"The {name} text is clipped.");
        Assert.True(text.TextLayout.TextLines.Sum(line => line.Length) >= expected.Length, $"The {name} text is truncated.");
    }

    /// <summary>Checks one localized count row independently of the dialog's count assignments.</summary>
    private static void AssertCount(Window window, LocView loc, string name, string key, int expected)
    {
        AssertLabel(window, name + "Label", loc["history.purge." + key]);
        AssertLabel(window, name + "Value", expected.ToString("N0", CultureInfo.CurrentCulture));
    }

    /// <summary>Checks that the action text and its hit target remain entirely inside the window.</summary>
    private static Rect AssertAction(Window window, string name, string expected)
    {
        var button = window.GetControl<Button>(name + "Button");
        var bounds = BoundsInWindow(window, button);
        Assert.Equal(expected, AutomationProperties.GetName(button));
        AssertLabel(window, name + "Label", expected);
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
        Assert.True(bounds.Width >= 88 && bounds.Height >= 38);
        Assert.True(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= window.Bounds.Width + 1 &&
                    bounds.Bottom <= window.Bounds.Height + 1);
        return bounds;
    }

    /// <summary>Converts arranged bounds to the window's input coordinates.</summary>
    private static Rect BoundsInWindow(Window window, Control control)
    {
        var origin = control.TranslatePoint(default, window);
        Assert.NotNull(origin);
        return new Rect(origin.Value, control.Bounds.Size);
    }

    /// <summary>Sends pointer input to the arranged center of the action.</summary>
    private static void Click(Window window, Button button)
    {
        var center = BoundsInWindow(window, button).Center;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
    }

    /// <summary>Sends one complete keystroke through the headless input route if the dialog remains open.</summary>
    private static void Press(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        if (window.IsVisible)
        {
            window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
        }
    }

    /// <summary>Settles pending headless layout after showing, resizing or scrolling the preview.</summary>
    private static async Task SettleLayoutAsync(Window window) =>
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);

    /// <summary>Shows the production dialog over a synthetic owner for one scenario.</summary>
    private static async Task WithPreviewAsync(UiLanguage language,
        Func<Window, HistoryClearWindow, Task<bool>, LocView, Task> scenario, ThemeVariant? theme = null)
    {
        var localization = new LocalizationService();
        localization.SetLanguage(language);
        var loc = new LocView(localization);
        var owner = new Window { Width = 620, Height = 580 };
        var window = new HistoryClearWindow(Preview, loc);
        if (theme is not null)
        {
            window.RequestedThemeVariant = theme;
        }

        owner.Show();
        try
        {
            var result = window.ShowDialog<bool>(owner);
            await SettleLayoutAsync(window);
            await scenario(owner, window, result, loc);
        }
        finally
        {
            if (window.IsVisible)
            {
                window.Close();
            }
            if (owner.IsVisible)
            {
                owner.Close();
            }
        }
    }

    /// <summary>Runs each scenario with the application styles on a dedicated headless dispatcher.</summary>
    private static async Task RunOnUiAsync(Func<CancellationToken, Task> scenario)
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await session.Dispatch<bool>(async () =>
        {
            await scenario(timeout.Token);
            return true;
        }, timeout.Token);
    }
}
