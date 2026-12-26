using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class X11FieldFocusTests
{
    private const nuint Root = 2;
    private const nuint Panel = 3;
    private const nuint Active = 10;
    private const nuint Child = 20;

    /// <summary>Accepts a top-level focus and nested fields while rejecting an unrelated active and focus pair.</summary>
    [Theory]
    [InlineData(10, true)]
    [InlineData(20, true)]
    [InlineData(21, true)]
    [InlineData(30, false)]
    [InlineData(31, false)]
    public void FocusMustBeInsideTheActiveWindow(int focus, bool expected)
    {
        var parents = new Dictionary<nuint, nuint>
        {
            [Active] = Root,
            [Child] = Active,
            [21] = Child,
            [30] = Root,
            [31] = 30
        };

        Assert.Equal(expected, X11Paste.FocusBelongsToWindow(Active, (nuint)focus, Panel, Root,
            window => parents.TryGetValue(window, out var parent) ? parent : null));
    }

    /// <summary>Rejects None, PointerRoot, the root and the panel as focus or destination without querying the tree.</summary>
    [Theory]
    [InlineData(0, 20)]
    [InlineData(1, 20)]
    [InlineData(2, 20)]
    [InlineData(3, 20)]
    [InlineData(10, 0)]
    [InlineData(10, 1)]
    [InlineData(10, 2)]
    [InlineData(10, 3)]
    public void IneligibleWindowsCannotBecomeATarget(int active, int focus)
    {
        Assert.False(X11Paste.FocusBelongsToWindow((nuint)active, (nuint)focus, Panel, Root,
            _ => throw new InvalidOperationException("The tree must not be queried for an ineligible window.")));
    }

    /// <summary>Fails closed when an ancestor query fails or the chain enters the panel.</summary>
    [Theory]
    [InlineData(10)]
    [InlineData(20)]
    public void UnprovenAncestryCannotVerifyFocus(int focus)
    {
        Assert.False(X11Paste.FocusBelongsToWindow(Active, (nuint)focus, Panel, Root,
            window => window == Child ? Active : null));
        Assert.False(X11Paste.FocusBelongsToWindow(Active, Child, Panel, Root,
            window => window == Child ? Panel : Active));
    }

    /// <summary>Detects a matching focus ID that was reparented to an unrelated window after capture.</summary>
    [Fact]
    public void UnchangedFocusIdRequiresFreshAncestry()
    {
        var parents = new Dictionary<nuint, nuint>
        {
            [Active] = Root,
            [Child] = Active,
            [30] = Root
        };

        Assert.True(X11Paste.FocusBelongsToWindow(Active, Child, Panel, Root, window => parents[window]));

        parents[Child] = 30;

        Assert.False(X11Paste.FocusBelongsToWindow(Active, Child, Panel, Root, window => parents[window]));
    }

    /// <summary>Bounds synchronous parent queries even when the reported ancestry cycles.</summary>
    [Fact]
    public void CyclicAncestryStopsWithinTheQueryLimit()
    {
        var queries = 0;

        var verified = X11Paste.FocusBelongsToWindow(Active, Child, Panel, Root, window =>
        {
            queries++;
            return window == Child ? 21u : Child;
        });

        Assert.False(verified);
        Assert.Equal(32, queries);
    }
}
