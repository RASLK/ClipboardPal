using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClipboardPal.Platform;

namespace ClipboardPal;

public partial class ScreenshotOverlayWindow
{
    private enum CaptureGoal { Screenshot, Markup, Text, Recording }

    private CaptureGoal _goal;
    private ScreenshotTool _markupTool = ScreenshotTool.Select;
    private bool _restoringMarkupTool;

    /// <summary>Names the four routes while preserving one crop, timing choice and set of marks.</summary>
    private void ConfigureEditorGoals()
    {
        ConfigureGoal(ScreenshotGoal, ScreenshotGoalTitle, ScreenshotGoalDetail, "still", 1);
        ConfigureGoal(MarkupGoal, MarkupGoalTitle, MarkupGoalDetail, "markup", 2);
        ConfigureGoal(TextGoal, TextGoalTitle, TextGoalDetail, "text", 3);
        ConfigureGoal(RecordingGoal, RecordingGoalTitle, RecordingGoalDetail, "record", 4);
        SetCommandLabel(DeleteMarkButton, "shot.editor.delete", "Delete");
        AutomationProperties.SetHelpText(DeleteMarkButton, _l10n["shot.editor.delete.help"]);
        ReviewTextLabel.Text = _l10n["shot.editor.text.review"];
        ReviewRegionsLabel.Text = _l10n["shot.editor.text.regions"];
        GoalShortcut.Text = "Alt+1–4";
        UpdateEditorGoal();
    }

    /// <summary>Advertises a destination in the toolbar and supplies its full explanation to delayed help.</summary>
    private void ConfigureGoal(Button button, TextBlock title, TextBlock detail, string key, int index)
    {
        var root = $"shot.editor.{key}";
        title.Text = _l10n[$"{root}.title"];
        detail.Text = _l10n[$"{root}.detail"];
        SetCommandLabel(button, $"{root}.title", $"Alt+{index}");
        AutomationProperties.SetHelpText(button, _l10n[$"{root}.help"]);
    }

    /// <summary>Changes context without publishing a capture or restarting the frame acquisition.</summary>
    private void Goal_Click(object? sender, RoutedEventArgs e)
    {
        var goal = sender == MarkupGoal ? CaptureGoal.Markup : sender == TextGoal ? CaptureGoal.Text :
            sender == RecordingGoal ? CaptureGoal.Recording : CaptureGoal.Screenshot;
        ChooseGoal(goal);
    }

    /// <summary>Routes intentional goal shortcuts before children consume them.</summary>
    private bool TryChooseGoal(Key key, KeyModifiers modifiers)
    {
        if (modifiers != KeyModifiers.Alt || _selection is not { Width: >= 4, Height: >= 4 })
        {
            return false;
        }
        CaptureGoal? goal = key switch
        {
            Key.D1 => CaptureGoal.Screenshot,
            Key.D2 => CaptureGoal.Markup,
            Key.D3 => CaptureGoal.Text,
            Key.D4 => CaptureGoal.Recording,
            _ => null
        };
        if (goal is not { } target)
        {
            return false;
        }
        ChooseGoal(target);
        Focus();
        return true;
    }

    /// <summary>Discards an uncommitted gesture and restores the last markup tool when returning.</summary>
    private void ChooseGoal(CaptureGoal goal)
    {
        if (_finished || _retryableSavePending || goal == _goal || _strip is not null)
        {
            return;
        }
        EndGesture(commit: false);
        DismissHint();
        RecordingOptions.Flyout?.Hide();
        ExportOptions.Flyout?.Hide();
        PrecisionButton.Flyout?.Hide();
        SelectMark(null);
        _goal = goal;
        _activeTool = goal == CaptureGoal.Markup ? _markupTool : ScreenshotTool.Select;
        if (goal == CaptureGoal.Markup)
        {
            _restoringMarkupTool = true;
            try
            {
                _tools.Single(entry => entry.Value.Tool == _activeTool).Key.IsChecked = true;
            }
            finally
            {
                _restoringMarkupTool = false;
            }
        }
        if (_activeTool != ScreenshotTool.Select)
        {
            ResetLoupe();
        }
        UpdateEditorGoal();
        UpdateLoupeHelp();
        UpdateToolControls();
        ApplyLayout();
        ShowToolbarIfSettled();
        if (_goal == CaptureGoal.Screenshot || _activeTool == ScreenshotTool.EditObjects)
        {
            Focus();
        }
    }

    /// <summary>Shows only the selected goal's actions. Screenshot and markup keep the same output controls.</summary>
    private void UpdateEditorGoal()
    {
        SetGoalState(ScreenshotGoal, _goal == CaptureGoal.Screenshot);
        SetGoalState(MarkupGoal, _goal == CaptureGoal.Markup);
        SetGoalState(TextGoal, _goal == CaptureGoal.Text);
        SetGoalState(RecordingGoal, _goal == CaptureGoal.Recording);
        MarkupTools.IsVisible = UndoButton.IsVisible = RedoButton.IsVisible = _goal == CaptureGoal.Markup;
        TextActions.IsVisible = _goal == CaptureGoal.Text;
        RecordActions.IsVisible = _goal == CaptureGoal.Recording;
        StillActions.IsVisible = _goal is CaptureGoal.Screenshot or CaptureGoal.Markup;
        UpdateGoalStatus();
    }

    /// <summary>Reports the active destination with its visual state and accessible item status.</summary>
    private void SetGoalState(Button button, bool active)
    {
        button.Classes.Set("active", active);
        AutomationProperties.SetItemStatus(button, active ? _l10n["shot.editor.active"] : string.Empty);
    }

    /// <summary>Shows how to act on the current tool or recover from a declined file export.</summary>
    private void UpdateGoalStatus()
    {
        var key = _goal switch
        {
            CaptureGoal.Markup when _activeTool == ScreenshotTool.EditObjects && _selectedMark is not null => "mark.selected",
            CaptureGoal.Markup when _activeTool == ScreenshotTool.EditObjects => "mark.select",
            CaptureGoal.Markup => "markup.status",
            CaptureGoal.Text => "text.status",
            CaptureGoal.Recording => "record.status",
            _ => "still.status"
        };
        var status = _l10n[$"shot.editor.{key}"];
        if (_goal == CaptureGoal.Recording && RecordingKeyboardHelp() is { } keyboardHelp)
        {
            status = keyboardHelp;
        }
        GoalStatus.IsVisible = _goal != CaptureGoal.Markup;
        GoalStatus.Text = MarkupHint.Text = status;
    }

    /// <summary>Preserves accessible labels on short or narrow displays while making descriptions available on demand.</summary>
    private void ArrangeEditorGoals()
    {
        var details = Toolbar.Width >= 680 && ViewportSize.Height >= 540;
        foreach (var detail in new[] { ScreenshotGoalDetail, MarkupGoalDetail, TextGoalDetail, RecordingGoalDetail })
        {
            detail.IsVisible = details;
        }
        GoalShortcut.IsVisible = Toolbar.Width >= 520;
        CopyTextLabel.Text = _l10n[Toolbar.Width < 340 ? "shot.editor.text.copy" : "shot.text"];
        var narrowOutput = Toolbar.Width < 360;
        StillFormatChevron.IsVisible = !narrowOutput;
        StillActions.ColumnDefinitions[0].Width = new GridLength(narrowOutput ? 1.4 : 1, GridUnitType.Star);
        if (_goal == CaptureGoal.Recording)
        {
            UpdateGoalStatus();
        }
    }
}
