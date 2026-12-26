using ClipboardPal.Core.Abstractions;

namespace ClipboardPal.Core.Services;

/// <summary>Owns the private review of a selected screenshot and its draft recognition.</summary>
public sealed class OcrReviewDraft
{
    private readonly byte[] _png;
    private readonly Lock _gate = new();
    private CancellationToken _lifetime;
    private IOcrService? _ocr;
    private Func<string, CancellationToken, Task<bool>>? _confirmWrite;
    private TaskCompletionSource? _active;
    private bool _copyUnconfirmed;

    /// <summary>Creates a standalone draft with the exact original text and a read-only preview.</summary>
    public OcrReviewDraft(byte[] png, string originalText)
    {
        _png = png;
        OriginalText = originalText;
    }

    /// <summary>Connects a draft to the current review's recognition and publication operations.</summary>
    internal OcrReviewDraft(byte[] png, string originalText, bool startsWithRegions, IOcrService ocr,
        Func<string, CancellationToken, Task<bool>> confirmWrite, CancellationToken lifetime)
        : this(png, originalText)
    {
        StartsWithRegions = startsWithRegions;
        _ocr = ocr;
        _confirmWrite = confirmWrite;
        _lifetime = lifetime;
    }

    /// <summary>The exact initial text of the review.</summary>
    public string OriginalText { get; }

    /// <summary>Whether the presenter should open directly in region selection.</summary>
    public bool StartsWithRegions { get; }

    /// <summary>Whether this review still supports recognition of selected regions.</summary>
    public bool CanRecognizeRegions
    {
        get
        {
            lock (_gate)
            {
                return _ocr is not null && !_lifetime.IsCancellationRequested && CopiedText is null && !_copyUnconfirmed;
            }
        }
    }

    /// <summary>A submitted write may still finish. Do not send another copy from this review.</summary>
    public bool CopyUnconfirmed
    {
        get
        {
            lock (_gate)
            {
                return _copyUnconfirmed;
            }
        }
    }

    internal string? CopiedText { get; private set; }

    /// <summary>Opens the selected crop for the presenter without giving it write access to the pixels.</summary>
    public Stream OpenImage() => new MemoryStream(_png, writable: false);

    /// <summary>Recognizes a prepared PNG crop without changing the clipboard or archived history.</summary>
    /// <param name="png">The prepared crop from the selected screenshot.</param>
    /// <param name="token">Additional cancellation for this region.</param>
    /// <exception cref="InvalidOperationException">The review cannot start a region operation in its current state.</exception>
    /// <exception cref="OperationCanceledException">The request or review was cancelled.</exception>
    public async Task<OcrResult> RecognizeRegionAsync(byte[] png, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        IOcrService ocr;
        CancellationToken lifetime;
        lock (_gate)
        {
            if (_ocr is not { } available || _active is not null || CopiedText is not null || _copyUnconfirmed)
            {
                throw new InvalidOperationException("Region recognition is unavailable in this review state.");
            }
            _lifetime.ThrowIfCancellationRequested();
            ocr = available;
            lifetime = _lifetime;
            _active = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        try
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
            OcrResult result;
            try
            {
                result = await ocr.RecognizePngAsync(png, attempt.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                result = new(OcrOutcome.Failed, null, null, null);
            }
            ThrowIfRegionCancelled(lifetime, token);
            return result.Outcome switch
            {
                OcrOutcome.Success when !string.IsNullOrWhiteSpace(result.Text) => result with { Error = null },
                OcrOutcome.Success or OcrOutcome.NoText => new(OcrOutcome.NoText, null, null, null),
                OcrOutcome.EngineUnavailable => new(OcrOutcome.EngineUnavailable, null, null, null),
                _ => new(OcrOutcome.Failed, null, null, null)
            };
        }
        finally
        {
            CompleteOperation();
        }
    }

    /// <summary>Tries to confirm one copy when no recognition or other write is active.</summary>
    internal async Task<bool> TryCopyAsync(string text, CancellationToken reviewToken)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        Func<string, CancellationToken, Task<bool>> confirmWrite;
        CancellationToken lifetime;
        lock (_gate)
        {
            if (_active is not null || CopiedText is not null || _copyUnconfirmed)
            {
                return false;
            }
            if (_confirmWrite is not { } available)
            {
                throw new OperationCanceledException("The OCR review has closed.");
            }
            _lifetime.ThrowIfCancellationRequested();
            confirmWrite = available;
            lifetime = _lifetime;
            _active = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        try
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(lifetime, reviewToken);
            var token = attempt.Token;
            token.ThrowIfCancellationRequested();
            bool confirmed;
            try
            {
                confirmed = await confirmWrite(text, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                // Cancelling the receipt wait cannot retract a write that may already be in progress.
                lock (_gate)
                {
                    _copyUnconfirmed = true;
                }
                throw;
            }
            lock (_gate)
            {
                _copyUnconfirmed = !confirmed;
                CopiedText = confirmed ? text : null;
            }
            return confirmed;
        }
        catch (Exception)
        {
            reviewToken.ThrowIfCancellationRequested();
            lifetime.ThrowIfCancellationRequested();
            return false;
        }
        finally
        {
            CompleteOperation();
        }
    }

    /// <summary>Prevents further work, detaches the services and returns the outstanding cleanup task.</summary>
    internal Task CloseAsync()
    {
        lock (_gate)
        {
            _ocr = null;
            _confirmWrite = null;
            _lifetime = default;
            return _active?.Task ?? Task.CompletedTask;
        }
    }

    /// <summary>Rejects results once the review closes, even before cancellation reaches the backend.</summary>
    private void ThrowIfRegionCancelled(CancellationToken lifetime, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lifetime.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_ocr is null)
            {
                throw new OperationCanceledException("The OCR review has closed.", lifetime);
            }
        }
    }

    /// <summary>Releases the shared operation slot after the operation has fully unwound.</summary>
    private void CompleteOperation()
    {
        lock (_gate)
        {
            _active!.SetResult();
            _active = null;
        }
    }
}
