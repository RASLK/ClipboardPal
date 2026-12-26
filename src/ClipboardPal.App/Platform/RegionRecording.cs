using ClipboardPal.Core.Models;

namespace ClipboardPal.Platform;

/// <summary>Samples one selection serially so slow native captures cannot queue frames or grow a backlog.</summary>
internal static class RegionRecording
{
    internal const int FramesPerSecond = AppSettings.DefaultRecordingFramesPerSecond;
    internal const long MaxBytes = 256L * 1024 * 1024;

    /// <summary>
    /// Writes timed frames to a seekable scratch stream. Manual stop keeps the frames
    /// already sampled, while application shutdown cancels the entire export. Returns a preview PNG.
    /// </summary>
    /// <param name="output">The caller's seekable scratch stream for the finished animation</param>
    /// <param name="sample">The callback that reads one PNG for a live frame</param>
    /// <param name="seconds">The requested active capture duration in seconds</param>
    /// <param name="quality">The quality setting for WebP encoding</param>
    /// <param name="stop">A request to finish with frames already sampled</param>
    /// <param name="shutdown">Cancellation that discards the entire export</param>
    /// <param name="gif">Whether to encode GIF instead of WebP</param>
    /// <returns>The final sampled PNG for the preview</returns>
    internal static Task<byte[]> WriteAsync(Stream output, Func<CancellationToken, Task<byte[]>> sample,
        int seconds, int quality, CancellationToken stop, CancellationToken shutdown, bool gif = false) =>
        WriteAsync(
            output: output,
            sample: sample,
            session: new RecordingSession(seconds, FramesPerSecond),
            quality: quality,
            stop: stop,
            shutdown: shutdown,
            gif: gif);

    /// <summary>Streams live captures using the same clock as the pause and countdown controls.</summary>
    /// <param name="output">The caller's seekable scratch stream for the finished animation</param>
    /// <param name="sample">The callback that reads one PNG for a live frame</param>
    /// <param name="session">The shared recording timeline, including pause state and frame rate</param>
    /// <param name="quality">The quality setting for WebP encoding</param>
    /// <param name="stop">A request to finish with frames already sampled</param>
    /// <param name="shutdown">Cancellation that discards the entire export</param>
    /// <param name="gif">Whether to encode GIF instead of WebP</param>
    /// <returns>The final sampled PNG for the preview</returns>
    internal static Task<byte[]> WriteAsync(Stream output, Func<CancellationToken, Task<byte[]>> sample,
        RecordingSession session, int quality, CancellationToken stop, CancellationToken shutdown, bool gif = false) =>
        WriteAnimationAsync(
            output: output,
            source: (append, token) => SampleAsync(
                sample: sample,
                append: append,
                session: session,
                stop: stop,
                shutdown: token),
            quality: quality,
            gif: gif,
            shutdown: shutdown);

    /// <summary>Encodes timed frames into a GIF or WebP and rewinds the completed stream for the caller.</summary>
    /// <param name="output">The caller's seekable scratch stream for the finished animation</param>
    /// <param name="source">The source that appends timed frames and returns its preview PNG</param>
    /// <param name="quality">The quality setting for WebP encoding</param>
    /// <param name="gif">Whether to encode GIF instead of WebP</param>
    /// <param name="shutdown">Cancellation for the entire export</param>
    /// <returns>The source's preview PNG after the animation stream has been rewound</returns>
    internal static async Task<byte[]> WriteAnimationAsync(Stream output, RecordingFrameSource source,
        int quality, bool gif, CancellationToken shutdown)
    {
        shutdown.ThrowIfCancellationRequested();
        using var scratch = new RecordingWriteStream(output, MaxBytes, shutdown);
        using IAnimationEncoder encoder = gif ? new AnimatedGif(scratch, shutdown) : new AnimatedWebP(scratch, quality);
        int elapsedMs = 0;
        int writtenUnits = 0;
        var preview = await source((png, durationMs, _) =>
        {
            shutdown.ThrowIfCancellationRequested();
            if (gif)
            {
                // Round shared boundaries, so sub-centisecond errors cannot accumulate across the clip.
                elapsedMs += durationMs;
                int boundary = Math.Max(writtenUnits + 1, (elapsedMs + 5) / 10);
                durationMs = (boundary - writtenUnits) * 10;
                writtenUnits = boundary;
            }
            encoder.AddFrame(png, durationMs);
            return Task.CompletedTask;
        }, shutdown).ConfigureAwait(false);
        encoder.Complete();
        shutdown.ThrowIfCancellationRequested();
        output.Position = 0;
        return preview;
    }

    /// <summary>Exports the same annotated samples as a silent H.264 MP4 using the explicitly configured executable.</summary>
    /// <param name="output">The caller's empty, seekable scratch stream for the MP4</param>
    /// <param name="sample">The callback that reads one PNG for a live frame</param>
    /// <param name="seconds">The requested active capture duration in seconds</param>
    /// <param name="quality">The H.264 quality setting</param>
    /// <param name="stop">A request to finish with frames already sampled</param>
    /// <param name="shutdown">Cancellation that discards the entire export</param>
    /// <param name="ffmpegPath">The explicitly configured FFmpeg executable path</param>
    /// <returns>The final sampled PNG for the preview</returns>
    internal static Task<byte[]> WriteMp4Async(Stream output, Func<CancellationToken, Task<byte[]>> sample,
        int seconds, int quality, CancellationToken stop, CancellationToken shutdown, string ffmpegPath) =>
        WriteMp4Async(
            output: output,
            sample: sample,
            session: new RecordingSession(seconds, FramesPerSecond),
            quality: quality,
            stop: stop,
            shutdown: shutdown,
            ffmpegPath: ffmpegPath);

    /// <summary>Exports timed live samples to H.264 at the session's selected rate.</summary>
    /// <param name="output">The caller's empty, seekable scratch stream for the MP4</param>
    /// <param name="sample">The callback that reads one PNG for a live frame</param>
    /// <param name="session">The shared recording timeline, including pause state and frame rate</param>
    /// <param name="quality">The H.264 quality setting</param>
    /// <param name="stop">A request to finish with frames already sampled</param>
    /// <param name="shutdown">Cancellation that discards the entire export</param>
    /// <param name="ffmpegPath">The explicitly configured FFmpeg executable path</param>
    /// <returns>The final sampled PNG for the preview</returns>
    internal static Task<byte[]> WriteMp4Async(Stream output, Func<CancellationToken, Task<byte[]>> sample,
        RecordingSession session, int quality, CancellationToken stop, CancellationToken shutdown, string ffmpegPath) =>
        Mp4Encoder.WriteAsync(
            output: output,
            sample: sample,
            session: session,
            quality: quality,
            stop: stop,
            shutdown: shutdown,
            ffmpegPath: ffmpegPath);

    /// <summary>Passes each completed PNG and its measured display duration to the selected encoder.</summary>
    /// <param name="sample">The callback that reads a PNG with cancellation for the current capture phase</param>
    /// <param name="append">The callback receiving a PNG, its duration in milliseconds and its final-frame flag</param>
    /// <param name="session">The recording timeline and sampling rate</param>
    /// <param name="stop">A request to end sampling and keep the last accepted frame</param>
    /// <param name="shutdown">Cancellation of sampling and the enclosing export</param>
    /// <returns>The last accepted PNG once it has been appended as the final frame</returns>
    internal static async Task<byte[]> SampleAsync(Func<CancellationToken, Task<byte[]>> sample,
        Func<byte[], int, bool, Task> append, RecordingSession session, CancellationToken stop, CancellationToken shutdown)
    {
        shutdown.ThrowIfCancellationRequested();
        using var stopRegistration = stop.Register(session.Stop);
        session.Start();
        var interval = TimeSpan.FromSeconds(1d / session.FramesPerSecond);
        byte[]? pending = null;
        int previousMs = 0;
        TimeSpan nextFrameAt = TimeSpan.Zero;
        RecordingState state;

        while (!(state = session.Read()).Ended)
        {
            shutdown.ThrowIfCancellationRequested();
            if (state.Paused || state.Elapsed < nextFrameAt)
            {
                var untilNext = nextFrameAt - state.Elapsed;
                var waitFor = state.Paused || untilNext > state.Remaining ? state.Remaining : untilNext;
                await WaitForFrameAsync(
                    changed: state.Changed,
                    waitFor: waitFor,
                    clock: session.Clock,
                    shutdown: shutdown).ConfigureAwait(false);
                continue;
            }

            var frame = await ReadFrameAsync(
                sample: sample,
                state: state,
                clock: session.Clock,
                shutdown: shutdown).ConfigureAwait(false);
            var after = session.Read();
            if (frame is null || state.Changed.IsCompleted || after.Ended)
            {
                // Slow capture cleanup can outlive a pause and resume. Its pixels belong to the old phase.
                continue;
            }

            int startedMs = (int)state.Elapsed.TotalMilliseconds;
            if (pending is not null)
            {
                await append(pending, Math.Max(1, startedMs - previousMs), false).ConfigureAwait(false);
                previousMs = startedMs;
            }
            pending = frame;
            nextFrameAt = state.Elapsed + interval;
        }

        shutdown.ThrowIfCancellationRequested();
        if (pending is null)
        {
            stop.ThrowIfCancellationRequested();
            throw new InvalidDataException("No screen frame arrived before the recording deadline.");
        }

        await append(pending, Math.Max(1, (int)state.Elapsed.TotalMilliseconds - previousMs), true).ConfigureAwait(false);
        shutdown.ThrowIfCancellationRequested();
        return pending;
    }

    /// <summary>Waits until the next sample slot, a control action or cancellation.</summary>
    /// <param name="changed">The signal that invalidates the current recording state</param>
    /// <param name="waitFor">How long to wait for the next sample slot or deadline</param>
    /// <param name="clock">The recording session's time provider</param>
    /// <param name="shutdown">Cancellation of the enclosing recording</param>
    private static async Task WaitForFrameAsync(Task changed, TimeSpan waitFor, TimeProvider clock, CancellationToken shutdown)
    {
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        var delay = Task.Delay(TimeSpan.FromMilliseconds(Math.Ceiling(waitFor.TotalMilliseconds)), clock, waiting.Token);
        if (await Task.WhenAny(delay, changed).ConfigureAwait(false) == changed)
        {
            await waiting.CancelAsync().ConfigureAwait(false);
        }
        shutdown.ThrowIfCancellationRequested();
    }

    /// <summary>Cancels a superseded native read and joins its cleanup before another read can start.</summary>
    /// <param name="sample">The callback that reads a PNG with the scoped cancellation token</param>
    /// <param name="state">The phase and remaining time captured before starting the read</param>
    /// <param name="clock">The time provider used for the read deadline</param>
    /// <param name="shutdown">Cancellation of the enclosing recording</param>
    /// <returns>The captured PNG, or null when the phase changes or its deadline expires</returns>
    private static async Task<byte[]?> ReadFrameAsync(Func<CancellationToken, Task<byte[]>> sample,
        RecordingState state, TimeProvider clock, CancellationToken shutdown)
    {
        using var deadline = new CancellationTokenSource(state.Remaining, clock);
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(shutdown, deadline.Token);
        try
        {
            reading.Token.ThrowIfCancellationRequested();
            if (state.Changed.IsCompleted)
            {
                return null;
            }
            var pending = sample(reading.Token);
            if (await Task.WhenAny(pending, state.Changed).ConfigureAwait(false) == state.Changed)
            {
                await reading.CancelAsync().ConfigureAwait(false);
            }
            var png = await pending.ConfigureAwait(false);
            shutdown.ThrowIfCancellationRequested();
            return reading.IsCancellationRequested ? null : png;
        }
        catch (OperationCanceledException) when (reading.IsCancellationRequested && !shutdown.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Bounds the requested capture window.</summary>
    /// <param name="seconds">The requested active recording duration in seconds</param>
    /// <returns>The duration clamped to the supported range of 2 to 30 seconds</returns>
    internal static int DurationSeconds(int seconds) => Math.Clamp(seconds, 2, 30);

    /// <summary>Limits all animation writes, including encoder finalization and seek-back header patches.</summary>
    /// <param name="output">The caller's scratch stream, which remains open when the wrapper is disposed</param>
    /// <param name="maxBytes">The maximum writable position in bytes, including finalization writes</param>
    /// <param name="shutdown">Cancellation checked before each write</param>
    internal sealed class RecordingWriteStream(Stream output, long maxBytes, CancellationToken shutdown) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => output.CanSeek;
        public override bool CanWrite => output.CanWrite;
        public override long Length => output.Length;
        public override long Position
        {
            get => output.Position;
            set => output.Position = value;
        }

        /// <summary>Forwards a flush to the caller's scratch stream.</summary>
        public override void Flush() => output.Flush();

        /// <summary>Rejects reads because only the caller consumes completed recordings.</summary>
        /// <param name="buffer">The destination array specified by the stream interface</param>
        /// <param name="offset">The destination offset specified by the stream interface</param>
        /// <param name="count">The requested byte count specified by the stream interface</param>
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        /// <summary>Allows a codec to return to a written header.</summary>
        /// <param name="offset">The position offset passed to the scratch stream</param>
        /// <param name="origin">The reference point for the offset</param>
        /// <returns>The new position reported by the scratch stream</returns>
        public override long Seek(long offset, SeekOrigin origin) => output.Seek(offset, origin);

        /// <summary>Rejects direct resizing so growth always passes through the write guard.</summary>
        /// <param name="value">The requested length in bytes</param>
        public override void SetLength(long value) => throw new NotSupportedException();

        /// <summary>Guards array writes with the same bound as span writes.</summary>
        /// <param name="buffer">The array containing the bytes to write</param>
        /// <param name="offset">The offset of the first source byte</param>
        /// <param name="count">The number of source bytes to copy</param>
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        /// <summary>Writes only when the entire chunk fits inside the scratch limit.</summary>
        /// <param name="buffer">The next encoded bytes to write at the current position</param>
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            shutdown.ThrowIfCancellationRequested();
            if (buffer.Length > maxBytes - output.Position)
            {
                throw new InvalidDataException("Recording size limit exceeded.");
            }
            output.Write(buffer);
        }

        /// <summary>Bounds single-byte codec trailers without allocating a temporary array.</summary>
        /// <param name="value">The single encoded byte to write at the current position</param>
        public override void WriteByte(byte value) => Write([value]);
    }
}

/// <summary>Appends PNGs with their display durations and returns the last rendered PNG.</summary>
internal delegate Task<byte[]> RecordingFrameSource(Func<byte[], int, bool, Task> append, CancellationToken token);

/// <summary>Writes one frame at a time to the caller's recording stream.</summary>
internal interface IAnimationEncoder : IDisposable
{
    /// <summary>Appends a PNG frame with its display duration in milliseconds.</summary>
    /// <param name="png">The encoded PNG frame to append</param>
    /// <param name="durationMs">The frame's display duration in milliseconds</param>
    void AddFrame(byte[] png, int durationMs);

    /// <summary>Finalizes the animation and leaves the caller's stream open.</summary>
    void Complete();
}
