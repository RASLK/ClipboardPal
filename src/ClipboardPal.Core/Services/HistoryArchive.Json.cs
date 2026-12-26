using System.Buffers;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.Services;

public static partial class HistoryArchive
{
    /// <summary>Serializes history with the same byte limit used when reading a profile or archive.</summary>
    private static Task WriteBoundedHistoryAsync(HistoryDocument history, Stream destination,
        CancellationToken cancellationToken, Func<string, string>? rebaseImage = null) =>
        history.WriteAsync(new BoundedHistoryBuffer(destination, cancellationToken),
            history.Items.Select(static item => new ClipPersistenceSnapshot(item)), cancellationToken, rebaseImage);

    /// <summary>Checks the archive size and token count after history is normalized for a later export.</summary>
    private static async Task CheckRepeatExportAsync(HistoryDocument history, long bytesOutsideJson,
        CancellationToken cancellationToken)
    {
        using var normalized = new MemoryStream();
        await WriteBoundedHistoryAsync(history, normalized, cancellationToken).ConfigureAwait(false);
        CheckPortableJson(normalized.GetBuffer().AsSpan(0, (int)normalized.Length), cancellationToken);
        if (bytesOutsideJson > MaxArchiveBytes - normalized.Length)
        {
            throw new InvalidDataException("The normalized history would exceed the archive limit on export.");
        }
    }

    /// <summary>Gives the JSON writer a reusable buffer and enforces the limit before each write to the destination.</summary>
    private sealed class BoundedHistoryBuffer(Stream destination, CancellationToken cancellationToken) : IBufferWriter<byte>
    {
        private byte[] _buffer = new byte[BufferSize];
        private int _written;

        /// <summary>Provides space for the next contiguous JSON write without allocating beyond the history limit.</summary>
        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Writer capacity hints may include space for punctuation beyond the final byte count.
            if (sizeHint > MaxHistoryBytes + BufferSize)
            {
                throw new InvalidDataException("The serialized history exceeds the archive JSON limit.");
            }
            if (sizeHint > _buffer.Length)
            {
                _buffer = new byte[sizeHint];
            }
            return _buffer;
        }

        /// <summary>Provides a span over the same reusable destination buffer.</summary>
        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

        /// <summary>Commits completed JSON bytes while checking cancellation and remaining output capacity.</summary>
        public void Advance(int count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (count > MaxHistoryBytes - _written)
            {
                throw new InvalidDataException("The serialized history exceeds the archive JSON limit.");
            }
            destination.Write(_buffer.AsSpan(0, count));
            _written += count;
        }
    }
}
