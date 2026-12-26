using System.Buffers.Binary;
using SkiaSharp;

namespace ClipboardPal.Platform;

/// <summary>
/// Writes an infinite-loop WebP animation one full-canvas frame at a time.
/// The caller owns the stream and must call <see cref="Complete"/> to finalize a successful recording.
/// </summary>
internal sealed class AnimatedWebP : IAnimationEncoder
{
    private const int MaxPngBytes = 65 * 1024 * 1024;
    private const int MaxDuration = 0xff_ffff;
    private const long MaxRiffSize = (1L << 32) - 10;

    private const int RiffSizeOffset = 4;
    private const int ExtendedFlagsOffset = 20;
    private const int FileHeaderSize = 44;
    private const int FrameHeaderSize = 24;
    private const byte AnimationFlag = 0x02;
    private const byte AlphaFlag = 0x10;

    private readonly Stream _output;
    private readonly long _start;
    private readonly int _quality;
    private SKSizeI _size;
    private bool _hasAlpha;
    private bool _completed;
    private bool _faulted;
    private bool _disposed;

    /// <summary>Starts an animation at the current end of a writable, seekable stream.</summary>
    internal AnimatedWebP(Stream output, int quality)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite || !output.CanSeek || output.Position != output.Length)
        {
            throw new ArgumentException("The output must be writable and positioned at its seekable end.", nameof(output));
        }

        CaptureExport.ValidateQuality(quality);
        _output = output;
        _start = output.Position;
        _quality = quality;
    }

    /// <summary>
    /// Encodes and writes one PNG immediately, using the first frame's unscaled dimensions for the canvas.
    /// Each frame completely replaces the previous display, including transparent pixels.
    /// </summary>
    public void AddFrame(byte[] png, int durationMs)
    {
        CheckState();
        if (_completed)
        {
            throw new InvalidOperationException("The WebP animation is already complete.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(durationMs, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(durationMs, MaxDuration);
        ArgumentNullException.ThrowIfNull(png);
        if (png.Length > MaxPngBytes)
        {
            throw new InvalidDataException("The recording frame exceeds the PNG input limit.");
        }

        using var codec = CaptureExport.OpenPng(png);
        SKSizeI size = codec.Info.Size;
        if (size.Width > CaptureExport.MaxWebPDimension || size.Height > CaptureExport.MaxWebPDimension ||
            (long)size.Width * size.Height > CaptureExport.MaxRecordingPixels)
        {
            throw new InvalidDataException("The recording frame exceeds the WebP frame size limit.");
        }

        bool firstFrame = _size.IsEmpty;
        if (!firstFrame && _size != size)
        {
            throw new InvalidDataException("All recording frames must have the same dimensions.");
        }

        using var pixels = CaptureExport.DecodePng(codec, SKAlphaType.Unpremul);
        using var encoded = CaptureExport.EncodeWebP(pixels, _quality);
        var frameData = encoded.AsSpan();
        var image = frameData[FindFrameData(frameData, out bool hasAlpha)];
        long fileSize = _output.Position - _start + (firstFrame ? FileHeaderSize : 0) + FrameHeaderSize + image.Length;
        if (fileSize - 8 > MaxRiffSize)
        {
            throw new InvalidDataException("The recording exceeds the WebP file size limit.");
        }

        // A stream write can fail after consuming bytes. Seal the encoder in that case.
        _faulted = true;
        if (firstFrame)
        {
            WriteFileHeader(size);
        }

        WriteFrameHeader(size, durationMs, image.Length);
        _output.Write(image);
        _size = size;
        _hasAlpha |= hasAlpha;
        _faulted = false;
    }

    /// <summary>Patches the container size and transparency flag, leaving the stream open and at its end.</summary>
    public void Complete()
    {
        CheckState();
        if (_completed)
        {
            return;
        }

        if (_size.IsEmpty)
        {
            throw new InvalidOperationException("The WebP animation has no frames.");
        }

        _faulted = true;
        long end = _output.Position;
        Span<byte> size = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)(end - _start - 8));
        _output.Position = _start + RiffSizeOffset;
        _output.Write(size);
        if (_hasAlpha)
        {
            _output.Position = _start + ExtendedFlagsOffset;
            _output.WriteByte(AnimationFlag | AlphaFlag);
        }

        _output.Position = end;
        _completed = true;
        _faulted = false;
    }

    /// <summary>Releases the encoder without finalizing partial data or closing the caller's stream.</summary>
    public void Dispose() => _disposed = true;

    /// <summary>Prevents further writes after disposal or an incomplete stream write.</summary>
    private void CheckState()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
        {
            throw new InvalidOperationException("The WebP animation stream was interrupted.");
        }
    }

    /// <summary>Writes RIFF, VP8X and ANIM with transparent background and an infinite repeat count.</summary>
    private void WriteFileHeader(SKSizeI size)
    {
        Span<byte> header = stackalloc byte[FileHeaderSize];
        header.Clear();
        "RIFF"u8.CopyTo(header);
        "WEBPVP8X"u8.CopyTo(header[8..]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], 10);
        header[ExtendedFlagsOffset] = AnimationFlag;
        WriteUInt24(header[24..], size.Width - 1);
        WriteUInt24(header[27..], size.Height - 1);
        "ANIM"u8.CopyTo(header[30..]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[34..], 6);
        _output.Write(header);
    }

    /// <summary>Writes an ANMF header at origin (0, 0), with full-canvas replacement and a duration in milliseconds.</summary>
    private void WriteFrameHeader(SKSizeI size, int durationMs, int imageLength)
    {
        Span<byte> header = stackalloc byte[FrameHeaderSize];
        header.Clear();
        "ANMF"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], (uint)(16 + imageLength));
        WriteUInt24(header[14..], size.Width - 1);
        WriteUInt24(header[17..], size.Height - 1);
        WriteUInt24(header[20..], durationMs);
        header[23] = 0x02; // B=1 replaces the rectangle, D=0 leaves it until the next frame.
        _output.Write(header);
    }

    /// <summary>
    /// Finds the padded VP8 or VP8L subchunk and its optional ALPH subchunk in the single-image WebP.
    /// The input pixels already use sRGB, so only frame subchunks are needed in ANMF.
    /// </summary>
    private static Range FindFrameData(ReadOnlySpan<byte> webp, out bool hasAlpha)
    {
        if (webp.Length < 12 || !webp[..4].SequenceEqual("RIFF"u8) ||
            !webp[8..12].SequenceEqual("WEBP"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(webp[4..]) != webp.Length - 8)
        {
            throw new InvalidDataException("The encoder returned an invalid WebP container.");
        }

        int alphaStart = -1;
        int offset = 12;
        while (webp.Length - offset >= 8)
        {
            var chunk = webp[offset..];
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            long paddedSize = (long)size + (size & 1);
            if (paddedSize > chunk.Length - 8)
            {
                break;
            }

            int next = offset + 8 + (int)paddedSize;
            if (chunk[..4].SequenceEqual("VP8 "u8))
            {
                hasAlpha = alphaStart >= 0;
                return (hasAlpha ? alphaStart : offset)..next;
            }

            if (chunk[..4].SequenceEqual("VP8L"u8) && size >= 5 && chunk[8] == 0x2f)
            {
                hasAlpha = (chunk[12] & 0x10) != 0; // Bit 28 of the lossless image header.
                return offset..next;
            }

            alphaStart = chunk[..4].SequenceEqual("ALPH"u8) ? offset : -1;
            offset = next;
        }

        throw new InvalidDataException("The encoder returned no usable WebP frame.");
    }

    /// <summary>Writes a 24-bit WebP field in little-endian order.</summary>
    private static void WriteUInt24(Span<byte> destination, int value)
    {
        destination[0] = (byte)value;
        destination[1] = (byte)(value >> 8);
        destination[2] = (byte)(value >> 16);
    }
}
