using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed partial class CaptureWorkflowTests
{
    /// <summary>A temporarily clipped annotation canvas must never expose the original pixels under a redaction.</summary>
    /// <param name="pendingLayout">Whether to leave the editor resize awaiting layout when the export is requested</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task BurstStripAndStillWaitForTheEntireMaskAfterViewportShrink(bool pendingLayout) =>
        InEditorAsync(ScreenshotTiming.Frozen, async (window, editor, source, scenario, _, token) =>
        {
            var writes = new List<byte[]>();
            scenario.Clipboard.ImageWrite = bytes => { writes.Add(bytes); return Task.CompletedTask; };
            await CaptureStripAsync(
                window: window,
                editor: editor,
                source: source,
                token: token);
            Click(window, editor, "MarkupGoal");
            window.UpdateLayout();
            Click(window, editor, "RedactButton");
            window.MouseDown(new Point(105, 85), MouseButton.Left);
            window.MouseMove(new Point(141, 119), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(141, 119), MouseButton.Left);
            editor.Width = 98;
            if (!pendingLayout)
            {
                window.UpdateLayout();
            }
            editor.GetControl<Button>("OpenBurstStrip").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.False(editor.GetControl<Grid>("BurstStripLayer").IsVisible);
            Assert.True(editor.GetControl<Canvas>("Surface").Bounds.Width < 105);
            editor.Width = double.NaN;
            window.UpdateLayout();
            editor.Width = 98;
            if (!pendingLayout)
            {
                window.UpdateLayout();
            }
            await editor.HandleEscapeAsync();
            Assert.Empty(writes);
            Assert.True(editor.GetControl<Border>("ClippedMarksNotice").IsEffectivelyVisible);
            Assert.True(window.IsVisible);

            editor.Width = double.NaN;
            window.UpdateLayout();
            Assert.False(editor.GetControl<Border>("ClippedMarksNotice").IsVisible);
            var view = await OpenStripAsync(window, editor, token);
            ClickStrip(window, view, "UseFrameButton");
            await editor.HandleEscapeAsync();
            await source.Finished.WaitAsync(token);
            using var png = SKBitmap.Decode(Assert.Single(writes));
            Assert.Equal(SKColors.Black, png.GetPixel(95, 50));
        });

    /// <summary>One physical Escape dismisses just the strip. A second press confirms the chosen still.</summary>
    [Fact]
    public Task BurstStripEscapeRepeatNeverCopiesAndChoosingAFrameReplacesLiveInput() =>
        InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, settings, token) =>
        {
            var writes = new List<byte[]>();
            scenario.Clipboard.ImageWrite = bytes => { writes.Add(bytes); return Task.CompletedTask; };
            editor.SafeTopInset = 42;
            await CaptureStripAsync(
                window: window,
                editor: editor,
                source: source,
                token: token);
            var reads = source.Count;
            var slider = editor.GetControl<Slider>("RecentSlider");
            var view = await OpenStripAsync(window, editor, token);
            Assert.True(view.TranslatePoint(default, window)!.Value.Y >= editor.SafeTopInset + 12);
            Assert.False(editor.GetControl<Canvas>("Surface").IsEffectivelyEnabled);
            var previous = view.GetControl<Image>("PreviewImage").Source;
            PressStripKey(window, Key.Left, PhysicalKey.ArrowLeft);
            Assert.Equal(slider.Maximum - 1, view.SelectedIndex);
            Assert.Same(previous, view.GetControl<Image>("PreviewImage").Source);
            PressStripKey(window, Key.Home, PhysicalKey.Home);
            Assert.Equal(0, view.SelectedIndex);

            window.KeyPress(
                key: Key.Escape,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Escape,
                keySymbol: null);
            var other = new Window();
            other.Show();
            other.Activate();
            other.Close();
            window.Activate();
            editor.Focus();
            window.KeyPress(
                key: Key.Escape,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Escape,
                keySymbol: null);
            window.KeyRelease(
                key: Key.Escape,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Escape,
                keySymbol: null);
            await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
            Assert.False(view.IsEffectivelyVisible);
            Assert.Null(view.GetControl<Image>("PreviewImage").Source);
            Assert.Equal(slider.Maximum, slider.Value);
            Assert.True(window.IsVisible);
            Assert.False(source.Finished.IsCompleted);
            Assert.Empty(writes);

            Click(window, editor, "LiveFrame");
            Assert.False(editor.GetControl<Image>("FrozenFrame").IsVisible);
            view = await OpenStripAsync(window, editor, token);
            Assert.Equal(slider.Value, view.SelectedIndex);
            ClickStrip(window, view, "UseFrameButton");
            // Confirmation may close the headless top-level before release.
            window.KeyPress(
                key: Key.Escape,
                modifiers: RawInputModifiers.None,
                physicalKey: PhysicalKey.Escape,
                keySymbol: null);
            await source.Finished.WaitAsync(token);
            Assert.Equal(reads, source.Count);
            using var png = SKBitmap.Decode(Assert.Single(writes));
            Assert.Equal(SKColors.Yellow, png.GetPixel(10, 10));
            Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
        });

    /// <summary>Cancel, retry and decode the selected two frames. No output may expose the covered pixels.</summary>
    /// <param name="gif">Selects GIF when true or animated WebP when false</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task BurstStripExportsOnlyTheMarkedRangeAfterCancellationAndDestinationFailure(bool gif) =>
        InEditorAsync(ScreenshotTiming.Frozen, async (window, editor, source, scenario, settings, token) =>
        {
            var writes = 0;
            scenario.Clipboard.ImageWrite = _ => { writes++; return Task.CompletedTask; };
            await CaptureStripAsync(
                window: window,
                editor: editor,
                source: source,
                token: token);
            var reads = source.Count;
            Click(window, editor, "MarkupGoal");
            window.UpdateLayout();
            Click(window, editor, "RedactButton");
            window.MouseDown(new Point(75, 85), MouseButton.Left);
            window.MouseMove(new Point(104, 119), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(104, 119), MouseButton.Left);
            var view = await OpenStripAsync(window, editor, token);
            ClickStrip(window, view, gif ? "WebpButton" : "GifButton");
            ClickStrip(window, view, gif ? "GifButton" : "WebpButton");
            Assert.Equal(gif, settings.RecordGif);
            Assert.False(settings.RecordMp4);
            Assert.Equal(gif ? "GIF" : "WebP", view.Format);
            view.GetControl<Slider>("QualitySlider").Value = 100;
            view.FocusCurrent();
            PressStripKey(window, Key.Home, PhysicalKey.Home);
            PressStripKey(window, Key.Right, PhysicalKey.ArrowRight);
            ClickStrip(window, view, "StartHereButton");
            view.FocusCurrent();
            PressStripKey(window, Key.Right, PhysicalKey.ArrowRight);
            ClickStrip(window, view, "EndHereButton");
            Assert.Equal((1, 2), (view.FirstIndex, view.LastIndex));
            await WaitForStripAsync(window, () => view.GetControl<Button>("ExportButton").IsEffectivelyEnabled, token);
            var progress = editor.GetControl<Border>("BurstExportProgress");
            Task? cancelled = null;
            // Headless pointer dispatch can drain a tiny export before MouseUp returns. Cancel at admission.
            void CancelFirstExport()
            {
                Assert.True(progress.IsVisible);
                cancelled = editor.HandleEscapeAsync();
            }
            view.ExportRequested += CancelFirstExport;
            ClickStrip(window, view, "ExportButton");
            view.ExportRequested -= CancelFirstExport;
            Assert.NotNull(cancelled);
            await cancelled;
            await WaitForStripAsync(window, () => !progress.IsVisible, token);
            Assert.False(view.GetControl<TextBlock>("ExportStatus").IsVisible);

            ClickStrip(window, view, "ExportButton");
            await WaitForStripAsync(window, () => !progress.IsVisible, token);
            Assert.True(view.GetControl<TextBlock>("ExportStatus").IsEffectivelyVisible);
            Assert.Equal((1, 2), (view.FirstIndex, view.LastIndex));
            Assert.Equal(100, view.Quality);
            Assert.Empty(scenario.Feedback);
            Assert.False(Directory.Exists(settings.ScreenshotFolder));

            Directory.CreateDirectory(settings.ScreenshotFolder);
            ClickStrip(window, view, "ExportButton");
            await source.Finished.WaitAsync(token);
            Assert.Equal(0, writes);
            Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
            Assert.Equal(reads, source.Count);
            Assert.Null(view.GetControl<Image>("PreviewImage").Source);
            var path = Assert.Single(Directory.GetFiles(settings.ScreenshotFolder));
            Assert.Equal(gif ? ".gif" : ".webp", Path.GetExtension(path));
            using var codec = SKCodec.Create(File.OpenRead(path));
            Assert.Equal(2, codec.FrameCount);
            Assert.Equal(new SKSizeI(120, 80), codec.Info.Size);
            var info = codec.Info.WithColorType(SKColorType.Rgba8888)
                .WithAlphaType(gif ? SKAlphaType.Opaque : SKAlphaType.Unpremul);
            for (int index = 0; index < 2; index++)
            {
                using var bitmap = new SKBitmap(info);
                Assert.Equal(SKCodecResult.Success,
                    codec.GetPixels(
                        info: info,
                        pixels: bitmap.GetPixels(),
                        rowBytes: bitmap.RowBytes,
                        options: new SKCodecOptions(index)));
                Assert.Equal(index == 0 ? SKColors.Blue : SKColors.Yellow, bitmap.GetPixel(10, 10));
                Assert.Equal(SKColors.Black, bitmap.GetPixel(50, 40));
            }
        }, missingDestination: true);

    /// <summary>Export through the real editor, restore the preference and decode the marked H.264 frames.</summary>
    [Mp4CodecFact]
    public async Task BurstStripExportsAMarkedMp4WithoutNewScreenReads()
    {
        var encoder = Assert.IsType<string>(Environment.GetEnvironmentVariable(Mp4CodecIntegrationTests.EncoderVariable));
        byte[] video = [];
        await InEditorAsync(ScreenshotTiming.Live, async (window, editor, source, scenario, settings, token) =>
        {
            int writes = 0;
            scenario.Clipboard.ImageWrite = _ => { writes++; return Task.CompletedTask; };
            await CaptureStripAsync(
                window: window,
                editor: editor,
                source: source,
                token: token);
            var reads = source.Count;
            Click(window, editor, "MarkupGoal");
            window.UpdateLayout();
            Click(window, editor, "RedactButton");
            window.MouseDown(new Point(75, 85), MouseButton.Left);
            window.MouseMove(new Point(104, 119), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(104, 119), MouseButton.Left);
            var view = await OpenStripAsync(window, editor, token);
            ClickStrip(window, view, "Mp4Button");
            var restored = JsonSerializer.Deserialize(JsonSerializer.Serialize(settings, AppJson.SettingsType),
                AppJson.SettingsType)!;
            Assert.True(restored.RecordMp4);
            Assert.False(restored.RecordGif);
            view.FocusCurrent();
            PressStripKey(window, Key.Home, PhysicalKey.Home);
            PressStripKey(window, Key.Right, PhysicalKey.ArrowRight);
            ClickStrip(window, view, "StartHereButton");
            await WaitForStripAsync(window, () => view.GetControl<Button>("ExportButton").IsEffectivelyEnabled, token);
            ClickStrip(window, view, "ExportButton");
            await source.Finished.WaitAsync(token);
            Assert.Equal(0, writes);
            Assert.Equal(reads, source.Count);
            Assert.Equal(FeedbackKind.Success, Assert.Single(scenario.Feedback).Kind);
            var path = Assert.Single(Directory.GetFiles(settings.ScreenshotFolder));
            Assert.Equal(".mp4", Path.GetExtension(path));
            video = await File.ReadAllBytesAsync(path, token);
        }, testEncoder: encoder);

        // Decode a narrow band containing both an uncovered reference and the inside of the mask.
        var pixels = await BurstMp4IntegrationTests.InspectAsync(encoder, video, "-v", "error", "-nostdin", "-xerror",
            "-protocol_whitelist", "pipe", "-f", "mov", "-i", "pipe:0", "-map", "0:v:0",
            "-threads", "1", "-vf", "crop=60:2:0:40", "-f", "rawvideo", "-pix_fmt", "rgb24", "pipe:1");
        const int stride = 60 * 2 * 3;
        Assert.Equal(0, pixels.Length % stride);
        Assert.True(pixels.Length >= 2 * stride);
        Assert.True(pixels[32] > 170 && pixels[30] < 60 && pixels[31] < 60);
        int last = pixels.Length - stride;
        Assert.True(pixels[last + 30] > 170 && pixels[last + 31] > 170 && pixels[last + 32] < 60);
        for (int offset = 0; offset < pixels.Length; offset += stride)
        {
            Assert.True(pixels[offset + 165] < 32 && pixels[offset + 166] < 32 && pixels[offset + 167] < 32);
        }
    }

    /// <summary>Shutdown drains the pending encoder and never reopens the host or saves a partial file.</summary>
    [Fact]
    public Task BurstStripShutdownDuringExportReleasesTheView() =>
        InEditorAsync(ScreenshotTiming.Frozen, async (window, editor, source, scenario, settings, token) =>
        {
            await CaptureStripAsync(
                window: window,
                editor: editor,
                source: source,
                token: token);
            var view = await OpenStripAsync(window, editor, token);
            Task? closed = null;
            view.ExportRequested += () =>
            {
                Assert.True(editor.GetControl<Border>("BurstExportProgress").IsVisible);
                closed = editor.StopAsync();
            };
            ClickStrip(window, view, "ExportButton");
            Assert.NotNull(closed);
            await closed.WaitAsync(token);
            Assert.False(window.IsVisible);
            Assert.Null(view.GetControl<Image>("PreviewImage").Source);
            Assert.Empty(view.GetControl<StackPanel>("FrameStrip").Children);
            Assert.Empty(scenario.Feedback);
            Assert.Empty(Directory.GetFiles(settings.ScreenshotFolder));
        });

    /// <summary>Generate distinct first frames followed by a static tail using only the synthetic desktop.</summary>
    /// <param name="window">Headless window receiving the selection and recording gestures</param>
    /// <param name="editor">Editor that records and finishes the burst</param>
    /// <param name="source">Synthetic desktop source whose frame colors and read count the fixture controls</param>
    /// <param name="token">Cancellation token for waiting on capture and layout</param>
    private static async Task CaptureStripAsync(Window window, ScreenshotOverlayWindow editor, Frames source,
        CancellationToken token)
    {
        Select(window);
        source.ColorForRead = index => index switch { 2 => SKColors.Green, 3 => SKColors.Blue, _ => SKColors.Yellow };
        Click(window, editor, "BurstButton");
        while (source.Count < 6)
        {
            await Task.Delay(10, token);
        }
        Assert.True(editor.FinishRecording());
        await WaitForStripAsync(window, () => window.IsVisible, token);
        Assert.True(editor.GetControl<Slider>("RecentSlider").Maximum >= 3);
    }

    /// <summary>Open the production view through its toolbar button and await its first real preview.</summary>
    /// <param name="window">Headless window receiving input for the editor toolbar</param>
    /// <param name="editor">Editor that hosts the filmstrip</param>
    /// <param name="token">Cancellation token for waiting until filmstrip controls become usable</param>
    /// <returns>The visible filmstrip with its Use Frame action enabled</returns>
    private static async Task<BurstStripView> OpenStripAsync(Window window, ScreenshotOverlayWindow editor,
        CancellationToken token)
    {
        await WaitForStripAsync(window, () => editor.GetControl<Button>("OpenBurstStrip").IsEffectivelyEnabled, token);
        Click(window, editor, "OpenBurstStrip");
        var view = Assert.IsType<BurstStripView>(editor.GetControl<Border>("BurstStripHost").Child);
        await WaitForStripAsync(window, () => view.GetControl<Button>("UseFrameButton").IsEffectivelyEnabled, token);
        Assert.True(view.IsEffectivelyVisible);
        return view;
    }

    /// <summary>Drain layout and rendering after a real state transition without sleeping for an assumed frame rate.</summary>
    /// <param name="window">Headless window whose layout is updated after the transition</param>
    /// <param name="ready">Condition that signals the required filmstrip state</param>
    /// <param name="token">Cancellation token for polling the condition</param>
    private static async Task WaitForStripAsync(Window window, Func<bool> ready, CancellationToken token)
    {
        while (!ready())
        {
            await Task.Delay(10, token);
        }
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
    }

    /// <summary>Click the actual hit target, including child controls inside the filmstrip namescope.</summary>
    /// <param name="window">Headless window receiving pointer events</param>
    /// <param name="view">Filmstrip that owns the named button</param>
    /// <param name="name">Button name in the filmstrip namescope</param>
    private static void ClickStrip(Window window, BurstStripView view, string name)
    {
        var button = view.GetControl<Button>(name);
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Assert.True(button.IsEffectivelyEnabled && button.IsEffectivelyVisible, name);
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        var hit = window.InputHitTest(point) as Visual;
        Assert.True(hit?.GetSelfAndVisualAncestors().OfType<Button>().FirstOrDefault() == button,
            $"{name} missed at {point} with {hit?.GetType().Name}.");
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
    }

    /// <summary>Press and release through Avalonia's keyboard input route.</summary>
    /// <param name="window">Headless window receiving both key events</param>
    /// <param name="key">Logical key sent to Avalonia</param>
    /// <param name="physicalKey">Physical key reported for the press and release</param>
    private static void PressStripKey(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(
            key: key,
            modifiers: RawInputModifiers.None,
            physicalKey: physicalKey,
            keySymbol: null);
        window.KeyRelease(
            key: key,
            modifiers: RawInputModifiers.None,
            physicalKey: physicalKey,
            keySymbol: null);
    }
}
