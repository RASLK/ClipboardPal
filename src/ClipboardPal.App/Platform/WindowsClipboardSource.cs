using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Platform;

/// <summary>
/// Captures a clipboard revision together with any source identity available at that revision
/// </summary>
/// <param name="Revision">The captured revision or Unknown</param>
/// <param name="OwnerWindow">The window reported as the owner</param>
/// <param name="OwnerProcessId">The process ID resolved from the owner</param>
internal readonly record struct ClipboardSource(long Revision, nint OwnerWindow = 0, uint OwnerProcessId = 0)
{
    public bool IsVerified => Revision != ClipboardRevision.Unknown && OwnerWindow != 0 && OwnerProcessId != 0;

    /// <summary>
    /// Applies the exclusion list, requiring a verified named source when exclusions are active
    /// </summary>
    /// <param name="settings">The settings holding clipboard exclusions</param>
    /// <param name="name">The process name resolved for this owner</param>
    /// <returns>True when the copy may enter history</returns>
    public bool AllowsArchive(AppSettings settings, string? name) =>
        settings.ExcludedProcessNames().Count == 0 ||
        (IsVerified && !string.IsNullOrWhiteSpace(name) && !settings.IsAppExcluded(name));

    /// <summary>
    /// Resolves a known clipboard owner to a process name while the owner is still alive
    /// </summary>
    /// <returns>The process name, or null for an unverified or inaccessible owner</returns>
    public string? GetOwnerProcessName() => IsVerified ? FindProcessName(OwnerProcessId) : null;

    /// <summary>
    /// Looks up a live process by its native ID and tolerates a disappearing owner
    /// </summary>
    /// <param name="processId">The platform process identifier</param>
    /// <returns>The running process name or null</returns>
    internal static string? FindProcessName(uint processId)
    {
        if (processId is 0 or > int.MaxValue)
            return null;

        try
        {
            using var process = Process.GetProcessById((int)processId);
            var name = process.ProcessName;
            return process.HasExited ? null : name;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The owner can exit before the snapshot is resolved, or be inaccessible.
            return null;
        }
    }
}

[SupportedOSPlatform("windows")]
internal static class WindowsClipboardSource
{
    /// <summary>
    /// Reads the Win32 clipboard owner window without opening the clipboard
    /// </summary>
    /// <returns>The owner window handle, or zero when there is no owner</returns>
    [DllImport("user32.dll")]
    private static extern nint GetClipboardOwner();

    /// <summary>
    /// Resolves a Win32 window to the thread and process that created it
    /// </summary>
    /// <param name="window">The window whose owner is queried</param>
    /// <param name="processId">Receives the process identifier</param>
    /// <returns>The creating thread ID, or zero on failure</returns>
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    /// <summary>
    /// Pairs the owner with a revision and discards the identity if the clipboard changes during the lookup
    /// </summary>
    /// <returns>A revision and owner snapshot, or an unknown snapshot when the clipboard moved</returns>
    public static ClipboardSource Capture()
    {
        var revision = ClipboardRevision.Current();
        var owner = GetClipboardOwner();
        var pid = GetProcessId(owner);
        return ClipboardRevision.IsCurrent(revision) ? new(revision, owner, pid) : new(ClipboardRevision.Unknown);
    }

    /// <summary>
    /// Resolves a window handle to a live process name for source attribution
    /// </summary>
    /// <param name="window">The window whose process is queried</param>
    /// <returns>The process name, or null if unavailable</returns>
    public static string? GetProcessName(nint window) => ClipboardSource.FindProcessName(GetProcessId(window));

    /// <summary>
    /// Reads the owning process only for a valid window and a successful User32 lookup
    /// </summary>
    /// <param name="window">The native window handle</param>
    /// <returns>The process ID, or zero when the lookup fails</returns>
    private static uint GetProcessId(nint window) =>
        window != 0 && GetWindowThreadProcessId(window, out var processId) != 0 ? processId : 0;
}
