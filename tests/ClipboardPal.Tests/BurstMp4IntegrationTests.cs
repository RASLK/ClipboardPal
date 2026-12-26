using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using ClipboardPal.Platform;
using SkiaSharp;
using static ClipboardPal.Tests.BurstExportTests;

namespace ClipboardPal.Tests;

public sealed class BurstMp4IntegrationTests
{
    /// <summary>Probes a trimmed burst and decodes each repeated frame on the shared MP4 timeline.</summary>
    [Mp4CodecFact]
    public async Task TrimmedBurstKeepsOrderAndRoundsTheTerminalSlotUp()
    {
        string encoder = LocalTool(Mp4CodecIntegrationTests.EncoderVariable);
        string probe = LocalTool(Mp4CodecIntegrationTests.ProbeVariable);
        byte[] red = MakePng(SKColors.Red);
        byte[] blue = MakePng(SKColors.Blue);
        byte[] outside = MakePng(SKColors.Lime);
        BurstFrame[] frames =
        [
            Frame(outside, 0), Frame(red, 350), Frame(red, 706), Frame(blue, 1_062), Frame(red, 1_568, 120)
        ];
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var output = new MemoryStream();

        byte[] preview = await BurstExport.WriteAsync(output, frames, 1, 4, (frame, _) => frame,
            100, "MP4", encoder, deadline.Token);

        Assert.Same(red, preview);
        Assert.Equal(0, output.Position);
        byte[] video = output.ToArray();
        byte[] metadata = await InspectAsync(probe, video, "-v", "error", "-protocol_whitelist", "pipe",
            "-f", "mov", "-i", "pipe:0", "-show_entries",
            "stream=codec_name,codec_type,width,height,r_frame_rate:frame=best_effort_timestamp_time", "-of", "json");
        using var document = JsonDocument.Parse(metadata);
        var stream = Assert.Single(document.RootElement.GetProperty("streams").EnumerateArray());
        Assert.Equal("h264", stream.GetProperty("codec_name").GetString());
        Assert.Equal("video", stream.GetProperty("codec_type").GetString());
        Assert.Equal("5/1", stream.GetProperty("r_frame_rate").GetString());
        Assert.Equal(16, stream.GetProperty("width").GetInt32());
        Assert.Equal(16, stream.GetProperty("height").GetInt32());

        var actualFrames = document.RootElement.GetProperty("frames");
        decimal[] timestamps = actualFrames.EnumerateArray().Select(frame =>
            decimal.Parse(frame.GetProperty("best_effort_timestamp_time").GetString()!, CultureInfo.InvariantCulture))
            .ToArray();
        Assert.Equal([0m, 0.2m, 0.4m, 0.6m, 0.8m, 1m, 1.2m], timestamps);
        Assert.Equal(TimeSpan.FromMilliseconds(1_338), BurstExport.Duration(frames, 1, 4));
        Assert.Equal(1.4m, timestamps[^1] + 0.2m);

        byte[] pixels = await InspectAsync(encoder, video, "-v", "error", "-nostdin", "-xerror",
            "-protocol_whitelist", "pipe", "-f", "mov", "-i", "pipe:0", "-map", "0:v:0",
            "-threads", "1", "-f", "rawvideo", "-pix_fmt", "rgb24", "pipe:1");
        const int frameBytes = 16 * 16 * 3;
        bool[] redFrames = [true, true, true, false, false, false, true];
        Assert.Equal(redFrames.Length * frameBytes, pixels.Length);
        for (int index = 0; index < redFrames.Length; index++)
        {
            int offset = index * frameBytes + (8 * 16 + 8) * 3;
            var pixel = new SKColor(pixels[offset], pixels[offset + 1], pixels[offset + 2]);
            Assert.True(redFrames[index] ? pixel.Red > 170 && pixel.Blue < 60 : pixel.Blue > 170 && pixel.Red < 60);
            Assert.InRange(pixel.Green, 0, 60);
        }
    }

    /// <summary>Verifies that sub-millisecond exposures do not create an extra 200 ms slot.</summary>
    [Mp4CodecFact]
    public async Task FractionalMillisecondsDoNotAddAnotherSlot()
    {
        string encoder = LocalTool(Mp4CodecIntegrationTests.EncoderVariable);
        var frames = ShortTerminalExposure(MakePng(SKColors.Red), MakePng(SKColors.Blue));
        using var output = new MemoryStream();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));

        await BurstExport.WriteAsync(output, frames, 0, 1, (frame, _) => frame, 100, "MP4", encoder, deadline.Token);

        byte[] pixels = await InspectAsync(encoder, output.ToArray(), "-v", "error", "-nostdin", "-xerror",
            "-protocol_whitelist", "pipe", "-f", "mov", "-i", "pipe:0", "-map", "0:v:0",
            "-threads", "1", "-f", "rawvideo", "-pix_fmt", "rgb24", "pipe:1");
        const int frameBytes = 16 * 16 * 3;
        Assert.Equal(2 * frameBytes, pixels.Length);
        Assert.True(pixels[0] > 170 && pixels[2] < 60);
        Assert.True(pixels[frameBytes] < 60 && pixels[frameBytes + 2] > 170);
    }

    /// <summary>Cancels a started worker before delivering its first PNG to stdin.</summary>
    [Mp4CodecFact]
    public async Task DiscardCancelsTheWorkerBeforeItCanPublish()
    {
        byte[] png = MakePng(SKColors.Red);
        BurstFrame[] frames = [Frame(png, 0), Frame(png, 350)];
        using var discard = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var output = new MemoryStream();
        int renders = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => BurstExport.WriteAsync(output, frames, 0, 1,
            (frame, _) =>
            {
                renders++;
                discard.Cancel();
                return frame;
            }, 100, "MP4", LocalTool(Mp4CodecIntegrationTests.EncoderVariable), discard.Token));
        Assert.Equal(1, renders);
        Assert.Empty(output.ToArray());
    }

    /// <summary>Gets an explicitly configured codec fixture tool.</summary>
    private static string LocalTool(string variable) =>
        Assert.IsType<string>(Environment.GetEnvironmentVariable(variable));

    /// <summary>Runs a diagnostic tool against a small synthetic MP4 with private pipes and a bounded lifetime.</summary>
    internal static async Task<byte[]> InspectAsync(string executable, byte[] video, params string[] arguments)
    {
        var start = Mp4Encoder.CreateLocalProcessInfo(executable);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var child = Assert.IsType<Process>(Process.Start(start));
        using var input = child.StandardInput.BaseStream;
        using var stdout = child.StandardOutput.BaseStream;
        using var stderr = child.StandardError.BaseStream;
        const int limit = 16 * 1024;
        var buffer = new byte[limit + 1];
        var feed = SendAsync();
        var read = stdout.ReadAtLeastAsync(buffer, buffer.Length, false, deadline.Token).AsTask();
        var errors = stderr.CopyToAsync(Stream.Null, 4_096, deadline.Token);
        var exit = child.WaitForExitAsync();
        try
        {
            int length = await read.WaitAsync(deadline.Token);
            Assert.InRange(length, 1, limit);
            await Task.WhenAll(feed, errors, exit).WaitAsync(deadline.Token);
            Assert.Equal(0, child.ExitCode);
            return buffer[..length];
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                await exit.WaitAsync(TimeSpan.FromSeconds(3));
            }
        }

        /// <summary>Sends the synthetic video and closes stdin so the tool can finish reading.</summary>
        async Task SendAsync()
        {
            await input.WriteAsync(video, deadline.Token);
            await input.DisposeAsync();
        }
    }
}
