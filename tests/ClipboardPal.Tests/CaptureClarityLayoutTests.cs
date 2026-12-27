using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using SharpHook.Native;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class CaptureClarityLayoutTests
{
    /// <summary>Checks capture timing, export destination and recording settings at the compact toolbar width in all languages.</summary>
    [Fact]
    public async Task CaptureSummaryShowsTheCurrentSourceAndDestinationInEveryLanguage()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var keys = new RecordingKeyboardBindings(
            Pause: KeyCode.VcF8,
            Discard: KeyCode.VcF9,
            AlternateStop: null,
            StopLabel: "Ctrl+Shift+7");
        var session = HeadlessTestHost.For<ScreenshotEditorTests.ScreenshotEditorApplication>();
        await session.Dispatch<bool>(async () =>
        {
            foreach (var language in Enum.GetValues<UiLanguage>())
            {
                var text = new LocalizationService();
                text.SetLanguage(language);
                var folder = Path.Combine(Path.GetTempPath(), "Synthetic captures", new string('a', 60));
                var settings = new AppSettings { ScreenshotFolder = folder, ScreenshotTiming = ScreenshotTiming.Frozen };
                var editor = new ScreenshotOverlayWindow(null!, text, null!, settings, null!, () => null, null!);
                editor.SafeTopInset = 38;
                editor.RecordingBindings = keys;
                editor.ConfigureFrameBar();
                var window = new Window { Width = 600, Height = 410, Content = editor };
                window.Show();
                try
                {
                    window.UpdateLayout();
                    Click(editor, "FullScreenButton");
                    await CaptureLayout.ResizeAsync(window, 280, 410, token);
                    var mode = editor.GetControl<TextBlock>("ModeLabel");
                    var destination = editor.GetControl<TextBlock>("FileDestination");
                    Assert.Equal(text["shot.atStart"], mode.Text);
                    Assert.Equal(text["shot.source.active"], AutomationProperties.GetItemStatus(editor.GetControl<Button>("ShortcutFrame")));
                    Click(editor, "LiveFrame");
                    window.UpdateLayout();
                    Assert.Equal(text["shot.atSave"], mode.Text);
                    Assert.Equal(text["shot.source.active"], AutomationProperties.GetItemStatus(editor.GetControl<Button>("LiveFrame")));
                    Assert.Empty(AutomationProperties.GetItemStatus(editor.GetControl<Button>("ShortcutFrame"))!);
                    Assert.Contains(folder, destination.Text);
                    Assert.Equal(destination.Text, ToolTip.GetTip(destination));
                    Assert.True(mode.IsEffectivelyVisible && destination.IsEffectivelyVisible);
                    AssertWithinWindow(window, mode);
                    AssertWithinWindow(window, destination);
                    Click(editor, "TextGoal");
                    window.UpdateLayout();
                    Assert.False(destination.IsEffectivelyVisible);
                    AssertWithinWindow(window, mode);

                    Click(editor, "RecordingGoal");
                    var options = editor.GetControl<Button>("RecordingOptions");
                    editor.GetControl<RadioButton>("RecordGif").IsChecked = true;
                    editor.GetControl<Slider>("Duration").Value = 30;
                    editor.GetControl<ComboBox>("RecordingRate").SelectedIndex = 2;
                    window.UpdateLayout();
                    var summary = editor.GetControl<TextBlock>("RecordTime");
                    var expectedSummary = $"GIF · {string.Format(text["shot.record.length"], 30)} · {string.Format(text["shot.record.rate.value"], 15)}";
                    Assert.Equal(expectedSummary, summary.Text);
                    Assert.DoesNotContain("shot.", summary.Text);
                    Assert.True(summary.IsEffectivelyVisible);
                    AssertWithinWindow(window, options);
                    AssertWithinWindow(window, summary);
                    var liveSource = editor.GetControl<TextBlock>("LiveRecordingSource");
                    Assert.True(liveSource.IsEffectivelyVisible);
                    Assert.False(mode.IsEffectivelyVisible);
                    Assert.Equal(text["shot.live"], liveSource.Text);
                    AssertWithinWindow(window, liveSource);
                    var status = editor.GetControl<TextBlock>("GoalStatus");
                    var controls = string.Format(text["shot.record.keys"], keys.PauseLabel, keys.StopLabel, keys.DiscardLabel);
                    Assert.Equal($"{text["shot.editor.record.status"]} · {controls}", status.Text);
                    Assert.True(status.IsEffectivelyVisible);
                    AssertWithinWindow(window, status);
                    Assert.All(new[] { "ShortcutFrame", "LiveFrame", "FreezeNow", "BurstButton" },
                        name => Assert.False(editor.GetControl<Button>(name).IsEffectivelyVisible));
                    Assert.All(new[] { "ScreenshotGoal", "MarkupGoal", "TextGoal", "RecordingGoal", "RecordButton" }, name =>
                    {
                        var button = editor.GetControl<Button>(name);
                        Assert.True(button.IsEffectivelyVisible);
                        AssertWithinWindow(window, button);
                    });

                    editor.GetControl<CheckBox>("RecordingSaveAs").IsChecked = true;
                    Assert.Equal(text["shot.destination.pickFile"], destination.Text);
                    Assert.DoesNotContain("shot.", destination.Text);
                    Assert.Equal(folder, settings.ScreenshotFolder);
                    Click(editor, "ScreenshotGoal");
                    Assert.True(mode.IsEffectivelyVisible);
                    Assert.True(editor.GetControl<Button>("LiveFrame").IsEffectivelyVisible);
                    Assert.Equal(text["shot.atSave"], mode.Text);
                    Assert.Contains(folder, destination.Text);
                    Click(editor, "RecordingGoal");
                    Assert.Equal(expectedSummary, summary.Text);
                    Assert.Equal(text["shot.destination.pickFile"], destination.Text);
                }
                finally
                {
                    window.Close();
                }

                var firstSave = new ScreenshotOverlayWindow(null!, text, null!, new AppSettings(), null!, () => null, null!);
                Assert.Equal(text["settings.capture.folder.default"], firstSave.GetControl<TextBlock>("FileDestination").Text);
                var pickFile = new ScreenshotOverlayWindow(null!, text, null!, new AppSettings { AskWhereToSave = true },
                    null!, () => null, null!);
                Assert.Equal(text["shot.destination.pickFile"], pickFile.GetControl<TextBlock>("FileDestination").Text);
            }
            return true;
        }, token);
    }

    /// <summary>Activates a real editor button without depending on the previous pointer position.</summary>
    /// <param name="editor">Editor owning the named control</param>
    /// <param name="name">Name of the button to invoke</param>
    private static void Click(ScreenshotOverlayWindow editor, string name) =>
        editor.GetControl<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>Checks that a visible control fits the compact viewport below the display cutout.</summary>
    /// <param name="window">Headless window defining the available viewport</param>
    /// <param name="control">Control whose arranged bounds must remain inside that viewport</param>
    private static void AssertWithinWindow(Window window, Control control)
    {
        var origin = control.TranslatePoint(default, window);
        Assert.NotNull(origin);
        var bounds = new Rect(origin.Value, control.Bounds.Size);
        Assert.True(new Rect(0, 38, window.ClientSize.Width, window.ClientSize.Height - 38).Contains(bounds));
    }
}
