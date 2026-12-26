using Avalonia;
using ClipboardPal.Platform;
using Xunit;

namespace ClipboardPal.Tests;

public sealed class MacStartupActivationTests
{
    /// <summary>
    /// Fails when the bundled Avalonia version changes so reviewers revisit the macOS activation callbacks before trusting the guard
    /// </summary>
    [Fact]
    public void BundledAvaloniaMatchesTheReviewedLaunchCallbacks()
    {
        // The native launch callbacks can change when Avalonia is upgraded. Catch a version
        // change here so the macOS launch fixture can be rerun before removing or updating the guard.
        Assert.Equal(MacStartupActivation.AuditedAvaloniaVersion,
            typeof(MacOSPlatformOptions).Assembly.GetName().Version);
    }
}
