using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace ClipboardPal.Core.Services;

public static partial class HistoryArchive
{
    // Both versions start with a history JSON record. Version 2 adds a clip list JSON record immediately
    // after history. PNG records follow in first-use order, one per distinct reference.
    // Each record is a little-endian 32-bit byte length, exactly that many bytes, and a 32-byte SHA-256 digest.
    // PNG data is already compressed. With no container directory or extraction paths, a reader can validate
    // lengths before allocating, stream PNGs to disk, and reject every unreferenced byte.
    private static ReadOnlySpan<byte> HeaderV1 => "CPALHIST\x01"u8;
    private static ReadOnlySpan<byte> HeaderV2 => "CPALHIST\x02"u8;
    private const int BufferSize = 64 * 1024;
    private const int MaxHistoryBytes = 64 * 1024 * 1024;
    private const int MaxPngBytes = 256 * 1024 * 1024;
    private const long MaxArchiveBytes = 16L * 1024 * 1024 * 1024;
    private const int MaxJsonTokens = 12_000_000;

    /// <summary>Writes a bounded JSON record with the checksum of its exact bytes.</summary>
    /// <param name="output">Archive stream positioned at the start of the next record</param>
    /// <param name="bytes">Serialized JSON payload to write and hash</param>
    /// <param name="cancellationToken">Cancellation token for the record write</param>
    private static async Task WriteRecordAsync(Stream output, ReadOnlyMemory<byte> bytes,
        CancellationToken cancellationToken)
    {
        await WriteLengthAsync(output, bytes.Length, cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(SHA256.HashData(bytes.Span), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads and verifies a bounded JSON record before its contents are parsed.</summary>
    /// <param name="input">Archive stream positioned at the next record length</param>
    /// <param name="maximum">Largest accepted JSON payload in bytes</param>
    /// <param name="cancellationToken">Cancellation token for reading the record and its checksum</param>
    /// <returns>Raw JSON payload whose bytes match the stored checksum</returns>
    private static async Task<byte[]> ReadRecordAsync(Stream input, int maximum, CancellationToken cancellationToken)
    {
        var length = await ReadLengthAsync(
            input: input,
            minimum: 2,
            maximum: maximum,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        var bytes = new byte[length];
        await input.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        await VerifyDigestAsync(input, SHA256.HashData(bytes), cancellationToken).ConfigureAwait(false);
        return bytes;
    }

    /// <summary>Limits JSON token and clip counts before the allocating history parser reads untrusted data.</summary>
    /// <param name="json">UTF-8 history JSON to scan before deserialization</param>
    /// <param name="cancellationToken">Cancellation token checked periodically during the token scan</param>
    private static void CheckPortableJson(ReadOnlySpan<byte> json, CancellationToken cancellationToken)
    {
        try
        {
            var reader = new Utf8JsonReader(json);
            var tokens = 0;
            var clips = 0;
            var itemsDepth = -1;
            var itemsProperty = false;
            while (reader.Read())
            {
                if (++tokens > MaxJsonTokens)
                {
                    throw new InvalidDataException("The archive JSON is too complex.");
                }
                if ((tokens & 1023) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var depth = reader.CurrentDepth;
                var type = reader.TokenType;
                if (type == JsonTokenType.StartArray && (depth == 0 || itemsProperty))
                {
                    itemsDepth = depth;
                }
                else if (itemsDepth >= 0 && depth == itemsDepth && type == JsonTokenType.EndArray)
                {
                    itemsDepth = -1;
                }
                else if (itemsDepth >= 0 && depth == itemsDepth + 1 && type == JsonTokenType.StartObject && ++clips > MaxClips)
                {
                    throw new InvalidDataException("The history has too many clips for one archive.");
                }
                itemsProperty = depth == 1 && type == JsonTokenType.PropertyName &&
                    string.Equals(reader.GetString(), "items", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The archive JSON is invalid.", error);
        }
    }

    /// <summary>Writes a record size after reserving capacity for its contents and checksum.</summary>
    /// <param name="output">Archive stream whose position determines the remaining capacity</param>
    /// <param name="length">Payload size in bytes, excluding the length prefix and checksum</param>
    /// <param name="cancellationToken">Cancellation token for writing the length prefix</param>
    private static async Task WriteLengthAsync(Stream output, int length, CancellationToken cancellationToken)
    {
        if (output.Position > MaxArchiveBytes - sizeof(int) - length - SHA256.HashSizeInBytes)
        {
            throw new InvalidDataException("The history archive exceeds its maximum size.");
        }
        var buffer = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, length);
        await output.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Rejects impossible and oversized record lengths before reading a payload.</summary>
    /// <param name="input">Archive stream positioned at the next record length</param>
    /// <param name="minimum">Smallest permitted payload size in bytes</param>
    /// <param name="maximum">Largest permitted payload size in bytes</param>
    /// <param name="cancellationToken">Cancellation token for reading the length prefix</param>
    /// <returns>Declared payload length in bytes after bounds and remaining space checks</returns>
    private static async Task<int> ReadLengthAsync(Stream input, int minimum, int maximum,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[sizeof(int)];
        await input.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(buffer);
        if (length < minimum || length > maximum || input.Length > MaxArchiveBytes ||
            input.Position > input.Length - length - SHA256.HashSizeInBytes)
        {
            throw new InvalidDataException("The history archive contains an invalid record length.");
        }
        return length;
    }

    /// <summary>Checks an archive record's raw bytes against the checksum that follows it.</summary>
    /// <param name="input">Archive stream positioned at the stored checksum after the payload</param>
    /// <param name="actual">SHA-256 digest calculated from the payload bytes</param>
    /// <param name="cancellationToken">Cancellation token for reading the stored checksum</param>
    private static async Task VerifyDigestAsync(Stream input, byte[] actual, CancellationToken cancellationToken)
    {
        var expected = new byte[SHA256.HashSizeInBytes];
        await input.ReadExactlyAsync(expected, cancellationToken).ConfigureAwait(false);
        if (!expected.AsSpan().SequenceEqual(actual))
        {
            throw new InvalidDataException("A history archive record failed its integrity check.");
        }
    }

}
