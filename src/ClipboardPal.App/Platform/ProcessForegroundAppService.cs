using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Platform;

public sealed class ProcessForegroundAppService : IForegroundAppService
{
    /// <summary>
    /// Resolves the foreground application through the current platform's available lookup
    /// </summary>
    /// <param name="cancellationToken">Cancellation for the lookup</param>
    /// <returns>An OS-supplied application or process name, or null if unavailable</returns>
    public async Task<string?> GetForegroundProcessNameAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (OperatingSystem.IsWindows())
                return WindowsForeground.GetProcessName();
            if (OperatingSystem.IsMacOS())
                return MacClipboardMetadataReader.ReadForeground(0)?.DisplayName;
            if (OperatingSystem.IsLinux())
                return await LinuxForeground.GetProcessNameAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }
}

[SupportedOSPlatform("windows")]
file static class WindowsForeground
{
    /// <summary>
    /// Reads the current Win32 foreground window for application attribution
    /// </summary>
    /// <returns>The current foreground window, or zero when absent</returns>
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    /// <summary>
    /// Resolves the owner of the Win32 foreground window to a live process name
    /// </summary>
    /// <returns>The process name or null</returns>
    public static string? GetProcessName() => WindowsClipboardSource.GetProcessName(GetForegroundWindow());
}

file static class LinuxForeground
{
    /// <summary>
    /// Bounds the Linux foreground lookup across both available X11 strategies
    /// </summary>
    /// <param name="cancellationToken">Cancellation requested by the caller</param>
    /// <returns>The active process name, or null on timeout or unavailable identification</returns>
    public static async Task<string?> GetProcessNameAsync(CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(ForegroundHelper.Budget);
        var token = deadline.Token;
        var lookup = Task.Run(() => LookupAsync(token), token);
        try
        {
            return await lookup.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            ForegroundHelper.ObserveFailure(lookup);
        }
    }

    /// <summary>
    /// Uses xdotool first and falls back to the X11 root and window properties
    /// </summary>
    /// <param name="cancellationToken">The common deadline for all helper calls</param>
    /// <returns>The process name, or null if neither lookup supplies a PID</returns>
    private static async Task<string?> LookupAsync(CancellationToken cancellationToken)
    {
        var pidText = await ForegroundHelper.RunAsync("xdotool", ["getactivewindow", "getwindowpid"], cancellationToken).ConfigureAwait(false);
        if (int.TryParse(pidText, CultureInfo.InvariantCulture, out var pid) && pid > 0)
            return NameFromPid(pid);

        var active = await ForegroundHelper.RunAsync("xprop", ["-root", "_NET_ACTIVE_WINDOW"], cancellationToken).ConfigureAwait(false);
        var window = active?.Split(' ').LastOrDefault();
        if (window is null || !window.StartsWith("0x", StringComparison.Ordinal) ||
            !uint.TryParse(window.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var id) || id == 0)
            return null;

        var property = await ForegroundHelper.RunAsync("xprop", ["-id", window, "_NET_WM_PID"], cancellationToken).ConfigureAwait(false);
        var separator = property?.IndexOf('=') ?? -1;
        return separator >= 0 && int.TryParse(property.AsSpan(separator + 1), CultureInfo.InvariantCulture, out pid) && pid > 0
            ? NameFromPid(pid)
            : null;
    }

    /// <summary>
    /// Reads the Linux kernel process name and falls back to the managed process API
    /// </summary>
    /// <param name="pid">The PID identified for the active window</param>
    /// <returns>The process name</returns>
    private static string? NameFromPid(int pid)
    {
        var comm = $"/proc/{pid}/comm";
        if (File.Exists(comm))
            return File.ReadAllText(comm).Trim();

        using var process = Process.GetProcessById(pid);
        return process.ProcessName;
    }
}

internal static class ForegroundHelper
{
    internal static readonly TimeSpan Budget = TimeSpan.FromSeconds(1.5);
    private const int OutputLimit = 4096;

    /// <summary>
    /// Runs a foreground helper with a bounded wait, draining both pipes and attempting to stop a live child during cleanup
    /// </summary>
    /// <param name="command">The executable to start</param>
    /// <param name="arguments">The arguments passed without shell expansion</param>
    /// <param name="deadline">The deadline shared by the child and its streams</param>
    /// <returns>Trimmed bounded stdout on success, otherwise null</returns>
    public static async Task<string?> RunAsync(string command, string[] arguments, CancellationToken deadline)
    {
        deadline.ThrowIfCancellationRequested();
        var startInfo = new ProcessStartInfo(command)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.Environment["LC_ALL"] = "C";
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
                return null;
        }
        catch (Win32Exception)
        {
            return null;
        }

        using var stdout = process.StandardOutput;
        using var stderr = process.StandardError;
        var output = ReadOutputAsync(stdout, deadline);
        var complete = Task.WhenAll(output, stderr.BaseStream.CopyToAsync(Stream.Null, deadline), process.WaitForExitAsync(deadline));
        try
        {
            // Some inherited pipes can outlive the process, so the deadline must bound both drains.
            await complete.WaitAsync(deadline).ConfigureAwait(false);
            return process.ExitCode == 0 ? await output.ConfigureAwait(false) : null;
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { }
                catch (AggregateException) { }
            }
            ObserveFailure(complete);
        }
    }

    /// <summary>
    /// Observes faults from timed-out work that may still finish later
    /// </summary>
    /// <param name="pending">The task whose eventual fault needs observing</param>
    internal static void ObserveFailure(Task pending) =>
        _ = pending.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    /// <summary>
    /// Drains a helper's stdout while rejecting output above the text limit
    /// </summary>
    /// <param name="stream">The standard output reader</param>
    /// <param name="cancellationToken">Cancellation for the pipe reads</param>
    /// <returns>Trimmed output within the limit, otherwise null</returns>
    private static async Task<string?> ReadOutputAsync(StreamReader stream, CancellationToken cancellationToken)
    {
        var buffer = new char[1024];
        var output = new StringBuilder();
        var tooLong = false;
        int count;
        while ((count = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
        {
            tooLong |= output.Length + count > OutputLimit;
            if (!tooLong)
                output.Append(buffer, 0, count);
        }
        return tooLong ? null : output.ToString().Trim();
    }
}
