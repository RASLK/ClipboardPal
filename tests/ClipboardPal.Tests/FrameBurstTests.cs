using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Threading.Channels;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class FrameBurstTests
{
    private const int MiB = 1024 * 1024;
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Keeps up to fifteen frames in capture order with their actual start times.</summary>
    [Fact]
    public async Task CaptureReturnsFifteenFramesInChronologicalOrder()
    {
        var clock = new StepClock();
        byte captureCount = 0;
        var finalRead = TimeSpan.FromMilliseconds(50);
        var burst = FrameBurst.CaptureAsync(_ =>
        {
            if (++captureCount == 15)
            {
                clock.Advance(finalRead);
            }
            return Task.FromResult(new[] { captureCount });
        }, default, default, clock);
        await clock.DelayAsync(Duration);
        for (var index = 1; index < 15; index++)
        {
            await clock.TickAsync(Interval);
        }

        var frames = await burst.WaitAsync(TestTimeout);
        Assert.Equal(15, captureCount);
        Assert.Equal(Enumerable.Range(1, 15).Select(index => ((byte)index, Interval * (index - 1))),
            frames.Select(frame => (Assert.Single(frame.Png), frame.Elapsed)));
        Assert.All(frames.Take(14), frame => Assert.Equal(Interval, frame.Duration));
        Assert.Equal(finalRead, frames[^1].Duration);
    }

    /// <summary>A slow capture is awaited before the next capture starts, which carries its actual elapsed time.</summary>
    [Fact]
    public async Task SlowCaptureDoesNotQueueAdditionalReads()
    {
        var clock = new StepClock();
        using var stop = new CancellationTokenSource();
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enteredThird = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        var burst = FrameBurst.CaptureAsync(async token =>
        {
            switch (Interlocked.Increment(ref count))
            {
                case 1:
                    await releaseFirst.Task.WaitAsync(TestTimeout);
                    return [1];
                case 2:
                    return [2];
                default:
                    enteredThird.SetResult();
                    return await WaitForCancellationAsync(token);
            }
        }, stop.Token, default, clock);
        await clock.DelayAsync(Duration);
        clock.Advance(TimeSpan.FromMilliseconds(700));
        Assert.Equal(1, Volatile.Read(ref count));
        releaseFirst.SetResult();
        await clock.TickAsync(Interval);
        await enteredThird.Task.WaitAsync(TestTimeout);

        await stop.CancelAsync();

        Assert.Collection(await burst.WaitAsync(TestTimeout),
            first => Assert.Equal(((byte)1, TimeSpan.Zero, Interval * 2),
                (Assert.Single(first.Png), first.Elapsed, first.Duration)),
            second => Assert.Equal(((byte)2, Interval * 2, Interval),
                (Assert.Single(second.Png), second.Elapsed, second.Duration)));
    }

    /// <summary>An explicit stop before the first completed capture returns an empty selection.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopBeforeFirstFrameReturnsEmpty(bool beforeStart)
    {
        var clock = new StepClock();
        using var stop = new CancellationTokenSource();
        if (beforeStart)
        {
            await stop.CancelAsync();
        }
        var samples = 0;
        var burst = FrameBurst.CaptureAsync(token =>
        {
            samples++;
            return WaitForCancellationAsync(token);
        }, stop.Token, default, clock);
        if (!beforeStart)
        {
            await clock.DelayAsync(Duration);
            await stop.CancelAsync();
        }

        Assert.Empty(await burst.WaitAsync(TestTimeout));
        Assert.Equal(beforeStart ? 0 : 1, samples);
    }

    /// <summary>The deadline cancels the active read and only permits returning frames already obtained.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeadlineCancelsActiveCapture(bool hasCompletedFrame)
    {
        var clock = new StepClock();
        var inFlight = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var burst = FrameBurst.CaptureAsync(token =>
        {
            if (hasCompletedFrame && ++calls == 1)
            {
                return Task.FromResult(new byte[] { 1 });
            }
            inFlight.SetResult(token);
            return WaitForCancellationAsync(token);
        }, default, default, clock);
        var deadline = await clock.DelayAsync(Duration);
        if (hasCompletedFrame)
        {
            await clock.TickAsync(Interval);
        }
        var captureToken = await inFlight.Task.WaitAsync(TestTimeout);

        clock.Advance(hasCompletedFrame ? Duration - Interval : Duration);
        deadline.Fire();

        if (hasCompletedFrame)
        {
            var frame = Assert.Single(await burst.WaitAsync(TestTimeout));
            Assert.Equal(1, Assert.Single(frame.Png));
            Assert.Equal(Duration, frame.Duration);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => burst.WaitAsync(TestTimeout));
        }
        Assert.True(captureToken.IsCancellationRequested);
    }

    /// <summary>Waits for a read which ignored cancellation so its late result cannot enter the picker.</summary>
    [Fact]
    public async Task StopAwaitsReadCleanupAndDiscardsItsLateResult()
    {
        var clock = new StepClock();
        using var stop = new CancellationTokenSource();
        var inFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var burst = FrameBurst.CaptureAsync(async _ =>
        {
            if (++calls == 1)
            {
                return [1];
            }
            inFlight.SetResult();
            await releaseRead.Task.WaitAsync(TestTimeout);
            return [2];
        }, stop.Token, default, clock);
        await clock.DelayAsync(Duration);
        await clock.TickAsync(Interval);
        await inFlight.Task.WaitAsync(TestTimeout);

        try
        {
            clock.Advance(TimeSpan.FromMilliseconds(40));
            await stop.CancelAsync();
            Assert.False(burst.IsCompleted);
            clock.Advance(TimeSpan.FromMilliseconds(900));
        }
        finally
        {
            releaseRead.TrySetResult();
        }

        var frame = Assert.Single(await burst.WaitAsync(TestTimeout));
        Assert.Equal(1, Assert.Single(frame.Png));
        Assert.Equal(Interval + TimeSpan.FromMilliseconds(40), frame.Duration);
    }

    /// <summary>The monotonic cutoff drops a read that finished at the deadline even if the timer is late.</summary>
    [Fact]
    public async Task LateTimerDoesNotAdmitFramesOutsideTheDeadline()
    {
        var clock = new StepClock();
        var burst = FrameBurst.CaptureAsync(_ =>
        {
            clock.Advance(Duration);
            return Task.FromResult(new byte[] { 1 });
        }, default, default, clock);

        await Assert.ThrowsAsync<InvalidDataException>(() => burst.WaitAsync(TestTimeout));
    }

    /// <summary>Shutdown propagates cancellation and cannot return a partially captured selection.</summary>
    [Fact]
    public async Task ShutdownDiscardsCompletedFrames()
    {
        var clock = new StepClock();
        using var shutdown = new CancellationTokenSource();
        var calls = 0;
        var burst = FrameBurst.CaptureAsync(_ =>
            Task.FromResult(new[] { (byte)++calls }), default, shutdown.Token, clock);
        await clock.DelayAsync(Duration);
        await clock.DelayAsync(Interval);

        await shutdown.CancelAsync();

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => burst.WaitAsync(TestTimeout));
        Assert.Equal(shutdown.Token, error.CancellationToken);
        Assert.Equal(1, calls);
    }

    /// <summary>Accepts exactly 80 MiB and retains earlier frames when the next frame would exceed the budget.</summary>
    [Theory]
    [InlineData(20, 4, 4)]
    [InlineData(30, 2, 3)]
    public async Task ByteBudgetStopsTheBurst(int frameMiB, int kept, int captures)
    {
        var clock = new StepClock();
        // Alternate two distinct payloads so each sample occupies a new adjacent run.
        var payloads = new[] { new byte[frameMiB * MiB], new byte[frameMiB * MiB] };
        payloads[1][0] = 1;
        var calls = 0;
        var burst = FrameBurst.CaptureAsync(_ =>
        {
            return Task.FromResult(payloads[calls++ % 2]);
        }, default, default, clock);
        await clock.DelayAsync(Duration);
        for (var index = 1; index < captures; index++)
        {
            await clock.TickAsync(Interval);
        }

        var frames = await burst.WaitAsync(TestTimeout);
        Assert.Equal(captures, calls);
        Assert.Equal(Enumerable.Range(0, kept).Select(index => index * Interval), frames.Select(frame => frame.Elapsed));
        Assert.All(frames, (frame, i) => Assert.Same(payloads[i % 2], frame.Png));
    }

    /// <summary>Keeps all timestamps and preserves byte-identical sharing for opaque payloads.</summary>
    [Fact]
    public async Task RepeatedPixelsRetainEachTimeAndOnlyOnePayloadPerRun()
    {
        var clock = new StepClock();
        var calls = 0;
        var burst = FrameBurst.CaptureAsync(_ =>
        {
            var png = new byte[64 * 1024];
            png[^1] = (byte)(calls++ == 6 ? 1 : 0);
            return Task.FromResult(png);
        }, default, default, clock);
        await clock.DelayAsync(Duration);
        for (var index = 1; index < 15; index++)
        {
            await clock.TickAsync(Interval);
        }
        var frames = await burst.WaitAsync(TestTimeout);
        Assert.Equal(15, calls);
        Assert.Equal(Enumerable.Range(0, calls).Select(index => index * Interval), frames.Select(frame => frame.Elapsed));
        Assert.Equal(3 * 64 * 1024, frames.Select(frame => frame.Png).Distinct().Sum(png => png.Length));
        Assert.All(frames, (frame, i) => Assert.Equal(i == 6 ? 1 : 0, frame.Png[^1]));
    }

    /// <summary>Shares consecutive PNGs with all four straight channels equal across encodings and retains each sample time.</summary>
    [Fact]
    public async Task DifferentPngEncodingsShareOnlyAdjacentEqualStraightPixels()
    {
        var first = Png(7, 5, CompressionLevel.Fastest);
        var reencoded = Png(7, 5, CompressionLevel.NoCompression);
        var transparentRgbChange = Png(7, 5, CompressionLevel.Fastest, lastRed: 107);
        Assert.False(first.AsSpan().SequenceEqual(reencoded));

        var frames = await CaptureSequenceAsync([first, reencoded, reencoded, transparentRgbChange, reencoded]);

        Assert.Equal(5, frames.Count);
        Assert.Equal(Enumerable.Range(0, 5).Select(index => index * Interval), frames.Select(frame => frame.Elapsed));
        Assert.Equal(TimeSpan.FromTicks(1), frames[^1].Duration);
        Assert.Same(first, frames[0].Png);
        Assert.Same(first, frames[1].Png);
        Assert.Same(first, frames[2].Png);
        Assert.Same(transparentRgbChange, frames[3].Png);
        Assert.Same(reencoded, frames[4].Png);
    }

    /// <summary>Leaves encoded input distinct if complete straight pixel equivalence cannot be proven.</summary>
    [Fact]
    public async Task UnsupportedOrIncompletePngDoesNotUseThePreviousBuffer()
    {
        var valid = Png(7, 5, CompressionLevel.Fastest);
        var incomplete = Png(7, 5, CompressionLevel.NoCompression, rows: 4);
        var animated = Png(7, 5, CompressionLevel.Fastest, animated: true);
        var oversized = Png(8_193, 5, CompressionLevel.Fastest);
        var oversizedReencoded = Png(8_193, 5, CompressionLevel.Optimal);

        var frames = await CaptureSequenceAsync([valid, incomplete, valid, animated, oversized, oversizedReencoded]);

        Assert.Collection(frames,
            frame => Assert.Same(valid, frame.Png),
            frame => Assert.Same(incomplete, frame.Png),
            frame => Assert.Same(valid, frame.Png),
            frame => Assert.Same(animated, frame.Png),
            frame => Assert.Same(oversized, frame.Png),
            frame => Assert.Same(oversizedReencoded, frame.Png));
    }

    /// <summary>Proves an adjacent match when the new encoding would otherwise exceed the retained byte limit.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EncodedBudgetCanReuseEqualPixelsAndKeepSampling(bool compactPrefix)
    {
        var opaque = new byte[(compactPrefix ? 78 : 79) * MiB];
        var first = Png(7, 5, CompressionLevel.Fastest, paddingBytes: 640 * 1024);
        var reencoded = Png(7, 5, CompressionLevel.NoCompression, paddingBytes: 640 * 1024);
        var change = Png(7, 5, CompressionLevel.Fastest, lastRed: 107, paddingBytes: compactPrefix ? 1100 * 1024 : 0);
        byte[][] payloads = compactPrefix ? [opaque, first, reencoded, first, change] : [opaque, first, reencoded, change];

        var frames = await CaptureSequenceAsync(payloads);

        Assert.Equal(payloads.Length, frames.Count);
        Assert.Same(opaque, frames[0].Png);
        Assert.All(frames.Skip(1).SkipLast(1), frame => Assert.Same(first, frame.Png));
        Assert.Same(change, frames[^1].Png);
        Assert.Equal(Interval * (payloads.Length - 1), frames[^1].Elapsed);
    }

    /// <summary>Limit comparisons per session while continuing to share byte-identical copies at every timestamp.</summary>
    [Fact]
    public async Task BudgetExhaustionKeepsUncomparedPixelsAndStillReusesEncodedMatches()
    {
        var a = Png(2048, 2048, CompressionLevel.Fastest);
        var b = Png(2048, 2048, CompressionLevel.Optimal);
        Assert.False(a.AsSpan().SequenceEqual(b));
        var frames = await CaptureSequenceAsync([a, b, a.ToArray(), b.ToArray(), a.ToArray(), b, b.ToArray()]);
        Assert.All(frames.Take(5), frame => Assert.Same(a, frame.Png));
        Assert.Same(b, frames[5].Png);
        Assert.Same(b, frames[6].Png);
    }

    /// <summary>Measures the ready time and memory for a synthetic Retina pair with and without pixel changes.</summary>
    [Fact]
    public async Task OptionalRetinaBurstSampleMetrics()
    {
        var directory = Environment.GetEnvironmentVariable("CLIPBOARDPAL_BURST_SAMPLE_DIR");
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        const int width = 3456;
        const int height = 2234;
        var first = Png(width, height, CompressionLevel.Fastest);
        var reencoded = Png(width, height, CompressionLevel.Optimal);
        var change = Png(width, height, CompressionLevel.Optimal, lastRed: 107);
        Assert.False(first.AsSpan().SequenceEqual(reencoded));
        var identical = await MeasureRetinaPairAsync("encoded-match", first, first.ToArray(), 0, shares: true);
        long decodedPairBytes = 8L * width * height;
        var same = await MeasureRetinaPairAsync("pixel-match", first, reencoded, decodedPairBytes, shares: true);
        var different = await MeasureRetinaPairAsync("pixel-change", first, change, decodedPairBytes, shares: false);
        var moving = await MeasureRetinaPairAsync("14-moving", first, change, decodedPairBytes, shares: false, count: 14);

        using var report = new FileStream(Path.Combine(directory, "frame-burst.csv"), FileMode.CreateNew, FileAccess.Write);
        await using var writer = new StreamWriter(report);
        await writer.WriteLineAsync("case,stop_to_ready_ms,encoded_input_bytes,retained_png_bytes,decoded_pair_bytes,baseline_working_set_bytes,ready_working_set_bytes,sampled_peak_working_set_bytes");
        await writer.WriteLineAsync(identical);
        await writer.WriteLineAsync(same);
        await writer.WriteLineAsync(different);
        await writer.WriteLineAsync(moving);
    }

    /// <summary>Drives a deterministic sequence and manually stops after all its samples have been accepted.</summary>
    private static async Task<IReadOnlyList<BurstFrame>> CaptureSequenceAsync(byte[][] payloads)
    {
        var clock = new StepClock();
        using var stop = new CancellationTokenSource();
        var calls = 0;
        var burst = FrameBurst.CaptureAsync(_ => Task.FromResult(payloads[calls++]), stop.Token, default, clock);
        await clock.DelayAsync(Duration);
        for (var index = 1; index < payloads.Length; index++)
        {
            await clock.TickAsync(Interval);
        }
        await clock.DelayAsync(Interval);
        await stop.CancelAsync();
        Assert.Equal(payloads.Length, calls);
        return await burst.WaitAsync(TestTimeout);
    }

    /// <summary>Samples process working set during postprocessing and records definitive retained PNG bytes.</summary>
    private static async Task<string> MeasureRetinaPairAsync(string name, byte[] first, byte[] second,
        long decodedPairBytes, bool shares, int count = 2)
    {
        var clock = new StepClock();
        using var stop = new CancellationTokenSource();
        var calls = 0;
        var sequence = Enumerable.Range(0, count).Select(i => (i % 2 == 0 ? first : second).ToArray()).ToArray();
        var burst = FrameBurst.CaptureAsync(_ => Task.FromResult(sequence[calls++]), stop.Token, default, clock);
        await clock.DelayAsync(Duration);
        for (var index = 1; index < count; index++)
        {
            await clock.TickAsync(Interval);
        }
        await clock.DelayAsync(Interval);

        using var process = Process.GetCurrentProcess();
        var baseline = WorkingSet(process);
        var peak = baseline;
        var started = Stopwatch.GetTimestamp();
        var stopping = stop.CancelAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!burst.IsCompleted)
        {
            await Task.WhenAny(burst, Task.Delay(5, timeout.Token));
            timeout.Token.ThrowIfCancellationRequested();
            peak = Math.Max(peak, WorkingSet(process));
        }
        var frames = await burst;
        await stopping;
        var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var ready = WorkingSet(process);
        Assert.Equal(count, calls);
        Assert.Equal(count, frames.Count);
        Assert.Equal(shares, ReferenceEquals(frames[0].Png, frames[1].Png));
        if (!shares)
        {
            Assert.Equal(sequence, frames.Select(frame => frame.Png));
        }
        var retainedBytes = frames.Select(frame => frame.Png).Distinct().Sum(png => png.Length);
        return FormattableString.Invariant(
            $"{name},{elapsed:F3},{sequence.Sum(bytes => bytes.Length)},{retainedBytes},{decodedPairBytes},{baseline},{ready},{Math.Max(peak, ready)}");
    }

    /// <summary>Reads the current process's resident working set, including native allocations.</summary>
    private static long WorkingSet(Process process)
    {
        process.Refresh();
        return process.WorkingSet64;
    }

    /// <summary>Writes synthetic straight RGBA fixtures with a hidden color change in the last transparent pixel.</summary>
    private static byte[] Png(int width, int height, CompressionLevel level, byte lastRed = 53,
        int? rows = null, int paddingBytes = 0, bool animated = false)
    {
        using var png = new MemoryStream();
        png.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6;
        WriteChunk(png, "IHDR"u8, header);
        if (paddingBytes > 0)
        {
            WriteChunk(png, "vpAg"u8, new byte[paddingBytes]);
        }
        if (animated)
        {
            WriteChunk(png, "acTL"u8, [0, 0, 0, 1, 0, 0, 0, 0]);
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, level, leaveOpen: true))
        {
            var row = new byte[1 + 4 * width];
            for (var offset = 1; offset < row.Length; offset += 4)
            {
                row[offset] = 53;
                row[offset + 1] = 81;
                row[offset + 2] = 17;
                row[offset + 3] = 255;
            }
            for (var y = 0; y < (rows ?? height); y++)
            {
                if (y == height - 1)
                {
                    row[^4] = lastRed;
                    row[^1] = 0;
                }
                zlib.Write(row);
            }
        }
        WriteChunk(png, "IDAT"u8, compressed.ToArray());
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    /// <summary>Writes a PNG chunk with its length and checksum.</summary>
    private static void WriteChunk(Stream png, ReadOnlySpan<byte> name, ReadOnlySpan<byte> payload)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, payload.Length);
        png.Write(word);
        png.Write(name);
        png.Write(payload);
        var crc = UpdateCrc(UpdateCrc(uint.MaxValue, name), payload);
        BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
        png.Write(word);
    }

    /// <summary>Updates the PNG CRC32 with the specified bytes.</summary>
    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (var value in bytes)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc >> 1) ^ ((crc & 1) == 1 ? 0xedb88320u : 0);
            }
        }
        return crc;
    }

    /// <summary>Rejects a first frame larger than the total size limit.</summary>
    [Fact]
    public async Task OversizedFirstFrameFails()
    {
        var burst = FrameBurst.CaptureAsync(_ => Task.FromResult(new byte[(80 * MiB) + 1]), default, default);
        await Assert.ThrowsAsync<InvalidDataException>(() => burst.WaitAsync(TestTimeout));
    }

    /// <summary>An empty frame is a capture failure even if an earlier read succeeded.</summary>
    [Fact]
    public async Task EmptyFrameFails()
    {
        var clock = new StepClock();
        var calls = 0;
        var burst = FrameBurst.CaptureAsync(_ =>
            Task.FromResult(++calls == 1 ? new byte[] { 1 } : Array.Empty<byte>()), default, default, clock);
        await clock.DelayAsync(Duration);
        await clock.TickAsync(Interval);

        await Assert.ThrowsAsync<InvalidDataException>(() => burst.WaitAsync(TestTimeout));
    }

    /// <summary>Reports unrelated acquisition failures to the session owner.</summary>
    [Fact]
    public async Task AcquisitionFailurePropagates()
    {
        var reason = new IOException("Synthetic capture failure.");
        var burst = FrameBurst.CaptureAsync(_ => Task.FromException<byte[]>(reason), default, default);

        Assert.Same(reason, await Assert.ThrowsAsync<IOException>(() => burst.WaitAsync(TestTimeout)));
    }

    /// <summary>Keeps the prefix and measures its endpoint before delivering the acquisition interruption.</summary>
    [Fact]
    public async Task AcquisitionInterruptionReportsTheFailureTime()
    {
        var clock = new StepClock();
        var calls = 0;
        var interruptions = 0;
        var failureDelay = TimeSpan.FromMilliseconds(60);
        var burst = FrameBurst.CaptureAsync(_ =>
        {
            if (++calls == 1)
            {
                return Task.FromResult(new byte[] { 1 });
            }
            clock.Advance(failureDelay);
            return Task.FromException<byte[]>(new IOException("Synthetic capture failure."));
        }, default, default, clock, () =>
        {
            interruptions++;
            clock.Advance(TimeSpan.FromSeconds(1));
        });
        await clock.DelayAsync(Duration);
        await clock.TickAsync(Interval);

        var frame = Assert.Single(await burst.WaitAsync(TestTimeout));
        Assert.Equal(Interval + failureDelay, frame.Duration);
        Assert.Equal(1, interruptions);
        Assert.Equal(2, calls);
    }

    /// <summary>A late I/O error after manual stop keeps the prefix without reporting an acquisition interruption.</summary>
    [Fact]
    public async Task StopTakesPrecedenceOverLateAcquisitionFailure()
    {
        var clock = new StepClock();
        using var stop = new CancellationTokenSource();
        var inFlight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var interruptions = 0;
        var burst = FrameBurst.CaptureAsync(async _ =>
        {
            if (++calls == 1)
            {
                return [1];
            }
            inFlight.SetResult();
            await releaseRead.Task.WaitAsync(TestTimeout);
            throw new IOException("Synthetic cleanup failure after stop.");
        }, stop.Token, default, clock, () => interruptions++);
        await clock.DelayAsync(Duration);
        await clock.TickAsync(Interval);
        await inFlight.Task.WaitAsync(TestTimeout);

        await stop.CancelAsync();
        clock.Advance(TimeSpan.FromSeconds(1));
        releaseRead.SetResult();

        var frame = Assert.Single(await burst.WaitAsync(TestTimeout));
        Assert.Equal(Interval, frame.Duration);
        Assert.Equal(0, interruptions);
        Assert.Equal(2, calls);
    }

    /// <summary>Blocks a synthetic read until it is canceled by the burst.</summary>
    private static async Task<byte[]> WaitForCancellationAsync(CancellationToken token)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
        throw new InvalidOperationException("The simulated read must be canceled.");
    }

    private sealed class StepClock : TimeProvider
    {
        private readonly Channel<ScheduledDelay> _delays = Channel.CreateUnbounded<ScheduledDelay>();
        private long _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        /// <summary>Reads the current monotonic time in ticks.</summary>
        public override long GetTimestamp() => Interlocked.Read(ref _timestamp);

        /// <summary>Moves the test clock forward without firing a capture timer.</summary>
        public void Advance(TimeSpan by) => Interlocked.Add(ref _timestamp, by.Ticks);

        /// <summary>Waits for the sampler to request a timer and checks its due time.</summary>
        public async Task<ScheduledDelay> DelayAsync(TimeSpan dueTime)
        {
            var delay = await _delays.Reader.ReadAsync().AsTask().WaitAsync(TestTimeout);
            Assert.Equal(dueTime, delay.DueTime);
            return delay;
        }

        /// <summary>Advances the test clock and releases one pending interval.</summary>
        public async Task TickAsync(TimeSpan by)
        {
            var delay = await DelayAsync(by);
            Advance(by);
            delay.Fire();
        }

        /// <summary>Records a one-shot timer and lets the test decide when it fires.</summary>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            var timer = new ScheduledDelay(callback, state, dueTime);
            Assert.True(_delays.Writer.TryWrite(timer));
            return timer;
        }
    }

    /// <summary>A manually fired one-shot timer for deterministic sampling tests.</summary>
    private sealed class ScheduledDelay(TimerCallback callback, object? state, TimeSpan dueTime) : ITimer
    {
        public TimeSpan DueTime { get; } = dueTime;

        /// <summary>Runs the callback for the requested interval or deadline.</summary>
        public void Fire() => callback(state);

        /// <summary>The sampler uses immutable, one-shot timers.</summary>
        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

        /// <summary>No resources need disposal.</summary>
        public void Dispose() { }

        /// <summary>No asynchronous cleanup is required.</summary>
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
