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
            var editor = new ScreenshotOverlayWindow(null!, text, null!, settings, null!);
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
        Box(84, 66, 1096, 685, 24, 0xFFF9FBFE);
        Box(85, 67, 1095, 116, 22, 0xFF16233C);
        Box(85, 94, 1095, 116, 0, 0xFF16233C);
        Label("Northwind Studio", 117, 98, subhead, 0xFFEBF2FF);
        Label("PROJECTS     /     DESIGN SYSTEM", 775, 98, font, 0xFFBACAE7);
        Label("Release readiness", 200, 206, heading, 0xFF182A49);
        Label("Review the outstanding work before the next release.", 200, 235, font, 0xFF596C88);
        Box(200, 263, 610, 473, 14, 0xFFEAF1FF);
        Box(627, 263, 977, 473, 14, 0xFFF0F4FA);
        Label("Implementation", 223, 292, subhead, 0xFF182A49);
        Box(223, 316, 581, 326, 5, 0xFFCED8EB);
        Box(223, 316, 528, 326, 5, 0xFF5375DF);
        Label("Editor   ·   Design approved", 223, 359, font, 0xFF314767);
        Label("Formats   ·   Review in progress", 223, 393, font, 0xFF314767);
        Label("Validation   ·   8 scenarios", 223, 427, font, 0xFF314767);
        Label("Validation checklist", 654, 292, subhead, 0xFF182A49);
        Box(655, 323, 663, 331, 4, 0xFF439E8C);
        Box(655, 360, 663, 368, 4, 0xFF439E8C);
        Box(655, 397, 663, 405, 4, 0xFF5579DD);
        Label("Geometry and keyboard", 677, 333, font, 0xFF244364);
        Label("Still export and OCR", 677, 370, font, 0xFF244364);
        Label("Recording compatibility", 677, 407, font, 0xFF244364);
        Label("ID   S-2026-07-14-EXAMPLE", 697, 445, font, 0xFF596C88);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = png.AsStream();
        return new Bitmap(stream);

        /// <summary>Fills a synthetic card or navigation shape.</summary>
        void Box(float left, float top, float right, float bottom, float radius, uint color)
        {
            paint.Color = new SKColor(color);
            canvas.DrawRoundRect(new SKRect(left, top, right, bottom), radius, radius, paint);
        }

        /// <summary>Places generated fixture text on the canvas.</summary>
        void Label(string value, float x, float y, SKFont face, uint color)
        {
            paint.Color = new SKColor(color);
            canvas.DrawText(value, x, y, SKTextAlign.Left, face, paint);
        }
    }
}
