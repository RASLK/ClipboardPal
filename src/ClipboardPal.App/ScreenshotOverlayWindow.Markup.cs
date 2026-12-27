using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClipboardPal.Platform;

namespace ClipboardPal;

internal partial class ScreenshotOverlayWindow
{
    // Missing offsets mean the mark is absent. Its index preserves stacking across undo and redo.
    /// <summary>
    /// Stores one annotation addition, removal or move for undo and redo
    /// </summary>
    /// <param name="Mark">Affected annotation instance retained for replay</param>
    /// <param name="Index">Position in the annotation layer used to restore drawing order</param>
    /// <param name="Before">Previous translation, or null if the annotation was absent</param>
    /// <param name="After">Resulting translation, or null if the annotation was removed</param>
    private readonly record struct MarkChange(ScreenshotAnnotation Mark, int Index, Vector? Before, Vector? After);

    private readonly Stack<MarkChange> _undo = new();
    private readonly Stack<MarkChange> _redo = new();
    private ScreenshotAnnotation? _selectedMark;
    private ScreenshotAnnotation? _movingMark;
    private Vector _markDragOffset;

    /// <summary>Finds the topmost visible annotation at a point in the crop.</summary>
    /// <param name="point">Pointer position in the editor surface</param>
    /// <returns>The frontmost annotation whose visible geometry hits the point, or null if there is no hit inside the crop</returns>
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
    /// <param name="mark">Annotation to select, or null to clear selection</param>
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
    /// <param name="point">Pointer position on the surface at the start of the gesture</param>
    private void BeginMarkMove(Point point)
    {
        _movingMark = HitMark(point);
        SelectMark(_movingMark);
        _markDragOffset = _movingMark?.Offset ?? default;
        _dragOrigin = point;
    }

    /// <summary>Moves the mark inside the same crop, using the original geometry on every pointer event.</summary>
    /// <param name="mark">Annotation being moved</param>
    /// <param name="original">Translation at the start of the move</param>
    /// <param name="requested">Desired translation from the original annotation geometry</param>
    private void MoveMark(ScreenshotAnnotation mark, Vector original, Vector requested)
    {
        mark.SetOffset(mark.ConstrainOffset(original, requested, _selection.Intersect(new Rect(ViewportSize))));
        UpdateMarkOutline();
    }

    /// <summary>Applies just one undo operation for the entire drag, or restores the previous position.</summary>
    /// <param name="commit">Whether to keep the endpoint and record a change instead of restoring the original translation</param>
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
            RememberChange(new MarkChange(
                Mark: mark,
                Index: AnnotationLayer.Children.IndexOf(mark),
                Before: _markDragOffset,
                After: mark.Offset));
        }
    }

    /// <summary>Handles object selection, one-pixel nudges and deletion when the markup surface has focus.</summary>
    /// <param name="key">Key pressed while editing annotations</param>
    /// <param name="modifiers">Active keyboard modifiers</param>
    /// <returns>True when the key is handled by the object editor, even if a nudge is blocked at the crop edge</returns>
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
            RememberChange(new MarkChange(
                Mark: selected,
                Index: AnnotationLayer.Children.IndexOf(selected),
                Before: original,
                After: selected.Offset));
        }
        return true;
    }

    /// <summary>Deletes an existing mark from the toolbar without leaving object selection mode.</summary>
    /// <param name="sender">Delete annotation button that raised the event</param>
    /// <param name="e">Routed click event</param>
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
        RememberChange(new MarkChange(
            Mark: mark,
            Index: index,
            Before: mark.Offset,
            After: null));
    }

    /// <summary>Updates the history after a committed action and releases the abandoned redo branch.</summary>
    /// <param name="change">Committed change to push onto the undo stack</param>
    private void RememberChange(MarkChange change)
    {
        _undo.Push(change);
        _redo.Clear();
        UpdateHistoryButtons();
    }

    /// <summary>Sends the toolbar command through the same undo operation as the keyboard shortcut.</summary>
    /// <param name="sender">Undo button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private void Undo_Click(object? sender, RoutedEventArgs e) => UndoAnnotation();

    /// <summary>Replays the last undone annotation change from the toolbar.</summary>
    /// <param name="sender">Redo button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private void Redo_Click(object? sender, RoutedEventArgs e) => RedoAnnotation();

    /// <summary>Moves one annotation change back while preserving its drawing order.</summary>
    private void UndoAnnotation() => ApplyHistory(_undo, _redo, undo: true);

    /// <summary>Reapplies an addition, movement or deletion from the editor's undo history.</summary>
    private void RedoAnnotation() => ApplyHistory(_redo, _undo, undo: false);

    /// <summary>Restores the mark's presence and position without rasterizing the current crop again.</summary>
    /// <param name="source">History stack supplying the change to apply</param>
    /// <param name="destination">History stack receiving the change after replay</param>
    /// <param name="undo">Whether to restore the previous state instead of the resulting state</param>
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
    /// <returns>One more than the highest surviving badge number, or one if there are no numbered badges</returns>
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
