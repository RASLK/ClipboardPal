using System.Text.Json;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal.Tests;

public sealed class ManagedRecordingTests
{
    /// <summary>Keeps the selected rate across reopening and normalizes old or out-of-range values.</summary>
    /// <param name="input">Frame rate stored before the settings round trip</param>
    /// <param name="expected">Normalized frame rate expected after reopening</param>
    [Theory]
    [InlineData(5, 5)]
    [InlineData(10, 10)]
    [InlineData(15, 15)]
    [InlineData(0, 5)]
    [InlineData(int.MaxValue, 5)]
    public void RatePresetSurvivesSerializationAndCanBeReset(int input, int expected)
    {
        var old = JsonSerializer.Deserialize("{}", AppJson.SettingsType)!;
        Assert.Equal(5, old.RecordingFramesPerSecond);
        old.RecordingFramesPerSecond = input;
        var settings = JsonSerializer.Deserialize(JsonSerializer.Serialize(old, AppJson.SettingsType), AppJson.SettingsType)!;
        Assert.Equal(expected, settings.RecordingFramesPerSecond);
        settings.ResetToDefaults();
        Assert.Equal(5, settings.RecordingFramesPerSecond);
    }

    /// <summary>Excludes repeated pauses, freezes the manual endpoint and bounds abandoned paused sessions.</summary>
    [Fact]
    public void OnlyActiveTimeAdvancesAndTheWallLimitEndsAnAbandonedPause()
    {
        var clock = new ManualClock();
        var session = new RecordingSession(2, 15, clock);
        session.Start();
        clock.Advance(200);
        Assert.True(session.TogglePause());
        clock.Advance(5_000);
        Assert.Equal(TimeSpan.FromMilliseconds(200), session.Read().Elapsed);
        Assert.True(session.TogglePause());
        clock.Advance(300);
        Assert.True(session.TogglePause());
        session.Stop();
        clock.Advance(10_000);
        Assert.Equal(TimeSpan.FromMilliseconds(500), session.Read().Elapsed);
        Assert.True(session.Read().Ended);
        Assert.False(session.TogglePause());

        var abandoned = new RecordingSession(2, 10, clock);
        abandoned.Start();
        clock.Advance(301);
        Assert.True(abandoned.TogglePause());
        clock.Advance((long)abandoned.WallLimit.TotalMilliseconds);
        Assert.True(abandoned.Read().Ended);
        Assert.Equal(TimeSpan.FromMilliseconds(301), abandoned.Read().Elapsed);
        Assert.False(abandoned.TogglePause());
    }

    /// <summary>Decodes both formats after a pause that interrupts the previous sample and a stop during the next pause.</summary>
    /// <param name="gif">Selects GIF when true or animated WebP when false</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PausedRecordingKeepsOrderGeometryAndActiveDuration(bool gif)
    {
        byte[] first = MakePng(SKColors.Red);
        byte[] stale = MakePng(SKColors.Lime);
        byte[] last = MakePng(SKColors.Blue);
        using var output = new MemoryStream();
        using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var stop = new CancellationTokenSource();
        var session = new RecordingSession(2, 15);
        var pausedRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelledRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finalRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads = 0;

        var recording = RegionRecording.WriteAsync(
            output: output,
            sample: SampleAsync,
            session: session,
            quality: 100,
            stop: stop.Token,
            shutdown: shutdown.Token,
            gif: gif);
        await pausedRead.Task.WaitAsync(shutdown.Token);
        Assert.True(session.TogglePause());
        var before = session.Read().Elapsed;
        await cancelledRead.Task.WaitAsync(shutdown.Token);
        await Task.Delay(350, shutdown.Token);
        Assert.Equal(before, session.Read().Elapsed);
        Assert.Equal(2, Volatile.Read(ref reads));
        Assert.True(session.TogglePause());
        await finalRead.Task.WaitAsync(shutdown.Token);
        Assert.True(session.TogglePause());
        stop.Cancel();
        int activeMs = (int)session.Read().Elapsed.TotalMilliseconds;
        Assert.Same(last, await recording);

        using var codec = SKCodec.Create(output)!;
        Assert.Equal(gif ? SKEncodedImageFormat.Gif : SKEncodedImageFormat.Webp, codec.EncodedFormat);
        Assert.Equal(new SKSizeI(33, 25), codec.Info.Size);
        Assert.Equal(2, codec.FrameCount);
        int playbackMs = codec.FrameInfo.Sum(frame => frame.Duration);
        Assert.InRange(playbackMs, activeMs - 5, activeMs + 5);
        Assert.Equal(SKColors.Red, ReadPixel(codec, 0));
        Assert.Equal(SKColors.Blue, ReadPixel(codec, 1));

        /// <summary>Emulates a capture that returns old pixels while cleaning up cancellation.</summary>
        async Task<byte[]> SampleAsync(CancellationToken token)
        {
            switch (Interlocked.Increment(ref reads))
            {
                case 1:
                    return first;
                case 2:
                    pausedRead.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.Infinite, token);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        cancelledRead.TrySetResult();
                    }
                    return stale;
                case 3:
                    return last;
                default:
                    finalRead.TrySetResult();
                    await Task.Delay(Timeout.Infinite, token);
                    return stale;
            }
        }
    }

    /// <summary>Accumulates GIF centisecond rounding across frame boundaries at the 15 fps preset.</summary>
    [Fact]
    public async Task GifRoundingKeepsTheWholeClipOnItsTimeline()
    {
        using var output = new MemoryStream();
        byte[] red = MakePng(SKColors.Red);
        byte[] blue = MakePng(SKColors.Blue);
        await RegionRecording.WriteAnimationAsync(
            output: output,
            source: async (append, _) =>
        {
            for (int index = 0; index < 30; index++)
            {
                await append(index % 2 == 0 ? red : blue, index % 3 == 2 ? 66 : 67, index == 29);
            }
            return blue;
        },
            quality: 100,
            gif: true,
            shutdown: default);

        using var codec = SKCodec.Create(output)!;
        Assert.Equal(30, codec.FrameCount);
        Assert.Equal(2_000, codec.FrameInfo.Sum(frame => frame.Duration));
    }

    /// <summary>Stops a scratch write at the byte limit and still permits a header patch.</summary>
    [Fact]
    public void ScratchLimitAlsoAppliesToTheTrailer()
    {
        using var output = new MemoryStream();
        using var scratch = new RegionRecording.RecordingWriteStream(output, 4, default);
        scratch.Write([1, 2, 3, 4]);
        Assert.Throws<InvalidDataException>(() => scratch.WriteByte(5));
        scratch.Position = 1;
        scratch.Write([0, 0]);
        Assert.Equal<byte>([1, 0, 0, 4], output.ToArray());
    }

    /// <summary>Creates synthetic pixels with odd dimensions so implicit rescaling is visible.</summary>
    /// <param name="color">Solid fill for the source frame</param>
    /// <returns>PNG bytes for a 33 by 25 pixel frame</returns>
    private static byte[] MakePng(SKColor color)
    {
        using var bitmap = new SKBitmap(33, 25);
        bitmap.Erase(color);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    /// <summary>Decodes an independent replacement frame at its declared size.</summary>
    /// <param name="codec">Decoder for the encoded test animation</param>
    /// <param name="index">Zero-based frame index passed to the decoder</param>
    /// <returns>Decoded color at pixel (16, 12)</returns>
    private static SKColor ReadPixel(SKCodec codec, int index)
    {
        var info = new SKImageInfo(
            width: codec.Info.Width,
            height: codec.Info.Height,
            colorType: SKColorType.Bgra8888,
            alphaType: SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        Assert.Equal(SKCodecResult.Success,
            codec.GetPixels(
                info: info,
                pixels: bitmap.GetPixels(),
                rowBytes: bitmap.RowBytes,
                options: new SKCodecOptions(index)));
        return bitmap.GetPixel(16, 12);
    }

    /// <summary>Controls the monotonic session timeline without waiting for a real pause budget.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private long _ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        /// <summary>Returns the current synthetic time in ticks.</summary>
        /// <returns>Current synthetic timestamp in <see cref="TimeSpan"/> ticks</returns>
        public override long GetTimestamp() => _ticks;

        /// <summary>Advances the test clock explicitly.</summary>
        /// <param name="milliseconds">Number of synthetic milliseconds to add to the clock</param>
        internal void Advance(long milliseconds) => _ticks += milliseconds * TimeSpan.TicksPerMillisecond;
    }
}
