using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using SkiaSharp;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class ImageComparisonWindowTests
{
    private const int ImageWidth = 640;
    private const int ImageHeight = 420;
    private const int ImagePixels = ImageWidth * ImageHeight;
    private static readonly PixelSize SingleChangeSize = new(1600, 900);
    private static readonly PixelPoint SingleChangedPixel = new(810, 410);

    /// <summary>Switches the visible second pane to a difference map and links both panes through keyboard zoom and pan.</summary>
    [Fact]
    public Task SwitchesDifferenceViewAndKeepsKeyboardZoomAndPanLinked() => RunHeadlessAsync(async timeout =>
    {
        var loc = new LocalizationService();
        var output = CreateOutput(changedPixels: 1);
        var window = new ImageComparisonWindow(loc, _ => Task.FromResult(output), () => true);
        await WithOpenWindowAsync(window, async () =>
        {
            await window.Loading.WaitAsync(timeout);
            await SettleLayoutAsync(window);

            var first = window.GetControl<Image>("FirstImage");
            var second = window.GetControl<Image>("SecondImage");
            var secondHeader = window.GetControl<TextBlock>("SecondHeader");
            var toggle = window.GetControl<ToggleButton>("DifferenceToggle");
            var viewport = window.GetControl<Border>("FirstViewport");
            AssertPair(window, output);
            Assert.Equal(loc["imageCompare.first"], window.GetControl<TextBlock>("FirstHeader").Text);
            Assert.Equal(loc["imageCompare.second"], secondHeader.Text);
            Assert.True(toggle.IsEffectivelyEnabled && toggle.IsEffectivelyVisible);
            var culture = CultureInfo.CurrentCulture;
            Assert.Equal(string.Format(culture, loc["imageCompare.different"], 1, ImagePixels, 0.00000372m.ToString("P6", culture)),
                window.GetControl<TextBlock>("Status").Text);

            var fit = first.Bounds.Size;
            Assert.True(fit.Width > 0 && fit.Height > 0);
            Assert.Equal(fit, second.Bounds.Size);
            viewport.Focus();
            Assert.Same(viewport, window.FocusManager?.GetFocusedElement());
            Press(window, Key.Add, PhysicalKey.NumPadAdd);
            await SettleLayoutAsync(window);
            var enlarged = first.Bounds.Size;
            Assert.True(enlarged.Width > fit.Width && enlarged.Height > fit.Height);
            Assert.Equal(enlarged, second.Bounds.Size);

            Click(window, toggle);
            await SettleLayoutAsync(window);
            Assert.True(toggle.IsChecked);
            Assert.Same(output.First, first.Source);
            Assert.Same(output.Difference, second.Source);
            Assert.True(first.IsEffectivelyVisible && second.IsEffectivelyVisible);
            Assert.Equal(loc["imageCompare.secondDifference"], secondHeader.Text);
            Assert.Equal(enlarged, first.Bounds.Size);
            Assert.Equal(enlarged, second.Bounds.Size);

            viewport.Focus();
            Assert.Same(viewport, window.FocusManager?.GetFocusedElement());
            var centered = Canvas.GetLeft(first);
            Press(window, Key.Right, PhysicalKey.ArrowRight);
            Assert.NotEqual(centered, Canvas.GetLeft(first));
            Assert.Equal(Canvas.GetLeft(first), Canvas.GetLeft(second), precision: 2);
            Press(window, Key.D0, PhysicalKey.Digit0);
            Assert.Equal(centered, Canvas.GetLeft(first), precision: 2);
            Assert.Equal(centered, Canvas.GetLeft(second), precision: 2);

            Click(window, toggle);
            Assert.False(toggle.IsChecked);
            AssertPair(window, output);
            Assert.Equal(loc["imageCompare.second"], secondHeader.Text);
            Press(window, Key.Add, PhysicalKey.NumPadAdd);
            Press(window, Key.Subtract, PhysicalKey.NumPadSubtract);
            await SettleLayoutAsync(window);
            Assert.Equal(enlarged, first.Bounds.Size);
            Assert.Equal(enlarged, second.Bounds.Size);
            Press(window, Key.F, PhysicalKey.F);
            await SettleLayoutAsync(window);
            Assert.Equal(fit, first.Bounds.Size);
            Assert.Equal(fit, second.Bounds.Size);

            Press(window, Key.Escape, PhysicalKey.Escape);
            Assert.False(window.IsVisible);
            AssertNoResult(window);
        });
    });

    /// <summary>Keeps one changed source pixel locatable in the rendered map at the smallest window size.</summary>
    [Fact]
    public Task MarkerLocatesSingleChangedPixelInCompactMap() => WithSavedImagesAsync(
        path => WriteSingleChangePng(path, null), path => WriteSingleChangePng(path, SingleChangedPixel),
        (firstPath, secondPath) => RunHeadlessAsync(async timeout =>
        {
            var loc = new LocalizationService();
            var window = new ImageComparisonWindow(loc, token => ImageComparisonLoader.LoadAsync(firstPath, secondPath, token), () => true)
            {
                Width = 460,
                Height = 380,
                RequestedThemeVariant = ThemeVariant.Dark
            };
            await WithOpenWindowAsync(window, async () =>
            {
                await window.Loading.WaitAsync(timeout);
                await SettleLayoutAsync(window);
                Assert.InRange(window.ClientSize.Width, 459, 461);
                Assert.InRange(window.ClientSize.Height, 379, 381);
                var culture = CultureInfo.CurrentCulture;
                var sourcePixels = SingleChangeSize.Width * SingleChangeSize.Height;
                Assert.Equal(string.Format(culture, loc["imageCompare.different"], 1, sourcePixels, (1m / sourcePixels).ToString("P6", culture)),
                    window.GetControl<TextBlock>("Status").Text);

                var toggle = window.GetControl<ToggleButton>("DifferenceToggle");
                var marker = window.GetControl<Control>("DifferenceMarker");
                var preview = window.GetControl<Image>("SecondImage");
                Assert.False(marker.IsEffectivelyVisible);

                Click(window, toggle);
                await SettleLayoutAsync(window);
                var fittedPoint = AssertMarkerAtChangedPixel(window, marker, preview);
                Assert.True(HasRenderedMarker(window, fittedPoint));

                var viewport = window.GetControl<Border>("SecondViewport");
                viewport.Focus();
                Assert.Same(viewport, window.FocusManager?.GetFocusedElement());
                Press(window, Key.Add, PhysicalKey.NumPadAdd);
                Press(window, Key.Add, PhysicalKey.NumPadAdd);
                await SettleLayoutAsync(window);
                var zoomedPoint = AssertMarkerAtChangedPixel(window, marker, preview);
                Press(window, Key.Right, PhysicalKey.ArrowRight);
                await SettleLayoutAsync(window);
                var pannedPoint = AssertMarkerAtChangedPixel(window, marker, preview);
                Assert.True(pannedPoint.X < zoomedPoint.X - 20);
                Assert.True(HasRenderedMarker(window, pannedPoint));
                Assert.False(HasRenderedMarker(window, zoomedPoint));

                Click(window, toggle);
                await SettleLayoutAsync(window);
                Assert.False(marker.IsEffectivelyVisible);
                Assert.False(HasRenderedMarker(window, pannedPoint));

                Click(window, toggle);
                await SettleLayoutAsync(window);
                AssertMarkerAtChangedPixel(window, marker, preview);
                window.InvalidateSource();
                Assert.False(marker.IsEffectivelyVisible);
                AssertNoResult(window);
            });
        }));

    /// <summary>Shows both ordered images and distinguishes equal pixels from unequal source dimensions.</summary>
    [Theory]
    [InlineData(0, 640, 420, "imageCompare.equal")]
    [InlineData(-1, 601, 419, "imageCompare.differentSize")]
    public Task ShowsBothPreviewsWithoutOfferingADifferenceMap(int changed, int secondWidth, int secondHeight, string statusKey) =>
        RunHeadlessAsync(async timeout =>
        {
            var loc = new LocalizationService();
            var output = CreateOutput(changed, secondWidth, secondHeight);
            var window = new ImageComparisonWindow(loc, _ => Task.FromResult(output), () => true);
            await WithOpenWindowAsync(window, async () =>
            {
                await window.Loading.WaitAsync(timeout);
                await SettleLayoutAsync(window);
                AssertPair(window, output);
                var culture = CultureInfo.CurrentCulture;
                var expectedStatus = changed < 0 ? loc[statusKey] : string.Format(culture, loc[statusKey], 0, ImagePixels, 0m.ToString("P2", culture));
                Assert.Equal(expectedStatus, window.GetControl<TextBlock>("Status").Text);
                Assert.Equal(string.Format(culture, loc["imageCompare.size"], ImageWidth, ImageHeight),
                    window.GetControl<TextBlock>("FirstSize").Text);
                Assert.Equal(string.Format(culture, loc["imageCompare.size"], secondWidth, secondHeight),
                    window.GetControl<TextBlock>("SecondSize").Text);
                AssertUnavailableMap(window);
            });
        });

    /// <summary>Requests cancellation on escape or source removal and discards a decoder's result if it arrives anyway.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task CancellationRejectsLateDecoderResults(bool closeWithEscape) => RunHeadlessAsync(async timeout =>
    {
        var loc = new LocalizationService();
        var pending = new TaskCompletionSource<ImageComparisonOutput>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new ImageComparisonWindow(loc, token =>
        {
            started.SetResult(token);
            return pending.Task;
        }, () => true);
        await WithOpenWindowAsync(window, async () =>
        {
            try
            {
                var requestToken = await started.Task.WaitAsync(timeout);
                Assert.False(window.Loading.IsCompleted);
                Assert.Equal(loc["imageCompare.working"], window.GetControl<TextBlock>("Status").Text);
                AssertNoResult(window);
                if (closeWithEscape)
                {
                    await SettleLayoutAsync(window);
                    Press(window, Key.Escape, PhysicalKey.Escape);
                }
                else
                {
                    window.InvalidateSource();
                }
                Assert.True(requestToken.IsCancellationRequested);
                Assert.Equal(!closeWithEscape, window.IsVisible);
                await Dispatcher.UIThread.InvokeAsync(() => Assert.False(window.Loading.IsCompleted), DispatcherPriority.Background);
                pending.SetResult(CreateOutput(changedPixels: 1));
                await window.Loading.WaitAsync(timeout);
                AssertNoResult(window);
                if (!closeWithEscape)
                {
                    Assert.Equal(loc["imageCompare.unavailable"], window.GetControl<TextBlock>("Status").Text);
                }
            }
            finally
            {
                pending.TrySetCanceled();
                await window.Loading.WaitAsync(timeout);
            }
        });
    });

    /// <summary>Revalidates the live selection after a successful asynchronous decode.</summary>
    [Fact]
    public Task RejectsSuccessfulLoadIfSelectionChangedWhileWaiting() => RunHeadlessAsync(async timeout =>
    {
        var loc = new LocalizationService();
        var current = true;
        var pending = new TaskCompletionSource<ImageComparisonOutput>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new ImageComparisonWindow(loc, _ => pending.Task, () => current);
        await WithOpenWindowAsync(window, async () =>
        {
            try
            {
                Assert.Equal(loc["imageCompare.working"], window.GetControl<TextBlock>("Status").Text);
                current = false;
                pending.SetResult(CreateOutput(changedPixels: 1));
                await window.Loading.WaitAsync(timeout);
                Assert.True(window.IsVisible);
                Assert.Equal(loc["imageCompare.unavailable"], window.GetControl<TextBlock>("Status").Text);
                AssertNoResult(window);
            }
            finally
            {
                pending.TrySetCanceled();
                await window.Loading.WaitAsync(timeout);
            }
        });
    });

    /// <summary>Reports a selection removed before the window opens without starting any decode.</summary>
    [Fact]
    public Task SkipsDecodingIfSelectionIsAlreadyUnavailable() => RunHeadlessAsync(async timeout =>
    {
        var loc = new LocalizationService();
        var loadCalls = 0;
        var window = new ImageComparisonWindow(loc, _ =>
        {
            loadCalls++;
            return Task.FromResult(CreateOutput(changedPixels: 1));
        }, () => false);
        await WithOpenWindowAsync(window, async () =>
        {
            await window.Loading.WaitAsync(timeout);
            Assert.Equal(0, loadCalls);
            Assert.Equal(loc["imageCompare.unavailable"], window.GetControl<TextBlock>("Status").Text);
            AssertNoResult(window);
        });
    });

    /// <summary>Explains missing, corrupt and unsupported images without disclosing decoder details.</summary>
    [Theory]
    [InlineData("imageCompare.unavailable")]
    [InlineData("imageCompare.error")]
    [InlineData("imageCompare.format")]
    public Task LoadFailureShowsLocalizedEmptyState(string statusKey) => RunHeadlessAsync(async timeout =>
    {
        var loc = new LocalizationService();
        loc.SetLanguage(UiLanguage.Russian);
        Exception failure = statusKey switch
        {
            "imageCompare.unavailable" => new FileNotFoundException("Synthetic file"),
            "imageCompare.error" => new InvalidDataException("Synthetic corrupt PNG"),
            "imageCompare.format" => new NotSupportedException("Synthetic unsupported color format"),
            _ => throw new ArgumentOutOfRangeException(nameof(statusKey))
        };
        var window = new ImageComparisonWindow(loc, _ => Task.FromException<ImageComparisonOutput>(failure), () => true);
        await WithOpenWindowAsync(window, async () =>
        {
            await window.Loading.WaitAsync(timeout);
            await SettleLayoutAsync(window);
            Assert.True(window.IsVisible);
            Assert.Equal(loc[statusKey], window.GetControl<TextBlock>("Status").Text);
            AssertNoResult(window);
            Click(window, window.GetControl<Button>("CloseButton"));
            Assert.False(window.IsVisible);
        });
    });

    /// <summary>Keeps the visible comparison controls and previews within the compact window in all supported languages.</summary>
    [Theory]
    [InlineData(460, 380, true)]
    [InlineData(520, 400, false)]
    public Task LocalizedComparisonFitsCompactWindow(int width, int height, bool reduced) => RunHeadlessAsync(async timeout =>
    {
        var localizedStatuses = new HashSet<string>();
        foreach (var language in Enum.GetValues<UiLanguage>())
        {
            var loc = new LocalizationService();
            loc.SetLanguage(language);
            const int changed = 67_200;
            var window = new ImageComparisonWindow(loc, _ => Task.FromResult(CreateOutput(changed, reduced: reduced)), () => true)
            {
                Width = width,
                Height = height
            };
            await WithOpenWindowAsync(window, async () =>
            {
                await window.Loading.WaitAsync(timeout);
                await SettleLayoutAsync(window);
                Assert.InRange(window.ClientSize.Width, width - 1, width + 1);
                Assert.InRange(window.ClientSize.Height, height - 1, height + 1);
                Assert.Equal(loc["imageCompare.start"], window.Title);
                Assert.Equal(loc["imageCompare.first"], window.GetControl<TextBlock>("FirstHeader").Text);
                var secondHeader = window.GetControl<TextBlock>("SecondHeader");
                var toggle = window.GetControl<ToggleButton>("DifferenceToggle");
                Assert.Equal(loc["imageCompare.second"], secondHeader.Text);
                Assert.Equal(loc["imageCompare.difference"], toggle.Content);
                var status = window.GetControl<TextBlock>("Status");
                var previewNote = window.GetControl<TextBlock>("PreviewNote");
                var culture = CultureInfo.CurrentCulture;
                var expectedStatus = string.Format(culture, loc["imageCompare.different"], changed, ImagePixels, 0.25m.ToString("P2", culture));
                Assert.Equal(expectedStatus, status.Text);
                Assert.True(localizedStatuses.Add(expectedStatus), $"{language}: the changed-pixel status reused another language's text.");
                Assert.Equal(reduced, previewNote.IsEffectivelyVisible);
                if (reduced)
                {
                    Assert.Equal(loc["imageCompare.reduced"], previewNote.Text);
                }

                (string Name, double MinWidth, double MinHeight)[] controls =
                [
                    ("FirstViewport", 110, 90), ("SecondViewport", 110, 90),
                    ("FirstHeader", 20, 12), ("SecondHeader", 20, 12),
                    ("FirstSize", 30, 12), ("SecondSize", 30, 12),
                    ("Status", 100, 12), ("CloseButton", 28, 22),
                    ("DifferenceToggle", 28, 22), ("FitButton", 22, 22), ("ResetButton", 22, 22),
                    ("ZoomOutButton", 22, 22), ("ZoomInButton", 22, 22), ("ZoomText", 16, 12), ("GestureHint", 100, 12)
                ];
                if (reduced)
                {
                    controls = [.. controls, ("PreviewNote", 100, 12)];
                }
                var scenario = $"{language} {width}×{height}";
                AssertNonoverlappingControls(window, controls, $"{scenario}, paired previews");

                Click(window, toggle);
                await SettleLayoutAsync(window);
                Assert.True(toggle.IsChecked);
                Assert.Equal(loc["imageCompare.secondDifference"], secondHeader.Text);
                Assert.Equal(loc["imageCompare.legend"], window.GetControl<TextBlock>("GestureHint").Text);
                AssertNonoverlappingControls(window, controls, $"{scenario}, difference map");
            });
        }
    });

    /// <summary>Captures the Russian paired previews and difference map using the production PNG loader.</summary>
    [Fact]
    public async Task RenderImageComparisonDocumentation()
    {
        var directory = Environment.GetEnvironmentVariable("CLIPBOARDPAL_WORKFLOW_CAPTURE_DIR");
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        await WithSavedImagesAsync(path => WriteDashboardPng(path, revised: false), path => WriteDashboardPng(path, revised: true),
            (firstPath, secondPath) => RunHeadlessAsync(async timeout =>
            {
                var loc = new LocalizationService();
                loc.SetLanguage(UiLanguage.Russian);
                var window = new ImageComparisonWindow(loc, token => ImageComparisonLoader.LoadAsync(firstPath, secondPath, token), () => true)
                {
                    Width = 1120,
                    Height = 670,
                    RequestedThemeVariant = ThemeVariant.Dark
                };
                await WithOpenWindowAsync(window, async () =>
                {
                    await window.Loading.WaitAsync(timeout);
                    var first = window.GetControl<Image>("FirstImage");
                    var second = window.GetControl<Image>("SecondImage");
                    Assert.Equal(new PixelSize(800, 520), Assert.IsType<Bitmap>(first.Source).PixelSize);
                    var originalSecond = Assert.IsType<Bitmap>(second.Source);
                    Assert.Equal(new PixelSize(800, 520), originalSecond.PixelSize);
                    await SaveFrameAsync(window, Path.Combine(directory, "image-comparison.ru.png"));

                    Click(window, window.GetControl<ToggleButton>("DifferenceToggle"));
                    Assert.NotSame(originalSecond, Assert.IsType<Bitmap>(second.Source));
                    Assert.Equal(loc["imageCompare.secondDifference"], window.GetControl<TextBlock>("SecondHeader").Text);
                    await SaveFrameAsync(window, Path.Combine(directory, "image-comparison-difference.ru.png"));
                });
            }));
    }

    /// <summary>Creates synthetic previews for exercising UI states independently of decoding.</summary>
    private static ImageComparisonOutput CreateOutput(long changedPixels, int secondWidth = ImageWidth, int secondHeight = ImageHeight,
        bool reduced = false)
    {
        var divisor = reduced ? 2 : 1;
        var first = CreateBitmap(ImageWidth / divisor, ImageHeight / divisor, SKColors.Navy);
        var second = CreateBitmap(secondWidth / divisor, secondHeight / divisor, changedPixels == 0 ? SKColors.Navy : SKColors.Teal);
        var difference = changedPixels > 0 ? CreateBitmap(ImageWidth / divisor, ImageHeight / divisor, SKColors.Magenta) : null;
        return new ImageComparisonOutput(first, second, difference, ImageWidth, ImageHeight, secondWidth, secondHeight, changedPixels)
        {
            FirstChange = changedPixels > 0 ? (ImageWidth / 2, ImageHeight / 2) : null
        };
    }

    /// <summary>Creates a platform bitmap from a synthetic in-memory image.</summary>
    private static Bitmap CreateBitmap(int width, int height, SKColor color)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(color);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = png.AsStream();
        return new Bitmap(stream);
    }

    /// <summary>Writes an original that differs from its pair only at the optional source pixel.</summary>
    private static void WriteSingleChangePng(string path, PixelPoint? changedPixel)
    {
        using var bitmap = new SKBitmap(SingleChangeSize.Width, SingleChangeSize.Height);
        bitmap.Erase(SKColor.Parse("#315B8B"));
        if (changedPixel is { } pixel)
        {
            bitmap.SetPixel(pixel.X, pixel.Y, SKColors.Magenta);
        }
        WritePng(path, bitmap);
    }

    /// <summary>Writes one version of a fictional analytics dashboard with a changed CTA, trend line and label.</summary>
    private static void WriteDashboardPng(string path, bool revised)
    {
        using var bitmap = new SKBitmap(800, 520);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { IsAntialias = true };
        using var heading = new SKFont(SKTypeface.Default, 30);
        using var body = new SKFont(SKTypeface.Default, 19);
        using var small = new SKFont(SKTypeface.Default, 15);
        var ink = SKColor.Parse("#162746");
        var muted = SKColor.Parse("#536785");
        var accent = SKColor.Parse(revised ? "#7549C1" : "#186BBF");
        canvas.Clear(SKColor.Parse("#EDF2FA"));

        paint.Color = ink;
        canvas.DrawRect(0, 0, 800, 68, paint);
        paint.Color = SKColor.Parse("#69DBC6");
        canvas.DrawCircle(39, 34, 11, paint);
        paint.Color = SKColors.White;
        canvas.DrawText("Signal Lab", 62, 42, SKTextAlign.Left, body, paint);
        paint.Color = SKColor.Parse("#C0CFE8");
        canvas.DrawText("WEEKLY REPORT", 761, 39, SKTextAlign.Right, small, paint);

        paint.Color = ink;
        canvas.DrawText("Traffic overview", 32, 121, SKTextAlign.Left, heading, paint);
        paint.Color = muted;
        canvas.DrawText("Weekly analytics  /  04–10 Nov", 34, 152, SKTextAlign.Left, small, paint);
        paint.Color = accent;
        canvas.DrawRoundRect(new SKRect(590, 96, 768, 146), 12, 12, paint);
        paint.Color = SKColors.White;
        canvas.DrawText(revised ? "Share report" : "Export report", 679, 127, SKTextAlign.Center, body, paint);

        paint.Color = SKColors.White;
        canvas.DrawRoundRect(new SKRect(32, 181, 768, 484), 18, 18, paint);
        paint.Color = ink;
        canvas.DrawText("Sessions", 56, 221, SKTextAlign.Left, body, paint);
        canvas.DrawText(revised ? "34.2k" : "29.8k", 742, 231, SKTextAlign.Right, heading, paint);
        paint.Color = muted;
        canvas.DrawText("Activity by day", 56, 247, SKTextAlign.Left, small, paint);

        paint.Color = SKColor.Parse("#DCE5F2");
        paint.StrokeWidth = 1;
        for (var y = 282; y <= 422; y += 35)
        {
            canvas.DrawLine(56, y, 744, y, paint);
        }

        SKPoint[] points =
        [
            new(68, 388), new(179, 368), new(290, 381), new(401, 345),
            new(512, revised ? 301 : 340), new(623, revised ? 324 : 365), new(734, revised ? 282 : 333)
        ];
        paint.Color = accent;
        paint.StrokeWidth = 5;
        for (var i = 1; i < points.Length; i++)
        {
            canvas.DrawLine(points[i - 1], points[i], paint);
        }

        var days = new[] { "MON", "TUE", "WED", "THU", "FRI", "SAT", "SUN" };
        for (var i = 0; i < points.Length; i++)
        {
            paint.Color = accent;
            canvas.DrawCircle(points[i], 6, paint);
            paint.Color = muted;
            canvas.DrawText(days[i], points[i].X, 452, SKTextAlign.Center, small, paint);
        }

        WritePng(path, bitmap);
    }

    /// <summary>Writes a synthetic PNG to its reserved fixture name.</summary>
    private static void WritePng(string path, SKBitmap bitmap)
    {
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        png.SaveTo(file);
    }

    /// <summary>Runs a comparison with unique source files inside the isolated test profile.</summary>
    private static async Task WithSavedImagesAsync(Action<string> writeFirst, Action<string> writeSecond, Func<string, string, Task> scenario)
    {
        Assert.Equal(Environment.GetEnvironmentVariable("CLIPBOARDPAL_DATA_DIR"), AppDataPaths.Root);
        Directory.CreateDirectory(AppDataPaths.ImagesDirectory);
        var firstPath = Path.Combine(AppDataPaths.ImagesDirectory, $"{Guid.NewGuid():N}.png");
        var secondPath = Path.Combine(AppDataPaths.ImagesDirectory, $"{Guid.NewGuid():N}.png");
        try
        {
            writeFirst(firstPath);
            writeSecond(secondPath);
            await scenario(firstPath, secondPath);
        }
        finally
        {
            File.Delete(firstPath);
            File.Delete(secondPath);
        }
    }

    /// <summary>Checks marker placement against the original pixel projected into the visible preview.</summary>
    private static Point AssertMarkerAtChangedPixel(Window window, Control marker, Image preview)
    {
        Assert.True(marker.IsEffectivelyVisible);
        var picturePoint = new Point(preview.Bounds.Width * (SingleChangedPixel.X + 0.5) / SingleChangeSize.Width,
            preview.Bounds.Height * (SingleChangedPixel.Y + 0.5) / SingleChangeSize.Height);
        var projected = preview.TranslatePoint(picturePoint, window);
        var center = marker.TranslatePoint(new Point(marker.Bounds.Width / 2, marker.Bounds.Height / 2), window);
        Assert.NotNull(projected);
        Assert.NotNull(center);
        Assert.InRange(center.Value.X, projected.Value.X - 1.5, projected.Value.X + 1.5);
        Assert.InRange(center.Value.Y, projected.Value.Y - 1.5, projected.Value.Y + 1.5);
        return center.Value;
    }

    /// <summary>Finds the marker's bright outline in the rendered frame of the dark synthetic preview.</summary>
    private static bool HasRenderedMarker(Window window, Point center)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        using var png = new MemoryStream();
        frame.Save(png);
        using var pixels = SKBitmap.Decode(png.ToArray());
        Assert.NotNull(pixels);
        var scale = window.RenderScaling;
        var centerX = (int)Math.Round(center.X * scale);
        var centerY = (int)Math.Round(center.Y * scale);
        var radius = (int)Math.Ceiling(10 * scale);
        Assert.InRange(centerX, radius, pixels.Width - radius - 1);
        Assert.InRange(centerY, radius, pixels.Height - radius - 1);

        var brightPixels = 0;
        for (var y = centerY - radius; y <= centerY + radius; y++)
        {
            for (var x = centerX - radius; x <= centerX + radius; x++)
            {
                var pixel = pixels.GetPixel(x, y);
                if (pixel.Red > 230 && pixel.Green > 230 && pixel.Blue > 230 && pixel.Alpha > 230)
                {
                    brightPixels++;
                }
            }
        }
        return brightPixels >= 8;
    }

    /// <summary>Checks that both displayed sources preserve their selection order.</summary>
    private static void AssertPair(ImageComparisonWindow window, ImageComparisonOutput output)
    {
        var first = window.GetControl<Image>("FirstImage");
        var second = window.GetControl<Image>("SecondImage");
        Assert.True(first.IsEffectivelyVisible && second.IsEffectivelyVisible);
        Assert.Same(output.First, first.Source);
        Assert.Same(output.Second, second.Source);
    }

    /// <summary>Checks that the map cannot be selected when there is no corresponding output.</summary>
    private static void AssertUnavailableMap(ImageComparisonWindow window)
    {
        var toggle = window.GetControl<ToggleButton>("DifferenceToggle");
        Assert.False(toggle.IsEffectivelyVisible && toggle.IsEffectivelyEnabled);
        Assert.False(toggle.IsChecked);
    }

    /// <summary>Checks that neither image nor a usable difference control leaks into an empty or dismissed state.</summary>
    private static void AssertNoResult(ImageComparisonWindow window)
    {
        Assert.Null(window.GetControl<Image>("FirstImage").Source);
        Assert.Null(window.GetControl<Image>("SecondImage").Source);
        AssertUnavailableMap(window);
    }

    /// <summary>Checks that all controls fit and keep their own space in the current comparison mode.</summary>
    private static void AssertNonoverlappingControls(Window window, (string Name, double MinWidth, double MinHeight)[] controls, string scenario)
    {
        var areas = controls.Select(item => (item.Name,
            Bounds: AssertVisibleBounds(window, window.GetControl<Control>(item.Name), item.MinWidth, item.MinHeight, scenario)))
            .ToArray();
        for (var index = 0; index < areas.Length; index++)
        {
            foreach (var other in areas.Skip(index + 1))
            {
                var area = areas[index];
                var overlap = area.Bounds.Intersect(other.Bounds);
                Assert.True(overlap.Width <= 1 || overlap.Height <= 1,
                    $"{scenario}: {area.Name} and {other.Name} overlap by {overlap.Size}.");
            }
        }
    }

    /// <summary>Checks that an arranged control is visible, usable and inside the top level.</summary>
    private static Rect AssertVisibleBounds(Window window, Control control, double minWidth, double minHeight, string scenario)
    {
        Assert.True(control.IsEffectivelyVisible, $"{scenario}: {control.Name} is hidden.");
        var position = control.TranslatePoint(default, window);
        Assert.NotNull(position);
        var bounds = new Rect(position.Value, control.Bounds.Size);
        Assert.True(bounds.Width >= minWidth && bounds.Height >= minHeight, $"{scenario}: {control.Name} is too small at {bounds}.");
        Assert.True(bounds.Left >= -1 && bounds.Top >= -1 && bounds.Right <= window.Bounds.Width + 1 &&
            bounds.Bottom <= window.Bounds.Height + 1, $"{scenario}: {control.Name} is outside the window at {bounds}.");
        return bounds;
    }

    /// <summary>Sends pointer input to the arranged center of an enabled button.</summary>
    private static void Click(Window window, Button button)
    {
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
        var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window);
        Assert.NotNull(center);
        window.MouseDown(center.Value, MouseButton.Left);
        window.MouseUp(center.Value, MouseButton.Left);
    }

    /// <summary>Sends a complete keystroke through the headless input route.</summary>
    private static void Press(Window window, Key key, PhysicalKey physicalKey)
    {
        window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
        if (window.IsVisible)
        {
            window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
        }
    }

    /// <summary>Drains earlier dispatcher work before measuring or hitting the layout.</summary>
    private static async Task SettleLayoutAsync(Window window) =>
        await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);

    /// <summary>Writes the rendered window's client area to the requested documentation path.</summary>
    private static async Task SaveFrameAsync(Window window, string path)
    {
        await SettleLayoutAsync(window);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        frame.Save(path);
    }

    /// <summary>Shows the production comparison window and closes it even when an assertion fails.</summary>
    private static async Task WithOpenWindowAsync(ImageComparisonWindow window, Func<Task> check)
    {
        window.Show();
        try
        {
            await check();
        }
        finally
        {
            if (window.IsVisible)
            {
                window.Close();
            }
        }
    }

    /// <summary>Runs a comparison scenario on the production theme and dedicated headless dispatcher.</summary>
    private static async Task RunHeadlessAsync(Func<CancellationToken, Task> scenario)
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
