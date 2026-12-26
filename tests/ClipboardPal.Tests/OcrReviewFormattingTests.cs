using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using ClipboardPal.Core.Services;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class OcrReviewFormattingTests
{
    /// <summary>Changes only the whitespace described for each mode and preserves line separators.</summary>
    [Theory]
    [InlineData(OcrReviewDraftMode.Text, "  alpha  \r\n\tbeta\t\n\r", "  alpha\r\n\tbeta\n\r")]
    [InlineData(OcrReviewDraftMode.Code, "\tif (a == \"O1\")  \r\n    a++;\n", "\tif (a == \"O1\")  \r\n    a++;\n")]
    [InlineData(OcrReviewDraftMode.Columns, "Jean Luc  004\r\n\r\n李 雷   009\n", "Jean Luc\t004\r\n\r\n李 雷\t009\n")]
    [InlineData(OcrReviewDraftMode.Columns, "x  y  z\r\na  b\n", "x  y  z\r\na  b\n")]
    [InlineData(OcrReviewDraftMode.Columns, "x  y\r\n", "x  y\r\n")]
    [InlineData(OcrReviewDraftMode.Columns, "x\ty\tz\na  b  c", "x\ty\tz\na  b  c")]
    [InlineData(OcrReviewDraftMode.Numbers, "  −001,20 \r\n +９.５\t\n  O12 \r  1 234  ", "−001,20\r\n+９.５\n  O12 \r  1 234  ")]
    public void FormattingPreservesUncertainStructureAndRecognizedCharacters(OcrReviewDraftMode mode, string input, string expected) =>
        Assert.Equal(expected, OcrReviewDraftFormatting.Preview(input, mode));

    /// <summary>Keeps manual edits through an abandoned format preview and publishes only after explicit copy.</summary>
    [Fact]
    public async Task FormatPreviewCanBeDiscardedOrAppliedWithoutPublishing()
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch(async () =>
        {
            const string original = "synthetic OCR output";
            const string manual = "  −003,40 \n  O12  ";
            const string formatted = "−003,40\n  O12  ";
            using var image = new SKBitmap(24, 16);
            image.Erase(SKColors.CornflowerBlue);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = png.AsStream();
            using var bitmap = new Bitmap(stream);
            var writes = new List<string>();
            var localization = new LocalizationService();
            var window = new OcrReviewWindow(new OcrReviewDraft(png.ToArray(), original), bitmap, localization, (text, _) =>
            {
                writes.Add(text);
                return Task.FromResult(true);
            });
            var review = window.RunAsync(timeout.Token);
            try
            {
                var editor = window.FindControl<TextBox>("Editor")!;
                var recognized = window.FindControl<TextBlock>("OriginalText")!;
                var mode = window.FindControl<ComboBox>("FormatMode")!;
                var preview = window.FindControl<TextBox>("PreviewText")!;
                var previewButton = window.FindControl<Button>("PreviewButton")!;
                var apply = window.FindControl<Button>("ApplyPreviewButton")!;
                var copy = window.FindControl<Button>("CopyButton")!;

                editor.Text = manual;
                mode.SelectedIndex = (int)OcrReviewDraftMode.Code;
                Assert.Equal(manual, editor.Text);
                Click(previewButton);
                Assert.Equal(manual, preview.Text);
                Assert.Equal(TextWrapping.NoWrap, preview.TextWrapping);
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                Assert.True(window.IsVisible);
                Assert.True(editor.IsVisible);
                Assert.Equal(manual, editor.Text);

                mode.SelectedIndex = (int)OcrReviewDraftMode.Numbers;
                Click(previewButton);
                Assert.Equal(formatted, preview.Text);
                Assert.Equal(manual, editor.Text);
                Assert.False(copy.IsEnabled);
                Click(copy);
                Assert.Empty(writes);
                Click(window.FindControl<Button>("DiscardPreviewButton")!);
                Assert.Equal(manual, editor.Text);

                Click(previewButton);
                Click(apply);
                Assert.Equal(formatted, editor.Text);
                Assert.Equal(original, recognized.Text);
                Assert.Empty(writes);
                Assert.True(copy.IsEnabled);
                Click(copy);
                await review;
                Assert.Equal(formatted, Assert.Single(writes));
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

    /// <summary>Raises the same confirmation handler as a pointer or keyboard click.</summary>
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
