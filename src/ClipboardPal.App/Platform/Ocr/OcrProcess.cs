using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace ClipboardPal.Platform.Ocr;

/// <summary>
/// Carries the outcome and trimmed output of an isolated OCR child
/// </summary>
/// <param name="ExitCode">The process exit status, or -1 on timeout</param>
/// <param name="StdOut">Captured standard output</param>
/// <param name="StdErr">Captured standard error</param>
/// <param name="TimedOut">Whether the local deadline expired</param>
internal readonly record struct OcrProcessResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);

internal static class OcrProcess
{
    // One region may use the entire 1 Mi UTF-16 text budget. JSON can use six units
    // per text unit, plus the envelope and line terminator.
    internal const int StandardOutputLimit = 6 * 1024 * 1024 + 4096;
    internal const int StandardErrorLimit = 64 * 1024;

    // Process.Start and native handle setup can themselves take time on a cold desktop.
    /// <summary>
    /// Starts the worker off the caller's thread, bounds its process and pipe waits, and attempts to stop it on exit
    /// </summary>
    /// <param name="startInfo">The child process configuration with redirected output and error</param>
    /// <param name="input">The input to write before closing stdin, when supplied</param>
    /// <param name="timeout">The local budget for the child and redirected streams</param>
    /// <param name="cancellationToken">Cancellation that propagates to the caller</param>
    /// <returns>The child status and output, or a timeout result</returns>
    /// <exception cref="InvalidDataException">Either pipe exceeds its output limit</exception>
    public static Task<OcrProcessResult> RunAsync(
        ProcessStartInfo startInfo, string? input, TimeSpan timeout, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);
            using var child = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Could not start OCR engine.");
            using var output = child.StandardOutput;
            using var error = child.StandardError;
            var outputLimitReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var stdout = ReadOutputAsync(output, StandardOutputLimit, outputLimitReached, deadline.Token);
            var stderr = ReadOutputAsync(error, StandardErrorLimit, outputLimitReached, deadline.Token);
            // A descendant can inherit the pipes and keep them open after the direct child exits.
            var completion = Task.WhenAll(stdout, stderr, child.WaitForExitAsync(deadline.Token),
                WriteInputAsync(child, input, deadline.Token));
            try
            {
                // Stop even if a worker keeps running or its other pipe never closes.
                await Task.WhenAny(completion, outputLimitReached.Task).WaitAsync(deadline.Token).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (outputLimitReached.Task.IsCompleted)
                {
                    throw new InvalidDataException("OCR worker output exceeded its limit.");
                }

                await completion.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                return new OcrProcessResult(child.ExitCode, (await stdout).Trim(), (await stderr).Trim(), false);
            }
            catch (Exception) when (deadline.IsCancellationRequested)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new OcrProcessResult(-1, string.Empty, string.Empty, true);
            }
            finally
            {
                deadline.Cancel();
                ForegroundHelper.ObserveFailure(completion);
                if (!child.HasExited)
                {
                    try
                    {
                        child.Kill(entireProcessTree: true);
                        await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                    }
                    catch (InvalidOperationException) { } // Exited between checking and killing.
                    catch (Exception ex) when (ex is Win32Exception or AggregateException)
                    {
                        // The OS may deny termination of a descendant. Still stop our own worker.
                        try { child.Kill(); }
                        catch (Exception failure) when (failure is InvalidOperationException or Win32Exception) { }
                    }
                    catch (TimeoutException) { } // Bound cleanup as well as recognition.
                }
            }
        }, cancellationToken);

    /// <summary>
    /// Reads decoded UTF-16 units up to the limit and signals the owner as soon as the pipe exceeds it
    /// </summary>
    /// <param name="reader">The redirected pipe reader</param>
    /// <param name="limit">The maximum number of UTF-16 units to keep</param>
    /// <param name="outputLimitReached">The signal to stop the child when either pipe exceeds its limit</param>
    /// <param name="token">Cancellation from the linked deadline</param>
    /// <returns>The complete output, or an empty string after signaling overflow</returns>
    private static async Task<string> ReadOutputAsync(
        StreamReader reader, int limit, TaskCompletionSource outputLimitReached, CancellationToken token)
    {
        var buffer = new char[4096];
        var text = new StringBuilder();
        while (true)
        {
            var remaining = limit - text.Length;
            var count = await reader.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining + 1)), token)
                .ConfigureAwait(false);
            if (count == 0)
            {
                return text.ToString();
            }

            if (count > remaining)
            {
                outputLimitReached.TrySetResult();
                return string.Empty;
            }

            text.Append(buffer, 0, count);
        }
    }

    /// <summary>
    /// Sends the optional input and closes the redirected stream so the child can read to EOF
    /// </summary>
    /// <param name="child">The OCR child process</param>
    /// <param name="input">The text to write, or null to leave stdin alone</param>
    /// <param name="token">Cancellation from the linked deadline</param>
    private static async Task WriteInputAsync(Process child, string? input, CancellationToken token)
    {
        if (input is null)
            return;

        await child.StandardInput.WriteAsync(input.AsMemory(), token).ConfigureAwait(false);
        await child.StandardInput.DisposeAsync().ConfigureAwait(false);
    }
}
