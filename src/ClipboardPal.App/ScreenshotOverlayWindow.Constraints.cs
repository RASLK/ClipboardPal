using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using ClipboardPal.Platform;

namespace ClipboardPal;

internal partial class ScreenshotOverlayWindow
{
    private static readonly (string Label, PixelSize Ratio)[] SelectionRatios =
    [
        ("1:1", new PixelSize(1, 1)), ("4:3", new PixelSize(4, 3)),
        ("3:2", new PixelSize(3, 2)), ("16:9", new PixelSize(16, 9)), ("9:16", new PixelSize(9, 16))
    ];
    private static int FixedModeIndex => SelectionRatios.Length + 1;
    private SelectionConstraint? _selectionConstraint;
    private (string Width, string Height) _constraintDraftDefaults;

    /// <summary>Identifies the grid and the geometry mode to apply to subsequent selection gestures.</summary>
    private sealed record SelectionConstraint(CaptureRegionGrid Grid, string UnitKey, int Mode, PixelSize Size)
    {
        internal bool IsFixed => Mode == FixedModeIndex;
        internal PixelSize? Ratio => IsFixed ? null : Size;
    }

    /// <summary>Localizes the optional modes without adding another toolbar or guide command.</summary>
    private void ConfigureConstraints()
    {
        ConstraintMode.Items.Add(_l10n["shot.selection.constraint.free"]);
        foreach (var (label, _) in SelectionRatios)
        {
            ConstraintMode.Items.Add(label);
        }
        ConstraintMode.Items.Add(_l10n["shot.selection.constraint.fixed"]);
        ConstraintModeLabel.Text = _l10n["shot.selection.constraint.mode"];
        ConstraintApply.Content = _l10n["shot.selection.constraint.apply"];
        ConstraintWidthLabel.Text = _l10n["shot.selection.constraint.width"];
        ConstraintHeightLabel.Text = _l10n["shot.selection.constraint.height"];
        AutomationProperties.SetName(ConstraintMode, ConstraintModeLabel.Text);
        AutomationProperties.SetName(ConstraintWidth, ConstraintWidthLabel.Text);
        AutomationProperties.SetName(ConstraintHeight, ConstraintHeightLabel.Text);
        ConstraintMode.SelectedIndex = 0;
        ConstraintMode.SelectionChanged += (_, _) =>
        {
            ConstraintDimensions.IsVisible = ConstraintMode.SelectedIndex == FixedModeIndex;
            ConstraintError.IsVisible = false;
        };
    }

    /// <summary>Starts an editable draft from the current crop and its actual capture units each time.</summary>
    private void PrecisionMenu_Opening(object? sender, EventArgs e)
    {
        CaptureMenu_Opening(sender, e);
        if (SafeTopInset <= 0 && sender is Flyout menu)
        {
            menu.Placement = Canvas.GetTop(Toolbar) < _selection.Top ? PlacementMode.Top : PlacementMode.Bottom;
        }
        ConstraintMode.SelectedIndex = _selectionConstraint?.Mode ?? 0;
        ConstraintDimensions.IsVisible = ConstraintMode.SelectedIndex == FixedModeIndex;
        ConstraintError.IsVisible = false;
        var pendingSource = _frameChange.IsCompleted && CurrentCaptureDisplay() is not null ? GetConstraintGrid() : null;
        ConstraintMode.IsEnabled = ConstraintApply.IsEnabled = pendingSource is not null;
        if (pendingSource is { } source)
        {
            UpdateConstraintDraftSize(source.Grid, reset: true);
            ConstraintUnits.Text = _l10n[source.UnitKey];
        }
        else
        {
            ShowConstraintError("shot.selection.constraint.unavailable");
        }
    }

    /// <summary>Keeps untouched dimensions in sync with the current crop and preserves each edited value.</summary>
    private void UpdateConstraintDraftSize(CaptureRegionGrid grid, bool reset = false)
    {
        var size = grid.Measure(_selection);
        var width = size.Width.ToString(CultureInfo.InvariantCulture);
        var height = size.Height.ToString(CultureInfo.InvariantCulture);
        if (reset || ConstraintWidth.Text == _constraintDraftDefaults.Width)
        {
            ConstraintWidth.Text = width;
            _constraintDraftDefaults.Width = width;
        }
        if (reset || ConstraintHeight.Text == _constraintDraftDefaults.Height)
        {
            ConstraintHeight.Text = height;
            _constraintDraftDefaults.Height = height;
        }
    }

    /// <summary>Applies only an explicit valid draft and keeps the existing selection on invalid input.</summary>
    private void ConstraintApply_Click(object? sender, RoutedEventArgs e)
    {
        var mode = ConstraintMode.SelectedIndex;
        if (_finished || _gesturePointer is not null || _activeTool != ScreenshotTool.Select || _selection.Width < 4 ||
            _selection.Height < 4 || mode < 0 || mode > FixedModeIndex)
        {
            return;
        }

        if (mode == 0)
        {
            SetConstraint(null);
            CompleteConstraintChange();
            return;
        }
        if (!_frameChange.IsCompleted || GetConstraintGrid() is not { } source || CurrentCaptureDisplay() is null)
        {
            ShowConstraintError("shot.selection.constraint.unavailable");
            return;
        }

        var grid = source.Grid;
        if (mode == FixedModeIndex)
        {
            if (!int.TryParse(ConstraintWidth.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var width) ||
                !int.TryParse(ConstraintHeight.Text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var height) ||
                !grid.Fits(new PixelSize(width, height)))
            {
                var min = grid.Minimum;
                var max = grid.Extent;
                ShowConstraintError("shot.selection.constraint.range", min.Width, min.Height,
                    max.Width, max.Height, _l10n[source.UnitKey]);
                return;
            }

            var size = new PixelSize(width, height);
            _selection = grid.Place(_selection.TopLeft, size);
            SetConstraint(new SelectionConstraint(grid, source.UnitKey, mode, size));
        }
        else
        {
            var ratio = SelectionRatios[mode - 1].Ratio;
            if (grid.Fit(_selection, ratio) is not { } fitted)
            {
                ShowConstraintError("shot.selection.constraint.ratioUnavailable");
                return;
            }
            _selection = fitted;
            SetConstraint(new SelectionConstraint(grid, source.UnitKey, mode, ratio));
        }

        CompleteConstraintChange();
    }

    /// <summary>Clears any old regional samples, places controls around the new crop and restores workspace focus.</summary>
    private void CompleteConstraintChange()
    {
        if (_burstFrames.Count > 0 && _selection != _burstSelection)
        {
            ClearBurst();
        }
        PrecisionButton.Flyout?.Hide();
        ApplyLayout();
        ShowToolbarIfSettled();
        Focus();
    }

    /// <summary>Uses the capture backend's actual coordinate grid and labels it independently of the editor scale.</summary>
    private (CaptureRegionGrid Grid, string UnitKey)? GetConstraintGrid()
    {
        if (IsCroppedFrame || _frameError || _initialCaptureDisplay is null)
        {
            return null;
        }

        var viewport = ViewportSize;
        string unit;
        if (_frozen is { } png)
        {
            if (PlatformScreenCaptureService.ReadPngSize(png) is not { Width: > 0, Height: > 0 })
            {
                return null;
            }
            unit = "shot.selection.constraint.px";
        }
        else
        {
            unit = _desktopWindow is null ? "shot.selection.constraint.pt" : "shot.selection.constraint.screenPx";
        }

        var scale = SelectionScaling(viewport);
        return double.IsFinite(scale.X) && double.IsFinite(scale.Y) && scale.X > 0 && scale.Y > 0
            ? (new CaptureRegionGrid(viewport, scale), unit) : null;
    }

    /// <summary>Does not carry a lock between capture units or keep its rectangle after the viewport changes.</summary>
    private void CheckConstraintGrid()
    {
        if (_selectionConstraint is not { } current)
        {
            return;
        }

        if (current.Grid.Viewport != ViewportSize)
        {
            _selection = default;
        }
        if (GetConstraintGrid() is not { } source || source.Grid != current.Grid || source.UnitKey != current.UnitKey)
        {
            SetConstraint(null);
        }
    }

    /// <summary>Shows an active menu state and enables resize controls only when the size is adjustable.</summary>
    private void SetConstraint(SelectionConstraint? constraint)
    {
        _selectionConstraint = constraint;
        PrecisionButton.Classes.Set("active", constraint is not null);
        PreciseResize.IsEnabled = constraint?.IsFixed != true;
        var hint = constraint switch
        {
            null => _l10n["shot.selection.precision.hint"],
            { IsFixed: true } => string.Format(_l10n["shot.selection.constraint.fixedHint"],
                constraint.Size.Width, constraint.Size.Height, _l10n[constraint.UnitKey]),
            _ => string.Format(_l10n["shot.selection.constraint.ratioHint"], SelectionRatios[constraint.Mode - 1].Label)
        };
        AutomationProperties.SetHelpText(PrecisionButton, hint);
    }

    /// <summary>Keeps validation visible in the menu without moving or replacing any crop.</summary>
    private void ShowConstraintError(string key, params object[] arguments)
    {
        ConstraintError.Text = string.Format(_l10n[key], arguments);
        ConstraintError.IsVisible = true;
    }

    /// <summary>Uses the same grid for a new selection, a move or a drag on a resize handle.</summary>
    private Rect? ConstrainGesture(SelectionConstraint constraint, Point current, Point raw)
    {
        var grid = constraint.Grid;
        if (_grip == Grip.Move)
        {
            return grid.Place(_selectionAtDragStart.TopLeft + (current - _dragOrigin), grid.Measure(_selectionAtDragStart));
        }
        if (constraint.IsFixed)
        {
            return grid.Place(current, constraint.Size);
        }

        if (_grip == Grip.NewSelection)
        {
            return grid.DrawRatio(Clamp(_dragOrigin), current, constraint.Size);
        }

        var horizontal = _grip is Grip.TopLeft or Grip.Left or Grip.BottomLeft ? -1
            : _grip is Grip.TopRight or Grip.Right or Grip.BottomRight ? 1 : 0;
        var vertical = _grip is Grip.TopLeft or Grip.Top or Grip.TopRight ? -1
            : _grip is Grip.BottomLeft or Grip.Bottom or Grip.BottomRight ? 1 : 0;
        return grid.ResizeRatio(_selectionAtDragStart, raw - _dragOrigin, horizontal, vertical, constraint.Size);
    }
}
