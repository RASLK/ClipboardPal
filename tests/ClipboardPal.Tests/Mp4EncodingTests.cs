using System.Buffers.Binary;
using System.Text;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class Mp4EncodingTests
{
    /// <summary>Rejects missing, relative, network and device paths without opening a process.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ffmpeg")]
    [InlineData("./ffmpeg")]
    [InlineData("file:///ffmpeg")]
    [InlineData("//server/share/ffmpeg")]
    [InlineData(@"\\server\share\ffmpeg.exe")]
    [InlineData(@"\\?\C:\tools\ffmpeg.exe")]
    public async Task MissingConfigurationCannotSample(string? path)
    {
        Assert.False(Mp4Encoder.IsLocalExecutablePath(path));
        using var output = new MemoryStream();
        var exception = await Assert.ThrowsAsync<Mp4EncodingException>(() =>
            RegionRecording.WriteMp4Async(output, _ => throw new InvalidOperationException(), 2, 80,
                default, default, path!));
        Assert.Equal(Mp4EncodingFailure.MissingConfiguration, exception.Failure);
        Assert.Null(exception.InnerException);
        Assert.Empty(output.ToArray());
    }

    /// <summary>Separates an explicitly configured but missing executable from a missing setting.</summary>
    [Fact]
    public async Task FailedLaunchDoesNotExposeThePathOrSample()
    {
        string path = Path.Combine(Path.GetTempPath(), $"mp4-missing-{Guid.NewGuid():N}", "ffmpeg.exe");
        Assert.True(Mp4Encoder.IsLocalExecutablePath(path));
        using var output = new MemoryStream();
        var exception = await Assert.ThrowsAsync<Mp4EncodingException>(() =>
            RegionRecording.WriteMp4Async(output, _ => throw new InvalidOperationException(), 2, 80,
                default, default, path));
        Assert.Equal(Mp4EncodingFailure.StartFailed, exception.Failure);
        Assert.Null(exception.InnerException);
        Assert.DoesNotContain("mp4-missing", exception.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Checks fixed pipe arguments and avoids shell launch, device capture and inherited secrets.</summary>
    [Fact]
    public void EncoderUsesAnExplicitExecutableAndPipes()
    {
        string path = Path.Combine(Path.GetTempPath(), "local tools", "ffmpeg.exe");
        var start = Mp4Encoder.CreateStartInfo(path, 65);
        Assert.Equal(path, start.FileName);
        Assert.Equal(Path.GetPathRoot(path), start.WorkingDirectory);
        Assert.False(start.UseShellExecute);
        Assert.True(start.RedirectStandardInput && start.RedirectStandardOutput && start.RedirectStandardError);
        Assert.Empty(start.Environment);
        Assert.Contains("pipe:0", start.ArgumentList);
        Assert.Equal("pipe:1", start.ArgumentList[^1]);
        Assert.Contains("-an", start.ArgumentList);
        Assert.Contains("libx264", start.ArgumentList);
        Assert.Contains("mp4", start.ArgumentList);
    }

    /// <summary>Retains missing frames' time and rounds on a shared grid instead of rounding each sample.</summary>
    [Fact]
    public void SlowAndFastSamplesShareOneFiveFpsTimeline()
    {
        int[] elapsed = [0, 200, 401, 976, 1_200, 2_000, 30_000];
        int[] frames = [0, 1, 2, 4, 6, 10, 150];
        Assert.Equal(frames, elapsed.Select(time => Mp4Encoder.FramesThrough(time, final: false)));
        Assert.Equal(2, RegionRecording.DurationSeconds(1));
        Assert.Equal(30, RegionRecording.DurationSeconds(31));
    }

    /// <summary>A partial terminal slot belongs to the last captured change after a short manual recording.</summary>
    [Fact]
    public void LastSampleRemainsVisibleWhenStoppedBetweenSlots()
    {
        int firstFrames = Mp4Encoder.FramesThrough(201, final: false);
        int totalFrames = Mp4Encoder.FramesThrough(350, final: true);
        var playback = Enumerable.Repeat("red", firstFrames).Concat(Enumerable.Repeat("blue", totalFrames - firstFrames));
        Assert.Equal(["red", "blue"], playback);
    }

    /// <summary>Maps the quality range to increasingly fine H.264 quantization without claiming lossless output.</summary>
    [Fact]
    public void HigherQualityLowersCrf()
    {
        Assert.Equal(35, Mp4Encoder.ConstantRateFactor(0));
        Assert.Equal(26, Mp4Encoder.ConstantRateFactor(50));
        Assert.Equal(17, Mp4Encoder.ConstantRateFactor(100));
        Assert.Throws<ArgumentOutOfRangeException>(() => Mp4Encoder.ConstantRateFactor(101));
    }

    /// <summary>Rejects an oversize write before it reaches scratch storage and accepts exactly the limit.</summary>
    [Fact]
    public async Task MuxedOutputIsCappedWhileCopying()
    {
        byte[] bytes = [.. Box("ftyp"), .. Box("moov"), .. Box("moof"), .. Box("mdat"), .. Box("mfra")];
        using var stdout = new MemoryStream(bytes, writable: false);
        using var scratch = new MemoryStream();

        var exception = await Assert.ThrowsAsync<Mp4EncodingException>(() =>
            Mp4Encoder.CopyOutputAsync(stdout, scratch, bytes.Length - 1, default));
        Assert.Equal(Mp4EncodingFailure.OutputLimit, exception.Failure);
        Assert.Equal(bytes.Length - Box("mfra").Length, scratch.Length);

        stdout.Position = 0;
        scratch.SetLength(0);
        await Mp4Encoder.CopyOutputAsync(stdout, scratch, bytes.Length, default);
        Assert.Equal(bytes, scratch.ToArray());
    }

    /// <summary>Rejects missing, empty and truncated media data even when the file has an MP4 header.</summary>
    [Theory]
    [InlineData("missing-mdat")]
    [InlineData("empty-mdat")]
    [InlineData("truncated-mdat")]
    [InlineData("missing-trailer")]
    [InlineData("truncated-trailer-header")]
    public async Task IncompleteFragmentedMp4Fails(string broken)
    {
        byte[] ftyp = Box("ftyp");
        byte[] moov = Box("moov");
        byte[] moof = Box("moof");
        byte[] mdat = Box("mdat");
        byte[] mfra = Box("mfra");
        byte[] bytes = broken switch
        {
            "missing-mdat" => [.. ftyp, .. moov, .. moof, .. mfra],
            "empty-mdat" => [.. ftyp, .. moov, .. moof, .. Box("mdat", 0), .. mfra],
            "truncated-mdat" => [.. ftyp, .. moov, .. moof, .. mdat[..^1]],
            "missing-trailer" => [.. ftyp, .. moov, .. moof, .. mdat],
            "truncated-trailer-header" => [.. ftyp, .. moov, .. moof, .. mdat, .. mfra[..7]],
            _ => throw new ArgumentOutOfRangeException(nameof(broken))
        };
        using var stdout = new MemoryStream(bytes, writable: false);
        using var scratch = new MemoryStream();
        var exception = await Assert.ThrowsAsync<Mp4EncodingException>(() =>
            Mp4Encoder.CopyOutputAsync(stdout, scratch, RegionRecording.MaxBytes, default));
        Assert.Equal(Mp4EncodingFailure.EncodingFailed, exception.Failure);
    }

    /// <summary>Cancellation prevents the output pump from copying the first box.</summary>
    [Fact]
    public async Task CancelledPumpLeavesScratchEmpty()
    {
        using var stdout = new MemoryStream(Box("ftyp"), writable: false);
        using var scratch = new MemoryStream();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Mp4Encoder.CopyOutputAsync(stdout, scratch, RegionRecording.MaxBytes, new CancellationToken(true)));
        Assert.Empty(scratch.ToArray());
    }

    /// <summary>Builds a small placeholder box for validating top-level order and byte boundaries.</summary>
    private static byte[] Box(string type, int payloadBytes = 1)
    {
        var bytes = new byte[8 + payloadBytes];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)bytes.Length);
        Encoding.ASCII.GetBytes(type, bytes.AsSpan(4, 4));
        return bytes;
    }
}
