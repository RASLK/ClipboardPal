using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Platform;

/// <summary>
/// Shows copy feedback without activating the app. Each result gets a visible interval.
/// </summary>
public sealed class FeedbackOverlayService : IFeedbackOverlay
{
    private readonly FeedbackResultQueue _results;
    private IDisposable? _closeTimer;
    private IDisposable? _exposureTimer;
    private Action? _closeCurrent;
    private FeedbackFlashView? _success;
    private PendingFeedback? _pendingOwner;

    /// <summary>
    /// Configures the result queue so each status has time to reach the compositor
    /// </summary>
    public FeedbackOverlayService()
    {
        _results = new FeedbackResultQueue(PresentResult, () => _success?.FinishSoon());
    }

    /// <summary>
    /// Queues final feedback on the UI thread if capture has not invalidated the request
    /// </summary>
    /// <param name="kind">The result kind</param>
    /// <param name="anchor">The optional desktop anchor</param>
    /// <param name="caption">The optional caption</param>
    public void Flash(FeedbackKind kind, ScreenPoint? anchor = null, string? caption = null)
    {
        var generation = _results.Generation;
        RunOnUi(() => _results.Enqueue(new FeedbackResult(kind, anchor, caption), generation));
    }

    /// <summary>
    /// Schedules a pending overlay for work that lasts beyond its initial delay
    /// </summary>
    /// <param name="anchor">The optional desktop anchor</param>
    /// <param name="caption">The pending status text</param>
    /// <returns>A handle that cancels or closes the pending overlay</returns>
    public IDisposable ShowWhileWaiting(ScreenPoint? anchor, string caption)
    {
        var pending = new PendingFeedback(this, anchor, caption, _results.Generation);
        RunOnUi(pending.Schedule);
        return pending;
    }

    /// <summary>
    /// Hides feedback on the UI thread and suspends new overlays until the handle is disposed
    /// </summary>
    /// <returns>The handle that releases this capture's suspension</returns>
    public IDisposable SuspendForCapture()
    {
        Dispatcher.UIThread.VerifyAccess();
        var suspension = _results.Suspend();
        _exposureTimer?.Dispose();
        _exposureTimer = null;
        CloseCurrent();
        return suspension;
    }

    /// <summary>
    /// Runs a callback directly on the UI thread or posts it there
    /// </summary>
    /// <param name="action">The callback that owns UI state</param>
    private static void RunOnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }

    /// <summary>
    /// Advances the queue after the success fade or the initial exposure interval for other results.
    /// </summary>
    private void PresentResult(FeedbackResult result, Action advance)
    {
        Show(result.Kind, result.Anchor, result.Caption, advance: advance);
        if (_success is null)
        {
            // Other results keep their existing minimum exposure before accepting a replacement.
            _exposureTimer = DispatcherTimer.RunOnce(() =>
            {
                _exposureTimer = null;
                advance();
            }, TimeSpan.FromMilliseconds(80));
        }
    }

    /// <summary>
    /// Replaces the current overlay with a platform-appropriate window and starts its presentation.
    /// </summary>
    /// <param name="kind">The feedback kind</param>
    /// <param name="anchor">The optional point used for placement</param>
    /// <param name="caption">The optional text below the status</param>
    /// <param name="pending">The owner of a pending overlay, if any</param>
    /// <param name="advance">The callback that releases this result's slot in the queue</param>
    private void Show(FeedbackKind kind, ScreenPoint? anchor, string? caption, PendingFeedback? pending = null,
        Action? advance = null)
    {
        CloseCurrent();
        try
        {
            var content = new FeedbackFlashView(kind, caption, kind == FeedbackKind.Success && advance is not null
                ? view => CompleteSuccess(view, advance)
                : null);
            if (kind == FeedbackKind.Success)
            {
                _success = content;
            }
            var size = string.IsNullOrWhiteSpace(caption) ? new Size(116, 116) : new Size(272, 152);
            if (OperatingSystem.IsMacOS())
            {
                var point = anchor is { } a
                    ? MacOverlayPanel.ToCocoaFrame(new Rect(a.X, a.Y, 0, 0)).Position
                    : MacOverlayPanel.PointerInCocoa();
                var screen = MacOverlayPanel.ScreenFrameAt(point);
                var x = Math.Clamp(point.X - size.Width / 2, screen.X, Math.Max(screen.X, screen.Right - size.Width));
                var y = Math.Clamp(point.Y + 28 - size.Height / 2, screen.Y, Math.Max(screen.Y, screen.Bottom - size.Height));
                var panel = new MacOverlayPanel(content, new Rect(x, y, size.Width, size.Height), interactive: false);
                _closeCurrent = panel.Dispose;
                panel.Show();
            }
            else
            {
                var window = new Window
                {
                    Content = content,
                    Width = size.Width,
                    Height = size.Height,
                    SystemDecorations = SystemDecorations.None,
                    TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
                    Background = Brushes.Transparent,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Topmost = true,
                    CanResize = false,
                    WindowStartupLocation = WindowStartupLocation.Manual
                };
                _closeCurrent = window.Close;
                window.Position = ResolvePosition(window, anchor);
                window.Opened += (_, _) => ClickThrough.Apply(window);
                window.Show();
            }
            _pendingOwner = pending;
            if (pending is null && _success is null)
            {
                _closeTimer = DispatcherTimer.RunOnce(CloseCurrent, TimeSpan.FromMilliseconds(2200));
            }
        }
        catch
        {
            CloseCurrent();
        }
    }

    /// <summary>Closes this success overlay and advances only if it still owns the presentation.</summary>
    private void CompleteSuccess(FeedbackFlashView view, Action advance)
    {
        if (ReferenceEquals(_success, view))
        {
            CloseCurrent();
            advance();
        }
    }

    /// <summary>
    /// Clears the current timer and owner before best-effort teardown of the overlay
    /// </summary>
    private void CloseCurrent()
    {
        _closeTimer?.Dispose();
        _closeTimer = null;
        _pendingOwner = null;
        _success = null;
        var close = _closeCurrent;
        _closeCurrent = null;
        try { close?.Invoke(); } catch { /* already gone */ }
    }

    /// <summary>
    /// Centres the flash on the anchor, lifted a little so it sits above the pointer instead of
    /// under it, and kept inside the screen it landed on.
    /// </summary>
    /// <param name="window">The feedback window supplying size and screen information</param>
    /// <param name="anchor">The optional desktop point used to select and position on a screen</param>
    private static PixelPoint ResolvePosition(Window window, ScreenPoint? anchor)
    {
        var screens = window.Screens;
        var point = anchor is { } a
            ? new PixelPoint(a.X, a.Y)
            : screens?.Primary?.WorkingArea.Center ?? new PixelPoint(0, 0);

        var screen = screens?.ScreenFromPoint(point) ?? screens?.Primary;
        var scaling = screen?.Scaling ?? 1.0;
        var size = new PixelSize(
            (int)Math.Round(window.Width * scaling),
            (int)Math.Round(window.Height * scaling));

        var x = point.X - size.Width / 2;
        var y = point.Y - size.Height / 2 - (int)Math.Round(28 * scaling);

        if (screen is { } s)
        {
            var area = s.WorkingArea;
            x = Math.Clamp(x, area.X, Math.Max(area.X, area.X + area.Width - size.Width));
            y = Math.Clamp(y, area.Y, Math.Max(area.Y, area.Y + area.Height - size.Height));
        }

        return new PixelPoint(x, y);
    }

    /// <summary>
    /// Owns delayed feedback while an operation is waiting
    /// </summary>
    /// <param name="owner">The service that presents and closes the overlay</param>
    /// <param name="anchor">An optional desktop anchor</param>
    /// <param name="caption">The pending status text</param>
    /// <param name="generation">The queue generation captured when the wait began</param>
    private sealed class PendingFeedback(
        FeedbackOverlayService owner, ScreenPoint? anchor, string caption, long generation) : IDisposable
    {
        private IDisposable? _timer;
        private int _disposed;

        /// <summary>
        /// Delays pending feedback and reschedules it while final feedback is in its exposure interval
        /// </summary>
        public void Schedule()
        {
            if (Volatile.Read(ref _disposed) == 1 || !owner._results.CanPresent(generation))
            {
                return;
            }
            _timer = DispatcherTimer.RunOnce(() =>
            {
                _timer = null;
                if (Volatile.Read(ref _disposed) == 0 && owner._results.CanPresent(generation))
                {
                    if (owner._results.Holding)
                    {
                        owner._success?.FinishSoon();
                        Schedule();
                    }
                    else
                    {
                        owner.Show(FeedbackKind.Pending, anchor, caption, this);
                    }
                }
            }, TimeSpan.FromMilliseconds(120));
        }

        /// <summary>
        /// Cancels delayed presentation and closes the overlay only if it still belongs to this wait
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }
            RunOnUi(() =>
            {
                _timer?.Dispose();
                _timer = null;
                if (ReferenceEquals(owner._pendingOwner, this))
                {
                    owner.CloseCurrent();
                }
            });
        }
    }
}

/// <summary>
/// Carries the final status content until the UI queue can present it
/// </summary>
/// <param name="Kind">The feedback kind</param>
/// <param name="Anchor">The optional placement anchor</param>
/// <param name="Caption">The optional caption</param>
internal readonly record struct FeedbackResult(FeedbackKind Kind, ScreenPoint? Anchor, string? Caption);

/// <summary>Serializes final statuses on the UI thread, allowing one exposure interval each.</summary>
/// <param name="present">Shows a status and invokes a callback when it can be replaced</param>
/// <param name="shorten">Requests a shorter presentation when more results are waiting</param>
internal sealed class FeedbackResultQueue(Action<FeedbackResult, Action> present, Action shorten)
{
    private readonly Queue<FeedbackResult> _pending = new();
    private long _generation;
    private int _suspensions;

    public bool Holding { get; private set; }
    public long Generation => Volatile.Read(ref _generation);

    /// <summary>
    /// Checks that capture has not suspended feedback and the request still belongs to the active generation
    /// </summary>
    /// <param name="generation">The generation captured by the request</param>
    /// <returns>True when the request may create an overlay</returns>
    public bool CanPresent(long generation) => _suspensions == 0 && Generation == generation;

    /// <summary>
    /// Presents or queues a final result without reusing requests from a previous capture generation
    /// </summary>
    /// <param name="result">The result to display</param>
    /// <param name="generation">The generation captured by the calling operation</param>
    public void Enqueue(FeedbackResult result, long generation)
    {
        if (!CanPresent(generation))
        {
            return;
        }
        if (Holding)
        {
            var firstWaiting = _pending.Count == 0;
            _pending.Enqueue(result);
            if (firstWaiting)
            {
                shorten();
            }
            return;
        }
        Present(result);
    }

    /// <summary>
    /// Invalidates queued and delayed feedback and enters a counted capture suspension
    /// </summary>
    /// <returns>A handle that releases this suspension</returns>
    public IDisposable Suspend()
    {
        _suspensions++;
        Interlocked.Increment(ref _generation);
        _pending.Clear();
        Holding = false;
        return new CaptureSuspension(this);
    }

    /// <summary>
    /// Shows one result and advances only if its exposure callback still belongs to the active generation
    /// </summary>
    /// <param name="result">The status to show</param>
    private void Present(FeedbackResult result)
    {
        var generation = Generation;
        Holding = true;
        present(result, () =>
        {
            if (CanPresent(generation))
            {
                Advance();
            }
        });
        if (_pending.Count != 0)
        {
            shorten();
        }
    }

    /// <summary>
    /// Releases the current result's exposure interval and presents the next queued status
    /// </summary>
    private void Advance()
    {
        Holding = false;
        if (_pending.TryDequeue(out var next))
        {
            Present(next);
        }
    }

    /// <summary>
    /// Owns one level of the feedback queue's capture suspension
    /// </summary>
    /// <param name="queue">The queue whose suspension this handle releases</param>
    private sealed class CaptureSuspension(FeedbackResultQueue queue) : IDisposable
    {
        private FeedbackResultQueue? _queue = queue;

        /// <summary>
        /// Releases this suspension once and invalidates callbacks from the suspended generation
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _queue, null) is { } owner)
            {
                owner._suspensions--;
                Interlocked.Increment(ref owner._generation);
            }
        }
    }
}
