using Avalonia.Media.Imaging;
using ClipboardPal.Platform;
using SkiaSharp;

namespace ClipboardPal;

/// <summary>Owns one frozen annotation picture and a bounded set of display images for an open filmstrip.</summary>
internal sealed class BurstStripSession : IAsyncDisposable
{
    private readonly CancellationTokenSource _lifetime;
    private readonly CaptureArea _area;
    private readonly SKPicture? _marks;
    private readonly Dictionary<byte[], Bitmap> _thumbnails = new(ReferenceEqualityComparer.Instance);
    private int _nextThumbnail;
    private int _wanted = -1;
    private Bitmap? _preview;
    private byte[]? _previewSource;
    private bool _checkedSize;
    private bool _failed;

    internal BurstStripView View { get; }
    internal IReadOnlyList<BurstFrame> Frames { get; }
    internal Task Worker { get; private set; } = Task.CompletedTask;
    internal Task Export { get; set; } = Task.CompletedTask;
    internal CancellationTokenSource? Saving { get; set; }

    /// <summary>Take ownership of the picture, leaving original PNG buffers with the editor.</summary>
    /// <param name="view">Strip that displays frames and the export range</param>
    /// <param name="frames">Borrowed captured frames in acquisition order</param>
    /// <param name="area">Capture geometry including the original pixel grid</param>
    /// <param name="marks">Optional editor marks recorded in viewport coordinates</param>
    /// <param name="shutdown">Cancels all session work on editor shutdown</param>
    internal BurstStripSession(BurstStripView view, IReadOnlyList<BurstFrame> frames,
        CaptureArea area, SKPicture? marks, CancellationToken shutdown)
    {
        View = view;
        Frames = frames;
        _area = area;
        _marks = marks;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
    }

    /// <summary>Composite at source resolution for export. The encoder awaits the last preview read first.</summary>
    /// <param name="png">Original PNG bytes of the captured region</param>
    /// <param name="token">Cancels pending export</param>
    /// <returns>The original or annotated PNG at capture resolution</returns>
    internal byte[] Render(byte[] png, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return _marks is null ? png :
            _area.RenderBurstFrame(png, _marks);
    }

    /// <summary>Navigation replaces one pending index rather than queuing an entire sequence of expensive decodes.</summary>
    /// <param name="index">Zero-based index of the latest requested frame</param>
    internal void RequestPreview(int index)
    {
        if (_preview is not null && ReferenceEquals(Frames[index].Png, _previewSource))
        {
            _wanted = -1;
            View.SetPreview(index, _preview);
            return;
        }
        _wanted = index;
        ResumePreviews();
    }

    /// <summary>Resume filling the strip after a cancelled export without recomputing finished thumbnails.</summary>
    internal void ResumePreviews()
    {
        if (!_failed && Worker.IsCompleted && Saving is null && !_lifetime.IsCancellationRequested)
        {
            Worker = FillAsync(_lifetime.Token);
        }
    }

    /// <summary>Decode at most one frame off-thread and publish only to this still-open session on the dispatcher.</summary>
    /// <param name="token">Cancels work when the session closes</param>
    private async Task FillAsync(CancellationToken token)
    {
        try
        {
            if (!_checkedSize)
            {
                // Every frame covers the same selected rectangle. Decide before enabling any output.
                var support = await Task.Run(() => BurstPreview.GetSupport(Frames[0].Png), token);
                token.ThrowIfCancellationRequested();
                _checkedSize = true;
                if (support == BurstFrameSupport.SliderOnly)
                {
                    _failed = true;
                    View.SetError(tooLarge: true);
                    return;
                }
                if (support == BurstFrameSupport.StillOnly)
                {
                    View.SetStillOnly();
                }
                else if (support == BurstFrameSupport.NoMp4)
                {
                    View.SetMp4SizeLimit();
                }
            }
            while (Saving is null && !token.IsCancellationRequested)
            {
                if (_wanted >= 0)
                {
                    var index = _wanted;
                    _wanted = -1;
                    var preview = await DecodeAsync(index, 1400, token);
                    // A second instant can point to the exact same immutable image while the first decode runs.
                    // Rebind that result to the newest index without ever showing a different frame's pixels.
                    var current = View.SelectedIndex;
                    if (token.IsCancellationRequested || (uint)current >= (uint)Frames.Count ||
                        !ReferenceEquals(Frames[current].Png, Frames[index].Png))
                    {
                        preview.Dispose();
                        continue;
                    }
                    _wanted = -1;
                    var previous = _preview;
                    _preview = preview;
                    _previewSource = Frames[index].Png;
                    View.SetPreview(current, preview);
                    previous?.Dispose();
                    continue;
                }

                if (_nextThumbnail >= Frames.Count)
                {
                    break;
                }
                var key = Frames[_nextThumbnail].Png;
                if (!_thumbnails.TryGetValue(key, out var thumbnail))
                {
                    thumbnail = await DecodeAsync(_nextThumbnail, 160, token);
                    _thumbnails.Add(key, thumbnail);
                }
                if (!token.IsCancellationRequested)
                {
                    View.SetThumbnail(_nextThumbnail++, thumbnail);
                }
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // End detached the controls. Disposal waits for this worker before releasing the picture.
        }
        catch (Exception)
        {
            _failed = true;
            View.SetError();
        }
    }

    /// <summary>Take all geometry and marks from the open-time snapshot, never the live display.</summary>
    /// <param name="index">Frame to decode</param>
    /// <param name="limit">Maximum preview dimension in pixels</param>
    /// <param name="token">Cancels work when the session closes</param>
    /// <returns>A display bitmap owned by the session</returns>
    private Task<Bitmap> DecodeAsync(int index, int limit, CancellationToken token) =>
        Task.Run(() => BurstPreview.Create(
            png: Frames[index].Png,
            marks: _marks,
            area: _area,
            longestSide: limit,
            token: token), token);

    /// <summary>The owner detaches the view first. Drain both consumers before releasing any shared native state.</summary>
    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        Saving?.Cancel();
        try
        {
            await Task.WhenAll(Worker, Export);
        }
        finally
        {
            _preview?.Dispose();
            foreach (var image in _thumbnails.Values)
            {
                image.Dispose();
            }
            _thumbnails.Clear();
            _marks?.Dispose();
            _lifetime.Dispose();
        }
    }
}
