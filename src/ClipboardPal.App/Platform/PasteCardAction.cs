using ClipboardPal.Core.Models;

namespace ClipboardPal.Platform;

internal static class PasteCardAction
{
    /// <summary>
    /// Resolves a card click and identifies when ordinary paste must wait for a possible plain-text double-click
    /// </summary>
    /// <param name="pressed">The card at pointer press</param>
    /// <param name="released">The card at pointer release</param>
    /// <param name="previous">The card from the preceding click</param>
    /// <param name="clickCount">The reported click count</param>
    /// <param name="doubleClickEnabled">Whether double-click handling is active</param>
    /// <param name="doubleClickAction">The action configured for a second click</param>
    /// <param name="replacesDeferredPaste">Whether the second click can replace a pending ordinary paste</param>
    /// <returns>The action, if any, and whether to defer it for a second click</returns>
    public static (ClipAction? Action, bool WaitForDoubleClick) Resolve(
        ClipItem pressed,
        ClipItem released,
        ClipItem? previous,
        int clickCount,
        bool doubleClickEnabled,
        ClipAction doubleClickAction,
        bool replacesDeferredPaste)
    {
        if (!ReferenceEquals(pressed, released))
            return (null, false);

        if (clickCount == 1)
            return (ClipAction.Paste, doubleClickEnabled && doubleClickAction == ClipAction.PasteAsPlainText);

        if (clickCount != 2 || !doubleClickEnabled || !ReferenceEquals(released, previous))
            return (null, false);

        return doubleClickAction switch
        {
            ClipAction.Copy or ClipAction.CopyAsPlainText => (doubleClickAction, false),
            ClipAction.PasteAsPlainText when replacesDeferredPaste => (doubleClickAction, false),
            _ => (null, false)
        };
    }
}
