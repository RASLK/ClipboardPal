using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Platform;

/// <summary>
/// Captures the current screen as PNG bytes. macOS shells out to the built-in
/// <c>screencapture</c> tool (no ScreenCaptureKit P/Invoke needed); Windows and Linux use their
/// own paths below.
/// </summary>
public sealed class PlatformScreenCaptureService : IScreenCaptureService
{
    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CaptureExitGracePeriod = TimeSpan.FromSeconds(1);
    private static readonly NativeScreenCaptureWorker WindowsCapture = new(CaptureTimeout);

    /// <summary>
    /// Checks macOS Screen Recording permission without prompting
    /// </summary>
    /// <returns>True when the process can capture the screen</returns>
    [SupportedOSPlatform("macos10.15")]
    [DllImport("/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics")]
    [return: MarshalAs(UnmanagedType.I1)]
    internal static extern bool CGPreflightScreenCaptureAccess();

    /// <summary>
    /// Reads a pointer position in the Windows or native X11 screenshot coordinate system
    /// </summary>
    /// <param name="cancellationToken">Cancellation for the X11 display query</param>
    /// <returns>The desktop pointer point, or null when the platform does not provide it</returns>
    internal static ValueTask<PixelPoint?> DesktopPointerPositionAsync(CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
            return ValueTask.FromResult(WindowsScreenCapture.PointerPosition());
        return OperatingSystem.IsLinux() ? X11ScreenCapture.PointerPositionAsync(cancellationToken) : default;
    }

    /// <summary>
    /// Dispatches a whole-screen capture to the current platform with cancellation
    /// </summary>
    /// <param name="cancellationToken">Cancellation for waiting on capture and reading its output</param>
    /// <returns>The capture, or null if the backend cannot supply it</returns>
    public async Task<ScreenCaptureResult?> CaptureScreenAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (OperatingSystem.IsMacOS())
            return await CaptureMacAsync(cancellationToken).ConfigureAwait(false);
        if (OperatingSystem.IsWindows())
            return await WindowsCapture.TryRunAsync(CaptureWindows, cancellationToken).ConfigureAwait(false);
        if (OperatingSystem.IsLinux())
            return await Task.Run(() => CaptureLinuxAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// Captures the main macOS display through screencapture
    /// </summary>
    /// <param name="cancellationToken">Cancellation for the subprocess and output read</param>
    /// <returns>The main-display PNG, or null on failure</returns>
    private static Task<ScreenCaptureResult?> CaptureMacAsync(CancellationToken cancellationToken) =>
        RunScreenCaptureAsync(null, cancellationToken);

    /// <summary>
    /// On a multi-monitor Mac, <c>screencapture</c> invoked with no <c>-D</c>/<c>-R</c> only ever
    /// captures the MAIN display — never a stitched image of every monitor. If the overlay window
    /// (and therefore the user's selection rectangle) is showing on a *different*, non-main
    /// display, cropping that selection's coordinates out of a screenshot of the main display
    /// crops into entirely unrelated content on the wrong screen; depending on monitor layout that
    /// can look like anything from noise to a directional "shift". <c>-R{x},{y},{w},{h}</c> makes
    /// the OS itself resolve which physical display(s) the requested rectangle (in the same global
    /// desktop point space as <see cref="Avalonia.Platform.Screen.Bounds"/>) falls on and hands
    /// back only those pixels, at full native resolution — removing the whole class of
    /// "which screen did this pixel data come from" bugs, not just the main/non-main case.
    /// </summary>
    /// <param name="x">The region left edge in desktop points</param>
    /// <param name="y">The region top edge in desktop points</param>
    /// <param name="width">The region width in desktop points</param>
    /// <param name="height">The region height in desktop points</param>
    /// <param name="cancellationToken">Cancellation for the capture process and PNG read</param>
    private static Task<ScreenCaptureResult?> CaptureMacRegionAsync(double x, double y, double width, double height, CancellationToken cancellationToken)
    {
        var region = ScreenshotGeometry.RoundRegion(new Rect(x, y, width, height));
        var argument = string.Create(CultureInfo.InvariantCulture, $"-R{region.X},{region.Y},{region.Width},{region.Height}");
        return RunScreenCaptureAsync(argument, cancellationToken);
    }

    /// <summary>
    /// Runs the macOS screenshot tool and reads a PNG from a private temporary directory
    /// </summary>
    /// <param name="extraArg">The optional screencapture region argument</param>
    /// <param name="cancellationToken">Cancellation for the child process and file read</param>
    /// <returns>The PNG and pixel dimensions, or null when capture fails</returns>
    private static async Task<ScreenCaptureResult?> RunScreenCaptureAsync(string? extraArg, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var output = new CaptureOutput();
            var path = output.FilePath;
            // -C bakes the live mouse cursor glyph into the captured PNG. Since this feature
            // crops to the user's just-drawn selection, and the OS pointer is still sitting at
            // wherever the mouse was released (typically a corner of that selection) when the
            // 150ms-later capture fires, the ~20px arrow icon can cover most or all of a small
            // crop — its ink extends up-and-left from the release point, visually painting over
            // the top of the region and making tiny selections look shifted upward even though
            // the crop math itself is correct. Omit -C so screenshots never include the cursor.
            var psi = new ProcessStartInfo("/usr/sbin/screencapture")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-x");
            psi.ArgumentList.Add("-t");
            psi.ArgumentList.Add("png");
            if (extraArg is not null)
                psi.ArgumentList.Add(extraArg);
            psi.ArgumentList.Add(path);
            using var process = Process.Start(psi);
            if (process is null)
                return null;

            if (!await WaitForCaptureExitAsync(process, CaptureTimeout, cancellationToken).ConfigureAwait(false) || !File.Exists(path))
                return null;

            var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            var size = ReadPngSize(bytes);
            return size is { Width: > 0, Height: > 0 }
                ? new ScreenCaptureResult(bytes, size.Width, size.Height)
                : null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Waits for a screenshot tool under a deadline and bounds cleanup after a best-effort kill
    /// </summary>
    /// <param name="process">The started capture process</param>
    /// <param name="captureTimeout">The maximum initial wait</param>
    /// <param name="cancellationToken">Cancellation requested by the caller</param>
    /// <returns>True for a successful exit before the deadline</returns>
    internal static async Task<bool> WaitForCaptureExitAsync(Process process, TimeSpan captureTimeout, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(captureTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
            {
                // The process may already be gone, or the OS may refuse a kill request.
            }
            using var exitGrace = new CancellationTokenSource(CaptureExitGracePeriod);
            try
            {
                await process.WaitForExitAsync(exitGrace.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (exitGrace.IsCancellationRequested)
            {
                // A failed termination must not leave the capture waiting on the tool.
            }
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    /// <summary>
    /// Requests a native region capture on macOS and a whole image for caller-side cropping elsewhere
    /// </summary>
    /// <param name="x">The selection's desktop X coordinate</param>
    /// <param name="y">The selection's desktop Y coordinate</param>
    /// <param name="width">The requested width</param>
    /// <param name="height">The requested height</param>
    /// <param name="cancellationToken">Cancellation for capture</param>
    /// <returns>The image returned by the platform backend, or null</returns>
    public async Task<ScreenCaptureResult?> CaptureRegionAsync(double x, double y, double width, double height, CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsMacOS())
            return await CaptureMacRegionAsync(x, y, width, height, cancellationToken).ConfigureAwait(false);

        // Windows/Linux capture paths return a full bitmap, which the overlay crops using
        // the desktop geometry of the selected screen and capture.
        return await CaptureScreenAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Invokes the desktop bitmap capture only on Windows
    /// </summary>
    /// <returns>The Windows virtual desktop capture, or null if unavailable</returns>
    private static ScreenCaptureResult? CaptureWindows()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        return WindowsScreenCapture.Capture();
    }

    /// <summary>
    /// Tries installed Linux screenshot tools and prefers a capture whose X11 desktop origin is established
    /// </summary>
    /// <param name="cancellationToken">Cancellation for helper calls and output reads</param>
    /// <returns>A valid PNG capture, or null when every helper fails</returns>
    private static async Task<ScreenCaptureResult?> CaptureLinuxAsync(CancellationToken cancellationToken)
    {
        ScreenCaptureResult? fallback = null;
        var usesX11 = X11ScreenCapture.HasDisplay;
        var tools = new[]
        {
            ("grim", ""),
            ("gnome-screenshot", "-f"),
            ("scrot", "")
        };

        foreach (var (tool, argPrefix) in tools)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsOnPath(tool))
                continue;

            try
            {
                using var output = new CaptureOutput();
                var path = output.FilePath;
                var psi = new ProcessStartInfo(tool)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                if (!string.IsNullOrEmpty(argPrefix))
                    psi.ArgumentList.Add(argPrefix);
                psi.ArgumentList.Add(path);
                using var process = Process.Start(psi);
                if (process is null)
                    continue;

                if (!await WaitForCaptureExitAsync(process, CaptureTimeout, cancellationToken).ConfigureAwait(false) || !File.Exists(path))
                    continue;

                var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                var size = ReadPngSize(bytes);
                if (size is { Width: > 0, Height: > 0 })
                {
                    var rootSize = await X11ScreenCapture.RootSizeAsync(cancellationToken).ConfigureAwait(false);
                    var capture = new ScreenCaptureResult(bytes, size.Width, size.Height)
                    {
                        DesktopOrigin = tool != "grim" && rootSize == new PixelSize(size.Width, size.Height)
                            ? new ScreenPoint(0, 0)
                            : null
                    };
                    if (capture.DesktopOrigin is not null || !usesX11)
                        return capture;

                    // A later tool may return the proven X11 root, including its origin.
                    fallback ??= capture;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Try the next tool.
            }
        }

        return fallback;
    }

    /// <summary>
    /// Checks whether a screenshot helper exists under any nonempty PATH entry
    /// </summary>
    /// <param name="tool">The helper executable name</param>
    /// <returns>True when a matching file exists</returns>
    private static bool IsOnPath(string tool)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathVar))
            return false;

        return pathVar.Split(Path.PathSeparator)
            .Where(dir => dir.Length > 0)
            .Select(dir => Path.Combine(dir, tool))
            .Any(File.Exists);
    }

    private sealed class CaptureOutput : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("clipboardpal-shot-");

        public string FilePath => Path.Combine(_directory.FullName, "capture.png");

        /// <summary>
        /// Best-effort removes the temporary PNG and its private directory
        /// </summary>
        public void Dispose()
        {
            try
            {
                File.Delete(FilePath);
                _directory.Delete();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Only remove the capture output and its empty private directory.
            }
        }
    }

    /// <summary>Reads width/height straight out of the IHDR chunk, avoiding a dependency on any
    /// imaging library just to know the pixel size of bytes we already have.</summary>
    /// <param name="png">The encoded PNG bytes to inspect</param>
    internal static (int Width, int Height) ReadPngSize(byte[] png)
    {
        ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
        if (png.Length < 33 || !png.AsSpan(0, 8).SequenceEqual(signature) ||
            !png.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            return (0, 0);

        var width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
        return (width, height);
    }
}

/// <summary>Bounds the wait for a synchronous native capture or display query.</summary>
/// <param name="timeout">The maximum time a caller waits for an accepted native operation</param>
internal sealed class NativeScreenCaptureWorker(TimeSpan timeout)
{
    private readonly SemaphoreSlim _slot = new(1, 1);

    /// <summary>
    /// Starts at most one native operation and limits the caller's wait while retaining the slot until the operation finishes
    /// </summary>
    /// <typeparam name="T">The result type produced by the native operation</typeparam>
    /// <param name="operation">The synchronous native operation</param>
    /// <param name="cancellationToken">Cancellation for requesting the slot and waiting</param>
    /// <returns>The operation result, or the default value when busy or timed out</returns>
    public async ValueTask<T?> TryRunAsync<T>(Func<T> operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_slot.Wait(0))
            return default;

        // The native API has no cancellation. Keep its slot occupied until it really exits,
        // even if the caller times out, so repeated hotkeys cannot pile up blocked workers.
        var work = Task.Run(() =>
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                return operation();
            }
            finally
            {
                _slot.Release();
            }
        });
        try
        {
            var result = await work.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch (TimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return default;
        }
        finally
        {
            // A native call can still fault after its caller timed out or left.
            if (!work.IsCompletedSuccessfully)
                ForegroundHelper.ObserveFailure(work);
        }
    }
}
