using ClipboardPal.Core.Abstractions;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class PasteWindowIdentityTests
{
    /// <summary>Requires both the saved Win32 window and its owner after disposing the original target.</summary>
    [Theory]
    [InlineData(10, 20, true)]
    [InlineData(11, 20, false)]
    [InlineData(10, 21, false)]
    public void WindowsRequiresTheSameWindowAndProcess(int window, int processId, bool expected)
    {
        using var identity = CaptureAndDisposeTarget(new WindowsPasteTarget(10, 20));
        using var candidate = new WindowsPasteTarget(window, (uint)processId);

        Assert.NotNull(identity);
        Assert.Equal(expected, identity.Matches(candidate));
    }

    /// <summary>Allows a new child focus in the same X11 window and rejects another top-level window.</summary>
    [Theory]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public void X11MatchesTheTopLevelWindowAfterFocusChanges(int window, bool expected)
    {
        using var identity = CaptureAndDisposeTarget(new X11PasteTarget(10, 100, 30, 55));
        using var candidate = new X11PasteTarget((nuint)window, 101, 30, 56);

        Assert.NotNull(identity);
        Assert.Equal(expected, identity.Matches(candidate));
    }

    /// <summary>Rejects absent, unidentifiable, cross-backend, and disposed identities.</summary>
    [Fact]
    public void WithoutAnEligibleWindowThereIsNoMatch()
    {
        using var unknown = new UnknownTarget();
        using var missingWindow = new WindowsPasteTarget(0, 20);
        using var missingOwner = new WindowsPasteTarget(10, 0);
        using var panel = new X11PasteTarget(10, 100, 10);
        using var initial = new WindowsPasteTarget(10, 20);
        using var otherBackend = new X11PasteTarget(10, 100, 30);

        Assert.Null(PasteWindowIdentity.Capture(null));
        Assert.Null(PasteWindowIdentity.Capture(unknown));
        Assert.Null(PasteWindowIdentity.Capture(missingWindow));
        Assert.Null(PasteWindowIdentity.Capture(missingOwner));
        Assert.Null(PasteWindowIdentity.Capture(panel));

        using var identity = PasteWindowIdentity.Capture(initial);
        Assert.NotNull(identity);
        Assert.False(identity.Matches(null));
        Assert.False(identity.Matches(unknown));
        Assert.False(identity.Matches(otherBackend));
        identity.Dispose();
        Assert.False(identity.Matches(initial));
    }

    /// <summary>Uses the result from a synthetic source, including its unavailable result.</summary>
    [Fact]
    public void CustomWindowSourceSuppliesTheIdentity()
    {
        using var identity = CaptureAndDisposeTarget(new WindowsPasteTarget(10, 20));
        using var source = new WindowSource(identity);
        using var unavailable = new WindowSource(null);

        Assert.NotNull(identity);
        Assert.Same(identity, PasteWindowIdentity.Capture(source));
        Assert.Null(PasteWindowIdentity.Capture(unavailable));
    }

    /// <summary>Returns an identity after the original target has been released.</summary>
    private static IPasteWindowIdentity? CaptureAndDisposeTarget(IPasteTarget target)
    {
        using (target)
            return PasteWindowIdentity.Capture(target);
    }

    /// <summary>Supplies no window information.</summary>
    private sealed class UnknownTarget : IPasteTarget
    {
        /// <summary>Completes disposal of the synthetic target.</summary>
        public void Dispose() { }
    }

    /// <summary>Provides a preselected identity for the capture factory.</summary>
    /// <param name="identity">The identity returned to the caller.</param>
    private sealed class WindowSource(IPasteWindowIdentity? identity) : IPasteTarget, IPasteWindowSource
    {
        /// <inheritdoc />
        public IPasteWindowIdentity? CaptureWindowIdentity() => identity;

        /// <summary>Completes disposal of the synthetic target.</summary>
        public void Dispose() { }
    }
}
