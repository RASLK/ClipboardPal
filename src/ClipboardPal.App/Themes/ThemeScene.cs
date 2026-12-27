using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Styling;
using Avalonia.Threading;
using ClipboardPal.Core.Models;
using SkiaSharp;

namespace ClipboardPal;

internal enum ScenePlacement { Preview, Header, Trim, Capture, Garland, Village, GalleryTile }

/// <summary>Paints one decorative surface without adding input targets or a visual per particle.</summary>
internal sealed class ThemeScene : Control
{
    // Emblems and the miniature village settle. Only a visible preview and an active garland loop.
    private const float EmblemSeconds = 1.65f;
    private const float PaletteSeconds = .25f;
    private const double StandardArtworkWidth = 180;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background)
    {
        Interval = SceneCadence.Normal
    };
    private readonly Stopwatch _clock = new();
    private SceneCadence _cadence;
    private App? _app;
    private Window? _window;
    private bool _attached;
    private bool _inView;
    private bool _active;
    private bool _motionSuppressed;
    private ThemeKind _lastPalette;
    private ThemeKind? _outgoing;
    private float _transitionStart;

    public ScenePlacement Placement { get; set; }
    internal bool IsPlaying => _timer.IsEnabled;
    internal ThemeKind Palette => Resolve(ActualThemeVariant);
    private bool IsPanelArt => Placement is ScenePlacement.Garland or ScenePlacement.Village;

    internal PanelEffects EffectLevel
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }
            field = value;
            RefreshPlayback();
            InvalidateVisual();
        }
    }

    private bool HasArtwork => !IsPanelArt || FitsPanelArtwork(Bounds.Width, Palette);
    private bool CanAnimateArtwork => !IsPanelArt || Palette == ThemeKind.NewYear || EffectLevel == PanelEffects.Atmospheric;
    private bool Loops => Placement is ScenePlacement.Preview or ScenePlacement.Garland;

    /// <summary>Decorations never compete with the controls underneath, including the capture overlay.</summary>
    public ThemeScene()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        _timer.Tick += Tick;
        EffectiveViewportChanged += ViewportChanged;
        ActualThemeVariantChanged += ThemeChanged;
        SizeChanged += ArtworkSizeChanged;
        PropertyChanged += HostChanged;
    }

    /// <summary>Fit the header motif after the panel has reserved space for its controls.</summary>
    /// <param name="available">Available logical width of the header artwork slot</param>
    /// <param name="palette">Resolved panel palette, which may change before the child inherits it</param>
    internal double FitHeaderArtwork(double available, ThemeKind palette) =>
        FitsPanelArtwork(available, palette) ? Math.Min(available, UsesStandardArtwork(palette) ? StandardArtworkWidth : 480) : 0;

    /// <summary>Choose the compact, still version of the non-seasonal panel art.</summary>
    /// <param name="palette">Resolved palette of the panel or its artwork slot</param>
    private bool UsesStandardArtwork(ThemeKind palette) =>
        IsPanelArt && palette != ThemeKind.NewYear && EffectLevel == PanelEffects.Standard;

    /// <summary>Show the motif only when the panel has room outside its controls.</summary>
    /// <param name="width">Available logical width of the corresponding artwork slot</param>
    /// <param name="palette">Resolved palette of the panel or its artwork slot</param>
    private bool FitsPanelArtwork(double width, ThemeKind palette) =>
        (palette == ThemeKind.NewYear || EffectLevel is PanelEffects.Standard or PanelEffects.Atmospheric) &&
        width >= (Placement == ScenePlacement.Garland ? 90 : 160);

    /// <summary>Repaint a resized artwork slot even when it has no animation timer.</summary>
    /// <param name="sender">Scene whose layout bounds changed</param>
    /// <param name="args">Notification that the layout assigned this scene a new size</param>
    private void ArtworkSizeChanged(object? sender, SizeChangedEventArgs args)
    {
        RefreshPlayback();
        if (IsPanelArt)
        {
            InvalidateVisual();
        }
    }

    /// <summary>Restart the small one-shot motion on a palette change without resetting the landscape.</summary>
    /// <param name="sender">Scene whose resolved palette changed</param>
    /// <param name="args">Notification that the actual theme variant changed</param>
    private void ThemeChanged(object? sender, EventArgs args)
    {
        if (Placement != ScenePlacement.Preview)
        {
            _active = false;
            RefreshPlayback();
        }
        else if (_active && Palette != _lastPalette)
        {
            _outgoing = _lastPalette;
            _transitionStart = (float)_clock.Elapsed.TotalSeconds;
        }
        _lastPalette = Palette;
        InvalidateVisual();
    }

    /// <summary>Uses the resolved system palette so a system appearance change also updates the art.</summary>
    /// <param name="theme">Resolved theme variant rather than the stored theme preference</param>
    /// <returns>The matching illustration palette, with dark as the fallback</returns>
    internal static ThemeKind Resolve(ThemeVariant theme) =>
        theme == App.NewYearTheme ? ThemeKind.NewYear :
        theme == App.DuskTheme ? ThemeKind.Dusk :
        theme == App.GraphiteTheme ? ThemeKind.Graphite :
        theme == App.NordicTheme ? ThemeKind.Nordic :
        theme == App.AuroraTheme ? ThemeKind.Aurora :
        theme == App.ForestTheme ? ThemeKind.Forest :
        theme == App.PaperTheme ? ThemeKind.Paper :
        theme == App.MidnightTheme ? ThemeKind.Midnight :
        theme == App.AutumnTheme ? ThemeKind.Autumn :
        theme == ThemeVariant.Light ? ThemeKind.Light : ThemeKind.Dark;

    /// <summary>Only attached scenes may listen to the application or own a dispatcher timer.</summary>
    /// <param name="e">Notification that the scene now belongs to a visual tree</param>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        _lastPalette = Palette;
        _app = Application.Current as App;
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_app is not null)
        {
            _app.PropertyChanged += HostChanged;
        }
        if (_window is not null)
        {
            _window.PropertyChanged += HostChanged;
        }
        RefreshPlayback();
    }

    /// <summary>Release both event sources and the timer even when a tab or the host closes mid-animation.</summary>
    /// <param name="e">Notification that the scene is leaving its visual tree</param>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = _inView = false;
        RefreshPlayback();
        if (_app is not null)
        {
            _app.PropertyChanged -= HostChanged;
        }
        if (_window is not null)
        {
            _window.PropertyChanged -= HostChanged;
        }
        _window = null;
        _app = null;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>A scrolled-out preview or a filtered settings card should not cost another frame.</summary>
    /// <param name="sender">Scene whose visible area changed</param>
    /// <param name="args">Effective viewport to intersect with the illustration bounds</param>
    private void ViewportChanged(object? sender, EffectiveViewportChangedEventArgs args)
    {
        _inView = args.EffectiveViewport.Intersects(new Rect(Bounds.Size));
        RefreshPlayback();
    }

    /// <summary>Pause a covered footer or inactive strand immediately, including while a window stays open.</summary>
    /// <param name="sender">Scene, application or host window reporting the change</param>
    /// <param name="args">Notification checked for motion, state, opacity or visibility changes</param>
    private void HostChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == App.ReduceMotionProperty || args.Property == Window.WindowStateProperty ||
            args.Property == Window.IsActiveProperty && IsPanelArt ||
            args.Property == OpacityProperty || args.Property == IsVisibleProperty)
        {
            RefreshPlayback();
        }
    }

    /// <summary>Keeps this scene still when its panel uses a quieter effect setting.</summary>
    /// <param name="suppressed">Whether this panel should suspend the scene clock and keep the illustration still</param>
    internal void SetMotionSuppressed(bool suppressed)
    {
        if (_motionSuppressed == suppressed)
        {
            return;
        }

        _motionSuppressed = suppressed;
        RefreshPlayback();
    }

    /// <summary>Keep a complete still illustration while motion is reduced or the host is minimized.</summary>
    internal void RefreshPlayback()
    {
        var active = _attached && _inView && CanAnimateArtwork && HasArtwork && Opacity > 0 && IsEffectivelyVisible &&
            !_motionSuppressed && _app?.ReduceMotion != true && (!IsPanelArt || _window?.IsActive == true) &&
            _window is not { IsVisible: false } and not { Opacity: <= 0 } and not { WindowState: WindowState.Minimized };
        if (active && !_active)
        {
            if (Loops)
            {
                _clock.Start();
            }
            else
            {
                _clock.Restart();
            }
            _cadence.Resume(_clock.Elapsed);
            _timer.Interval = SceneCadence.Normal;
            _timer.Start();
        }
        else if (!active)
        {
            _timer.Stop();
            _clock.Stop();
            if (_outgoing.HasValue)
            {
                _outgoing = null;
                InvalidateVisual();
            }
            if (!Loops)
            {
                _clock.Reset();
                InvalidateVisual();
            }
        }
        _active = active;
    }

    /// <summary>Invalidate pixels only, without remeasuring controls or incrementing a frame backlog.</summary>
    /// <param name="sender">Dispatcher timer advancing the scene</param>
    /// <param name="args">Timer tick used to recheck visibility and animation completion</param>
    private void Tick(object? sender, EventArgs args)
    {
        if (!IsEffectivelyVisible)
        {
            RefreshPlayback();
            return;
        }
        var interval = _cadence.Sample(_clock.Elapsed);
        if (_timer.Interval != interval)
        {
            _timer.Interval = interval;
        }
        if (!Loops && _clock.Elapsed.TotalSeconds >= EmblemSeconds)
        {
            _timer.Stop();
            _clock.Reset();
        }
        if (_outgoing.HasValue && _clock.Elapsed.TotalSeconds - _transitionStart >= PaletteSeconds)
        {
            _outgoing = null;
        }
        InvalidateVisual();
    }

    /// <summary>Snapshot scalar values for the compositor. The draw operation never retains an Avalonia window.</summary>
    /// <param name="context">Drawing context that receives the compositor operation for the current scene</param>
    public override void Render(DrawingContext context)
    {
        if (HasArtwork && Bounds.Width > 0 && Bounds.Height > 0)
        {
            var palette = Palette;
            var standard = UsesStandardArtwork(palette);
            var elapsed = standard ? 0 : (float)_clock.Elapsed.TotalSeconds;
            var width = standard ? Math.Min(StandardArtworkWidth, Bounds.Width) : Bounds.Width;
            var progress = _outgoing.HasValue ? Math.Clamp((elapsed - _transitionStart) / PaletteSeconds, 0, 1) : 1;
            context.Custom(new SceneFrame(
                bounds: new Rect(0, 0, width, Bounds.Height),
                theme: palette,
                placement: Placement,
                seconds: elapsed,
                outgoing: _outgoing,
                progress: progress));
        }
    }

    /// <summary>A frame holds no native resources between renders and can be discarded immediately on resize.</summary>
    /// <param name="bounds">Drawing bounds for this frame in scene coordinates</param>
    /// <param name="theme">Current palette to paint</param>
    /// <param name="placement">Placement determining the illustration composition</param>
    /// <param name="seconds">Elapsed scene time in seconds for the motion sample</param>
    /// <param name="outgoing">Previous palette while the preview is transitioning, otherwise null</param>
    /// <param name="progress">Fraction of the palette transition already completed</param>
    private sealed class SceneFrame(Rect bounds, ThemeKind theme, ScenePlacement placement, float seconds,
        ThemeKind? outgoing, float progress)
        : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        /// <summary>Allow the pointer to reach the original content.</summary>
        /// <param name="point">Point in the decoration to test for input</param>
        /// <returns>Always false so the decoration cannot intercept the pointer</returns>
        public bool HitTest(Point point) => false;

        /// <summary>Repaint a new time sample even if the bounds have not changed.</summary>
        /// <param name="other">Compositor operation to compare with this frame</param>
        /// <returns>Whether both operations are the same instance, so a newly sampled frame is repainted</returns>
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        /// <summary>Borrow Skia only for this paint, preserving the caller's clipping and transforms.</summary>
        /// <param name="context">Immediate drawing context from which the frame borrows a Skia canvas</param>
        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (feature is null)
            {
                return;
            }
            using var lease = feature.Lease();
            ThemeIllustration.Draw(
                canvas: lease.SkCanvas,
                width: (float)bounds.Width,
                height: (float)bounds.Height,
                theme: theme,
                placement: placement,
                seconds: seconds,
                outgoing: outgoing,
                progress: progress);
        }

        /// <summary>No leased objects escape Render.</summary>
        public void Dispose() { }
    }
}
