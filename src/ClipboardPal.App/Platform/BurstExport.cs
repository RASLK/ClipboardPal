namespace ClipboardPal.Platform;

/// <summary>Exports a contiguous selection of completed burst frames without capturing the screen again.</summary>
internal static class BurstExport
{
    /// <summary>Writes an inclusive zero-based range into a scratch stream and returns its last rendered PNG.</summary>
    internal static async Task<byte[]> WriteAsync(Stream output, IReadOnlyList<BurstFrame> frames, int first, int last,
        Func<byte[], CancellationToken, byte[]> render, int quality, string format, string? ffmpegPath,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(render);
        if (!output.CanWrite || !output.CanSeek || output.Length != 0 || output.Position != 0)
        {
            throw new ArgumentException("Burst export requires an empty, writable, seekable stream.", nameof(output));
        }

        var duration = Duration(frames, first, last);
        int unitMs = format == "GIF" ? 10 : 1;
        return await (format switch
        {
            "GIF" or "WebP" => RegionRecording.WriteAnimationAsync(output, AppendFramesAsync, quality, format == "GIF", token),
            "MP4" => Mp4Encoder.WriteFramesAsync(output, AppendFramesAsync, TimeSpan.Zero, quality, default, token,
                ffmpegPath ?? string.Empty),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        }).ConfigureAwait(false);

        /// <summary>Renders each selected frame and rounds elapsed boundaries on one shared timeline.</summary>
        async Task<byte[]> AppendFramesAsync(Func<byte[], int, bool, Task> append, CancellationToken lifetime)
        {
            var start = frames[first].Elapsed;
            long unitTicks = unitMs * TimeSpan.TicksPerMillisecond;
            // Preserve MP4's floor for completed slots and ceiling for the final slot when passing integer milliseconds.
            bool mp4 = format == "MP4";
            long endRounding = mp4 ? unitTicks - 1 : unitTicks / 2;
            long boundaryRounding = mp4 ? 0 : endRounding;
            int endMs = Math.Max((last - first + 1) * unitMs,
                (int)((duration.Ticks + endRounding) / unitTicks) * unitMs);
            int writtenMs = 0;
            byte[] preview = [];
            for (int index = first; index <= last; index++)
            {
                lifetime.ThrowIfCancellationRequested();
                preview = render(frames[index].Png, lifetime);
                lifetime.ThrowIfCancellationRequested();
                bool final = index == last;
                int boundaryMs = endMs;
                if (!final)
                {
                    var elapsed = frames[index + 1].Elapsed - start;
                    boundaryMs = (int)((elapsed.Ticks + boundaryRounding) / unitTicks) * unitMs;
                }

                // Reserve one timing unit for each remaining frame, even when the last exposure is very short.
                int latestBoundaryMs = endMs - (last - index) * unitMs;
                int frameMs = Math.Max(unitMs, Math.Min(boundaryMs, latestBoundaryMs) - writtenMs);
                await append(preview, frameMs, final).ConfigureAwait(false);
                writtenMs += frameMs;
            }

            lifetime.ThrowIfCancellationRequested();
            return preview;
        }
    }

    /// <summary>Measures an inclusive range through the next captured instant or the original burst endpoint.</summary>
    internal static TimeSpan Duration(IReadOnlyList<BurstFrame> frames, int first, int last)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentOutOfRangeException.ThrowIfNegative(first);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(last, first);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(last, frames.Count);

        var start = frames[first].Elapsed;
        if (start < TimeSpan.Zero)
        {
            throw new InvalidDataException("Invalid burst frame timeline.");
        }

        var previous = start;
        int boundary = Math.Min(last + 1, frames.Count - 1);
        for (int index = first + 1; index <= boundary; index++)
        {
            var current = frames[index].Elapsed;
            if (current <= previous)
            {
                throw new InvalidDataException("Burst frames must be in chronological order.");
            }

            previous = current;
        }

        var tail = TimeSpan.Zero;
        if (last == boundary)
        {
            tail = frames[last].Duration;
            if (tail == TimeSpan.Zero)
            {
                // Older in-memory fixtures do not carry the terminal display duration.
                tail = FrameBurst.Interval;
            }
        }

        var elapsed = previous - start;
        var maximum = TimeSpan.FromSeconds(FrameBurst.Seconds) + FrameBurst.Interval;
        if (tail < TimeSpan.Zero || tail > maximum - elapsed)
        {
            throw new InvalidDataException("Burst duration exceeds the timeline limit.");
        }

        return elapsed + tail;
    }
}
