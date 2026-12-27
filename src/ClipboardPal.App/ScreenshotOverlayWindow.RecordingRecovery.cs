namespace ClipboardPal;

/// <summary>Explains why the completed recording still needs a destination.</summary>
internal enum RecordingSaveProblem
{
    DestinationCancelled,
    WriteFailed
}

/// <summary>Describes the next action on the completed recording.</summary>
internal enum RecordingSaveAction
{
    Discard,
    Retry,
    SaveAs
}

internal partial class ScreenshotOverlayWindow
{
    /// <summary>Retries publication sequentially while the calling recording session owns the scratch file.</summary>
    /// <param name="source">Seekable stream for one completed recording</param>
    /// <param name="folder">Original preferred destination, empty for first use or null for a file picker</param>
    /// <param name="save">Saves to a destination or returns false when its picker was dismissed</param>
    /// <param name="choose">Asks what to do next without exposing the failed path or exception</param>
    /// <param name="token">Cancellation token of the owning capture session</param>
    /// <returns>True when the destination committed, or false if the recording was discarded</returns>
    internal static async Task<bool> SaveRecordingWithRecoveryAsync(Stream source, string? folder,
        Func<Stream, string?, CancellationToken, Task<bool>> save,
        Func<RecordingSaveProblem, CancellationToken, Task<RecordingSaveAction>> choose, CancellationToken token)
    {
        var destination = folder;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            // An earlier write may have consumed some or all of the original stream.
            source.Position = 0;
            var problem = RecordingSaveProblem.DestinationCancelled;
            try
            {
                if (await save(source, destination, token))
                {
                    return true;
                }
            }
            catch (Exception)
            {
                // Native pickers and storage providers can fail with platform-specific exceptions.
                // Keep the bytes for retry and never surface paths or provider details.
                problem = RecordingSaveProblem.WriteFailed;
            }

            token.ThrowIfCancellationRequested();
            var action = await choose(problem, token);
            token.ThrowIfCancellationRequested();
            switch (action)
            {
                case RecordingSaveAction.Discard:
                    return false;
                case RecordingSaveAction.Retry:
                    destination = folder;
                    break;
                case RecordingSaveAction.SaveAs:
                    destination = null;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(action));
            }
        }
    }
}
