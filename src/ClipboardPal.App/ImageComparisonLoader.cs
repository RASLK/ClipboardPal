using System.Buffers.Binary;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ClipboardPal.Core.Services;
using SkiaSharp;

namespace ClipboardPal;

/// <summary>Decodes saved screenshots in a bounded worker and transfers only their previews to the window.</summary>
internal static class ImageComparisonLoader
{
    private const int MaxEncodedBytes = 128 * 1024 * 1024;
    private const int MaxSourcePixels = 24 * 1024 * 1024;
    private const int MaxSourceSide = 32_768;
    private const int PreviewSide = 1600;
    private const int PngHeaderBytes = 24;
    private const int FileBufferBytes = 64 * 1024;
    private const FileAttributes LinkOrDevice = FileAttributes.ReparsePoint | FileAttributes.Device;
    private static readonly SemaphoreSlim DecodeSlot = new(1, 1);

    /// <summary>Loads one pair off the UI thread, holding the single decode slot through native cleanup.</summary>
    internal static async Task<ImageComparisonOutput> LoadAsync(string firstPath, string secondPath, CancellationToken token)
    {
        await DecodeSlot.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => LoadCoreAsync(firstPath, secondPath, token), token).ConfigureAwait(false);
        }
        finally
        {
            DecodeSlot.Release();
        }
    }

    /// <summary>Publishes only a complete result and disposes any partial construction when a stage fails.</summary>
    private static async Task<ImageComparisonOutput> LoadCoreAsync(string firstPath, string secondPath, CancellationToken token)
    {
        // Validate both names before opening either file.
        firstPath = GetManagedPath(firstPath);
        secondPath = GetManagedPath(secondPath);
        using var first = await DecodeAsync(firstPath, token).ConfigureAwait(false);
        using var second = await DecodeAsync(secondPath, token).ConfigureAwait(false);
        return BuildOutput(first, second, token);
    }

    /// <summary>Accepts a single PNG file name under the configured, fully qualified images directory.</summary>
    private static string GetManagedPath(string path)
    {
        var directory = AppDataPaths.ImagesDirectory;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!Path.IsPathFullyQualified(directory) || directory.StartsWith("//", StringComparison.Ordinal) ||
            directory.StartsWith("\\\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(path))
        {
            throw new IOException("Image comparison requires local paths in the saved pictures directory.");
        }

        var fileName = Path.GetFileName(path);
        var managedPath = Path.Combine(directory, fileName);
        if (!string.Equals(path, managedPath, comparison) || fileName.Contains(':') ||
            fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new IOException("Only pictures directly in the saved pictures directory can be compared.");
        }

        if (!string.Equals(Path.GetExtension(fileName), ".png", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Only saved PNG pictures can be compared.");
        }

        return UseMacSystemDirectory(managedPath);
    }

    /// <summary>Uses the real system path for macOS temporary folders without traversing their legacy root aliases.</summary>
    private static string UseMacSystemDirectory(string path)
    {
        if (OperatingSystem.IsMacOS() && path.StartsWith("/var/", StringComparison.Ordinal) &&
            new DirectoryInfo("/var").LinkTarget == "private/var")
        {
            return "/private" + path;
        }

        if (OperatingSystem.IsMacOS() && path.StartsWith("/tmp/", StringComparison.Ordinal) &&
            new DirectoryInfo("/tmp").LinkTarget == "private/tmp")
        {
            return "/private" + path;
        }

        return path;
    }

    /// <summary>Checks each parent entry from the volume root down before reading picture data.</summary>
    private static void CheckLocalDirectory(DirectoryInfo directory)
    {
        if (directory.Parent is { } parent)
        {
            CheckLocalDirectory(parent);
        }

        // Check a Windows drive mapping before inspecting entries on the drive.
        if (directory.Parent is null && new DriveInfo(directory.FullName).DriveType == DriveType.Network)
        {
            throw new IOException("Image comparison requires local storage.");
        }

        if ((File.GetAttributes(directory.FullName) & (FileAttributes.Directory | LinkOrDevice)) != FileAttributes.Directory)
        {
            throw new IOException("The saved pictures directory contains a linked or non-directory entry.");
        }

        // A Unix path can cross into a separate volume. Check only entries known to be plain directories.
        if (!OperatingSystem.IsWindows() && new DriveInfo(directory.FullName).DriveType == DriveType.Network)
        {
            throw new IOException("Image comparison requires local storage.");
        }
    }

    /// <summary>Opens a plain PNG in the checked directory for reading, without accepting alternate streams or redirections.</summary>
    private static FileStream OpenLocalPng(string path)
    {
        var directory = new DirectoryInfo(Path.GetDirectoryName(path)!);
        CheckLocalDirectory(directory);
        if ((File.GetAttributes(path) & (FileAttributes.Directory | LinkOrDevice)) != 0)
        {
            throw new IOException("The saved picture is a linked or non-file entry.");
        }

        // Check before opening: Unix special files such as FIFOs have no PNG data length.
        CheckEncodedLength(new FileInfo(path).Length);
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            FileBufferBytes, FileOptions.Asynchronous);
    }

    /// <summary>Rejects missing header bytes and bounds the original stream before validation and decoding.</summary>
    private static void CheckEncodedLength(long length)
    {
        if (length < PngHeaderBytes)
        {
            throw new InvalidDataException("The saved picture has an incomplete PNG header.");
        }

        if (length > MaxEncodedBytes)
        {
            throw new ImageComparisonLimitException();
        }
    }

    /// <summary>Checks PNG limits before creating a codec and rejects every decode status except complete success.</summary>
    private static async Task<SKBitmap> DecodeAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await using var input = OpenLocalPng(path);
        var length = input.Length;
        CheckEncodedLength(length);

        var header = new byte[PngHeaderBytes];
        await input.ReadExactlyAsync(header, token).ConfigureAwait(false);
        var dimensions = CheckHeader(header);

        input.Position = 0;
        await HistoryArchive.ValidateComparisonPngAsync(input, (int)length, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        input.Position = 0;
        using var source = new SKManagedStream(input, disposeManagedStream: false);
        using var codec = SKCodec.Create(source, out var status);
        // Static PNGs can report zero frames. Animated PNG chunks are rejected during validation.
        if (status != SKCodecResult.Success || codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png ||
            codec.Info.Width != dimensions.Width || codec.Info.Height != dimensions.Height || codec.FrameCount > 1)
        {
            throw new InvalidDataException("The saved picture is not a readable single-frame PNG.");
        }

        return DecodePixels(codec, token);
    }

    /// <summary>Verifies the PNG signature and limits from the initial IHDR bytes.</summary>
    private static SKSizeI CheckHeader(ReadOnlySpan<byte> header)
    {
        ReadOnlySpan<byte> signatureAndHeader = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82];
        if (!header.StartsWith(signatureAndHeader))
        {
            throw new InvalidDataException("The saved picture is not a PNG.");
        }

        var width = BinaryPrimitives.ReadUInt32BigEndian(header[16..]);
        var height = BinaryPrimitives.ReadUInt32BigEndian(header[20..]);
        if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue)
        {
            throw new InvalidDataException("The saved picture has invalid PNG dimensions.");
        }

        if (width > MaxSourceSide || height > MaxSourceSide || (ulong)width * height > MaxSourcePixels)
        {
            throw new ImageComparisonLimitException();
        }

        return new SKSizeI((int)width, (int)height);
    }

    /// <summary>Preserves all four straight BGRA8 channels without premultiplication or color conversion.</summary>
    private static SKBitmap DecodePixels(SKCodec codec, CancellationToken token)
    {
        var source = codec.Info;
        var alpha = source.AlphaType == SKAlphaType.Opaque ? SKAlphaType.Opaque : SKAlphaType.Unpremul;
        var info = new SKImageInfo(source.Width, source.Height, SKColorType.Bgra8888, alpha);
        var pixels = new SKBitmap(info);
        try
        {
            if (codec.GetPixels(info, pixels.GetPixels(), pixels.RowBytes, SKCodecOptions.Default) != SKCodecResult.Success)
            {
                throw new InvalidDataException("The saved picture has invalid or incomplete PNG pixels.");
            }

            token.ThrowIfCancellationRequested();
            return pixels;
        }
        catch
        {
            pixels.Dispose();
            throw;
        }
    }

    /// <summary>Builds bounded snapshots and, when needed, projects the exact source changes onto a muted preview.</summary>
    private static ImageComparisonOutput BuildOutput(SKBitmap first, SKBitmap second, CancellationToken token)
    {
        var firstSize = PreviewSize(first);
        var secondSize = PreviewSize(second);
        long changed = -1;
        bool[]? mask = null;
        (int X, int Y)? firstChange = null;
        if (first.Width == second.Width && first.Height == second.Height)
        {
            (changed, mask, firstChange) = ImageComparison.Compare(first.GetPixelSpan(), second.GetPixelSpan(), first.Width, first.Height,
                firstSize.Width, firstSize.Height, token);
        }

        token.ThrowIfCancellationRequested();
        using var firstPreview = ScalePreview(first, firstSize);
        Bitmap? left = null;
        Bitmap? right = null;
        Bitmap? difference = null;
        try
        {
            left = CopyToAvalonia(firstPreview);
            token.ThrowIfCancellationRequested();
            using (var secondPreview = ScalePreview(second, secondSize))
            {
                right = CopyToAvalonia(secondPreview);
            }

            if (mask is not null)
            {
                // Avalonia already copied the first preview, so reuse its working buffer for the difference.
                ColorDifference(firstPreview, mask, first.Width != firstSize.Width || first.Height != firstSize.Height, token);
                difference = CopyToAvalonia(firstPreview);
            }

            token.ThrowIfCancellationRequested();
            return new ImageComparisonOutput(left, right, difference, first.Width, first.Height, second.Width, second.Height, changed)
            {
                FirstChange = firstChange
            };
        }
        catch
        {
            left?.Dispose();
            right?.Dispose();
            difference?.Dispose();
            throw;
        }
    }

    /// <summary>Computes a nonempty, aspect-preserving size that fits within the preview limit.</summary>
    private static SKSizeI PreviewSize(SKBitmap bitmap)
    {
        var longestSide = Math.Max(bitmap.Width, bitmap.Height);
        var scale = Math.Min(1d, (double)PreviewSide / longestSide);
        return new SKSizeI(Math.Max(1, (int)Math.Round(bitmap.Width * scale)),
            Math.Max(1, (int)Math.Round(bitmap.Height * scale)));
    }

    /// <summary>Uses a bounded premultiplied surface for display, independent of the straight comparison pixels.</summary>
    private static SKBitmap ScalePreview(SKBitmap bitmap, SKSizeI size)
    {
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        return bitmap.Resize(info, new SKSamplingOptions(SKFilterMode.Linear)) ??
            throw new InvalidDataException("The saved picture could not be scaled for display.");
    }

    /// <summary>Copies the bounded pixels into a bitmap that owns its own native storage.</summary>
    private static Bitmap CopyToAvalonia(SKBitmap pixels) => new(PixelFormats.Bgra8888, AlphaFormat.Premul,
        pixels.GetPixels(), new PixelSize(pixels.Width, pixels.Height), new Vector(96, 96), pixels.RowBytes);

    /// <summary>Highlights changed positions in yellow on darkened greyscale, including a one-pixel halo after downscaling.</summary>
    private static void ColorDifference(SKBitmap preview, bool[] mask, bool addHalo, CancellationToken token)
    {
        var width = preview.Width;
        var height = preview.Height;
        var pixels = preview.GetPixelSpan();
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = pixels.Slice(y * preview.RowBytes, width * 4);
            for (var x = 0; x < width; x++)
            {
                var offset = 4 * x;
                var highlighted = mask[y * width + x] || (addHalo && BordersChange(mask, x, y, width, height));
                var luma = (row[offset] * 19 + row[offset + 1] * 183 + row[offset + 2] * 54) / 256;
                var gray = (byte)(24 + luma / 3);
                row[offset] = highlighted ? (byte)0 : gray;
                row[offset + 1] = highlighted ? (byte)225 : gray;
                row[offset + 2] = highlighted ? (byte)255 : gray;
                row[offset + 3] = 255;
            }
        }
    }

    /// <summary>Finds a highlighted preview pixel immediately next to the given position.</summary>
    private static bool BordersChange(bool[] mask, int x, int y, int width, int height)
    {
        var left = Math.Max(0, x - 1);
        var right = Math.Min(width - 1, x + 1);
        var startRow = Math.Max(0, y - 1);
        var endRow = Math.Min(height - 1, y + 1);
        for (var row = startRow; row <= endRow; row++)
        {
            var offset = row * width;
            for (var column = left; column <= right; column++)
            {
                if (mask[offset + column])
                {
                    return true;
                }
            }
        }

        return false;
    }
}

/// <summary>Indicates that a saved picture exceeds the comparison worker's size limits.</summary>
internal sealed class ImageComparisonLimitException : IOException
{
    /// <summary>Creates a size-limit report without including an image path.</summary>
    internal ImageComparisonLimitException() : base("The saved picture exceeds the image comparison size limit.")
    {
    }
}

/// <summary>Owns the bounded previews and reports the comparison at original resolution.</summary>
internal sealed record ImageComparisonOutput(Bitmap First, Bitmap Second, Bitmap? Difference,
    int FirstWidth, int FirstHeight, int SecondWidth, int SecondHeight, long ChangedPixels) : IDisposable
{
    private int _disposed;

    /// <summary>First changed source pixel in row order, before any preview scaling.</summary>
    internal (int X, int Y)? FirstChange { get; init; }

    /// <summary>Releases all previews once after the owner removes them from the window.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            First.Dispose();
            Second.Dispose();
            Difference?.Dispose();
        }
    }
}
