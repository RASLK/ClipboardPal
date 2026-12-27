using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace ClipboardPal;

internal partial class ScreenshotOverlayWindow
{
    private bool _draggingToolbar;

    /// <summary>Allows the image shortcut only when the editor owns input for a committed selection.</summary>
    /// <param name="source">The routed key event source, which can belong to a text editor</param>
    /// <returns>True when the shortcut can use the current selection</returns>
    private bool CanCopySelection(object? source) =>
        Toolbar.IsVisible && Outputs.IsEnabled && !_finished && !_retryableSavePending && _gesturePointer is null && !_draggingToolbar && !_frameError &&
        _strip is null && !IsTakingBurst && _selection is { Width: >= 4, Height: >= 4 } &&
        PrecisionButton.Flyout?.IsOpen != true && RecordingOptions.Flyout?.IsOpen != true &&
        ExportOptions.Flyout?.IsOpen != true &&
        !(source is Visual visual && visual.GetSelfAndVisualAncestors().Any(control => control is TextBox or SelectableTextBlock));
}
