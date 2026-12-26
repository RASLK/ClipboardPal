namespace ClipboardPal.Core.Services;

/// <summary>Bounds confirmation of one user-initiated capture without transferring native ownership to the caller.</summary>
internal static class CaptureClipboardWrite
{
    // Allow time for a busy system clipboard to become available, including platform retries.
    internal static readonly TimeSpan ConfirmationLimit = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Returns true only for an acknowledged write. False means the outcome remains unknown.
    /// The platform retains its serialization gate until the actual write ends, even if this wait expires.
    /// </summary>
    internal static async Task<bool> ConfirmAsync(Func<CancellationToken, Task<long>> write,
        CancellationToken owner, TimeProvider clock)
    {
        owner.ThrowIfCancellationRequested();
        using var deadline = new CancellationTokenSource(ConfirmationLimit, clock);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(owner, deadline.Token);
        var token = attempt.Token;
        var confirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Decide exactly once, including cancellation during the synchronous hand-off. A completed
        // native task observed after cancellation must never bypass the decision.
        using var registration = token.Register(static state =>
            ((TaskCompletionSource<bool>)state!).TrySetResult(false), confirmation);
        try
        {
            token.ThrowIfCancellationRequested();
            _ = ObserveReceiptAsync(write(token), confirmation, token);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            owner.ThrowIfCancellationRequested();
            return false;
        }

        if (await confirmation.Task.ConfigureAwait(false))
        {
            return true;
        }

        owner.ThrowIfCancellationRequested();
        return false;
    }

    /// <summary>Observes the native task through completion without retaining the caller's window or callback.</summary>
    private static async Task ObserveReceiptAsync(Task<long> pending, TaskCompletionSource<bool> confirmation,
        CancellationToken token)
    {
        try
        {
            await pending.ConfigureAwait(false);
            confirmation.TrySetResult(!token.IsCancellationRequested);
        }
        catch (Exception error)
        {
            // A genuine rejection permits retry. After the deadline even a late error is observation only.
            if (!token.IsCancellationRequested)
            {
                confirmation.TrySetException(error);
            }
        }
    }
}
