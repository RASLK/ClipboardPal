using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ClipboardPal.Core.Services;

public static partial class HistoryArchive
{
    // PNG signature, complete IHDR, one IDAT with a zlib header/body/trailer, and IEND.
    private const int MinPngBytes = 8 + (12 + 13) + (12 + 8) + 12;
    private const ulong MaxPngPixels = 64ul * 1024 * 1024;
    private const uint Ihdr = 0x49484452;
    private const uint Plte = 0x504C5445;
    private const uint Idat = 0x49444154;
    private const uint Iend = 0x49454E44;
    private static ReadOnlySpan<byte> PngSignature => [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] PngCrcTable = CreatePngCrcTable();

    /// <summary>Validates an original for exact comparison using the archive reader's framing and checksum checks.</summary>
    public static async Task ValidateComparisonPngAsync(Stream input, int length, CancellationToken token)
    {
        await CopyPngAsync(input, Stream.Null, length, token, forComparison: true).ConfigureAwait(false);
    }

    /// <summary>Copies and hashes one bounded PNG, checking every chunk without inflating pixel data.</summary>
    private static async Task<byte[]> CopyPngAsync(Stream input, Stream output, int length,
        CancellationToken cancellationToken, bool forComparison = false)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        var remaining = length;
        try
        {
            var signature = await TransferAsync(PngSignature.Length).ConfigureAwait(false);
            if (!signature.Span.SequenceEqual(PngSignature))
            {
                throw new InvalidDataException("A history picture has an invalid PNG signature.");
            }

            var header = await ReadChunkHeaderAsync().ConfigureAwait(false);
            if (header.Name != Ihdr || header.Length != 13)
            {
                throw new InvalidDataException("A history picture has an invalid PNG header chunk.");
            }
            var headerData = await TransferAsync(header.Length).ConfigureAwait(false);
            var (bitDepth, colorType) = CheckPngHeader(headerData.Span);
            await VerifyChunkCrcAsync(UpdatePngCrc(header.Crc, headerData.Span)).ConfigureAwait(false);

            // The comparison reader uses straight BGRA8. Never report equality after discarding low bits.
            if (forComparison && bitDepth > 8)
            {
                throw new NotSupportedException("High-depth PNG comparisons require a wider pixel format.");
            }

            var hasPalette = false;
            var imageDataBytes = 0;
            var sawImageData = false;
            var finishedImageData = false;
            while (remaining > 0)
            {
                var (name, chunkLength, crc) = await ReadChunkHeaderAsync().ConfigureAwait(false);
                finishedImageData |= sawImageData && name != Idat;
                switch (name)
                {
                    case 0x6163544C when forComparison: // acTL marks an animated PNG.
                        throw new NotSupportedException("Only still pictures can be compared.");
                    case Plte:
                        if (sawImageData || hasPalette || colorType is 0 or 4 || chunkLength is < 3 or > 768 ||
                            chunkLength % 3 != 0 || (colorType == 3 && chunkLength / 3 > 1 << bitDepth))
                        {
                            throw new InvalidDataException("A history picture has an invalid PNG palette chunk.");
                        }
                        hasPalette = true;
                        break;
                    case Idat:
                        if (finishedImageData || (colorType == 3 && !hasPalette))
                        {
                            throw new InvalidDataException("A history picture has misplaced PNG image data.");
                        }
                        sawImageData = true;
                        imageDataBytes += chunkLength;
                        break;
                    case Iend:
                        if (chunkLength != 0 || imageDataBytes < 8 || remaining != sizeof(uint))
                        {
                            throw new InvalidDataException("A history picture has an incomplete PNG data stream.");
                        }
                        await VerifyChunkCrcAsync(crc).ConfigureAwait(false);
                        return hash.GetHashAndReset();
                    default:
                        // The first letter's case distinguishes ancillary and critical chunks.
                        if ((name & 0x20000000) == 0)
                        {
                            throw new InvalidDataException("A history picture has an unsupported critical PNG chunk.");
                        }
                        break;
                }

                while (chunkLength > 0)
                {
                    var data = await TransferAsync(Math.Min(chunkLength, BufferSize)).ConfigureAwait(false);
                    crc = UpdatePngCrc(crc, data.Span);
                    chunkLength -= data.Length;
                }
                await VerifyChunkCrcAsync(crc).ConfigureAwait(false);
            }
            throw new InvalidDataException("A history picture is missing the final PNG chunk.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer, clearArray: true);
        }

        // Every transfer stays within this archive record. The staging stream is private until validation finishes.
        async ValueTask<Memory<byte>> TransferAsync(int count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (count > remaining)
            {
                throw new InvalidDataException("A history picture contains a truncated PNG chunk.");
            }
            var data = buffer.AsMemory(0, count);
            await input.ReadExactlyAsync(data, cancellationToken).ConfigureAwait(false);
            hash.AppendData(data.Span);
            await output.WriteAsync(data, cancellationToken).ConfigureAwait(false);
            remaining -= count;
            return data;
        }

        // Validate the declared size before consuming the chunk payload.
        async ValueTask<(uint Name, int Length, uint Crc)> ReadChunkHeaderAsync()
        {
            var header = await TransferAsync(8).ConfigureAwait(false);
            var chunkLength = BinaryPrimitives.ReadUInt32BigEndian(header.Span);
            var name = BinaryPrimitives.ReadUInt32BigEndian(header.Span[4..]);
            if (remaining < sizeof(uint) || chunkLength > (uint)(remaining - sizeof(uint)) ||
                !IsChunkName(header.Span[4..]))
            {
                throw new InvalidDataException("A history picture contains an invalid PNG chunk.");
            }
            return (name, (int)chunkLength, UpdatePngCrc(uint.MaxValue, header.Span[4..]));
        }

        // Check the stored checksum before advancing to the next chunk.
        async ValueTask VerifyChunkCrcAsync(uint crc)
        {
            var checksum = await TransferAsync(sizeof(uint)).ConfigureAwait(false);
            if (BinaryPrimitives.ReadUInt32BigEndian(checksum.Span) != ~crc)
            {
                throw new InvalidDataException("A history picture has a PNG chunk checksum mismatch.");
            }
        }
    }

    /// <summary>Validates IHDR fields and limits dimensions before the profile can use the image.</summary>
    private static (byte BitDepth, byte ColorType) CheckPngHeader(ReadOnlySpan<byte> header)
    {
        var width = BinaryPrimitives.ReadUInt32BigEndian(header);
        var height = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
        var bitDepth = header[8];
        var colorType = header[9];
        var validDepth = colorType switch
        {
            0 => bitDepth is 1 or 2 or 4 or 8 or 16,
            3 => bitDepth is 1 or 2 or 4 or 8,
            2 or 4 or 6 => bitDepth is 8 or 16,
            _ => false
        };
        if (width == 0 || height == 0 || (ulong)width * height > MaxPngPixels || !validDepth ||
            header[10] != 0 || header[11] != 0 || header[12] > 1)
        {
            throw new InvalidDataException("A history picture has invalid or unsupported PNG dimensions or format.");
        }
        return (bitDepth, colorType);
    }

    /// <summary>Checks that a PNG chunk type consists of ASCII letters and uses the reserved bit correctly.</summary>
    private static bool IsChunkName(ReadOnlySpan<byte> name)
    {
        foreach (var character in name)
        {
            if ((character & ~0x20) is < 'A' or > 'Z')
            {
                return false;
            }
        }
        return (name[2] & 0x20) == 0;
    }

    /// <summary>Applies the PNG CRC-32 polynomial to the next part of a chunk.</summary>
    private static uint UpdatePngCrc(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var value in data)
        {
            crc = PngCrcTable[(crc ^ value) & 0xff] ^ (crc >> 8);
        }
        return crc;
    }

    /// <summary>Builds the standard reflected CRC-32 lookup table used by PNG.</summary>
    private static uint[] CreatePngCrcTable()
    {
        const uint polynomial = 0xedb88320;
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            var crc = index;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) == 0 ? crc >> 1 : polynomial ^ (crc >> 1);
            }
            table[index] = crc;
        }
        return table;
    }
}
