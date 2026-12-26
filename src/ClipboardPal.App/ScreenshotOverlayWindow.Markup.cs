using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClipboardPal.Platform;

namespace ClipboardPal;

public partial class ScreenshotOverlayWindow
{
    // Missing offsets mean the mark is absent. Its index preserves stacking across undo and redo.
    private readonly record struct MarkChange(ScreenshotAnnotation Mark, int Index, Vector? Before, Vector? After);

    private readonly Stack<MarkChange> _undo = new();
    private readonly Stack<MarkChange> _redo = new();
    private ScreenshotAnnotation? _selectedMark;
    private ScreenshotAnnotation? _movingMark;
    private Vector _markDragOffset;

    /// <summary>Finds the topmost visible annotation at a point in the crop.</summary>
    private ScreenshotAnnotation? HitMark(Point point)
    {
        if (!_selection.Contains(point))
        {
            return null;
        }
        for (var index = AnnotationLayer.Children.Count - 1; index >= 0; index--)
        {
            if (AnnotationLayer.Children[index] is ScreenshotAnnotation mark && mark.HitMark(point, 5))
            {
                return mark;
            }
        }
        return null;
    }

    /// <summary>Updates the selection outline in the overlay, outside the layer used by capture and OCR.</summary>
    private void SelectMark(ScreenshotAnnotation? mark)
    {
        _selectedMark = mark;
        DeleteMarkButton.IsVisible = _activeTool == ScreenshotTool.EditObjects;
        DeleteMarkButton.IsEnabled = mark is not null;
        UpdateMarkOutline();
        UpdateGoalStatus();
    }

    /// <summary>Positions the object outline within the visible crop.</summary>
    private void UpdateMarkOutline()
    {
        var bounds = _selectedMark?.MarkBounds.Inflate(3).Intersect(_selection).Intersect(new Rect(ViewportSize)) ?? default;
        SelectedMarkOutline.IsVisible = _activeTool == ScreenshotTool.EditObjects && bounds is { Width: > 0, Height: > 0 };
        if (SelectedMarkOutline.IsVisible)
        {
            Canvas.SetLeft(SelectedMarkOutline, bounds.Left);
            Canvas.SetTop(SelectedMarkOutline, bounds.Top);
            SelectedMarkOutline.Width = bounds.Width;
            SelectedMarkOutline.Height = bounds.Height;
        }
    }

    /// <summary>Selects a mark under the pointer and holds its original position for undo or cancellation.</summary>
    private void BeginMarkMove(Point point)
    {
        _movingMark = HitMark(point);
        SelectMark(_movingMark);
        _markDragOffset = _movingMark?.Offset ?? default;
        _dragOrigin = point;
    }

    /// <summary>Moves the mark inside the same crop, using the original geometry on every pointer event.</summary>
    private void MoveMark(ScreenshotAnnotation mark, Vector original, Vector requested)
    {
        mark.SetOffset(mark.ConstrainOffset(original, requested, _selection.Intersect(new Rect(ViewportSize))));
        UpdateMarkOutline();
    }

    /// <summary>Applies just one undo operation for the entire drag, or restores the previous position.</summary>
    private void EndMarkMove(bool commit)
    {
        if (_movingMark is not { } mark)
        {
            return;
        }
        _movingMark = null;
        if (!commit)
        {
            mark.SetOffset(_markDragOffset);
            UpdateMarkOutline();
        }
        else if (mark.Offset != _markDragOffset)
        {
            RememberChange(new MarkChange(mark, AnnotationLayer.Children.IndexOf(mark), _markDragOffset, mark.Offset));
        }
    }

    /// <summary>Handles object selection, one-pixel nudges and deletion when the markup surface has focus.</summary>
    private bool TryEditMark(Key key, KeyModifiers modifiers)
    {
        if (_activeTool != ScreenshotTool.EditObjects || _gesturePointer is not null ||
            _finished || _retryableSavePending || modifiers != KeyModifiers.None)
        {
            return false;
        }
        if (key == Key.Space)
        {
            var marks = AnnotationLayer.Children.OfType<ScreenshotAnnotation>()
                .Where(mark => mark.MarkBounds.Intersects(_selection)).ToArray();
            if (marks.Length > 0)
            {
                var index = Array.IndexOf(marks, _selectedMark!);
                SelectMark(marks[(index + 1) % marks.Length]);
            }
            return true;
        }
        if (_selectedMark is not { } selected)
        {
            return false;
        }
        if (key == Key.Delete || OperatingSystem.IsMacOS() && key == Key.Back)
        {
            DeleteSelectedMark();
            return true;
        }
        var scale = SelectionScaling(ViewportSize);
        var delta = key switch
        {
            Key.Left => new Vector(-1 / scale.X, 0),
            Key.Right => new Vector(1 / scale.X, 0),
            Key.Up => new Vector(0, -1 / scale.Y),
            Key.Down => new Vector(0, 1 / scale.Y),
            _ => default
        };
        if (delta == default)
        {
            return false;
        }
        var original = selected.Offset;
        MoveMark(selected, original, original + delta);
        if (selected.Offset != original)
        {
            RememberChange(new MarkChange(selected, AnnotationLayer.Children.IndexOf(selected), original, selected.Offset));
        }
        return true;
    }

    /// <summary>Deletes an existing mark from the toolbar without leaving object selection mode.</summary>
    private void DeleteMark_Click(object? sender, RoutedEventArgs e)
    {
        DeleteSelectedMark();
        Focus();
    }

    /// <summary>Records a reversible removal at the original stack position.</summary>
    private void DeleteSelectedMark()
    {
        if (_selectedMark is not { } mark || _finished || _retryableSavePending || _gesturePointer is not null)
        {
            return;
        }
        var index = AnnotationLayer.Children.IndexOf(mark);
        AnnotationLayer.Children.RemoveAt(index);
        SelectMark(null);
        RememberChange(new MarkChange(mark, index, mark.Offset, null));
    }

    /// <summary>Updates the history after a committed action and releases the abandoned redo branch.</summary>
    private void RememberChange(MarkChange change)
    {
        _undo.Push(change);
        _redo.Clear();
        UpdateHistoryButtons();
    }

    /// <summary>Sends the toolbar command through the same undo operation as the keyboard shortcut.</summary>
    private void Undo_Click(object? sender, RoutedEventArgs e) => UndoAnnotation();

    /// <summary>Replays the last undone annotation change from the toolbar.</summary>
    private void Redo_Click(object? sender, RoutedEventArgs e) => RedoAnnotation();

    /// <summary>Moves one annotation change back while preserving its drawing order.</summary>
    private void UndoAnnotation() => ApplyHistory(_undo, _redo, undo: true);

    /// <summary>Reapplies an addition, movement or deletion from the editor's undo history.</summary>
    private void RedoAnnotation() => ApplyHistory(_redo, _undo, undo: false);

    /// <summary>Restores the mark's presence and position without rasterizing the current crop again.</summary>
    private void ApplyHistory(Stack<MarkChange> source, Stack<MarkChange> destination, bool undo)
    {
        if (_finished || _retryableSavePending || _gesturePointer is not null || !source.TryPop(out var change))
        {
            return;
        }
        if ((undo ? change.Before : change.After) is { } offset)
        {
            change.Mark.SetOffset(offset);
            if (!AnnotationLayer.Children.Contains(change.Mark))
            {
                AnnotationLayer.Children.Insert(change.Index, change.Mark);
                if (change.Mark.Classes.Contains(LoupeRedactionClass))
                {
                    ResetLoupe();
                }
            }
            UpdateMarkOutline();
        }
        else
        {
            AnnotationLayer.Children.Remove(change.Mark);
            if (_selectedMark == change.Mark)
            {
                SelectMark(null);
            }
        }
        destination.Push(change);
        UpdateHistoryButtons();
    }

    /// <summary>Allocates the next label without duplicating surviving badges after a deletion.</summary>
    private int NextMarkNumber() => AnnotationLayer.Children.OfType<ScreenshotAnnotation>()
        .Select(mark => mark.Number.GetValueOrDefault()).DefaultIfEmpty().Max() + 1;

    /// <summary>Enables the history actions and refreshes hints affected by the remaining annotations.</summary>
    private void UpdateHistoryButtons()
    {
        UndoButton.IsEnabled = _undo.Count > 0;
        RedoButton.IsEnabled = _redo.Count > 0;
        if (AnnotationLayer.Children.Count == 0)
        {
            ClippedMarksNotice.IsVisible = false;
        }
        AutomationProperties.SetHelpText(NumberButton, ToolHelp(ScreenshotTool.Number));
        UpdateLoupeHelp();
    }
}
