using System.Buffers.Binary;
using SkiaSharp;

namespace ClipboardPal.Platform;

/// <summary>A completed capture and its start time. Adjacent samples may share immutable PNG bytes.</summary>
internal sealed record BurstFrame(byte[] Png, TimeSpan Elapsed)
{
    /// <summary>The display time up to the next sample or the actual end of the burst.</summary>
    internal TimeSpan Duration { get; init; }
}

/// <summary>Samples one selection serially and keeps a bounded sequence of stills for the frame picker.</summary>
internal static class FrameBurst
{
    internal const int Seconds = 5;
    internal static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(350);
    private const int MaxFrames = 15;
    private const int MaxBytes = 80 * 1024 * 1024;
    private const int MaxComparisonPixels = 16 * 1024 * 1024;
    private const int MaxComparisonSide = 8_192;
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(Seconds);

    /// <summary>Captures stills in chronological order. Manual stop keeps completed frames, and shutdown cancels the burst.</summary>
    internal static async Task<IReadOnlyList<BurstFrame>> CaptureAsync(Func<CancellationToken, Task<byte[]>> sample,
        CancellationToken stop, CancellationToken shutdown, TimeProvider? timeProvider = null, Action? onInterrupted = null)
    {
        ArgumentNullException.ThrowIfNull(sample);
        shutdown.ThrowIfCancellationRequested();
        if (stop.IsCancellationRequested)
        {
            return [];
        }

        var clock = timeProvider ?? TimeProvider.System;
        var started = clock.GetTimestamp();
        using var deadline = new CancellationTokenSource(Duration, clock);
        using var recording = CancellationTokenSource.CreateLinkedTokenSource(shutdown, deadline.Token);
        long stopTicks = long.MaxValue;
        using var stopRegistration = stop.Register(() =>
        {
            // Timestamp the request before waking a capture that may take time to clean up.
            Volatile.Write(ref stopTicks, clock.GetElapsedTime(started).Ticks);
            recording.Cancel();
        });
        var token = recording.Token;
        var frames = new List<BurstFrame>(MaxFrames);
        var retainedBytes = 0;
        var nextComparison = 1;
        // Bound native work for the entire burst. A moving Retina sequence otherwise decodes every
        // neighboring pair when the user stops, delaying the reappearance of the editor.
        var comparisonBudget = MaxComparisonPixels;
        var ended = Duration;

        try
        {
            while (!stop.IsCancellationRequested)
            {
                token.ThrowIfCancellationRequested();
                var elapsed = clock.GetElapsedTime(started);
                if (elapsed >= Duration)
                {
                    break;
                }
                // Await the in-flight capture even after cancellation so the caller can safely restore the editor.
                var png = await sample(token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                var completed = clock.GetElapsedTime(started);
                if (stop.IsCancellationRequested || completed >= Duration)
                {
                    break;
                }
                if (png is not { Length: > 0 })
                {
                    throw new InvalidDataException("Selection capture returned an empty frame.");
                }
                // Encoded equality is cheap for stationary captures. Ordinarily the more
                // expensive pixel proof runs only after the last sample.
                if (frames.Count > 0 && png.AsSpan().SequenceEqual(frames[^1].Png))
                {
                    png = frames[^1].Png;
                }
                else if (png.Length > MaxBytes - retainedBytes)
                {
                    if (frames.Count == 0)
                    {
                        throw new InvalidDataException("The first captured frame exceeds the burst size limit.");
                    }

                    // Resolve pending comparisons before dropping a frame on account
                    // of its encoded bytes. Only this budget boundary can delay a read.
                    CompactFrames(frames, ref nextComparison, ref retainedBytes, ref comparisonBudget, shutdown);
                    if (png.Length > MaxBytes - retainedBytes)
                    {
                        if (!HaveSamePixels(frames[^1].Png, png, ref comparisonBudget, shutdown))
                        {
                            ended = completed;
                            break;
                        }
                        png = frames[^1].Png;
                    }
                }
                if (frames.Count == 0 || !ReferenceEquals(frames[^1].Png, png))
                {
                    retainedBytes += png.Length;
                }
                frames.Add(new BurstFrame(png, elapsed));
                if (retainedBytes == MaxBytes && frames.Count < MaxFrames)
                {
                    CompactFrames(frames, ref nextComparison, ref retainedBytes, ref comparisonBudget, shutdown);
                }
                if (frames.Count == MaxFrames || retainedBytes == MaxBytes)
                {
                    ended = completed;
                    break;
                }

                var remaining = Interval - (clock.GetElapsedTime(started) - elapsed);
                if (remaining > TimeSpan.Zero)
                {
                    await Task.Delay(remaining, clock, token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || stop.IsCancellationRequested)
        {
            // Manual stop and the deadline keep the completed frames. Shutdown takes precedence below.
        }

        catch (Exception ex) when (ex is InvalidDataException or IOException or UnmappedDesktopCaptureException)
        {
            ended = clock.GetElapsedTime(started);
            if (!token.IsCancellationRequested && !stop.IsCancellationRequested && ended < Duration)
            {
                // Only callers that surface the interruption may offer the completed prefix for selection.
                if (frames.Count == 0 || onInterrupted is null)
                {
                    throw;
                }
                onInterrupted();
            }
        }

        shutdown.ThrowIfCancellationRequested();
        if (frames.Count == 0 && !stop.IsCancellationRequested)
        {
            throw new InvalidDataException("No selection frame arrived before the burst deadline.");
        }

        var stopped = Volatile.Read(ref stopTicks);
        if (stopped == long.MaxValue && stop.IsCancellationRequested)
        {
            // CancelAsync may mark the token before its registered callback can run.
            stopped = clock.GetElapsedTime(started).Ticks;
        }
        var cutoff = TimeSpan.FromTicks(Math.Min(Math.Min(ended.Ticks, Duration.Ticks), stopped));
        CompactFrames(frames, ref nextComparison, ref retainedBytes, ref comparisonBudget, shutdown);
        for (var index = 0; index < frames.Count; index++)
        {
            var frame = frames[index];
            var next = index + 1 < frames.Count ? frames[index + 1].Elapsed : cutoff;
            frames[index] = frame with { Duration = TimeSpan.FromTicks(Math.Max(1, (next - frame.Elapsed).Ticks)) };
        }
        shutdown.ThrowIfCancellationRequested();
        return frames;
    }

    /// <summary>Shares each proven adjacent run while preserving its original sample times and byte accounting.</summary>
    private static void CompactFrames(List<BurstFrame> frames, ref int nextComparison, ref int retainedBytes,
        ref int comparisonBudget, CancellationToken shutdown)
    {
        if (nextComparison >= frames.Count)
        {
            return;
        }

        var previousInput = frames[nextComparison - 1].Png;
        for (; nextComparison < frames.Count; nextComparison++)
        {
            shutdown.ThrowIfCancellationRequested();
            var frame = frames[nextComparison];
            var canonical = frames[nextComparison - 1].Png;
            var sameBuffer = ReferenceEquals(previousInput, frame.Png);
            var sameCanonical = ReferenceEquals(canonical, frame.Png);
            if (sameBuffer || sameCanonical || HaveSamePixels(canonical, frame.Png, ref comparisonBudget, shutdown))
            {
                if (!sameBuffer)
                {
                    retainedBytes -= frame.Png.Length;
                }
                if (!sameCanonical)
                {
                    frames[nextComparison] = frame with { Png = canonical };
                }
            }
            previousInput = frame.Png;
        }
    }

    /// <summary>Compares every straight RGBA byte of two complete static PNG decodes with the same color space.</summary>
    private static bool HaveSamePixels(byte[] firstPng, byte[] secondPng, ref int comparisonBudget, CancellationToken shutdown)
    {
        if (comparisonBudget <= 0 || !TryReadComparableSize(firstPng, out var firstSize) ||
            !TryReadComparableSize(secondPng, out var secondSize) || firstSize != secondSize)
        {
            return false;
        }

        int pixels = firstSize.Width * firstSize.Height;
        if (pixels > comparisonBudget)
        {
            return false;
        }
        comparisonBudget -= pixels;
        shutdown.ThrowIfCancellationRequested();
        using var first = SKCodec.Create(new MemoryStream(firstPng, writable: false), out var firstStatus);
        using var second = SKCodec.Create(new MemoryStream(secondPng, writable: false), out var secondStatus);
        if (first is null || second is null || firstStatus != SKCodecResult.Success || secondStatus != SKCodecResult.Success ||
            first.EncodedFormat != SKEncodedImageFormat.Png || second.EncodedFormat != SKEncodedImageFormat.Png ||
            first.Info.Size != firstSize || second.Info.Size != firstSize ||
            first.EncodedOrigin != second.EncodedOrigin)
        {
            return false;
        }

        var firstSpace = first.Info.ColorSpace;
        var secondSpace = second.Info.ColorSpace;
        if (!ReferenceEquals(firstSpace, secondSpace) &&
            (firstSpace is null || secondSpace is null || !SKColorSpace.Equal(firstSpace, secondSpace)))
        {
            return false;
        }

        // The two native buffers are scoped to this comparison (at most 128 MiB together).
        using var firstPixels = new SKBitmap();
        if (!TryDecodeStraight(first, firstPixels))
        {
            return false;
        }

        shutdown.ThrowIfCancellationRequested();
        using var secondPixels = new SKBitmap();
        if (!TryDecodeStraight(second, secondPixels))
        {
            return false;
        }

        shutdown.ThrowIfCancellationRequested();
        return firstPixels.GetPixelSpan().SequenceEqual(secondPixels.GetPixelSpan());
    }

    /// <summary>Decodes straight RGBA8 without color conversion, even for fully transparent source pixels.</summary>
    private static bool TryDecodeStraight(SKCodec codec, SKBitmap pixels)
    {
        var source = codec.Info;
        var alpha = source.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul;
        var info = new SKImageInfo(source.Width, source.Height, SKColorType.Rgba8888, alpha);
        return pixels.TryAllocPixels(info, info.RowBytes) &&
            codec.GetPixels(info, pixels.GetPixels(), pixels.RowBytes, SKCodecOptions.Default) == SKCodecResult.Success;
    }

    /// <summary>Checks dimensions, channel precision and animation chunks before allocating decoded pixels.</summary>
    private static bool TryReadComparableSize(ReadOnlySpan<byte> png, out SKSizeI size)
    {
        size = default;
        ReadOnlySpan<byte> signatureAndHeader = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];
        if (png.Length < 33 || png.Length > MaxBytes || !png.StartsWith(signatureAndHeader) || png[24] > 8)
        {
            return false;
        }
        var width = BinaryPrimitives.ReadUInt32BigEndian(png[16..]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(png[20..]);
        if (width is 0 or > MaxComparisonSide || height is 0 or > MaxComparisonSide ||
            (ulong)width * height > MaxComparisonPixels)
        {
            return false;
        }

        // APNG needs an animation proof. The first decoded image alone is insufficient.
        for (var chunks = png[33..]; chunks.Length >= 12;)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(chunks);
            if (length > chunks.Length - 12)
            {
                return false;
            }
            var name = chunks.Slice(4, 4);
            if (name.SequenceEqual("acTL"u8) || name.SequenceEqual("fcTL"u8) || name.SequenceEqual("fdAT"u8))
            {
                return false;
            }
            chunks = chunks[(12 + (int)length)..];
            if (name.SequenceEqual("IEND"u8))
            {
                size = new SKSizeI((int)width, (int)height);
                return length == 0 && chunks.IsEmpty;
            }
        }
        return false;
    }
}
