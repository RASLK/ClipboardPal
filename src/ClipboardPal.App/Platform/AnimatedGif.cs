using System.Buffers.Binary;
using System.Numerics;
using SkiaSharp;

namespace ClipboardPal.Platform;

/// <summary>Streams full-canvas, opaque GIF89a frames to a caller-owned recording stream.</summary>
internal sealed class AnimatedGif : IAnimationEncoder
{
    private const int MaxPngBytes = 65 * 1024 * 1024;
    private const int MaxColors = 256;
    private const int CubeLevels = 6;
    private const int CubeColors = CubeLevels * CubeLevels * CubeLevels;
    private const int CubeStep = 255 / (CubeLevels - 1);
    private const int GrayColors = MaxColors - CubeColors;
    private static readonly byte[] FallbackPalette = CreateFallbackPalette();

    private readonly Stream _output;
    private readonly CancellationToken _shutdown;
    private SKSizeI _size;
    private bool _completed;
    private bool _faulted;
    private bool _disposed;

    /// <summary>Starts an animation at the current end of a writable, seekable stream.</summary>
    internal AnimatedGif(Stream output, CancellationToken shutdown = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (!output.CanWrite || !output.CanSeek || output.Position != output.Length)
        {
            throw new ArgumentException("The output must be writable and positioned at its seekable end.", nameof(output));
        }

        _output = output;
        _shutdown = shutdown;
    }

    /// <summary>Writes one PNG with its own palette, flattening alpha over white for full-frame replacement.</summary>
    public void AddFrame(byte[] png, int durationMs)
    {
        CheckState();
        if (_completed)
        {
            throw new InvalidOperationException("The GIF animation is already complete.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(durationMs, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(durationMs, ushort.MaxValue * 10);
        ArgumentNullException.ThrowIfNull(png);
        if (png.Length > MaxPngBytes)
        {
            throw new InvalidDataException("The recording frame exceeds the PNG input limit.");
        }

        _shutdown.ThrowIfCancellationRequested();
        using var codec = CaptureExport.OpenPng(png);
        SKSizeI size = codec.Info.Size;
        if (size.Width > ushort.MaxValue || size.Height > ushort.MaxValue ||
            (long)size.Width * size.Height > CaptureExport.MaxRecordingPixels)
        {
            throw new InvalidDataException("The recording frame exceeds the GIF frame size limit.");
        }

        bool firstFrame = _size.IsEmpty;
        if (!firstFrame && _size != size)
        {
            throw new InvalidDataException("All recording frames must have the same dimensions.");
        }

        using var pixels = CaptureExport.DecodePng(codec, SKAlphaType.Unpremul);
        byte[] palette = BuildPalette(pixels, out var exactColors);

        // A failed or cancelled write may already have emitted part of this frame.
        _faulted = true;
        if (firstFrame)
        {
            WriteFileHeader(size);
        }

        int paletteBits = BitOperations.Log2((uint)(palette.Length / 3));
        int delay = Math.Max(1, (durationMs + 5) / 10);
        WriteFrameHeader(size, delay, paletteBits);
        _output.Write(palette);
        WritePixels(pixels, exactColors, Math.Max(2, paletteBits));
        _size = size;
        _faulted = false;
    }

    /// <summary>Writes the GIF trailer and leaves the stream open at its end.</summary>
    public void Complete()
    {
        CheckState();
        if (_completed)
        {
            return;
        }

        if (_size.IsEmpty)
        {
            throw new InvalidOperationException("The GIF animation has no frames.");
        }

        _shutdown.ThrowIfCancellationRequested();
        _faulted = true;
        _output.WriteByte(0x3b);
        _completed = true;
        _faulted = false;
    }

    /// <summary>Releases the encoder without finalizing partial data or closing the caller's stream.</summary>
    public void Dispose() => _disposed = true;

    /// <summary>Rejects use after disposal or an interrupted write.</summary>
    private void CheckState()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
        {
            throw new InvalidOperationException("The GIF animation stream was interrupted.");
        }
    }

    /// <summary>Writes the logical canvas and the application extension for infinite looping.</summary>
    private void WriteFileHeader(SKSizeI size)
    {
        Span<byte> header = stackalloc byte[13];
        header.Clear();
        "GIF89a"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..], (ushort)size.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..], (ushort)size.Height);
        header[10] = 0x70; // Eight source bits per channel, with only local color tables.
        _output.Write(header);
        _output.Write([0x21, 0xff, 0x0b]);
        _output.Write("NETSCAPE2.0"u8);
        _output.Write([0x03, 0x01, 0x00, 0x00, 0x00]); // Zero repetitions means an infinite loop.
    }

    /// <summary>Writes a centisecond delay and a full-canvas image descriptor with a local color table.</summary>
    private void WriteFrameHeader(SKSizeI size, int delay, int paletteBits)
    {
        Span<byte> header = stackalloc byte[18];
        header.Clear();
        header[0] = 0x21;
        header[1] = 0xf9;
        header[2] = 4;
        header[3] = 0x04; // Keep the frame visible until the next full-canvas replacement.
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], (ushort)delay);
        header[8] = 0x2c;
        BinaryPrimitives.WriteUInt16LittleEndian(header[13..], (ushort)size.Width);
        BinaryPrimitives.WriteUInt16LittleEndian(header[15..], (ushort)size.Height);
        header[17] = (byte)(0x80 | (paletteBits - 1));
        _output.Write(header);
    }

    /// <summary>Uses the exact colors of simple captures and a color cube with extra grays for complex captures.</summary>
    private byte[] BuildPalette(SKBitmap pixels, out Dictionary<int, int>? exactColors)
    {
        var colors = new Dictionary<int, int>(MaxColors);
        var bytes = pixels.GetPixelSpan();
        for (int y = 0; y < pixels.Height; y++)
        {
            _shutdown.ThrowIfCancellationRequested();
            var row = bytes.Slice(y * pixels.RowBytes, pixels.Width * 4);
            for (int offset = 0; offset < row.Length; offset += 4)
            {
                colors.TryAdd(ReadColor(row, offset), colors.Count);
                if (colors.Count > MaxColors)
                {
                    exactColors = null;
                    return FallbackPalette;
                }
            }
        }

        int entries = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Max(2, colors.Count));
        var palette = new byte[entries * 3];
        foreach (var color in colors)
        {
            WritePaletteColor(palette, color.Value, color.Key >> 16, (color.Key >> 8) & 255, color.Key & 255);
        }

        exactColors = colors;
        return palette;
    }

    /// <summary>Reads sRGB RGBA bytes and composites partially transparent pixels over white.</summary>
    private static int ReadColor(ReadOnlySpan<byte> row, int offset)
    {
        int red = row[offset];
        int green = row[offset + 1];
        int blue = row[offset + 2];
        int alpha = row[offset + 3];
        if (alpha < 255)
        {
            int white = 255 * (255 - alpha) + 127;
            red = (red * alpha + white) / 255;
            green = (green * alpha + white) / 255;
            blue = (blue * alpha + white) / 255;
        }

        return (red << 16) | (green << 8) | blue;
    }

    /// <summary>Builds a stable 216-color cube and adds shades for gray text and backgrounds.</summary>
    private static byte[] CreateFallbackPalette()
    {
        var palette = new byte[MaxColors * 3];
        for (int index = 0; index < CubeColors; index++)
        {
            WritePaletteColor(palette, index, index / (CubeLevels * CubeLevels) * CubeStep,
                index / CubeLevels % CubeLevels * CubeStep, index % CubeLevels * CubeStep);
        }

        for (int index = 0; index < GrayColors; index++)
        {
            int gray = (index + 1) * 255 / (GrayColors + 1);
            WritePaletteColor(palette, CubeColors + index, gray, gray, gray);
        }

        return palette;
    }

    /// <summary>Stores an RGB entry in the GIF color table.</summary>
    private static void WritePaletteColor(byte[] palette, int index, int red, int green, int blue)
    {
        palette[index * 3] = (byte)red;
        palette[index * 3 + 1] = (byte)green;
        palette[index * 3 + 2] = (byte)blue;
    }

    /// <summary>Picks the closer of the nearest color-cube point and the nearest additional gray.</summary>
    private static int Quantize(int color)
    {
        int red = color >> 16;
        int green = (color >> 8) & 255;
        int blue = color & 255;
        int r = (red + CubeStep / 2) / CubeStep;
        int g = (green + CubeStep / 2) / CubeStep;
        int b = (blue + CubeStep / 2) / CubeStep;
        int cube = (r * CubeLevels + g) * CubeLevels + b;
        int gray = Math.Clamp(((red + green + blue) * (GrayColors + 1) + 382) / 765 - 1, 0, GrayColors - 1);
        int value = FallbackPalette[(CubeColors + gray) * 3];
        int cubeError = Square(red - r * CubeStep) + Square(green - g * CubeStep) + Square(blue - b * CubeStep);
        int grayError = Square(red - value) + Square(green - value) + Square(blue - value);
        return grayError < cubeError ? CubeColors + gray : cube;
    }

    /// <summary>Squares a channel error for nearest-color comparison.</summary>
    private static int Square(int value) => value * value;

    /// <summary>Sends palette indices directly to LZW without buffering an indexed or compressed frame.</summary>
    private void WritePixels(SKBitmap pixels, Dictionary<int, int>? exactColors, int minimumCodeSize)
    {
        var writer = new LzwWriter(_output, minimumCodeSize);
        var bytes = pixels.GetPixelSpan();
        for (int y = 0; y < pixels.Height; y++)
        {
            _shutdown.ThrowIfCancellationRequested();
            var row = bytes.Slice(y * pixels.RowBytes, pixels.Width * 4);
            for (int offset = 0; offset < row.Length; offset += 4)
            {
                int color = ReadColor(row, offset);
                writer.Add(exactColors is null ? Quantize(color) : exactColors[color]);
            }
        }

        writer.Complete();
    }

    /// <summary>Encodes one GIF image using a bounded LZW dictionary and 255-byte data sub-blocks.</summary>
    private sealed class LzwWriter
    {
        private const int DictionaryLimit = 4096;
        private readonly Stream _stream;
        private readonly int _minimumCodeSize;
        private readonly int _clearCode;
        private readonly Dictionary<int, int> _dictionary = new(DictionaryLimit);
        private readonly byte[] _block = new byte[256];
        private int _blockSize;
        private uint _bits;
        private int _bitCount;
        private int _codeSize;
        private int _nextCode;
        private int _prefix = -1;

        /// <summary>Writes the initial code size and starts a fresh image dictionary.</summary>
        internal LzwWriter(Stream stream, int minimumCodeSize)
        {
            _stream = stream;
            _minimumCodeSize = minimumCodeSize;
            _clearCode = 1 << minimumCodeSize;
            _codeSize = minimumCodeSize + 1;
            _nextCode = _clearCode + 2;
            _stream.WriteByte((byte)minimumCodeSize);
            WriteCode(_clearCode);
        }

        /// <summary>Extends the current prefix or writes it and starts a new one.</summary>
        internal void Add(int symbol)
        {
            if (_prefix < 0)
            {
                _prefix = symbol;
                return;
            }

            int key = (_prefix << 8) | symbol;
            if (_dictionary.TryGetValue(key, out int longer))
            {
                _prefix = longer;
                return;
            }

            WritePrefix();
            if (_nextCode < DictionaryLimit)
            {
                _dictionary.Add(key, _nextCode++);
            }
            else
            {
                WriteCode(_clearCode);
                _dictionary.Clear();
                _codeSize = _minimumCodeSize + 1;
                _nextCode = _clearCode + 2;
            }

            _prefix = symbol;
        }

        /// <summary>Emits the last prefix, end code and data-block terminator.</summary>
        internal void Complete()
        {
            WritePrefix();
            WriteCode(_clearCode + 1);
            if (_bitCount > 0)
            {
                WriteByte((byte)_bits);
            }

            if (_blockSize > 0)
            {
                FlushBlock();
            }

            _stream.WriteByte(0);
        }

        /// <summary>Emits a prefix before growing the code size because the decoder adds entries one code later.</summary>
        private void WritePrefix()
        {
            WriteCode(_prefix);
            if (_nextCode == (1 << _codeSize) && _nextCode < DictionaryLimit)
            {
                _codeSize++;
            }
        }

        /// <summary>Packs codes into the byte stream starting with the least significant bits.</summary>
        private void WriteCode(int code)
        {
            _bits |= (uint)code << _bitCount;
            _bitCount += _codeSize;
            while (_bitCount >= 8)
            {
                WriteByte((byte)_bits);
                _bits >>= 8;
                _bitCount -= 8;
            }
        }

        /// <summary>Appends a packed byte and writes a finished data sub-block immediately.</summary>
        private void WriteByte(byte value)
        {
            _block[++_blockSize] = value;
            if (_blockSize == 255)
            {
                FlushBlock();
            }
        }

        /// <summary>Writes a length-prefixed data sub-block.</summary>
        private void FlushBlock()
        {
            _block[0] = (byte)_blockSize;
            _stream.Write(_block.AsSpan(0, _blockSize + 1));
            _blockSize = 0;
        }
    }
}
