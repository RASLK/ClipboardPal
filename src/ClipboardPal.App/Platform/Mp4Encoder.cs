using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using SkiaSharp;

namespace ClipboardPal.Platform;

/// <summary>Encodes annotated PNG samples into a fragmented H.264 MP4 over local pipes.</summary>
internal static class Mp4Encoder
{
    private const int MaxPngBytes = 65 * 1024 * 1024;
    private const int EncodingGraceSeconds = 15;
    private static readonly TimeSpan EncodingGrace = TimeSpan.FromSeconds(EncodingGraceSeconds);
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Returns the explicitly configured executable path after a syntax-only check.</summary>
    internal static string? ConfiguredPath
    {
        get
        {
            string? path = Environment.GetEnvironmentVariable("CLIPBOARDPAL_FFMPEG");
            return IsLocalExecutablePath(path) ? path : null;
        }
    }

    /// <summary>Accepts a fully qualified local path without looking in PATH or the working directory.</summary>
    /// <param name="path">The configured executable path to check</param>
    /// <returns>True when the path passes the platform's absolute local path syntax checks</returns>
    internal static bool IsLocalExecutablePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl) || !Path.IsPathFullyQualified(path))
        {
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            return !path.StartsWith("//", StringComparison.Ordinal) && !Path.EndsInDirectorySeparator(path);
        }

        // A drive-qualified .exe avoids UNC and device paths, shell scripts and executable extension inference.
        return path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' &&
               !path.AsSpan(2).Contains(':') && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Writes a complete MP4 into the caller's empty scratch stream and returns its last sampled PNG.</summary>
    /// <param name="output">The caller's empty, writable, seekable scratch stream</param>
    /// <param name="sample">The callback that captures one PNG with the frame cancellation token</param>
    /// <param name="session">The active timeline and frame rate for live sampling</param>
    /// <param name="quality">The requested H.264 quality setting</param>
    /// <param name="stop">A request to finish early using frames already captured</param>
    /// <param name="shutdown">Cancellation that discards the entire recording</param>
    /// <param name="ffmpegPath">The explicitly configured FFmpeg executable path</param>
    /// <returns>The last sampled PNG for the preview</returns>
    internal static Task<byte[]> WriteAsync(Stream output, Func<CancellationToken, Task<byte[]>> sample,
        RecordingSession session, int quality, CancellationToken stop, CancellationToken shutdown, string ffmpegPath) =>
        WriteFramesAsync(
            output: output,
            source: (append, token) => RegionRecording.SampleAsync(
                sample: sample,
                append: append,
                session: session,
                stop: stop,
                shutdown: token),
            captureTime: session.WallLimit,
            quality: quality,
            stop: stop,
            shutdown: shutdown,
            ffmpegPath: ffmpegPath,
            framesPerSecond: session.FramesPerSecond);

    /// <summary>Encodes a timed PNG source with the same bounded worker for live and completed captures.</summary>
    /// <param name="output">The caller's empty, writable, seekable scratch stream</param>
    /// <param name="source">The source that appends timed PNGs and supplies the preview</param>
    /// <param name="captureTime">The source time budget before the encoder grace period is added</param>
    /// <param name="quality">The requested H.264 quality setting</param>
    /// <param name="stop">A stop request that starts the worker's finalization grace period</param>
    /// <param name="shutdown">Cancellation that aborts the whole operation</param>
    /// <param name="ffmpegPath">The explicitly configured FFmpeg executable path</param>
    /// <param name="framesPerSecond">The output frame rate used for input timing and sample repetition</param>
    /// <param name="workerStarted">An optional callback that receives the new worker's process ID</param>
    /// <returns>The preview PNG supplied by the source after the MP4 stream has been rewound</returns>
    internal static async Task<byte[]> WriteFramesAsync(Stream output, RecordingFrameSource source,
        TimeSpan captureTime, int quality, CancellationToken stop, CancellationToken shutdown, string ffmpegPath,
        int framesPerSecond = RegionRecording.FramesPerSecond, Action<int>? workerStarted = null)
    {
        shutdown.ThrowIfCancellationRequested();
        stop.ThrowIfCancellationRequested();
        if (!output.CanWrite || !output.CanSeek || output.Length != 0 || output.Position != 0)
        {
            throw new ArgumentException("MP4 recording requires an empty, writable, seekable stream.", nameof(output));
        }

        var startInfo = CreateStartInfo(ffmpegPath, quality, framesPerSecond);
        using var stopDeadline = new CancellationTokenSource();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdown, stopDeadline.Token);
        lifetime.CancelAfter(captureTime + EncodingGrace);
        using var stopRegistration = stop.Register(() => stopDeadline.CancelAfter(EncodingGrace));
        using var process = Start(startInfo);
        using var input = process.StandardInput.BaseStream;
        using var stdout = process.StandardOutput.BaseStream;
        using var stderr = process.StandardError.BaseStream;
        var exit = process.WaitForExitAsync();
        var reap = StopWorkerOnCancellationAsync(process, exit, lifetime.Token);
        Mp4EncodingException? outputFailure = null;
        var pipes = Task.WhenAll(PumpOutputAsync(), stderr.CopyToAsync(Stream.Null, 4_096, lifetime.Token));
        SKSizeI dimensions = default;
        int elapsedMs = 0;
        int frameCount = 0;
        bool complete = false;

        try
        {
            workerStarted?.Invoke(process.Id);
            var preview = await source(AppendAsync, lifetime.Token).ConfigureAwait(false);
            await input.DisposeAsync().ConfigureAwait(false);
            await pipes.WaitAsync(lifetime.Token).ConfigureAwait(false);
            await exit.WaitAsync(lifetime.Token).ConfigureAwait(false);
            lifetime.Token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
            {
                throw new Mp4EncodingException(Mp4EncodingFailure.EncodingFailed);
            }

            output.Position = 0;
            complete = true;
            return preview;
        }
        catch (Exception) when (shutdown.IsCancellationRequested)
        {
            shutdown.ThrowIfCancellationRequested();
            throw;
        }
        catch (Exception) when (Volatile.Read(ref outputFailure) is { } failure)
        {
            throw failure;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            throw new Mp4EncodingException(Mp4EncodingFailure.TimedOut);
        }
        catch (Exception error) when (error is IOException and not Mp4EncodingException or UnauthorizedAccessException)
        {
            // Pipe and filesystem exceptions can contain private paths or system details.
            if (lifetime.IsCancellationRequested)
            {
                throw new Mp4EncodingException(Mp4EncodingFailure.TimedOut);
            }

            throw new Mp4EncodingException(Mp4EncodingFailure.EncodingFailed);
        }
        finally
        {
            try
            {
                if (!complete)
                {
                    await lifetime.CancelAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                try
                {
                    await reap.ConfigureAwait(false);
                }
                catch (Mp4EncodingException) when (!complete)
                {
                    // Keep the original failure if the OS does not finish reaping in time.
                }
                finally
                {
                    await JoinPipesAsync(pipes).ConfigureAwait(false);
                }
            }
        }

        /// <summary>Fills the elapsed active-time range on the selected frame grid using the last captured image.</summary>
        async Task AppendAsync(byte[] png, int durationMs, bool final)
        {
            lifetime.Token.ThrowIfCancellationRequested();
            dimensions = ValidateFrame(png, dimensions);
            elapsedMs += durationMs;
            int through = Math.Max(1, FramesThrough(elapsedMs, final, framesPerSecond));
            while (frameCount < through)
            {
                await input.WriteAsync(png, lifetime.Token).ConfigureAwait(false);
                frameCount++;
            }
        }

        /// <summary>Signals a failed or oversized output to sampling before any more PNGs are requested.</summary>
        async Task PumpOutputAsync()
        {
            try
            {
                await CopyOutputAsync(
                    stdout: stdout,
                    output: output,
                    maxBytes: RegionRecording.MaxBytes,
                    token: lifetime.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                var failure = error as Mp4EncodingException ?? new Mp4EncodingException(Mp4EncodingFailure.EncodingFailed);
                Volatile.Write(ref outputFailure, failure);
                await lifetime.CancelAsync().ConfigureAwait(false);
                throw failure;
            }
        }
    }

    /// <summary>Counts complete frame slots on an exact integer-rate grid, rounding the final partial slot up.</summary>
    /// <param name="elapsedMs">The cumulative active duration in milliseconds</param>
    /// <param name="final">Whether the final partial slot counts</param>
    /// <param name="framesPerSecond">The number of frame slots per second</param>
    /// <returns>The number of frame slots through the supplied duration</returns>
    internal static int FramesThrough(int elapsedMs, bool final, int framesPerSecond = RegionRecording.FramesPerSecond) =>
        (elapsedMs * framesPerSecond + (final ? 999 : 0)) / 1_000;

    /// <summary>Translates higher UI quality to lower CRF; yuv420p shares subsampled chroma at every setting.</summary>
    /// <param name="quality">The UI quality value to convert to an encoder setting</param>
    /// <returns>The corresponding H.264 constant rate factor, with smaller values for higher quality</returns>
    internal static int ConstantRateFactor(int quality)
    {
        CaptureExport.ValidateQuality(quality);
        return 35 - (quality * 18 + 50) / 100;
    }

    /// <summary>Selects only piped PNG input and silent H.264 MP4 output, with bounded codec threading.</summary>
    /// <param name="ffmpegPath">The explicitly configured FFmpeg executable path</param>
    /// <param name="quality">The requested quality converted to the H.264 rate factor</param>
    /// <param name="framesPerSecond">The frame rate declared on the PNG input pipe</param>
    /// <returns>The process settings and arguments for the local encoder worker</returns>
    internal static ProcessStartInfo CreateStartInfo(string ffmpegPath, int quality,
        int framesPerSecond = RegionRecording.FramesPerSecond)
    {
        var start = CreateLocalProcessInfo(ffmpegPath);
        string rate = framesPerSecond.ToString(CultureInfo.InvariantCulture);
        string crf = ConstantRateFactor(quality).ToString(CultureInfo.InvariantCulture);
        // Keep padding in RGB so odd-width and odd-height edges are preserved before chroma subsampling.
        string[] arguments =
        [
            "-hide_banner", "-loglevel", "error", "-nostats", "-nostdin", "-xerror", "-abort_on", "empty_output",
            "-filter_threads", "1",
            "-protocol_whitelist", "pipe", "-f", "image2pipe", "-framerate", rate, "-c:v", "png", "-threads", "1",
            "-i", "pipe:0", "-map", "0:v:0", "-map_metadata", "-1", "-map_chapters", "-1", "-an", "-sn", "-dn",
            "-vf", "format=rgba,pad=ceil(iw/2)*2:ceil(ih/2)*2:0:0:black,format=rgba",
            "-c:v", "libx264", "-threads", "2", "-preset", "veryfast", "-crf", crf,
            "-pix_fmt", "yuv420p", "-bf", "0", "-movflags", "+empty_moov+default_base_moof",
            "-frag_duration", "1000000", "-f", "mp4", "pipe:1"
        ];
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return start;
    }

    /// <summary>Creates a direct subprocess with private pipes and no inherited environment variables.</summary>
    /// <param name="executablePath">The fully qualified local executable path</param>
    /// <returns>Start information with redirected standard streams and an empty environment</returns>
    internal static ProcessStartInfo CreateLocalProcessInfo(string executablePath)
    {
        if (!IsLocalExecutablePath(executablePath))
        {
            throw new Mp4EncodingException(Mp4EncodingFailure.MissingConfiguration);
        }

        var start = new ProcessStartInfo(executablePath)
        {
            WorkingDirectory = Path.GetPathRoot(executablePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        // For example, FFREPORT might otherwise write a log on disk and loader settings can inject code.
        start.Environment.Clear();
        return start;
    }

    /// <summary>Check the even dimensions required for H.264 so the editor can explain a padded size limit.</summary>
    /// <param name="size">The decoded frame size before even-dimension padding</param>
    /// <returns>True when the dimensions and padded pixel count fit the recording limits</returns>
    internal static bool FitsFrame(SKSizeI size) =>
        size.Width is > 0 and <= CaptureExport.MaxWebPDimension &&
        size.Height is > 0 and <= CaptureExport.MaxWebPDimension &&
        (long)(size.Width + (size.Width & 1)) * (size.Height + (size.Height & 1)) <= CaptureExport.MaxRecordingPixels;

    /// <summary>Rejects unreadable inputs, changing dimensions and excessive decoded sizes before writing a PNG.</summary>
    /// <param name="png">The next encoded PNG frame</param>
    /// <param name="dimensions">The size of the first frame, or an empty size before that frame</param>
    /// <returns>The validated dimensions of the supplied PNG</returns>
    private static SKSizeI ValidateFrame(byte[] png, SKSizeI dimensions)
    {
        if (png.Length > MaxPngBytes)
        {
            throw new InvalidDataException("The recording frame exceeds the PNG input limit.");
        }

        using var codec = CaptureExport.OpenPng(png);
        var size = codec.Info.Size;
        if (!FitsFrame(size))
        {
            throw new InvalidDataException("The recording frame exceeds the MP4 frame size limit.");
        }

        if (!dimensions.IsEmpty && dimensions != size)
        {
            throw new InvalidDataException("All recording frames must have the same dimensions.");
        }

        return size;
    }

    /// <summary>Validates top-level MP4 framing and copies payloads without buffering the video.</summary>
    /// <param name="stdout">The MP4 byte stream emitted by the encoder</param>
    /// <param name="output">The scratch stream that receives validated MP4 boxes</param>
    /// <param name="maxBytes">The total number of output bytes allowed, including box headers</param>
    /// <param name="token">Cancellation for reads from the worker and writes to scratch storage</param>
    internal static async Task CopyOutputAsync(Stream stdout, Stream output, long maxBytes, CancellationToken token)
    {
        var header = new byte[16];
        var buffer = new byte[64 * 1024];
        long bytesWritten = 0;
        var expected = BoxOrder.FileType;
        int read;
        while ((read = await stdout.ReadAtLeastAsync(
            buffer: header.AsMemory(0, 8),
            minimumBytes: 8,
            throwOnEndOfStream: false,
            cancellationToken: token)
                   .ConfigureAwait(false)) != 0)
        {
            if (read != 8)
            {
                throw new Mp4EncodingException(Mp4EncodingFailure.EncodingFailed);
            }

            int headerLength = 8;
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size == 1)
            {
                read = await stdout.ReadAtLeastAsync(
                    buffer: header.AsMemory(8, 8),
                    minimumBytes: 8,
                    throwOnEndOfStream: false,
                    cancellationToken: token).ConfigureAwait(false);
                if (read != 8)
                {
                    throw new Mp4EncodingException(Mp4EncodingFailure.EncodingFailed);
                }

                headerLength = 16;
                size = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8));
            }

            if (size <= (ulong)headerLength)
            {
                throw new Mp4EncodingException(Mp4EncodingFailure.EncodingFailed);
            }

            expected = NextBox(expected, header.AsSpan(4, 4));
            if (size > (ulong)(maxBytes - bytesWritten))
            {
                throw new Mp4EncodingException(Mp4EncodingFailure.OutputLimit);
            }

            await output.WriteAsync(header.AsMemory(0, headerLength), token).ConfigureAwait(false);
            long remaining = (long)size - headerLength;
            while (remaining > 0)
            {
                read = await stdout.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), token)
                    .ConfigureAwait(false);
                if (read == 0)
                {
                    throw new Mp4EncodingException(Mp4EncodingFailure.EncodingFailed);
                }

                await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                remaining -= read;
            }

            bytesWritten += (long)size;
        }

        token.ThrowIfCancellationRequested();
        if (expected != BoxOrder.Complete)
        {
            throw new Mp4EncodingException(Mp4EncodingFailure.EncodingFailed);
        }
    }

    /// <summary>Requires the fixed FFmpeg muxer's header, one or more media fragments and its final trailer.</summary>
    /// <param name="expected">The next allowed position in the MP4 box sequence</param>
    /// <param name="type">The four-byte box type from the current header</param>
    /// <returns>The next expected position after the current box</returns>
    private static BoxOrder NextBox(BoxOrder expected, ReadOnlySpan<byte> type) => expected switch
    {
        BoxOrder.FileType when type.SequenceEqual("ftyp"u8) => BoxOrder.Movie,
        BoxOrder.Movie when type.SequenceEqual("moov"u8) => BoxOrder.FirstFragment,
        BoxOrder.FirstFragment or BoxOrder.FragmentOrTrailer when type.SequenceEqual("moof"u8) => BoxOrder.MediaData,
        BoxOrder.MediaData when type.SequenceEqual("mdat"u8) => BoxOrder.FragmentOrTrailer,
        BoxOrder.FragmentOrTrailer when type.SequenceEqual("mfra"u8) => BoxOrder.Complete,
        _ => throw new Mp4EncodingException(Mp4EncodingFailure.EncodingFailed)
    };

    private enum BoxOrder
    {
        FileType,
        Movie,
        FirstFragment,
        MediaData,
        FragmentOrTrailer,
        Complete
    }

    /// <summary>Starts the configured executable and replaces OS errors with a fixed failure.</summary>
    /// <param name="start">The configured launch information with redirected pipes</param>
    /// <returns>The process handle for the started encoder</returns>
    private static Process Start(ProcessStartInfo start)
    {
        try
        {
            return Process.Start(start) ?? throw new Mp4EncodingException(Mp4EncodingFailure.StartFailed);
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            throw new Mp4EncodingException(Mp4EncodingFailure.StartFailed);
        }
    }

    /// <summary>Terminates a cancelled worker and awaits its exit independently of the cancelled token.</summary>
    /// <param name="process">The worker process whose pipes belong to this operation</param>
    /// <param name="exit">The task that completes when the process exits</param>
    /// <param name="token">Cancellation that triggers worker termination</param>
    private static async Task StopWorkerOnCancellationAsync(Process process, Task exit, CancellationToken token)
    {
        try
        {
            await exit.WaitAsync(token).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // FFmpeg uses threads. The tree form also stops any descendants retaining these pipes.
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { } // Already exited.
            catch (Exception error) when (error is Win32Exception or AggregateException)
            {
                try { process.Kill(); }
                catch (Exception failure) when (failure is InvalidOperationException or Win32Exception) { }
            }

            try
            {
                await exit.WaitAsync(CleanupTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new Mp4EncodingException(Mp4EncodingFailure.TimedOut);
            }
        }
    }

    /// <summary>Observes cancelled or failed pipe tasks before releasing the process handles.</summary>
    /// <param name="pipes">The combined task that drains standard output and standard error</param>
    private static async Task JoinPipesAsync(Task pipes)
    {
        try
        {
            await pipes.WaitAsync(CleanupTimeout).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The recording path already reported the failure; keep cleanup diagnostics private.
            ForegroundHelper.ObserveFailure(pipes);
        }
    }
}

internal enum Mp4EncodingFailure
{
    MissingConfiguration,
    StartFailed,
    EncodingFailed,
    TimedOut,
    OutputLimit
}

/// <summary>Reports a predefined encoding failure without subprocess diagnostics or user paths.</summary>
internal sealed class Mp4EncodingException : IOException
{
    /// <summary>Creates a safe failure for the editor to present in the user's language.</summary>
    /// <param name="failure">The predefined failure category retained for presentation</param>
    internal Mp4EncodingException(Mp4EncodingFailure failure) : base("MP4 recording failed.") => Failure = failure;

    internal Mp4EncodingFailure Failure { get; }
}
