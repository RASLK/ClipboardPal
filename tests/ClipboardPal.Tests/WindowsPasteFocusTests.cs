using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class WindowsPasteFocusTests
{
    /// <summary>Requires a strict dispatch to observe the captured focus handle and thread together.</summary>
    [Theory]
    [InlineData(11, 30, true)]
    [InlineData(12, 30, false)]
    [InlineData(11, 31, false)]
    [InlineData(0, 30, false)]
    [InlineData(11, 0, false)]
    [InlineData(0, 0, false)]
    public void FieldDispatchRequiresTheCapturedHandleAndThread(int window, uint threadId, bool expected)
    {
        using var target = new WindowsPasteTarget(10, 20)
        {
            Focus = new WindowsPasteFocus(11, 30),
            RequireFieldFocus = true
        };

        Assert.Equal(expected, target.CanPostWithFocus(new WindowsPasteFocus(window, threadId)));
    }

    /// <summary>Does not treat a late focus observation as a substitute for the pre-panel capture.</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 30)]
    [InlineData(11, 0)]
    public void FieldDispatchRefusesAnUnknownCapture(int window, uint threadId)
    {
        using var target = new WindowsPasteTarget(10, 20)
        {
            Focus = new WindowsPasteFocus(window, threadId),
            RequireFieldFocus = true
        };

        Assert.False(target.HasVerifiedFocus);
        Assert.False(target.CanPostWithFocus(new WindowsPasteFocus(11, 30)));
        Assert.False(target.CanPostWithFocus(target.Focus));
    }

    /// <summary>Preserves the window-only dispatch policy for ordinary paste and legacy snapshots.</summary>
    [Fact]
    public void OrdinaryPasteDoesNotRequireFieldFocus()
    {
        using var legacy = new WindowsPasteTarget(Window: 10, ProcessId: 20);
        using var captured = legacy with { Focus = new WindowsPasteFocus(11, 30) };

        Assert.True(legacy.CanPostWithFocus(default));
        Assert.True(captured.CanPostWithFocus(new WindowsPasteFocus(12, 30)));
    }

    /// <summary>Allows a new field in the saved window on the next activation and checks only that field at dispatch.</summary>
    [Fact]
    public void NextActivationUsesFreshFocusInTheSameWindow()
    {
        using var first = new WindowsPasteTarget(10, 20) { Focus = new WindowsPasteFocus(11, 30) };
        using var identity = PasteWindowIdentity.Capture(first);
        using var next = new WindowsPasteTarget(10, 20)
        {
            Focus = new WindowsPasteFocus(12, 30),
            RequireFieldFocus = true
        };

        Assert.NotNull(identity);
        Assert.True(identity.Matches(next));
        Assert.True(next.CanPostWithFocus(next.Focus));
        Assert.False(next.CanPostWithFocus(first.Focus));
    }

    /// <summary>Accepts a valid native focus snapshot when the foreground window itself receives keyboard input.</summary>
    [Fact]
    public void TheForegroundWindowItselfCanOwnNativeFocus()
    {
        using var target = new WindowsPasteTarget(10, 20)
        {
            Focus = new WindowsPasteFocus(10, 30),
            RequireFieldFocus = true
        };

        Assert.True(target.HasVerifiedFocus);
        Assert.True(target.CanPostWithFocus(new WindowsPasteFocus(10, 30)));
    }
}
