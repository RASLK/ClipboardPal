using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClipboardPal.Platform;

namespace ClipboardPal;

internal partial class ScreenshotOverlayWindow
{
    private static readonly TimeSpan HintDelay = TimeSpan.FromMilliseconds(800);
    private IDisposable? _hintTimer;
    private Control? _hintOwner;

    /// <summary>Schedules one cancellable dwell callback on the editor's dispatcher.</summary>
    internal Func<Action, TimeSpan, IDisposable> ScheduleHint { get; set; } =
        static (callback, delay) => DispatcherTimer.RunOnce(callback, delay, DispatcherPriority.Background);

    /// <summary>Wait for deliberate hover. Keyboard navigation requests help without requiring a mouse.</summary>
    /// <param name="control">Control whose hover and focus events trigger help</param>
    private void RegisterHint(Control control)
    {
        control.PointerEntered += (_, e) =>
        {
            if (e.GetCurrentPoint(control).Properties.IsLeftButtonPressed || e.Pointer.Type == PointerType.Touch)
            {
                return;
            }
            DismissHint();
            _hintOwner = control;
            _hintTimer = ScheduleHint(() =>
            {
                _hintTimer = null;
                if (_hintOwner == control && control.IsPointerOver)
                {
                    ShowHint(control);
                }
            }, HintDelay);
        };
        control.PointerExited += (_, _) => DismissHint(control);
        control.GotFocus += (_, e) =>
        {
            if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional)
            {
                DismissHint();
                _hintOwner = control;
                ShowHint(control);
            }
        };
        control.LostFocus += (_, _) => DismissHint(control);
    }

    /// <summary>Cancel pending work before a click, a capture, host teardown or another control taking ownership.</summary>
    /// <param name="owner">Control allowed to dismiss its own hint, or null to dismiss any hint</param>
    private void DismissHint(Control? owner = null)
    {
        if (owner is not null && owner != _hintOwner)
        {
            return;
        }
        _hintTimer?.Dispose();
        _hintTimer = null;
        _hintOwner = null;
        if (HintCard.IsVisible)
        {
            HintCard.IsVisible = false;
            HintCard.Classes.Set("showing", false);
            GesturePreview.Finish();
        }
    }

    /// <summary>Present one non-interactive example without changing the toolbar layout or the active tool.</summary>
    /// <param name="control">Visible control whose accessible description and tool example supply the hint</param>
    private void ShowHint(Control control)
    {
        if (_finished || _gesturePointer is not null || !control.IsEffectivelyVisible || !control.IsEffectivelyEnabled ||
            RecordingOptions.Flyout?.IsOpen == true || ExportOptions.Flyout?.IsOpen == true ||
            control.TranslatePoint(default, Surface) is not { } origin)
        {
            return;
        }

        var tool = control is RadioButton radio && _tools.TryGetValue(radio, out var item)
            ? item.Tool : (ScreenshotTool?)null;
        var shortcut = AutomationProperties.GetAcceleratorKey(control);
        var title = control == RecordButton ? RecordLabel.Text : AutomationProperties.GetName(control);
        ToolCaption.Text = string.IsNullOrEmpty(shortcut) ? title : $"{title}   {shortcut}";
        ToolTipLine.Text = control == RecordButton ? AutomationProperties.GetName(control) : AutomationProperties.GetHelpText(control);
        ToolTipLine.IsVisible = !string.IsNullOrWhiteSpace(ToolTipLine.Text);
        var anchor = new Rect(origin, control.Bounds.Size);
        var bounds = Toolbar.IsVisualAncestorOf(control) ? Toolbar.Bounds : anchor;
        var preview = tool.HasValue && tool != ScreenshotTool.EditObjects && !(tool == ScreenshotTool.Select && IsCroppedFrame);
        if (!PlaceHint(bounds, anchor, preview))
        {
            DismissHint();
            return;
        }
        LoupeFrame.IsVisible = false;
        HintCard.Classes.Set("showing", true);
        if (tool is { } gesture && DemoFrame.IsVisible)
        {
            GesturePreview.Present(gesture, gesture == ScreenshotTool.Marker ? _markerColor : _strokeColor,
                !Classes.Contains("reduced"));
        }
    }

    /// <summary>Prefer a free side of the toolbar. On smaller screens keep the text outside the row of buttons.</summary>
    /// <param name="bounds">Bounds the hint must avoid, normally the toolbar bounds</param>
    /// <param name="anchor">Bounds of the control that opened the hint</param>
    /// <param name="preview">Whether a tool example can be included if there is enough space</param>
    /// <returns>True when the hint fits in the viewport without overlapping the protected bounds</returns>
    private bool PlaceHint(Rect bounds, Rect anchor, bool preview)
    {
        const double gap = 20;
        const double inset = 8;
        var viewport = ViewportSize;
        var above = bounds.Top - SafeTopInset;
        var below = viewport.Height - bounds.Bottom;
        var room = Math.Max(bounds.Left, viewport.Width - bounds.Right) - gap - inset;
        var beside = room >= 180;
        HintCard.MaxWidth = Math.Min(beside ? Math.Min(room, 226) : 292, Math.Max(1, viewport.Width - inset * 2));
        HintCard.Width = ToolTipLine.IsVisible ? HintCard.MaxWidth : double.NaN;
        DemoFrame.IsVisible = preview && (beside || Math.Max(above, below) > 225);
        HintCard.IsVisible = true;
        HintCard.Measure(Size.Infinity);
        var (width, height) = HintCard.DesiredSize;
        var x = bounds.Right + gap;
        var y = anchor.Center.Y - height / 2;
        var left = bounds.Left - gap - width;
        if (left >= inset && (anchor.Center.X < bounds.Center.X || x + width > viewport.Width - inset))
        {
            x = left;
        }
        else if (x + width > viewport.Width - inset)
        {
            x = anchor.Center.X < bounds.Center.X ? anchor.Right + gap : anchor.Left - gap - width;
            y = above > below ? bounds.Top - gap - height : bounds.Bottom + gap;
        }
        x = Math.Clamp(x, inset, Math.Max(inset, viewport.Width - inset - width));
        var top = SafeTopInset + inset;
        y = Math.Clamp(y, top, Math.Max(top, viewport.Height - inset - height));
        if (new Rect(
            x: x,
            y: y,
            width: width,
            height: height).Intersects(bounds) || height > viewport.Height - top - inset)
        {
            return false;
        }
        Canvas.SetLeft(HintCard, x);
        Canvas.SetTop(HintCard, y);
        return true;
    }

    /// <summary>Describe the next gesture, including the actual number or a locked frame selection.</summary>
    /// <param name="tool">Tool whose next action is described</param>
    /// <returns>Localized guidance for the tool, or an empty string when no guidance applies</returns>
    private string ToolHelp(ScreenshotTool tool) => tool switch
    {
        ScreenshotTool.Select => _l10n[!IsCroppedFrame ? "shot.tip.crop" :
            ReferenceEquals(_displayedCrop, _burstArea) ? "shot.burst.lock" : "shot.retry.crop"],
        ScreenshotTool.EditObjects => _l10n["shot.editor.mark.select"],
        ScreenshotTool.Rectangle => _l10n["shot.tip.box"],
        ScreenshotTool.Ellipse => _l10n["shot.tip.oval"],
        ScreenshotTool.Marker => _l10n["shot.tip.marker"],
        ScreenshotTool.Redact => _l10n["shot.tip.cover"],
        ScreenshotTool.Number => string.Format(_l10n["shot.tip.count"], NextMarkNumber()),
        ScreenshotTool.Arrow => _l10n["shot.tip.arrow"],
        _ => _l10n["shot.tip.draw"]
    };
}
