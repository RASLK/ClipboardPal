using ClipboardPal.Core.Models;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class ClipboardSourceTests
{
    /// <summary>
    /// Checks that a copy from an excluded Windows owner stays excluded after focus changes while a verified allowed owner passes
    /// </summary>
    [Fact]
    public void ExcludedClipboardOwnerRemainsExcludedAfterFocusMovesAndAllowedCopyStillPasses()
    {
        var settings = new AppSettings { ExcludedApps = "private-app.exe" };
        var clipboard = new ClipboardSource(Revision: 10, OwnerWindow: 20, OwnerProcessId: 30);

        Assert.False(clipboard.AllowsArchive(settings, "private-app"));

        var nextCopy = new ClipboardSource(Revision: 11, OwnerWindow: 21, OwnerProcessId: 31);
        Assert.True(nextCopy.AllowsArchive(settings, "ordinary-app"));
    }

    /// <summary>
    /// Rejects incomplete owner identity while exclusions are configured and allows it when the exclusion list is empty
    /// </summary>
    /// <param name="revision">Clipboard revision reported by Windows</param>
    /// <param name="hwnd">Clipboard owner window handle</param>
    /// <param name="pid">Clipboard owner process identifier</param>
    /// <param name="name">Resolved owner process name, if any</param>
    [Theory]
    [InlineData(-1, 21, 31, "ordinary-app")]
    [InlineData(11, 0, 31, "ordinary-app")]
    [InlineData(11, 21, 0, "ordinary-app")]
    [InlineData(11, 21, 31, null)]
    public void UnverifiedOwnershipCannotPassWhileExclusionsAreActive(int revision, int hwnd, int pid, string? name)
    {
        var settings = new AppSettings { ExcludedApps = "private-app" };
        var clipboard = new ClipboardSource(revision, hwnd, (uint)pid);

        Assert.False(clipboard.AllowsArchive(settings, name));
        settings.ExcludedApps = string.Empty;
        Assert.True(clipboard.AllowsArchive(settings, name));
    }
}
