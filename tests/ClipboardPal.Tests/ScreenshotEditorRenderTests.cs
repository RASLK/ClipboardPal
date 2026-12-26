using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using SkiaSharp;
using Bitmap = Avalonia.Media.Imaging.Bitmap;

namespace ClipboardPal.Tests;

public sealed partial class ScreenshotEditorTests
{
    /// <summary>Renders all four capture goals over one generated display without desktop input or clipboard writes.</summary>
    [Fact]
    public async Task EditorGoalsRenderTheSameSyntheticFrame()
    {
        var session = HeadlessTestHost.For<ScreenshotEditorApplication>();
        await session.Dispatch(() =>
        {
            var text = new LocalizationService();
            text.SetLanguage(UiLanguage.Russian);
            var settings = new AppSettings { ReducePanelMotion = true, ScreenshotTiming = ScreenshotTiming.Frozen };
            var editor = new ScreenshotOverlayWindow(
                screenCapture: null!,
                l10n: text,
                saveService: null!,
                settings: settings,
                feedback: null!);
            editor.ConfigureFrameBar();
            using var background = DrawEditorFixture();
            var preview = editor.GetControl<Image>("FrozenFrame");
            preview.Source = background;
            preview.IsVisible = true;
            var window = new Window { Width = 1180, Height = 750, Content = editor };
            window.Show();
            try
            {
                window.UpdateLayout();
                Drag(window, new Point(172, 142), new Point(1008, 504));
                RenderGoal(window, "screenshot");
                Click(window, editor, "MarkupGoal");
                Click(window, editor, "RedactButton");
                Drag(window, new Point(695, 428), new Point(922, 451));
                Click(window, editor, "ArrowButton");
                Drag(window, new Point(635, 270), new Point(522, 303));
                Click(window, editor, "NumberButton");
                Drag(window, new Point(197, 308), new Point(197, 308));
                Click(window, editor, "EditMarkButton");
                Drag(window, new Point(784, 441), new Point(778, 441));
                Assert.True(editor.GetControl<Avalonia.Controls.Shapes.Rectangle>("SelectedMarkOutline").IsVisible);
                RenderGoal(window, "markup");
                Click(window, editor, "TextGoal");
                RenderGoal(window, "text");
                Click(window, editor, "RecordingGoal");
                RenderGoal(window, "recording");
            }
            finally
            {
                window.Close();
                preview.Source = null;
            }
        }, CancellationToken.None);
    }

    /// <summary>Checks that headless rendering includes the whole editor and optionally writes the requested fixture PNG.</summary>
    /// <param name="window">Headless window containing the laid-out editor</param>
    /// <param name="name">Goal name used in the optional fixture PNG filename</param>
    private static void RenderGoal(Window window, string name)
    {
        window.MouseMove(new Point(18, 730));
        window.UpdateLayout();
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Assert.Equal(new PixelSize(1180, 750), frame.PixelSize);
        if (Environment.GetEnvironmentVariable("CLIPBOARDPAL_EDITOR_RENDER_DIR") is { Length: > 0 } directory)
        {
            frame.Save(System.IO.Path.Combine(directory, $"editor-{name}.ru.png"));
        }
    }

    /// <summary>Draws a fictitious release canvas for visual and mask checks.</summary>
    /// <returns>Bitmap of the synthetic release canvas for use as the full editor image</returns>
    private static Bitmap DrawEditorFixture()
    {
        using var bitmap = new SKBitmap(1180, 750);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(new SKColor(226, 232, 241));
        using var paint = new SKPaint { IsAntialias = true };
        using var sans = SKTypeface.FromFamilyName("sans-serif");
        using var bold = SKTypeface.FromFamilyName("sans-serif", SKFontStyle.Bold);
        using var font = new SKFont(sans, 15);
        using var heading = new SKFont(bold, 32);
        using var subhead = new SKFont(bold, 17);
        Box(
            left: 84,
            top: 66,
            right: 1096,
            bottom: 685,
            radius: 24,
            color: 0xFFF9FBFE);
        Box(
            left: 85,
            top: 67,
            right: 1095,
            bottom: 116,
            radius: 22,
            color: 0xFF16233C);
        Box(
            left: 85,
            top: 94,
            right: 1095,
            bottom: 116,
            radius: 0,
            color: 0xFF16233C);
        Label(
            value: "Northwind Studio",
            x: 117,
            y: 98,
            face: subhead,
            color: 0xFFEBF2FF);
        Label(
            value: "PROJECTS     /     DESIGN SYSTEM",
            x: 775,
            y: 98,
            face: font,
            color: 0xFFBACAE7);
        Label(
            value: "Release readiness",
            x: 200,
            y: 206,
            face: heading,
            color: 0xFF182A49);
        Label(
            value: "Review the outstanding work before the next release.",
            x: 200,
            y: 235,
            face: font,
            color: 0xFF596C88);
        Box(
            left: 200,
            top: 263,
            right: 610,
            bottom: 473,
            radius: 14,
            color: 0xFFEAF1FF);
        Box(
            left: 627,
            top: 263,
            right: 977,
            bottom: 473,
            radius: 14,
            color: 0xFFF0F4FA);
        Label(
            value: "Implementation",
            x: 223,
            y: 292,
            face: subhead,
            color: 0xFF182A49);
        Box(
            left: 223,
            top: 316,
            right: 581,
            bottom: 326,
            radius: 5,
            color: 0xFFCED8EB);
        Box(
            left: 223,
            top: 316,
            right: 528,
            bottom: 326,
            radius: 5,
            color: 0xFF5375DF);
        Label(
            value: "Editor   ·   Design approved",
            x: 223,
            y: 359,
            face: font,
            color: 0xFF314767);
        Label(
            value: "Formats   ·   Review in progress",
            x: 223,
            y: 393,
            face: font,
            color: 0xFF314767);
        Label(
            value: "Validation   ·   8 scenarios",
            x: 223,
            y: 427,
            face: font,
            color: 0xFF314767);
        Label(
            value: "Validation checklist",
            x: 654,
            y: 292,
            face: subhead,
            color: 0xFF182A49);
        Box(
            left: 655,
            top: 323,
            right: 663,
            bottom: 331,
            radius: 4,
            color: 0xFF439E8C);
        Box(
            left: 655,
            top: 360,
            right: 663,
            bottom: 368,
            radius: 4,
            color: 0xFF439E8C);
        Box(
            left: 655,
            top: 397,
            right: 663,
            bottom: 405,
            radius: 4,
            color: 0xFF5579DD);
        Label(
            value: "Geometry and keyboard",
            x: 677,
            y: 333,
            face: font,
            color: 0xFF244364);
        Label(
            value: "Still export and OCR",
            x: 677,
            y: 370,
            face: font,
            color: 0xFF244364);
        Label(
            value: "Recording compatibility",
            x: 677,
            y: 407,
            face: font,
            color: 0xFF244364);
        Label(
            value: "ID   S-2026-07-14-EXAMPLE",
            x: 697,
            y: 445,
            face: font,
            color: 0xFF596C88);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = png.AsStream();
        return new Bitmap(stream);

        /// <summary>Fills a synthetic card or navigation shape.</summary>
        void Box(float left, float top, float right, float bottom, float radius, uint color)
        {
            paint.Color = new SKColor(color);
            canvas.DrawRoundRect(
                rect: new SKRect(
                    left: left,
                    top: top,
                    right: right,
                    bottom: bottom),
                rx: radius,
                ry: radius,
                paint: paint);
        }

        /// <summary>Places generated fixture text on the canvas.</summary>
        void Label(string value, float x, float y, SKFont face, uint color)
        {
            paint.Color = new SKColor(color);
            canvas.DrawText(
                text: value,
                x: x,
                y: y,
                textAlign: SKTextAlign.Left,
                font: face,
                paint: paint);
        }
    }
}
