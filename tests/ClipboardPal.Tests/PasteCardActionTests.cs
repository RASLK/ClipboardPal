using ClipboardPal.Core.Models;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class PasteCardActionTests
{
    /// <summary>
    /// Checks that a plain-text double click can replace only an armed pending paste for the same card
    /// </summary>
    [Fact]
    public void PlainTextDoubleClickReplacesFirstPasteInsteadOfAddingASecond()
    {
        var clip = new ClipItem();
        Assert.Equal((ClipAction.Paste, true), PasteCardAction.Resolve(
            clip, clip, null, 1, true, ClipAction.PasteAsPlainText, false));

        Assert.Equal((ClipAction.PasteAsPlainText, false), PasteCardAction.Resolve(
            clip, clip, clip, 2, true, ClipAction.PasteAsPlainText, true));

        Assert.Null(PasteCardAction.Resolve(clip, clip, clip, 2, true, ClipAction.PasteAsPlainText, false).Action);
        Assert.Null(PasteCardAction.Resolve(clip, clip, clip, 3, true, ClipAction.PasteAsPlainText, false).Action);
    }

    /// <summary>
    /// Simulates a recycled card container and checks that release cannot paste the new clip
    /// </summary>
    [Fact]
    public void ACardWhoseItemChangedBetweenPressAndReleaseCannotPaste()
    {
        var pressed = new ClipItem();
        var recycled = new ClipItem();
        Assert.Null(PasteCardAction.Resolve(pressed, recycled, null, 1, true, ClipAction.Paste, false).Action);
    }

    /// <summary>
    /// Keeps single-click paste immediate while allowing only configured copy actions on the second click
    /// </summary>
    /// <param name="setting">Double-click action selected in settings</param>
    /// <param name="secondAction">Expected action on the second click</param>
    [Theory]
    [InlineData(ClipAction.Paste, null)]
    [InlineData(ClipAction.Copy, ClipAction.Copy)]
    [InlineData(ClipAction.CopyAsPlainText, ClipAction.CopyAsPlainText)]
    public void OrdinarySingleClickStaysImmediateAndSecondClickCanOnlyCopy(
        ClipAction setting, ClipAction? secondAction)
    {
        var clip = new ClipItem();
        Assert.Equal((ClipAction.Paste, false), PasteCardAction.Resolve(
            clip, clip, null, 1, true, setting, false));
        Assert.Equal(secondAction, PasteCardAction.Resolve(
            clip, clip, clip, 2, true, setting, false).Action);
    }

    /// <summary>
    /// Simulates queue advancement between clicks and checks that the second click cannot paste the adjacent card
    /// </summary>
    [Fact]
    public void ASecondPhysicalClickCannotPasteAnAdjacentQueueCardInTheFirstCardsPlace()
    {
        var first = new ClipItem();
        var next = new ClipItem();
        Assert.Null(PasteCardAction.Resolve(next, next, first, 2, true, ClipAction.PasteAsPlainText, false).Action);
    }
}
