using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed partial class CaptureWorkflowTests
{
    /// <summary>Old settings keep live capture. A missing folder now selects automatic saving.</summary>
    [Fact]
    public void CapturePreferencesAreAdditiveAndResetInPlace()
    {
        var settings = JsonSerializer.Deserialize("""{"SchemaVersion":3,"ClipboardMonitoringEnabled":false}""",
            AppJson.SettingsType)!;
        Assert.False(settings.ClipboardMonitoringEnabled);
        Assert.Equal(ScreenshotTiming.Live, settings.ScreenshotTiming);
        Assert.Equal(ScreenshotFormat.Png, settings.ScreenshotFormat);
        Assert.Empty(settings.ScreenshotFolder);
        Assert.False(settings.AskWhereToSave);
        Assert.False(settings.RecordGif);
        settings.ScreenshotTiming = ScreenshotTiming.Frozen;
        settings.ScreenshotFormat = ScreenshotFormat.WebP;
        settings.ScreenshotQuality = 71;
        settings.RecordingSeconds = 12;
        settings.ScreenshotFolder = "synthetic";
        var restored = JsonSerializer.Deserialize(JsonSerializer.Serialize(settings, AppJson.SettingsType),
            AppJson.SettingsType)!;
        Assert.Equal(ScreenshotTiming.Frozen, restored.ScreenshotTiming);
        Assert.Equal(ScreenshotFormat.WebP, restored.ScreenshotFormat);
        Assert.Equal(71, restored.ScreenshotQuality);
        Assert.Equal(12, restored.RecordingSeconds);
        Assert.Equal("synthetic", restored.ScreenshotFolder);
        restored.ResetToDefaults();
        Assert.Equal(90, restored.ScreenshotQuality);
        Assert.Equal(5, restored.RecordingSeconds);
        Assert.Empty(restored.ScreenshotFolder);
    }

    /// <summary>Drives a real selection through Escape twice. The original picture reaches the clipboard exactly once.</summary>
    /// <param name="timing">Initial mode selecting shortcut pixels or a fresh desktop read</param>
    [Theory]
    [InlineData(ScreenshotTiming.Live)]
    [InlineData(ScreenshotTiming.Frozen)]
    public Task EscapePublishesTheFrameShownByTheSelectedMode(ScreenshotTiming timing) =>
        InEditorAsync(timing, async (window, editor, source, scenario, _, token) =>
        {
            Assert.Equal(1, source.Count); // Even a live session keeps the original frame available.
            source.Color = SKColors.Green;
            var writes = new List<byte[]>();
            scenario.Clipboard.ImageWrite = bytes => { writes.Add(bytes); return Task.CompletedTask; };
            Select(window);
            window.KeyPress(
                key: Key.Escape,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Escape,
                keySymbol: null);
            await editor.HandleEscapeAsync();
            await source.Finished.WaitAsync(token);
            using var png = SKBitmap.Decode(Assert.Single(writes));
            Assert.Equal(new SKSizeI(120, 80), png.Info.Size);
            Assert.Equal(timing == ScreenshotTiming.Live ? SKColors.Green : SKColors.Red, png.GetPixel(10, 10));
            Assert.Equal(timing == ScreenshotTiming.Frozen ? 1 : 2, source.Count);
            Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
            Assert.Null(editor.FindControl<Image>("FrozenFrame")!.Source);
        });

    /// <summary>Exercises the review button through the crop pipeline and never publishes an empty result.</summary>
    /// <param name="timing">Initial mode controlling whether review uses the frozen frame or samples the desktop</param>
    [Theory]
    [InlineData(ScreenshotTiming.Live)]
    [InlineData(ScreenshotTiming.Frozen)]
    public Task ReviewActionReadsTheSelectionBeforeOpeningAnyDraft(ScreenshotTiming timing) =>
        InEditorAsync(timing, async (window, editor, source, scenario, settings, token) =>
        {
            var writes = 0;
            scenario.Recognize = _ => Task.FromResult(OcrResult.Success(" ", "fixture"));
            scenario.Clipboard.TextWrite = _ =>
            {
                writes++;
                return Task.CompletedTask;
            };
            Select(window);
            Click(window, editor, "TextGoal");
            window.UpdateLayout();
            Click(window, editor, "ReviewTextButton");
            await WaitForRetryAsync(window, editor, source, token);
            Assert.Equal(1, scenario.OcrCalls);
            Assert.Equal(0, writes);
            Assert.Equal(FeedbackKind.Failure, Assert.Single(scenario.Feedback).Kind);
            Assert.False(editor.IsRecognizingText);
            Assert.Equal(new LocalizationService()["shot.retry.text"], editor.GetControl<TextBlock>("GoalStatus").Text);
            Click(window, editor, "CancelButton");
            await source.Finished.WaitAsync(token);
            Assert.Equal(0, writes);
        });

    /// <summary>Both capture paths export the top row even when tools must avoid a camera housing.</summary>
    /// <param name="timing">Initial mode that determines the expected source of the top row</param>
    [Theory]
    [InlineData(ScreenshotTiming.Live)]
    [InlineData(ScreenshotTiming.Frozen)]
    public Task FullScreenExportKeepsPixelsAboveTheToolbar(ScreenshotTiming timing) =>
        InEditorAsync(timing, async (window, editor, source, scenario, settings, token) =>
        {
            editor.SafeTopInset = 38;
            source.Color = SKColors.Green;
            var display = source.Bounds();
            Click(window, editor, "FullScreenButton");
            window.UpdateLayout();
            Click(window, editor, "SaveButton");
            await source.Finished.WaitAsync(token);
            Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
            using var png = SKBitmap.Decode(Assert.Single(Directory.GetFiles(settings.ScreenshotFolder)));
            Assert.Equal(new SKSizeI(display.Width, display.Height), png.Info.Size);
            Assert.Equal(timing == ScreenshotTiming.Live ? SKColors.Green : SKColors.Red, png.GetPixel(display.Width / 2, 0));
        });

    /// <summary>The editor can return to the shortcut or acquire new pixels without moving the crop.</summary>
    /// <param name="initial">Capture mode before the toolbar command is invoked</param>
    /// <param name="command">Editor button name selecting shortcut, live, or newly frozen pixels</param>
    [Theory]
    [InlineData(ScreenshotTiming.Live, "ShortcutFrame")]
    [InlineData(ScreenshotTiming.Frozen, "LiveFrame")]
    [InlineData(ScreenshotTiming.Live, "FreezeNow")]
    public Task TimingButtonsChangeTheActualExport(ScreenshotTiming initial, string command) =>
        InEditorAsync(initial, async (window, editor, source, scenario, settings, token) =>
        {
            Select(window);
            source.Color = SKColors.Green;
            Click(window, editor, command);
            if (command == "FreezeNow")
            {
                Assert.False(window.IsVisible);
                while (!window.IsVisible)
                {
                    await Task.Delay(10, token);
                }
                window.UpdateLayout();
                source.Color = SKColors.Blue;
            }
            Click(window, editor, "SaveButton");
            await source.Finished.WaitAsync(token);
            Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
            using var png = SKBitmap.Decode(Assert.Single(Directory.GetFiles(settings.ScreenshotFolder)));
            Assert.Equal(new SKSizeI(120, 80), png.Info.Size);
            Assert.Equal(command == "ShortcutFrame" ? SKColors.Red : SKColors.Green, png.GetPixel(10, 10));
            Assert.Equal(command == "ShortcutFrame" ? 1 : 2, source.Count);
            Assert.Equal(initial, settings.ScreenshotTiming);
        });

    /// <summary>Start only on request, keep marks editable and commit the last scrub position even on immediate Escape.</summary>
    [Fact]
    public Task BurstCapturesTheSelectionAndExportsOnlyTheChosenFrame() =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, _, token) =>
        {
            var writes = new List<byte[]>();
            scenario.Clipboard.ImageWrite = bytes => { writes.Add(bytes); return Task.CompletedTask; };
            Select(window);
            var slider = editor.FindControl<Slider>("RecentSlider")!;
            Assert.False(slider.IsEffectivelyVisible);
            Assert.Equal(1, source.Count);
            source.ColorForRead = index => index switch { 2 => SKColors.Green, 3 => SKColors.Blue, _ => SKColors.Yellow };
            var states = new List<bool>();
            editor.RecordingChanged += states.Add;
            Click(window, editor, "BurstButton");
            Assert.False(window.IsVisible);
            Assert.True(editor.IsTakingBurst);
            // Wait for two completed yellow samples even when stop discards the in-flight read.
            while (source.Count < 6)
            {
                await Task.Delay(10, token);
            }
            Assert.True(editor.FinishRecording());
            while (!window.IsVisible)
            {
                await Task.Delay(10, token);
            }
            window.UpdateLayout();
            Assert.Equal([true, false], states);
            Assert.True(slider.IsEffectivelyVisible);
            AssertThumbFits(slider);
            Assert.True(slider.Maximum >= 3);
            Assert.Equal(slider.Maximum, slider.Value);
            Assert.Empty(writes);
            Assert.Equal(new Size(120, 80), editor.FindControl<Image>("FrozenFrame")!.Bounds.Size);
            var preview = editor.FindControl<Image>("FrozenFrame")!.Source;
            var timestamp = editor.FindControl<TextBlock>("RecentTime")!.Text;
            // Resize the editor inside its headless host. The virtual window manager can
            // leave the top-level bounds unchanged after a hide and show cycle.
            var surface = editor.FindControl<Canvas>("Surface")!;
            var originalSize = surface.Bounds.Size;
            editor.Width = originalSize.Width - 48;
            editor.Height = originalSize.Height - 24;
            window.UpdateLayout();
            Assert.Equal(new Size(originalSize.Width - 48, originalSize.Height - 24), surface.Bounds.Size);
            slider.Value--;
            window.UpdateLayout();
            Assert.NotEqual(timestamp, editor.FindControl<TextBlock>("RecentTime")!.Text);
            Assert.Equal(editor.FindControl<TextBlock>("RecentTime")!.Text, editor.FindControl<TextBlock>("ModeLabel")!.Text);
            Assert.Same(preview, editor.FindControl<Image>("FrozenFrame")!.Source);
            Assert.Equal(new Rect(
                x: 30,
                y: 50,
                width: 120,
                height: 80), editor.FindControl<Image>("FrozenFrame")!.Bounds);
            editor.Width = double.NaN;
            editor.Height = double.NaN;
            window.UpdateLayout();
            Assert.Equal(originalSize, surface.Bounds.Size);
            var reads = source.Count;
            window.MouseDown(new Point(90, 90), MouseButton.Left);
            window.MouseMove(new Point(112, 95), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(112, 95), MouseButton.Left);
            Assert.Equal(new Rect(
                x: 30,
                y: 50,
                width: 120,
                height: 80), editor.FindControl<Control>("Marquee")!.Bounds);
            Click(window, editor, "MarkupGoal");
            window.UpdateLayout();
            Click(window, editor, "RedactButton");
            window.MouseDown(new Point(75, 85), MouseButton.Left);
            window.MouseMove(new Point(104, 119), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(104, 119), MouseButton.Left);
            slider.Value = 0;
            Assert.False(editor.FindControl<Button>("PreviousFrame")!.IsEnabled);
            slider.Value = 2;
            Assert.True(editor.FindControl<Button>("PreviousFrame")!.IsEnabled);
            slider.Value = slider.Maximum;
            Assert.False(editor.FindControl<Button>("NextFrame")!.IsEnabled);
            slider.Value = 1;
            Assert.True(editor.FindControl<Button>("NextFrame")!.IsEnabled);
            slider.Value = 2;
            Click(window, editor, "PreviousFrame");
            Assert.Equal(1, slider.Value);
            await editor.HandleEscapeAsync();
            await source.Finished.WaitAsync(token);
            Assert.Equal(reads, source.Count);
            using var png = SKBitmap.Decode(Assert.Single(writes));
            Assert.Equal(new SKSizeI(120, 80), png.Info.Size);
            Assert.Equal(SKColors.Blue, png.GetPixel(10, 10));
            Assert.Equal(SKColors.Black, png.GetPixel(50, 40));
            Assert.Null(editor.FindControl<Image>("FrozenFrame")!.Source);
        });

    /// <summary>Discarding a burst must not close the editor or alter the selected original frame.</summary>
    [Fact]
    public Task DiscardBurstRestoresThePreviousSourceAndLeavesTheSelectionUsable() =>
        InEditorAsync(ScreenshotTiming.Frozen, async (window, editor, source, scenario, settings, token) =>
        {
            Select(window);
            source.Color = SKColors.Green;
            Click(window, editor, "BurstButton");
            editor.DiscardRecording();
            while (!window.IsVisible)
            {
                await Task.Delay(10, token);
            }
            window.UpdateLayout();
            Assert.False(editor.IsTakingBurst);
            Assert.False(editor.FindControl<Grid>("RecentBar")!.IsVisible);
            Assert.Empty(scenario.Feedback);
            Click(window, editor, "SaveButton");
            await source.Finished.WaitAsync(token);
            using var png = SKBitmap.Decode(Assert.Single(Directory.GetFiles(settings.ScreenshotFolder)));
            Assert.Equal(SKColors.Red, png.GetPixel(10, 10));
        });

    /// <summary>A failed fresh read must never silently export the old frame. A valid choice recovers in place.</summary>
    [Fact]
    public Task MissingFrameRequiresAValidChoiceBeforeSaving() =>
        InEditorAsync(ScreenshotTiming.Frozen, async (window, editor, source, scenario, settings, token) =>
        {
            Select(window);
            source.Missing = true;
            Click(window, editor, "FreezeNow");
            while (!window.IsVisible)
            {
                await Task.Delay(10, token);
            }
            await editor.HandleEscapeAsync();
            Assert.False(source.Finished.IsCompleted);
            Assert.False(editor.FindControl<Grid>("Outputs")!.IsEnabled);
            Assert.Empty(scenario.Feedback);
            source.Missing = false;
            Click(window, editor, "LiveFrame");
            source.Color = SKColors.Yellow;
            Click(window, editor, "SaveButton");
            await source.Finished.WaitAsync(token);
            using var png = SKBitmap.Decode(Assert.Single(Directory.GetFiles(settings.ScreenshotFolder)));
            Assert.Equal(SKColors.Yellow, png.GetPixel(10, 10));
        });

    /// <summary>When a later read fails, show the interruption and still offer the completed prefix.</summary>
    [Fact]
    public Task PartialBurstKeepsCompletedPixelsWithoutRecapturing() =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, settings, token) =>
        {
            Select(window);
            source.ColorForRead = index => index == 2 ? SKColors.Blue : throw new InvalidDataException();
            Click(window, editor, "BurstButton");
            while (!window.IsVisible)
            {
                await Task.Delay(10, token);
            }
            window.UpdateLayout();
            Assert.Equal("Burst interrupted", editor.FindControl<TextBlock>("ModeLabel")!.Text);
            Assert.False(editor.FindControl<Slider>("RecentSlider")!.IsEnabled);
            Click(window, editor, "SaveButton");
            await source.Finished.WaitAsync(token);
            Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
            using var png = SKBitmap.Decode(Assert.Single(Directory.GetFiles(settings.ScreenshotFolder)));
            Assert.Equal(SKColors.Blue, png.GetPixel(10, 10));
        });

    /// <summary>The saved mask must start at the same column as the preview on a fractional Retina selection.</summary>
    [Fact]
    public async Task FractionalBurstRedactionUsesTheDisplayedCrop()
    {
        var area = new CaptureArea(
            Display: new PixelRect(
                x: 0,
                y: 0,
                width: 100,
                height: 100),
            ScreenCount: 1,
            NativeRegion: true,
            Origin: default,
            Scaling: 1,
            Viewport: new Size(100, 100),
            Selection: new Rect(
                x: 10.5,
                y: 10,
                width: 20,
                height: 20));
        using var bitmap = new SKBitmap(40, 40);
        bitmap.Erase(SKColors.White);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var recorder = new SKPictureRecorder();
        using var black = new SKPaint { Color = SKColors.Black };
        var canvas = recorder.BeginRecording(new SKRect(
            left: 0,
            top: 0,
            right: 100,
            bottom: 100));
        canvas.DrawRect(
            x: 15,
            y: 11,
            w: 10,
            h: 15,
            paint: black);
        using var mask = recorder.EndRecording();
        using var saved = SKBitmap.Decode(await area.AnnotateBurstAsync(png.ToArray(), mask, default));
        Assert.Equal(SKColors.White, saved.GetPixel(8, 10));
        Assert.Equal(SKColors.Black, saved.GetPixel(9, 10));
        Assert.Equal(SKColors.Black, saved.GetPixel(28, 10));
        Assert.Equal(SKColors.White, saved.GetPixel(29, 10));
    }

    /// <summary>A user can interrupt a hidden freeze and resume editing the same picture.</summary>
    [Fact]
    public Task SecondShortcutCancelsAStalledFreezeWithoutLosingTheOriginal() =>
        InEditorAsync(ScreenshotTiming.Frozen, async (window, editor, source, scenario, settings, token) =>
        {
            Select(window);
            source.Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            source.Block = true;
            Click(window, editor, "FreezeNow");
            await source.Started.Task.WaitAsync(token);
            Assert.True(editor.CancelPendingFrame());
            while (!window.IsVisible)
            {
                await Task.Delay(10, token);
            }
            Assert.True(source.Aborted);
            Assert.False(editor.CancelPendingFrame());
            window.UpdateLayout();
            Click(window, editor, "SaveButton");
            await source.Finished.WaitAsync(token);
            Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
            using var png = SKBitmap.Decode(Assert.Single(Directory.GetFiles(settings.ScreenshotFolder)));
            Assert.Equal(SKColors.Red, png.GetPixel(10, 10));
        });

    /// <summary>A canceled fresh capture must release the hidden host without resurrecting it or publishing a file.</summary>
    [Fact]
    public Task ShutdownDuringFreezeDoesNotReopenTheEditor() =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, settings, token) =>
        {
            Select(window);
            source.Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            source.Block = true;
            Click(window, editor, "FreezeNow");
            await source.Started.Task.WaitAsync(token);
            await editor.StopAsync().WaitAsync(token);
            Assert.True(source.Aborted);
            Assert.False(window.IsVisible);
            Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
            Assert.Empty(scenario.Feedback);
        });

    /// <summary>Closing an empty selection must not recapture the desktop or alter the clipboard.</summary>
    [Fact]
    public Task EscapeWithoutAnAreaDiscardsTheSession() =>
        InEditorAsync(ScreenshotTiming.Live, async (_, editor, source, scenario, _, token) =>
        {
            await editor.HandleEscapeAsync();
            await source.Finished.WaitAsync(token);
            Assert.Equal(1, source.Count); // No new capture after the initial shortcut frame.
            Assert.Empty(scenario.Feedback);
        });

    /// <summary>File export bypasses the picker, clipboard and OCR, and respects the selected format.</summary>
    /// <param name="format">Screenshot format selected for file export</param>
    /// <param name="encoded">Expected format detected by the decoder</param>
    [Theory]
    [InlineData(ScreenshotFormat.Png, SKEncodedImageFormat.Png)]
    [InlineData(ScreenshotFormat.Jpeg, SKEncodedImageFormat.Jpeg)]
    [InlineData(ScreenshotFormat.WebP, SKEncodedImageFormat.Webp)]
    public Task SaveButtonUsesOneConfiguredDestination(ScreenshotFormat format, SKEncodedImageFormat encoded) =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, settings, token) =>
        {
            Select(window);
            if (format != ScreenshotFormat.Png)
            {
                Click(window, editor, "ExportOptions");
                Assert.True(editor.FindControl<Button>("ExportOptions")!.Flyout!.IsOpen);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                var save = editor.FindControl<Button>("SaveWithOptions")!;
                var before = save.TranslatePoint(default, window)!.Value;
                Click(window, editor, "Still" + format);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                Assert.Equal(before, save.TranslatePoint(default, window)!.Value);
            }
            Assert.True(editor.FindControl<RadioButton>("Still" + format)!.IsChecked);
            Assert.Equal(format != ScreenshotFormat.Png, editor.FindControl<Grid>("QualityControls")!.IsVisible);
            if (format != ScreenshotFormat.Png)
            {
                AssertThumbFits(editor.FindControl<Slider>("ExportQuality")!);
            }
            Assert.Equal(ScreenshotFormat.Png, settings.ScreenshotFormat);
            var copied = false;
            scenario.Clipboard.ImageWrite = _ => { copied = true; return Task.CompletedTask; };
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            var command = format == ScreenshotFormat.Png ? "SaveButton" : "SaveWithOptions";
            var button = editor.FindControl<Button>(command)!;
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            var target = window.InputHitTest(point) as Visual;
            Assert.True(target?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault() == button,
                $"{command} center {point.X:0},{point.Y:0} observed {target?.GetType().Name}");
            Click(window, editor, command);
            Assert.False(window.IsVisible);
            await source.Finished.WaitAsync(token);
            Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
            var file = Assert.Single(Directory.GetFiles(settings.ScreenshotFolder));
            Assert.Equal("." + CaptureExport.Extension(format), Path.GetExtension(file));
            using var codec = SKCodec.Create(file);
            Assert.Equal(encoded, codec.EncodedFormat);
            Assert.Equal(new SKSizeI(120, 80), codec.Info.Size);
            Assert.False(copied);
            Assert.Equal(0, scenario.OcrCalls);
        });

    /// <summary>The format follows the last explicit choice across menus and profiles even without starting a recording.</summary>
    [Fact]
    public Task RecordingFormatSurvivesDismissalAndReopeningInBothDirections() =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, settings, token) =>
        {
            Select(window);
            Click(window, editor, "RecordingGoal");
            foreach (var gif in new[] { true, false })
            {
                Click(window, editor, "RecordingOptions");
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                var name = gif ? "RecordGif" : "RecordWebP";
                var button = editor.FindControl<RadioButton>(name)!;
                Assert.False(button.IsChecked);
                var start = editor.FindControl<Button>("StartRecording")!;
                AssertThumbFits(editor.FindControl<Slider>("Duration")!);
                if (gif)
                {
                    AssertThumbFits(editor.FindControl<Slider>("RecordingQuality")!);
                }
                var before = start.TranslatePoint(default, window)!.Value;
                Click(window, editor, name);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                Assert.Equal(before, start.TranslatePoint(default, window)!.Value);
                Assert.True(button.IsChecked);
                editor.FindControl<ComboBox>("RecordingRate")!.SelectedIndex = gif ? 1 : 2;
                Assert.Equal(gif ? 10 : 15, settings.RecordingFramesPerSecond);
                Assert.Contains(gif ? "10 fps" : "15 fps", editor.FindControl<TextBlock>("AnimationInfo")!.Text);
                var target = settings.ScreenshotFolder;
                var saveAs = editor.FindControl<CheckBox>("RecordingSaveAs")!;
                Assert.True(saveAs.IsVisible);
                saveAs.IsChecked = true;
                Assert.False(editor.FindControl<TextBlock>("RecordingFolder")!.IsVisible);
                Assert.Equal(target, settings.ScreenshotFolder);
                Assert.False(settings.AskWhereToSave);
                saveAs.IsChecked = false;
                editor.FindControl<Slider>("Duration")!.Value = 15;
                editor.FindControl<Slider>("RecordingQuality")!.Value = 72;
                await editor.HandleEscapeAsync();
                Assert.False(editor.FindControl<Button>("RecordingOptions")!.Flyout!.IsOpen);
                Assert.Equal(gif, settings.RecordGif);
                Assert.Equal(!gif, editor.FindControl<Grid>("RecordingQualityControls")!.IsVisible);
                Assert.Contains(gif ? "GIF" : "WebP", editor.FindControl<TextBlock>("RecordTime")!.Text);
                var restored = JsonSerializer.Deserialize(JsonSerializer.Serialize(settings, AppJson.SettingsType),
                    AppJson.SettingsType)!;
                var reopened = new ScreenshotOverlayWindow(
                    screenCapture: source,
                    l10n: new LocalizationService(),
                    saveService: scenario.Capture,
                    settings: restored,
                    feedback: scenario);
                Assert.True(reopened.FindControl<RadioButton>(name)!.IsChecked);
                Assert.False(reopened.FindControl<RadioButton>(gif ? "RecordWebP" : "RecordGif")!.IsChecked);
                Assert.Contains(gif ? "GIF" : "WebP", reopened.FindControl<TextBlock>("RecordTime")!.Text);
                Assert.Equal(5, reopened.FindControl<Slider>("Duration")!.Value);
                Assert.Equal(100, reopened.FindControl<Slider>("RecordingQuality")!.Value);
                Assert.Equal(gif ? 1 : 2, reopened.FindControl<ComboBox>("RecordingRate")!.SelectedIndex);
                Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
                window.UpdateLayout();
            }
            Click(window, editor, "CancelButton");
            await source.Finished.WaitAsync(token);
        });

    /// <summary>Even with a frozen background, the recording button samples changing live pixels and honors early stop.</summary>
    /// <param name="gif">Selects GIF and exercises its options when true, or uses the default animated WebP format when false</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RecordingUsesLiveFramesAndStopsOnTheSecondShortcut(bool gif) =>
        InEditorAsync(ScreenshotTiming.Frozen, async (window, editor, source, scenario, settings, token) =>
        {
            Select(window);
            Click(window, editor, "RecordingGoal");
            if (gif)
            {
                Click(window, editor, "RecordingOptions");
                var menu = editor.FindControl<Button>("RecordingOptions")!.Flyout!;
                Assert.True(menu.IsOpen);
                Assert.True(editor.FindControl<Grid>("RecordingQualityControls")!.IsVisible);
                editor.FindControl<Slider>("RecordingQuality")!.Value = 80;
                Assert.Equal("80%", editor.FindControl<TextBlock>("RecordingQualityValue")!.Text);
                Assert.Equal(100, settings.ScreenshotQuality);
                editor.FindControl<RadioButton>("RecordGif")!.IsChecked = true;
                Assert.False(editor.FindControl<Grid>("RecordingQualityControls")!.IsVisible);
                editor.FindControl<Slider>("Duration")!.Value = 12;
                var caption = editor.FindControl<TextBlock>("RecordTime")!.Text;
                Assert.Contains("GIF", caption);
                Assert.Contains("12", caption);
                Assert.True(settings.RecordGif);
                Assert.Equal(5, settings.RecordingSeconds);
                await editor.HandleEscapeAsync();
                Assert.False(menu.IsOpen);
                Assert.False(source.Finished.IsCompleted);
                window.UpdateLayout();
            }
            source.ColorForRead = index => index == 2 ? SKColors.Green : SKColors.Blue;
            Click(window, editor, "RecordButton");
            while (source.Count < 4)
            {
                await Task.Delay(10, token);
            }
            Assert.True(editor.FinishRecording());
            await source.Finished.WaitAsync(token);
            Assert.False(editor.FinishRecording());
            Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
            var file = Assert.Single(Directory.GetFiles(settings.ScreenshotFolder));
            using var codec = SKCodec.Create(file);
            Assert.Equal(gif ? ".gif" : ".webp", Path.GetExtension(file));
            Assert.Equal(gif ? SKEncodedImageFormat.Gif : SKEncodedImageFormat.Webp, codec.EncodedFormat);
            Assert.Equal(new SKSizeI(120, 80), codec.Info.Size);
            Assert.True(codec.FrameCount >= 2);
            using var pixels = new SKBitmap(codec.Info);
            Assert.Equal(SKCodecResult.Success, codec.GetPixels(pixels.Info, pixels.GetPixels(), new SKCodecOptions(0)));
            Assert.Equal(SKColors.Green, pixels.GetPixel(10, 10));
            Assert.Equal(SKCodecResult.Success, codec.GetPixels(pixels.Info, pixels.GetPixels(), new SKCodecOptions(1)));
            Assert.Equal(SKColors.Blue, pixels.GetPixel(10, 10));
        });

    /// <summary>Quitting during a pending native read must cancel it and leave no partial file.</summary>
    [Fact]
    public Task ShutdownCancelsRecordingAndRemovesThePartialOutput() =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, settings, token) =>
        {
            Select(window);
            Click(window, editor, "RecordingGoal");
            source.Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            source.Block = true;
            Click(window, editor, "RecordButton");
            await source.Started.Task.WaitAsync(token);
            await editor.StopAsync().WaitAsync(token);
            Assert.True(source.Aborted);
            Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
            Assert.Empty(scenario.Feedback);
        });

    /// <summary>Checks native Mac coordinates on a Retina monitor to the left of the primary display.</summary>
    [Fact]
    public async Task FrozenRetinaCropAndLiveRegionUseTheSameGlobalSelection()
    {
        var source = new Frames();
        var area = new CaptureArea(
            Display: new PixelRect(
                x: -240,
                y: -100,
                width: 240,
                height: 160),
            ScreenCount: 2,
            NativeRegion: true,
            Origin: new PixelPoint(-240, -100),
            Scaling: 1,
            Viewport: new Size(240, 160),
            Selection: new Rect(
                x: 10,
                y: 22,
                width: 111,
                height: 63));
        var frozen = await CaptureArea.FreezeAsync(
            source: source,
            display: area.Display,
            screenCount: 2,
            nativeRegion: true,
            token: default);
        Assert.Equal(new Rect(
            x: -240,
            y: -100,
            width: 240,
            height: 160), source.Rectangle);
        source.Color = SKColors.Blue;
        using var first = SKBitmap.Decode(await area.ReadAsync(
            source: source,
            frozen: frozen,
            annotations: null,
            token: default));
        Assert.Equal(1, source.Count);
        using var current = SKBitmap.Decode(await area.ReadAsync(
            source: source,
            frozen: null,
            annotations: null,
            token: default));
        Assert.Equal(new Rect(
            x: -230,
            y: -78,
            width: 111,
            height: 63), source.Rectangle);
        Assert.Equal(new SKSizeI(222, 126), first.Info.Size);
        Assert.Equal(first.Info.Size, current.Info.Size);
        Assert.Equal(SKColors.Red, first.GetPixel(0, 0));
        Assert.Equal(SKColors.Blue, current.GetPixel(0, 0));
    }

    /// <summary>Prevents an incomplete monitor image from being stretched or substituted silently.</summary>
    [Fact]
    public async Task MissingMonitorFailsInsteadOfFallingBackToAnotherScreen()
    {
        var source = new Frames();
        await Assert.ThrowsAsync<UnmappedDesktopCaptureException>(() =>
            CaptureArea.FreezeAsync(
                source: source,
                display: new PixelRect(
                    x: -150,
                    y: 0,
                    width: 200,
                    height: 150),
                screenCount: 2,
                nativeRegion: false,
                token: default));
    }

    /// <summary>A display change must not silently trim a live selection or move its marks.</summary>
    [Fact]
    public async Task LiveCaptureRejectsAnAreaThatNoLongerFitsTheDesktop()
    {
        var source = new Frames { Bounds = () => new PixelRect(
            x: -320,
            y: 0,
            width: 640,
            height: 200) };
        var area = new CaptureArea(
            Display: new PixelRect(
                x: -320,
                y: 0,
                width: 320,
                height: 200),
            ScreenCount: 2,
            NativeRegion: false,
            Origin: new PixelPoint(-320, 0),
            Scaling: 1.25,
            Viewport: new Size(256, 160),
            Selection: new Rect(
                x: 8,
                y: 8,
                width: 80,
                height: 40));
        using var first = SKBitmap.Decode(await area.ReadAsync(
            source: source,
            frozen: null,
            annotations: null,
            token: default));
        Assert.Equal(new SKSizeI(100, 50), first.Info.Size);

        source.Bounds = () => new PixelRect(
            x: -280,
            y: 0,
            width: 600,
            height: 200);
        await Assert.ThrowsAsync<UnmappedDesktopCaptureException>(() =>
            area.ReadAsync(
                source: source,
                frozen: null,
                annotations: null,
                token: default));
    }

    /// <summary>A stop during the second capture must keep the first frame and leave a valid file.</summary>
    [Fact]
    public async Task EarlyStopKeepsACompletedFrame()
    {
        var source = new Frames();
        using var stop = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var output = new MemoryStream();
        var preview = await RegionRecording.WriteAsync(
            output: output,
            sample: async token =>
        {
            if (source.Count > 0)
            {
                stop.Cancel();
                token.ThrowIfCancellationRequested();
            }
            return (await source.CaptureScreenAsync(token))!.Png;
        },
            seconds: 5,
            quality: 85,
            stop: stop.Token,
            shutdown: timeout.Token);
        Assert.NotEmpty(preview);
        using var codec = SKCodec.Create(output);
        Assert.Equal(1, codec.FrameCount);
        Assert.Equal(SKEncodedImageFormat.Webp, codec.EncodedFormat);
    }

    /// <summary>The tray can cancel before the first frame without waiting on the desktop compositor.</summary>
    [Fact]
    public Task DiscardDuringStartupPreventsAcquisitionAndPublication() =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, settings, token) =>
        {
            var states = new List<bool>();
            editor.RecordingChanged += states.Add;
            Select(window);
            Click(window, editor, "RecordingGoal");
            Click(window, editor, "RecordButton");
            editor.DiscardRecording();
            await source.Finished.WaitAsync(token);
            Assert.Equal([true, false], states);
            Assert.Equal(1, source.Count); // No new capture after the initial shortcut frame.
            Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
            Assert.Empty(scenario.Feedback);
        });

    /// <summary>A lost source after frames reach the encoder leaves no published clip.</summary>
    [Fact]
    public Task RecordingSourceLossDoesNotPublishPartialOutput() =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, settings, token) =>
        {
            Select(window);
            Click(window, editor, "RecordingGoal");
            source.ColorForRead = index => index < 4 ? SKColors.Blue : throw new InvalidDataException();
            Click(window, editor, "RecordButton");
            await source.Finished.WaitAsync(token);
            Assert.Equal(3, source.Count);
            Assert.False(editor.IsRecording);
            Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
            Assert.Equal(FeedbackKind.Failure, Assert.Single(scenario.Feedback).Kind);
        });

    /// <summary>Verifies that no recording control is placed over the selected pixels, even on a scaled left monitor.</summary>
    [Fact]
    public void FullScreenReliesOnTrayAndSmallerRegionsKeepAnExternalStopControl()
    {
        var area = new CaptureArea(
            Display: new PixelRect(
                x: -1920,
                y: -180,
                width: 1920,
                height: 1080),
            ScreenCount: 2,
            NativeRegion: false,
            Origin: new PixelPoint(-1920, -180),
            Scaling: 1.5,
            Viewport: new Size(1280, 720),
            Selection: new Rect(
                x: 0,
                y: 0,
                width: 1280,
                height: 720));
        Assert.Null(RecordingIndicator.Place(area));
        var smaller = area with { Selection = new Rect(
            x: 0,
            y: 0,
            width: 960,
            height: 720) };
        var location = Assert.IsType<Rect>(RecordingIndicator.Place(smaller));
        Assert.False(smaller.DesktopRegion.Intersects(location));
        Assert.InRange(location.Right, -1920, 0);
    }

    /// <summary>Ask once across formats, remember only successful writes and keep newer choices made during the picker.</summary>
    [Fact]
    public async Task FirstSaveRemembersOnlyASuccessfulFolderChoice()
    {
        var root = Directory.CreateTempSubdirectory("capture-choice-");
        try
        {
            var settings = new AppSettings();
            using var data = new MemoryStream([1, 2, 3]);
            Assert.False(await CaptureDestination.SaveToPreferredFolderAsync(
                settings: settings,
                folder: "",
                extension: "png",
                source: data,
                chooseFolder: () => Task.FromResult<string?>(null),
                token: default));
            await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
                CaptureDestination.SaveToPreferredFolderAsync(
                    settings: settings,
                    folder: "",
                    extension: "png",
                    source: data,
                    chooseFolder: () => Task.FromResult<string?>("relative"),
                    token: default));
            using var failing = new InterruptedInput();
            await Assert.ThrowsAsync<IOException>(() => CaptureDestination.SaveToPreferredFolderAsync(
                settings: settings,
                folder: "",
                extension: "png",
                source: failing,
                chooseFolder: () => Task.FromResult<string?>(root.FullName),
                token: default));
            Assert.Empty(settings.ScreenshotFolder);
            Assert.Empty(Directory.GetFiles(root.FullName));
            var choices = 0;
            foreach (var format in new[] { "gif", "png", "webp" })
            {
                data.Position = 0;
                Assert.True(await CaptureDestination.SaveToPreferredFolderAsync(
                    settings: settings,
                    folder: settings.ScreenshotFolder,
                    extension: format,
                    source: data,
                    chooseFolder: () =>
                    {
                        choices++;
                        return Task.FromResult<string?>(root.FullName);
                    },
                    token: default));
                var file = Assert.Single(Directory.GetFiles(root.FullName, "*." + format));
                Assert.Equal(data.ToArray(), await File.ReadAllBytesAsync(file));
                Assert.Equal(root.FullName, settings.ScreenshotFolder);
            }
            Assert.Equal(1, choices);
            var restored = JsonSerializer.Deserialize(JsonSerializer.Serialize(settings, AppJson.SettingsType),
                AppJson.SettingsType)!;
            Assert.Equal(root.FullName, restored.ScreenshotFolder);
            settings.ScreenshotFolder = "";
            data.Position = 0;
            await CaptureDestination.SaveToPreferredFolderAsync(
                settings: settings,
                folder: "",
                extension: "gif",
                source: data,
                chooseFolder: () =>
            {
                settings.AskWhereToSave = true;
                return Task.FromResult<string?>(root.FullName);
            },
                token: default);
            Assert.Empty(settings.ScreenshotFolder);
        }
        finally
        {
            root.Delete(true);
        }
    }

    /// <summary>Failed replacement, a stale preset and an interrupted write must preserve the previous file.</summary>
    [Fact]
    public async Task FailedExportLeavesNoPartialFileAndKeepsTheOriginal()
    {
        var directory = Directory.CreateTempSubdirectory("capture-atomic-");
        try
        {
            var target = Path.Combine(directory.FullName, "existing.png");
            var original = new byte[] { 1, 2, 3 };
            await File.WriteAllBytesAsync(target, original);
            using var input = new MemoryStream([4, 5]);
            await Assert.ThrowsAsync<IOException>(() =>
                CaptureDestination.WriteLocalAsync(
                    path: target,
                    source: input,
                    overwrite: false,
                    token: default));
            await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
                CaptureDestination.SaveInFolderAsync(
                    folder: "relative",
                    extension: "png",
                    source: input,
                    token: default));
            using var failing = new InterruptedInput();
            await Assert.ThrowsAsync<IOException>(() =>
                CaptureDestination.WriteLocalAsync(
                    path: target,
                    source: failing,
                    overwrite: true,
                    token: default));
            Assert.Equal(original, await File.ReadAllBytesAsync(target));
            Assert.Single(Directory.GetFiles(directory.FullName));
            Assert.True(CaptureDestination.HasExtension("one.JPEG", "jpg"));
            Assert.False(CaptureDestination.HasExtension("one.jpg", "webp"));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    /// <summary>Cancellation frees the screenshot session even if a portal returns a stream later.</summary>
    [Fact]
    public async Task StalledProviderCannotRetainALateStream()
    {
        var pending = new TaskCompletionSource<Stream>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        var opening = CaptureDestination.OpenProviderAsync(pending.Task, cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => opening.WaitAsync(TimeSpan.FromSeconds(2)));
        using var late = new MemoryStream();
        pending.SetResult(late);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (late.CanWrite)
        {
            await Task.Delay(10, timeout.Token);
        }
        Assert.False(late.CanRead);
    }

    private sealed class InterruptedInput : MemoryStream
    {
        /// <summary>Simulates a read failure after a prefix has reached the temporary file.</summary>
        /// <param name="destination">Stream that receives the prefix before the simulated failure</param>
        /// <param name="bufferSize">Requested buffer size, ignored because the fixture writes a fixed prefix</param>
        /// <param name="cancellationToken">Cancellation token passed to the partial write</param>
        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            await destination.WriteAsync(new byte[] { 4, 5 }, cancellationToken);
            throw new IOException("Synthetic transfer failure.");
        }
    }

    /// <summary>Exercise the actual editor lifecycle in Avalonia headless with independent storage and input.</summary>
    /// <param name="timing">Capture mode when the headless editor opens</param>
    /// <param name="check">Scenario to run with the visible headless window and its fixture services</param>
    /// <param name="missingDestination">Whether the configured screenshot directory should be a nonexistent child of the temporary directory</param>
    /// <param name="testEncoder">Optional local encoder path exposed to the editor</param>
    /// <param name="captureHistory">Whether to retain synthetic history entries for clipboard assertions</param>
    private static async Task InEditorAsync(ScreenshotTiming timing, Func<Window, ScreenshotOverlayWindow, Frames,
        FeedbackCaptureTests.CaptureScenario, AppSettings, CancellationToken, Task> check, bool missingDestination = false,
        string? testEncoder = null, bool captureHistory = false, TimeProvider? clipboardClock = null)
    {
        var session = HeadlessTestHost.For<ScreenshotEditorTests.ScreenshotEditorApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        await session.Dispatch<bool>(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("capture-workflow-");
            await using var scenario = new FeedbackCaptureTests.CaptureScenario(captureHistory: captureHistory, clipboardClock: clipboardClock);
            var settings = new AppSettings
            {
                ScreenshotTiming = timing, ScreenshotFolder = directory.FullName, ScreenshotQuality = 100,
                ScreenshotEscSavesOcrText = false
            };
            if (missingDestination)
            {
                settings.ScreenshotFolder = Path.Combine(directory.FullName, "disconnected");
            }
            var source = new Frames();
            var opened = 0;
            var editor = new ScreenshotOverlayWindow(
                screenCapture: source,
                l10n: new LocalizationService(),
                saveService: scenario.Capture,
                settings: settings,
                feedback: scenario,
                mp4Path: () => testEncoder,
                writeMp4: RegionRecording.WriteMp4Async)
            {
                HostShown = () => opened++
            };
            var display = new Window();
            var bounds = display.Screens.Primary!.Bounds;
            display.Close();
            source.Bounds = () => bounds;
            var running = editor.RunAsync(_ => ValueTask.FromResult<PixelPoint?>(null));
            try
            {
                while (TopLevel.GetTopLevel(editor) is not Window { IsVisible: true } && !running.IsCompleted)
                {
                    await Task.Delay(10, token);
                }
                var window = Assert.IsType<Window>(TopLevel.GetTopLevel(editor));
                window.UpdateLayout();

                source.Finished = running;
                Assert.Equal(1, opened);
                await check(window, editor, source, scenario, settings, token);
                await running.WaitAsync(token);
                Assert.Equal(1, opened);
                return true;
            }
            finally
            {
                await editor.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
                directory.Delete(true);
            }
        }, CancellationToken.None);
    }

    /// <summary>Check the actual Fluent thumb, since a shorter slider can still arrange a full-height track.</summary>
    /// <param name="slider">Laid-out slider whose visible thumb must fit within its bounds</param>
    private static void AssertThumbFits(Slider slider)
    {
        var thumb = Assert.Single(slider.GetVisualDescendants().OfType<Thumb>(), t => t.IsEffectivelyVisible);
        var top = thumb.TranslatePoint(default, slider)!.Value.Y;
        Assert.True(top >= 0 && top + thumb.Bounds.Height <= slider.Bounds.Height,
            $"{slider.Name} overflow at {top} + {thumb.Bounds.Height} of {slider.Bounds.Height}");
    }

    /// <summary>Draws a region of known size inside both headless and scaled test displays.</summary>
    /// <param name="window">Headless window receiving the fixed crop gesture</param>
    private static void Select(Window window)
    {
        window.MouseDown(new Point(30, 50), MouseButton.Left);
        window.MouseMove(new Point(150, 130), RawInputModifiers.LeftMouseButton);
        window.MouseUp(new Point(150, 130), MouseButton.Left);
        window.UpdateLayout();

    }

    /// <summary>Resolves the laid-out toolbar button, including any wrapping onto a new row.</summary>
    /// <param name="window">Headless window receiving both pointer events</param>
    /// <param name="editor">Editor that owns the toolbar button</param>
    /// <param name="name">Button name in the editor markup</param>
    private static void Click(Window window, ScreenshotOverlayWindow editor, string name)
    {
        var button = editor.FindControl<Button>(name)!;
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    /// <summary>Supplies generated pixels only. Never accesses a clipboard, desktop or physical display.</summary>
    private sealed class Frames : IScreenCaptureService
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public SKColor Color = SKColors.Red;
        public Rect Rectangle;
        public Func<int, SKColor>? ColorForRead;
        public bool Missing;
        public bool Block;
        public bool Aborted;
        public NativeScreenCaptureWorker? Worker;
        public Task Finished = Task.CompletedTask;
        public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Func<PixelRect> Bounds = () => new PixelRect(
            x: 0,
            y: 0,
            width: 320,
            height: 200);

        /// <summary>Supplies a synthetic virtual desktop or a cancellable stalled capture.</summary>
        /// <param name="cancellationToken">Cancellation token that releases the simulated blocked read</param>
        /// <returns>Synthetic desktop PNG with its origin, or <see langword="null"/> when the fixture simulates an unavailable capture</returns>
        public async Task<ScreenCaptureResult?> CaptureScreenAsync(CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            if (Block)
            {
                try { await Task.Delay(Timeout.Infinite, cancellationToken); }
                finally { Aborted = cancellationToken.IsCancellationRequested; }
            }
            if (Missing)
            {
                return null;
            }
            var bounds = Bounds();
            var frame = Worker is null
                ? MakeFrame(bounds.Width, bounds.Height)
                : await Worker.TryRunAsync(() => MakeFrame(bounds.Width, bounds.Height), cancellationToken).ConfigureAwait(false);
            return frame is null ? null : frame with { DesktopOrigin = new ScreenPoint(bounds.X, bounds.Y) };
        }

        /// <summary>Emulates macOS region capture at two native pixels per point.</summary>
        /// <param name="x">Requested left edge in desktop points</param>
        /// <param name="y">Requested top edge in desktop points</param>
        /// <param name="width">Requested region width in desktop points</param>
        /// <param name="height">Requested region height in desktop points</param>
        /// <param name="cancellationToken">Cancellation token accepted by the fixture but unused for this immediate read</param>
        /// <returns>Generated PNG with twice the truncated width and height in pixels</returns>
        public Task<ScreenCaptureResult?> CaptureRegionAsync(double x, double y, double width, double height,
            CancellationToken cancellationToken = default)
        {
            Rectangle = new Rect(
                x: x,
                y: y,
                width: width,
                height: height);
            return Task.FromResult<ScreenCaptureResult?>(MakeFrame((int)width * 2, (int)height * 2));
        }

        /// <summary>Counts a frame only after its color has been sampled.</summary>
        /// <param name="width">Generated PNG width in pixels</param>
        /// <param name="height">Generated PNG height in pixels</param>
        /// <returns>Encoded synthetic frame with its pixel dimensions</returns>
        private ScreenCaptureResult MakeFrame(int width, int height)
        {
            using var bitmap = new SKBitmap(width, height);
            bitmap.Erase(ColorForRead?.Invoke(Count + 1) ?? Color);
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            Interlocked.Increment(ref _count);
            return new ScreenCaptureResult(encoded.ToArray(), width, height);
        }
    }
}
