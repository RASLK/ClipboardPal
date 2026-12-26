using System.Diagnostics;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class ForegroundHelperTests
{
    /// <summary>
    /// Starts a silent shell child and verifies deadline cancellation and prompt child termination using a temporary PID file
    /// </summary>
    [UnixFact]
    public async Task SilentChildIsKilledAndTheReaderReturnsWithinItsDeadline()
    {
        var directory = Directory.CreateTempSubdirectory("clipboardpal-helper-");
        try
        {
            var pidFile = Path.Combine(directory.FullName, "pid");
            using var deadline = new CancellationTokenSource(ForegroundHelper.Budget);
            var timer = Stopwatch.StartNew();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ForegroundHelper.RunAsync("/bin/sh",
                ["-c", "printf '%s' \"$$\" > \"$1\"; exec /bin/sleep 4", "sh", pidFile], deadline.Token));
            Assert.InRange(timer.Elapsed, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2.5));

            var pid = int.Parse(await File.ReadAllTextAsync(pidFile));
            try
            {
                using var process = Process.GetProcessById(pid);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(500));
            }
            catch (ArgumentException)
            {
                // Already reaped before the assertion acquired its handle.
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Fills the helper error pipe before writing its answer and checks that stdout still arrives
    /// </summary>
    [UnixFact]
    public async Task ErrorPipeIsDrainedWhileWaitingForStandardOutput()
    {
        using var deadline = new CancellationTokenSource(ForegroundHelper.Budget);
        var text = await ForegroundHelper.RunAsync("/bin/sh",
            ["-c", "/bin/dd if=/dev/zero bs=1024 count=1024 >&2; printf '42\\n'"], deadline.Token);

        Assert.Equal("42", text);
    }

    private sealed class UnixFactAttribute : FactAttribute
    {
        /// <summary>
        /// Skips process fixtures on Windows because they invoke a POSIX shell
        /// </summary>
        public UnixFactAttribute()
        {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            {
                Skip = "Requires a POSIX shell.";
            }
        }
    }
}
