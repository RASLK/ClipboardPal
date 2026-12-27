using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>A pause has no history across hide or resume and a single miss never changes the frame rate.</summary>
    [Fact]
    public void PanelMotionAmbientCadenceAdaptsAndRecovers()
    {
        var cadence = new SceneCadence();
        cadence.Resume(TimeSpan.Zero);
        Assert.Equal(SceneCadence.Normal, cadence.Sample(TimeSpan.FromMilliseconds(180)));
        Assert.Equal(SceneCadence.Normal, cadence.Sample(TimeSpan.FromMilliseconds(230)));
        Assert.Equal(SceneCadence.Normal, cadence.Sample(TimeSpan.FromMilliseconds(330)));
        Assert.Equal(SceneCadence.Quiet, cadence.Sample(TimeSpan.FromMilliseconds(470)));
        for (var index = 1; index < 12; index++)
        {
            Assert.Equal(SceneCadence.Quiet, cadence.Sample(TimeSpan.FromMilliseconds(470 + index * 100)));
        }
        Assert.Equal(SceneCadence.Normal, cadence.Sample(TimeSpan.FromMilliseconds(1670)));
        Assert.Equal(SceneCadence.Normal, cadence.Sample(TimeSpan.FromMilliseconds(1870)));
        cadence.Resume(TimeSpan.FromMinutes(2));
        Assert.Equal(SceneCadence.Normal, cadence.Sample(TimeSpan.FromMinutes(2) + TimeSpan.FromMilliseconds(140)));
    }

    /// <summary>Measures warmed command drawing in isolation, excluding the compositor and image encoding.</summary>
    [Fact]
    public Task PanelMotionDrawingAllocationSample() =>
        WithPanelAsync(SampleCards(3), async (window, _, settings, _, _) =>
        {
            var directory = Environment.GetEnvironmentVariable("CLIPBOARDPAL_MOTION_SAMPLE_DIR");
            var app = Assert.IsAssignableFrom<App>(Application.Current);
            app.ApplyTheme(ThemeKind.NewYear);
            settings.ReducePanelMotion = false;
            await SettleLayoutAsync(window);
            var layer = window.GetControl<PanelMotionLayer>("PanelEffectsLayer");
            var clock = new PanelFrameClock();
            layer.Clock = clock;

            using var target = new RenderTargetBitmap(new PixelSize(600, 240));
            using var drawing = target.CreateDrawingContext();
            var results = new List<string> { "cue,calls,managed_bytes" };
            foreach (var kind in new[] { PanelMotionKind.Selection, PanelMotionKind.Preview, PanelMotionKind.Queue })
            {
                layer.Play(Guid.NewGuid(), kind, new Rect(24, 50, 180, 160), new Rect(10, 40, 580, 180),
                    kind == PanelMotionKind.Preview ? new Rect(230, 52, 200, 150) : null,
                    kind == PanelMotionKind.Queue ? new Rect(480, 2, 92, 30) : null, new Point(50, 180),
                    radius: 12, vertical: false, subtle: false);
                for (var tick = 0; tick < 3; tick++)
                {
                    clock.Advance(40);
                    layer.AdvanceFrame();
                    layer.Render(drawing);
                }
                var calls = string.IsNullOrEmpty(directory) ? 4 : 256;
                var start = GC.GetAllocatedBytesForCurrentThread();
                for (var draw = 0; draw < calls; draw++)
                {
                    layer.Render(drawing);
                }
                var bytes = GC.GetAllocatedBytesForCurrentThread() - start;
                // Allow headroom above the warmed Skia cost, while catching per-frame mutable pens and brushes.
                Assert.True(bytes <= calls * 2048L, $"{kind} allocated {bytes} bytes in {calls} draws.");
                results.Add($"{kind},{calls},{bytes}");
                Assert.Equal(kind, layer.ActiveKind);
                layer.Stop();
            }
            if (!string.IsNullOrEmpty(directory))
            {
                Assert.Empty(Directory.EnumerateFileSystemEntries(directory));
                File.WriteAllLines(Path.Combine(directory, "motion.csv"), results);
            }
        });
}
