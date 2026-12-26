using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal;

/// <summary>Sizes for the free space around the captured region.</summary>
internal enum RecordingCountdownLayout { Wide, Compact, Narrow }

/// <summary>Displays the capture mode, remaining time and session commands.</summary>
internal sealed partial class RecordingCountdownView : UserControl
{
    private readonly int _seconds;
    private readonly ILocalizationService _text;
    private readonly bool _burst;
    private readonly bool _preparing;
    private readonly bool _canPause;
    private readonly string _format;
    private readonly ScaleTransform _remainingScale = new();
    private int _displayedSeconds = -1;
    private bool _languageSubscribed;
    private bool _paused;

    private string ModeName => _preparing
        ? _text[_format == "MP4" ? "shot.mp4.preparing" : "shot.record.prepare.status"]
        : _burst ? _text["shot.burst"] : _paused ? _text["shot.record.paused"] : _format;

    private string PauseCommandName => _text[_paused ? "shot.record.resume" : "shot.record.pause"];

    /// <summary>Builds a countdown for the selected animation format or a still-frame burst.</summary>
    /// <param name="seconds">The displayed countdown duration in seconds</param>
    /// <param name="text">The localization service for the controls and accessible labels</param>
    /// <param name="stop">The action invoked by the finish button</param>
    /// <param name="discard">The action invoked by the discard button</param>
    /// <param name="burst">Whether the view is for a still-frame burst</param>
    /// <param name="gif">Whether GIF is the default when no explicit format is supplied</param>
    /// <param name="layout">The size and arrangement selected by the host</param>
    /// <param name="preparing">Whether to show pre-capture preparation controls</param>
    /// <param name="format">The explicit format label, or null to choose the GIF or WebP default</param>
    /// <param name="togglePause">The optional pause action for active recordings</param>
    internal RecordingCountdownView(int seconds, ILocalizationService text, Action stop, Action discard,
        bool burst = false, bool gif = false, RecordingCountdownLayout layout = RecordingCountdownLayout.Wide,
        bool preparing = false, string? format = null, Action? togglePause = null)
    {
        InitializeComponent();
        _seconds = Math.Max(0, seconds);
        _text = text;
        _burst = burst;
        _preparing = preparing;
        _canPause = togglePause is not null && !preparing && !burst;
        _format = format ?? (gif ? "GIF" : "WebP");
        ApplyLayout(layout);
        ActivityDot.Classes.Set("burst", burst);
        ActivityDot.Classes.Set("preparing", preparing);
        Finish.IsVisible = !preparing;
        Pause.IsVisible = _canPause;
        Pause.Click += (_, _) => togglePause?.Invoke();
        Finish.Click += (_, _) => stop();
        Discard.Click += (_, _) => discard();
        if (layout == RecordingCountdownLayout.Wide && !preparing)
        {
            Finish.PointerEntered += (_, _) => ShowHint(_text[_burst ? "shot.burst.pick" : "shot.record.save"]);
            Discard.PointerEntered += (_, _) => ShowHint(_text["shot.cancel"]);
            Pause.PointerEntered += (_, _) => ShowHint(PauseCommandName);
            Finish.PointerExited += (_, _) => RestoreMode();
            Discard.PointerExited += (_, _) => RestoreMode();
            Pause.PointerExited += (_, _) => RestoreMode();
        }
        RemainingBar.RenderTransform = _remainingScale;
        ApplyLanguage();
        UpdateElapsed(TimeSpan.Zero, reduceMotion: false);
    }

    /// <summary>Returns the dimensions in display-independent units shared by the hosts and view.</summary>
    /// <param name="layout">The layout selected for the available space</param>
    /// <param name="canPause">Whether a pause command needs space in the layout</param>
    /// <returns>The width and height in display-independent units</returns>
    internal static Size SizeFor(RecordingCountdownLayout layout, bool canPause = false) => layout switch
    {
        RecordingCountdownLayout.Wide => new Size(208, 64),
        RecordingCountdownLayout.Compact => new Size(160, 48),
        RecordingCountdownLayout.Narrow => new Size(canPause ? 112 : 88, 108),
        _ => throw new ArgumentOutOfRangeException(nameof(layout))
    };

    /// <summary>Updates the remaining time without changing geometry when digits change.</summary>
    /// <param name="elapsed">Active elapsed time measured from the start of the countdown</param>
    /// <param name="reduceMotion">Whether progress changes in whole displayed seconds</param>
    internal void UpdateElapsed(TimeSpan elapsed, bool reduceMotion)
    {
        var remaining = Math.Clamp(_seconds - elapsed.TotalSeconds, 0, _seconds);
        var displayedSeconds = (int)Math.Ceiling(remaining);
        if (_displayedSeconds != displayedSeconds)
        {
            _displayedSeconds = displayedSeconds;
            TimeText.Text = TimeSpan.FromSeconds(displayedSeconds).ToString(@"m\:ss", CultureInfo.InvariantCulture);
        }
        _remainingScale.ScaleX = _seconds == 0 ? 0 : (reduceMotion ? displayedSeconds : remaining) / _seconds;
    }

    /// <summary>Updates the button and activity state without moving the clock or its controls.</summary>
    /// <param name="paused">Whether the current capture session is paused</param>
    /// <param name="canToggle">Whether the pause or resume command can still be invoked</param>
    internal void UpdatePause(bool paused, bool canToggle = true)
    {
        if (!_canPause)
        {
            return;
        }
        Pause.IsEnabled = canToggle;
        if (_paused == paused)
        {
            return;
        }
        _paused = paused;
        PauseGlyph.IsVisible = !paused;
        ResumeGlyph.IsVisible = paused;
        ActivityDot.Classes.Set("paused", paused);
        ApplyLanguage();
    }

    /// <summary>Subscribes to localization while either platform host displays the view.</summary>
    /// <param name="e">Avalonia's attachment data for the newly associated visual tree</param>
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _text.LanguageChanged += LanguageChanged;
        _languageSubscribed = true;
        ApplyLanguage();
    }

    /// <summary>Releases localization notifications when the host closes.</summary>
    /// <param name="e">Avalonia's detachment data for the former visual tree</param>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _languageSubscribed = false;
        _text.LanguageChanged -= LanguageChanged;
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>Stacks the commands beneath the clock when only a thin vertical strip is available.</summary>
    /// <param name="layout">The arrangement chosen by the indicator placement search</param>
    private void ApplyLayout(RecordingCountdownLayout layout)
    {
        var size = SizeFor(layout, _canPause);
        Width = size.Width;
        Height = size.Height;
        if (layout == RecordingCountdownLayout.Compact)
        {
            // This layout also fits a 64 DIP horizontal margin left by a nearly full-screen selection.
            Card.Padding = new Thickness(
                left: 8,
                top: 3,
                right: 7,
                bottom: 3);
            CountdownGrid.RowSpacing = 3;
            TimeText.FontSize = 18;
            TimeText.LineHeight = 20;
        }
        if (layout == RecordingCountdownLayout.Narrow)
        {
            Card.Padding = new Thickness(7, 8);
            Body.ColumnDefinitions = new ColumnDefinitions("*");
            Body.RowDefinitions = new RowDefinitions("*,Auto");
            Body.RowSpacing = 4;
            Grid.SetColumn(Commands, 0);
            Grid.SetRow(Commands, 1);
            Commands.HorizontalAlignment = HorizontalAlignment.Center;
            TimeText.TextAlignment = TextAlignment.Center;
            if (_preparing)
            {
                ActivityDot.IsVisible = false;
                Grid.SetColumn(ModeText, 0);
                Grid.SetColumnSpan(ModeText, 2);
                ModeText.TextAlignment = TextAlignment.Center;
            }
        }
        if (_canPause && layout != RecordingCountdownLayout.Wide)
        {
            Pause.Width = Finish.Width = Discard.Width = 28;
        }
    }

    /// <summary>Refreshes text on the UI dispatcher if the view is still attached.</summary>
    private void LanguageChanged()
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            ApplyLanguage();
            return;
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (_languageSubscribed)
            {
                ApplyLanguage();
            }
        });
    }

    /// <summary>Refreshes the visible mode and the commands' accessible names.</summary>
    private void ApplyLanguage()
    {
        RestoreMode();
        AutomationProperties.SetName(ModeText, ModeName);
        AutomationProperties.SetName(Finish, _text[_burst ? "shot.burst.stop" : "shot.record.stop"]);
        AutomationProperties.SetName(Discard, _text[_burst || _preparing ? "shot.cancel" : "shot.record.discard"]);
        AutomationProperties.SetName(Pause, PauseCommandName);
    }

    /// <summary>Leaves the hint within the panel so it cannot appear over the captured region.</summary>
    /// <param name="hint">The localized command hint to show when it fits in the mode label</param>
    private void ShowHint(string hint)
    {
        var typeface = new Typeface(ModeText.FontFamily, ModeText.FontStyle, ModeText.FontWeight);
        var measurement = new FormattedText(
            textToFormat: hint,
            culture: CultureInfo.CurrentCulture,
            flowDirection: FlowDirection.LeftToRight,
            typeface: typeface,
            emSize: ModeText.FontSize,
            foreground: ModeText.Foreground);
        if (measurement.Width <= ModeText.Bounds.Width)
        {
            ModeText.Text = hint;
        }
    }

    /// <summary>Shows the export format or burst mode when neither command is hovered.</summary>
    private void RestoreMode() => ModeText.Text = ModeName;
}
