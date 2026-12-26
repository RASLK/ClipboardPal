using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal;

/// <summary>Renders status feedback with the active palette and motion preference.</summary>
internal partial class FeedbackFlashView : UserControl
{
    private const double Entrance = 165;
    private const double FadeStart = 660;
    private const double End = 880;
    private const double BriefHold = 25;
    private const double BriefFade = 105;
    private const double FrameInterval = 1000.0 / 60;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private long? _startedAt;
    internal TimeProvider PlaybackClock { get; init; } = TimeProvider.System;
    private double ElapsedMilliseconds => _startedAt is { } start ? PlaybackClock.GetElapsedTime(start).TotalMilliseconds : 0;
    private readonly ScaleTransform _seatScale = new();
    private readonly RotateTransform _glyphRotation = new();
    private Action<FeedbackFlashView>? _completed;
    private App? _app;
    private double _fadeAt = FadeStart;
    private double _endAt = End;
    private bool _reduceMotion;

    /// <summary>
    /// Selects the status and optional caption before the feedback view is displayed.
    /// </summary>
    /// <param name="kind">Feedback outcome selecting the icon and brush</param>
    /// <param name="caption">Caption to reveal when it contains visible text</param>
    /// <param name="completed">Callback that removes a timed success view when its presentation ends</param>
    public FeedbackFlashView(FeedbackKind kind, string? caption, Action<FeedbackFlashView>? completed = null)
    {
        InitializeComponent();
        _completed = completed;
        _timer.Tick += Advance;
        GlyphSeat.RenderTransform = _seatScale;
        Glyph.RenderTransform = _glyphRotation;

        Classes.Add(kind switch
        {
            FeedbackKind.Success => "success",
            FeedbackKind.Failure => "failure",
            FeedbackKind.Pending => "pending",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        });
        ActualThemeVariantChanged += ThemeChanged;
        ThemeChanged(this, EventArgs.Empty);

        if (!string.IsNullOrWhiteSpace(caption))
        {
            CaptionText.Text = caption;
            CaptionText.IsVisible = true;
        }
    }

    /// <summary>Starts the presentation clock when the success card is first attached.</summary>
    /// <param name="e">Notification that the view has joined its visual tree</param>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_completed is null)
        {
            return;
        }
        _app = Application.Current as App;
        if (_app is not null)
        {
            _app.PropertyChanged += MotionChanged;
        }
        _reduceMotion = _app?.ReduceMotion == true;
        _startedAt = PlaybackClock.GetTimestamp();
        _timer.Interval = TimeSpan.FromMilliseconds(FrameInterval);
        _timer.Start();
        Advance(this, EventArgs.Empty);
    }

    /// <summary>Stops the clock and lets owners release the view when it is detached early.</summary>
    /// <param name="e">Notification that the view has left its visual tree</param>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Complete();
        if (_app is not null)
        {
            _app.PropertyChanged -= MotionChanged;
            _app = null;
        }
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Lets a queued result follow the current success after a short, smooth exit.</summary>
    internal void FinishSoon()
    {
        var elapsed = ElapsedMilliseconds;
        if (_fadeAt < FadeStart || elapsed >= _fadeAt)
        {
            return;
        }
        _fadeAt = Math.Max(Entrance + BriefHold, elapsed);
        _endAt = _fadeAt + BriefFade;
        if (_timer.IsEnabled)
        {
            Advance(this, EventArgs.Empty);
        }
    }

    /// <summary>Updates the motion and schedules the next frame or the end of the stationary hold.</summary>
    /// <param name="sender">Source of the frame update, such as the dispatcher timer</param>
    /// <param name="e">Notification for the frame update</param>
    private void Advance(object? sender, EventArgs e)
    {
        var elapsed = ElapsedMilliseconds;
        if (elapsed >= _endAt)
        {
            Complete();
            return;
        }

        RenderSuccessFrame(elapsed);
        var next = elapsed + FrameInterval;
        if ((_reduceMotion || elapsed >= Entrance) && elapsed < _fadeAt)
        {
            next = _fadeAt;
        }
        _timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, next - elapsed));
    }

    /// <summary>Draws a success frame in place, keeping the caption and card layout stable.</summary>
    /// <param name="elapsedMilliseconds">Milliseconds since the presentation started</param>
    internal void RenderSuccessFrame(double elapsedMilliseconds)
    {
        // Reduced motion starts fully visible. The same opacity tail avoids a flash on a late preference change.
        var entering = _reduceMotion ? 1 : Ease(elapsedMilliseconds / Entrance);
        var leaving = Ease((elapsedMilliseconds - _fadeAt) / (_endAt - _fadeAt));
        StatusCard.Opacity = entering * (1 - leaving);
        _seatScale.ScaleX = _seatScale.ScaleY = .93 + .07 * entering;
        _glyphRotation.Angle = ActualThemeVariant == App.NewYearTheme ? -12 * (1 - entering) : 0;
    }

    /// <summary>Eases both endpoints to avoid a speed change where the card settles or disappears.</summary>
    /// <param name="progress">Normalized animation progress, clamped to the unit interval</param>
    /// <returns>Smoothed progress in the unit interval</returns>
    private static double Ease(double progress)
    {
        var t = Math.Clamp(progress, 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>Stops all work and schedules one removal after Avalonia finishes rendering or detaching.</summary>
    private void Complete()
    {
        _timer.Stop();
        _startedAt = null;
        var completed = _completed;
        _completed = null;
        if (completed is not null)
        {
            StatusCard.Opacity = 0;
            Dispatcher.UIThread.Post(() => completed(this), DispatcherPriority.Background);
        }
    }

    /// <summary>Selects the visual treatment after Avalonia resolves the inherited theme.</summary>
    /// <param name="sender">View whose effective theme is being applied</param>
    /// <param name="e">Notification that the effective theme has changed</param>
    private void ThemeChanged(object? sender, EventArgs e)
    {
        var theme = ActualThemeVariant;
        Classes.Set("winter", theme == App.NewYearTheme);
        Classes.Set("dusk", theme == App.DuskTheme);
        Classes.Set("dark", theme == ThemeVariant.Dark);
        var palette = ThemeScene.Resolve(theme);
        var collection = ThemeCollectionArt.HasArtwork(palette);
        Classes.Set("collection", collection);
        Classes.Set("light", !collection && theme != App.NewYearTheme && theme != App.DuskTheme && theme != ThemeVariant.Dark);
        if (Classes.Contains("success"))
        {
            if (ThemeCollectionArt.SuccessGlyph(palette) is { } geometry)
            {
                Glyph.Data = geometry;
            }
            else
            {
                // Release the local value so the standard theme style owns the path again.
                Glyph.ClearValue(Avalonia.Controls.Shapes.Path.DataProperty);
            }
        }
    }

    /// <summary>Settles immediately when motion is reduced and leaves this presentation still.</summary>
    /// <param name="sender">Application object that publishes the motion setting</param>
    /// <param name="e">Changed property checked for reduced motion</param>
    private void MotionChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == App.ReduceMotionProperty && _app?.ReduceMotion == true && _timer.IsEnabled)
        {
            _reduceMotion = true;
            Advance(this, EventArgs.Empty);
        }
    }
}
