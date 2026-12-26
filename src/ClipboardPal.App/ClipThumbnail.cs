using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;

namespace ClipboardPal;

/// <summary>Loads just the thumbnails in the viewport. A recycled card never inherits an old image.</summary>
public sealed class ClipThumbnail : Image
{
    public static readonly StyledProperty<string?> ThumbnailPathProperty =
        AvaloniaProperty.Register<ClipThumbnail, string?>(nameof(ThumbnailPath));

    private static readonly ThumbnailCache Cache = new(32 * 1024 * 1024);
    private static readonly Func<string, CancellationToken, ThumbnailCache.Lease?> SharedReader = Cache.Get;
    private static readonly SemaphoreSlim Decoders = new(2, 2);
    private CancellationTokenSource? _pending;
    private ThumbnailCache.Lease? _displayed;

    internal Func<string, CancellationToken, ThumbnailCache.Lease?> ReadThumbnail { get; init; } = SharedReader;

    public string? ThumbnailPath
    {
        get => GetValue(ThumbnailPathProperty);
        set => SetValue(ThumbnailPathProperty, value);
    }

    /// <summary>Starts loading the current card when its visual is realized.</summary>
    /// <param name="e">Attachment to the card host</param>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Load(ThumbnailPath);
    }

    /// <summary>Cancels pending work and releases the displayed thumbnail when the visual leaves the tree.</summary>
    /// <param name="e">Detachment from the card host</param>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Load(null);
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Restarts the request when a realized card is recycled for a different file.</summary>
    /// <param name="change">Property update that may replace the thumbnail source</param>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ThumbnailPathProperty && this.IsAttachedToVisualTree())
        {
            Load(ThumbnailPath);
        }
    }

    /// <summary>Releases the previous image and publishes only the current request on the UI thread.</summary>
    /// <param name="path">Image file, or null to release the previous thumbnail</param>
    private async void Load(string? path)
    {
        _pending?.Cancel();
        _pending = null;
        Source = null;
        _displayed?.Dispose();
        _displayed = null;
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        using var request = new CancellationTokenSource();
        _pending = request;
        try
        {
            var lease = await DecodeAsync(ReadThumbnail, path, request.Token);
            if (request.IsCancellationRequested)
            {
                return;
            }

            _displayed = lease;
            Source = lease?.Image;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            // A capture can be deleted while its card is being prepared.
        }
        finally
        {
            if (ReferenceEquals(_pending, request))
            {
                _pending = null;
            }
        }
    }

    /// <summary>Returns decoder capacity before posting to a potentially suspended UI dispatcher.</summary>
    /// <param name="read">Cache read that acquires an independent display lease</param>
    /// <param name="path">Path for the current card</param>
    /// <param name="token">Private request token cancelled on recycling or detach</param>
    /// <returns>The display lease, or null for an unreadable image</returns>
    private static async Task<ThumbnailCache.Lease?> DecodeAsync(
        Func<string, CancellationToken, ThumbnailCache.Lease?> read, string path, CancellationToken token)
    {
        await Decoders.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var lease = await Task.Run(() => read(path, token), token).ConfigureAwait(false);
            if (lease is not null)
            {
                // While delivery is queued the request owns the lease. Disposing its source after
                // successful publication removes the callback and transfers ownership to the card.
                token.UnsafeRegister(static value => ((ThumbnailCache.Lease)value!).Dispose(), lease);
            }
            return lease;
        }
        finally
        {
            Decoders.Release();
        }
    }
}

/// <summary>LRU by decoded pixel cost. The cache and each displayed card own independent references.</summary>
/// <param name="budget">Maximum retained cost of decoded cache entries in bytes</param>
/// <param name="decode">Decoder for the opened file and requested size limit</param>
internal sealed class ThumbnailCache(long budget, Func<Stream, int, CancellationToken, Bitmap?>? decode = null)
{
    /// <summary>Holds the bitmap and pixel cost until its cache and display references are released.</summary>
    /// <param name="path">Source path used for eviction</param>
    /// <param name="writeTime">Last write time observed before decoding</param>
    /// <param name="image">Bitmap transferred to the entry</param>
    internal sealed class Entry(string path, DateTime writeTime, Bitmap image)
    {
        private int _owners = 1;

        public string Path { get; } = path;
        public DateTime WriteTime { get; } = writeTime;
        public Bitmap Image { get; } = image;
        public long Size { get; } = 4L * image.PixelSize.Width * image.PixelSize.Height;

        /// <summary>Acquires a card reference while the caller still owns the cache reference.</summary>
        /// <returns>A reference the consumer must release on cancellation or detachment</returns>
        public Lease Acquire()
        {
            Interlocked.Increment(ref _owners);
            return new Lease(this);
        }

        /// <summary>Disposes the bitmap when neither the cache nor any card still needs it.</summary>
        public void Release()
        {
            if (Interlocked.Decrement(ref _owners) == 0)
            {
                Image.Dispose();
            }
        }
    }

    /// <summary>Keeps one card's bitmap available independently of eviction from the cache.</summary>
    /// <param name="entry">Entry whose reference count was incremented for this consumer</param>
    internal sealed class Lease(Entry entry) : IDisposable
    {
        private Entry? _entry = entry;

        public Bitmap Image => (_entry ?? throw new ObjectDisposedException(nameof(Lease))).Image;

        /// <summary>Releases this card's reference at most once.</summary>
        public void Dispose() => Interlocked.Exchange(ref _entry, null)?.Release();
    }

    private readonly Dictionary<string, LinkedListNode<Entry>> _byPath = new();
    private readonly LinkedList<Entry> _recent = new();
    private long _bytes;

    /// <summary>Gets a disposable reference to the current file's thumbnail, decoding on a cache miss.</summary>
    /// <param name="path">Source path used for decoding and cache lookup</param>
    /// <param name="cancellationToken">Cancels work when the source changes</param>
    /// <returns>A reference owned by the caller, or null for an unsupported image</returns>
    public Lease? Get(string path, CancellationToken cancellationToken = default)
    {
        var timestamp = File.GetLastWriteTimeUtc(path);
        lock (_recent)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_byPath.TryGetValue(path, out var hit) && hit.Value.WriteTime == timestamp)
            {
                _recent.Remove(hit);
                _recent.AddFirst(hit);
                return hit.Value.Acquire();
            }
        }

        Bitmap? bitmap;
        using (var stream = ImagePreview.OpenSource(path))
        {
            // A 2x card is 400 pixels wide. Bound height too for very tall screenshots.
            bitmap = (decode ?? ImagePreview.Decode)(stream, 400, cancellationToken);
        }
        if (bitmap is null)
        {
            return null;
        }

        lock (_recent)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                bitmap.Dispose();
                cancellationToken.ThrowIfCancellationRequested();
            }
            if (_byPath.TryGetValue(path, out var previous))
            {
                if (previous.Value.WriteTime == timestamp)
                {
                    bitmap.Dispose();
                    _recent.Remove(previous);
                    _recent.AddFirst(previous);
                    return previous.Value.Acquire();
                }

                Remove(previous);
            }

            var entry = new Entry(path, timestamp, bitmap);
            var lease = entry.Acquire();
            _byPath[path] = _recent.AddFirst(entry);
            _bytes += entry.Size;
            while (_bytes > budget && _recent.Last is { } oldest)
            {
                Remove(oldest);
            }
            return lease;
        }
    }

    /// <summary>Removes an entry from the LRU and releases the cache's reference.</summary>
    /// <param name="node">Cache node to unlink from both indexes</param>
    private void Remove(LinkedListNode<Entry> node)
    {
        _byPath.Remove(node.Value.Path);
        _recent.Remove(node);
        _bytes -= node.Value.Size;
        node.Value.Release();
    }
}

/// <summary>Decodes a bounded bitmap for use in a preview surface.</summary>
internal static class ImagePreview
{
    /// <summary>Allow history cleanup to retire a PNG while an in-flight preview finishes reading it.</summary>
    /// <param name="path">Path to the source image selected for display</param>
    /// <returns>A read-only stream owned by the decoder's caller</returns>
    internal static FileStream OpenSource(string path) =>
        new(
            path: path,
            mode: FileMode.Open,
            access: FileAccess.Read,
            share: FileShare.Read | FileShare.Delete);

    /// <summary>
    /// Scales the longest side down to the requested bound, keeping both dimensions at least one pixel
    /// </summary>
    /// <param name="stream">The seekable encoded input positioned at the beginning of the image</param>
    /// <param name="longestSide">The maximum width or height, in pixels</param>
    /// <param name="cancellationToken">Cancellation checked before probing and decoding the image</param>
    /// <returns>A bitmap owned by the caller, or null when the image header cannot be read</returns>
    public static Bitmap? Decode(Stream stream, int longestSide, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(longestSide);
        cancellationToken.ThrowIfCancellationRequested();
        var start = stream.Position;
        SKImageInfo info;
        using (var probe = new SKManagedStream(stream, false))
        using (var codec = SKCodec.Create(probe, out var result))
        {
            if (result != SKCodecResult.Success || codec is null)
            {
                return null;
            }

            info = codec.Info;
        }

        cancellationToken.ThrowIfCancellationRequested();
        stream.Position = start;
        var portrait = info.Height > info.Width;
        var sourceLongSide = portrait ? info.Height : info.Width;
        var sourceShortSide = portrait ? info.Width : info.Height;
        var targetLongSide = Math.Min(sourceLongSide, longestSide);
        // Avalonia 11.3 truncates the calculated short side to an integer. When that becomes
        // zero, decode the source first and pass an explicit nonempty size to its scaler.
        if ((double)sourceShortSide / sourceLongSide * targetLongSide < 1)
        {
            using var original = new Bitmap(stream);
            cancellationToken.ThrowIfCancellationRequested();
            var size = portrait ? new PixelSize(1, targetLongSide) : new PixelSize(targetLongSide, 1);
            return original.CreateScaledBitmap(size);
        }

        return portrait ? Bitmap.DecodeToHeight(stream, targetLongSide) : Bitmap.DecodeToWidth(stream, targetLongSide);
    }
}
