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

internal enum ScenePlacement { Preview, Header, Trim, Capture }

/// <summary>Paints one decorative surface without adding input targets or a visual per particle.</summary>
internal sealed class ThemeScene : Control
{
    // Panel and header marks acknowledge an opening or a palette change, then go idle.
    private const float EmblemSeconds = 1.65f;
    private const float PaletteSeconds = .25f;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(50)
    };
    private readonly Stopwatch _clock = new();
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

    /// <summary>Decorations never compete with the controls underneath, including the capture overlay.</summary>
    public ThemeScene()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        _timer.Tick += Tick;
        EffectiveViewportChanged += ViewportChanged;
        ActualThemeVariantChanged += ThemeChanged;
    }

    /// <summary>Restart the small one-shot motion on a palette change without resetting the landscape.</summary>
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
    private void ViewportChanged(object? sender, EffectiveViewportChangedEventArgs args)
    {
        _inView = args.EffectiveViewport.Intersects(new Rect(Bounds.Size));
        RefreshPlayback();
    }

    /// <summary>The reusable Windows and Linux panels also hide by setting their opacity to zero.</summary>
    private void HostChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property == App.ReduceMotionProperty || args.Property == Window.WindowStateProperty ||
            args.Property == OpacityProperty || args.Property == IsVisibleProperty)
        {
            RefreshPlayback();
        }
    }

    /// <summary>Keeps this scene still when its panel uses a quieter effect setting.</summary>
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
        var active = _attached && _inView && IsEffectivelyVisible && !_motionSuppressed && _app?.ReduceMotion != true &&
            _window is not { IsVisible: false } and not { Opacity: <= 0 } and not { WindowState: WindowState.Minimized };
        if (active && !_active)
        {
            if (Placement == ScenePlacement.Preview)
            {
                _clock.Start();
            }
            else
            {
                _clock.Restart();
            }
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
            if (Placement != ScenePlacement.Preview)
            {
                _clock.Reset();
                InvalidateVisual();
            }
        }
        _active = active;
    }

    /// <summary>Invalidate pixels only, without remeasuring controls or incrementing a frame backlog.</summary>
    private void Tick(object? sender, EventArgs args)
    {
        if (!IsEffectivelyVisible)
        {
            RefreshPlayback();
            return;
        }
        if (Placement != ScenePlacement.Preview && _clock.Elapsed.TotalSeconds >= EmblemSeconds)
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
    public override void Render(DrawingContext context)
    {
        if (Bounds.Width > 0 && Bounds.Height > 0)
        {
            var elapsed = (float)_clock.Elapsed.TotalSeconds;
            var progress = _outgoing.HasValue ? Math.Clamp((elapsed - _transitionStart) / PaletteSeconds, 0, 1) : 1;
            context.Custom(new SceneFrame(new Rect(Bounds.Size), Palette, Placement, elapsed, _outgoing, progress));
        }
    }

    /// <summary>A frame holds no native resources between renders and can be discarded immediately on resize.</summary>
    private sealed class SceneFrame(Rect bounds, ThemeKind theme, ScenePlacement placement, float seconds,
        ThemeKind? outgoing, float progress)
        : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        /// <summary>Allow the pointer to reach the original content.</summary>
        public bool HitTest(Point point) => false;

        /// <summary>Repaint a new time sample even if the bounds have not changed.</summary>
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        /// <summary>Borrow Skia only for this paint, preserving the caller's clipping and transforms.</summary>
        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (feature is null)
            {
                return;
            }
            using var lease = feature.Lease();
            ThemeIllustration.Draw(lease.SkCanvas, (float)bounds.Width, (float)bounds.Height, theme, placement,
                seconds, outgoing, progress);
        }

        /// <summary>No leased objects escape Render.</summary>
        public void Dispose() { }
    }
}
