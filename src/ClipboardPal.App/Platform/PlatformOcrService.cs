using ClipboardPal.Core.Abstractions;
using ClipboardPal.Platform.Ocr;

namespace ClipboardPal.Platform;

/// <summary>
/// Recognizes text on images using only what is already available: the OS engine where there is
/// one (Apple Vision on macOS, Windows OCR on Windows) and an embedded PP-OCRv5 model everywhere
/// else. Nothing is installed, nothing is downloaded, and the app works offline on first run.
/// </summary>
public sealed class PlatformOcrService : IOcrService, IAsyncDisposable
{
    // Each native attempt has its own process. Reserve one slot for the user's selection
    // even during a backlog, and keep bulk imports to one concurrent inference.
    private readonly SemaphoreSlim _interactive = new(1, 1);
    private readonly SemaphoreSlim _indexing = new(1, 1);
    private readonly SemaphoreSlim _diagnostics = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _stopping;
    private readonly TimeSpan _timeout;
    private readonly TimeProvider _clock;

    private readonly IOcrEngine[] _engines;
    private readonly ILocalizationService _l10n;
    internal Action<OcrOutcome>? RecordOutcome { get; init; }

    /// <summary>
    /// Configures the platform's supported engine order and default recognition budget
    /// </summary>
    /// <param name="l10n">The localization service for engine error messages</param>
    public PlatformOcrService(ILocalizationService l10n)
        : this(l10n, CreateEngines(), TimeSpan.FromSeconds(30)) { }

    /// <summary>
    /// Creates a service with a specified priority chain and timing budget
    /// </summary>
    /// <param name="l10n">The localization service for engine error messages</param>
    /// <param name="engines">The engines in attempt order</param>
    /// <param name="timeout">The total recognition budget</param>
    /// <param name="clock">Monotonic clock for measuring and cancelling the same operation</param>
    internal PlatformOcrService(ILocalizationService l10n, IOcrEngine[] engines, TimeSpan timeout,
        TimeProvider? clock = null)
    {
        _l10n = l10n;
        _engines = engines;
        _timeout = timeout;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>The engine chain in priority order. Public so the <c>--ocr-doctor</c> report can
    /// exercise each backend individually instead of only the one that happens to answer first.</summary>
    public static IOcrEngine[] CreateEngines()
    {
        var engines = new List<IOcrEngine>();
        if (OperatingSystem.IsMacOS())
            engines.Add(new AppleVisionOcrEngine());
        engines.Add(new OnnxOcrEngine());
        if (OperatingSystem.IsWindows())
            engines.Add(new WindowsMediaOcrEngine());

        return engines.Where(static e => e.IsSupported).ToArray();
    }

    /// <summary>
    /// Recognizes an explicitly requested image using the reserved interactive slot
    /// </summary>
    /// <param name="imagePath">The image to recognize</param>
    /// <param name="cancellationToken">Cancellation for queuing and recognition</param>
    /// <returns>The selected engine result or an aggregate failure</returns>
    public Task<OcrResult> RecognizeAsync(string imagePath, CancellationToken cancellationToken = default) =>
        RecognizeAsync(imagePath, _interactive, cancellationToken);

    /// <summary>
    /// Runs background recognition with its own single slot so indexing can queue independently
    /// </summary>
    /// <param name="imagePath">The image to index</param>
    /// <param name="cancellationToken">Cancellation for queuing and recognition</param>
    /// <returns>The text or final outcome for the indexer</returns>
    public Task<OcrResult> RecognizeForIndexAsync(string imagePath, CancellationToken cancellationToken = default) =>
        RecognizeAsync(imagePath, _indexing, cancellationToken);

    /// <summary>
    /// Runs recognition in the chosen slot and forwards the resulting category to diagnostics
    /// </summary>
    /// <param name="imagePath">The image to recognize</param>
    /// <param name="gate">The interactive or indexing concurrency gate</param>
    /// <param name="cancellationToken">Cancellation for the operation</param>
    /// <returns>The final recognition outcome</returns>
    private async Task<OcrResult> RecognizeAsync(string imagePath, SemaphoreSlim gate, CancellationToken cancellationToken)
    {
        var result = await RunRecognitionAsync(imagePath, gate, cancellationToken).ConfigureAwait(false);
        RecordOutcome?.Invoke(result.Outcome);
        return result;
    }

    /// <summary>
    /// Attempts engines in priority order, retaining the first no-text result if no engine finds readable text
    /// </summary>
    /// <param name="imagePath">The image file to read</param>
    /// <param name="gate">The gate defining the queue and when its deadline starts</param>
    /// <param name="cancellationToken">Cancellation requested by the caller</param>
    /// <returns>The first usable text, no text, or a localized failure</returns>
    private async Task<OcrResult> RunRecognitionAsync(string imagePath, SemaphoreSlim gate, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return OcrResult.Failed($"Image file not found: {imagePath}");

        var shutdown = _shutdown.Token;
        using var owner = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown);
        var acquired = false;
        OcrResult? noText = null;
        try
        {
            // Only interactive requests spend their budget in the queue. An indexing
            // backlog must not mark later files as failed before their first attempt.
            if (gate == _indexing)
            {
                await gate.WaitAsync(owner.Token).ConfigureAwait(false);
                acquired = true;
            }
            var start = _clock.GetTimestamp();
            using var timeout = new CancellationTokenSource(_timeout, _clock);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(owner.Token, timeout.Token);
            if (!acquired)
            {
                await gate.WaitAsync(deadline.Token).ConfigureAwait(false);
                acquired = true;
            }
            var problems = new List<string>();

            for (int i = 0; i < _engines.Length; i++)
            {
                ThrowIfCancelled(cancellationToken, shutdown, deadline.Token);
                var elapsed = _clock.GetElapsedTime(start);
                var remaining = _timeout - elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    return noText ?? OcrResult.Failed(Localize(OcrErrorKeys.Timeout));
                }
                // Reserve half of what is left, including time spent waiting for the slot.
                TimeSpan? limit = i < _engines.Length - 1 ? remaining / 2 : null;
                var engine = _engines[i];
                var result = await TryEngineAsync(engine, imagePath, limit, deadline.Token)
                    .ConfigureAwait(false);
                ThrowIfCancelled(cancellationToken, shutdown, deadline.Token);
                // A busy timer queue can deliver cancellation after the result arrives.
                var finished = _clock.GetElapsedTime(start);
                if (finished >= _timeout)
                {
                    return noText ?? OcrResult.Failed(Localize(OcrErrorKeys.Timeout));
                }
                if (limit is { } share && finished - elapsed >= share)
                {
                    result = OcrEngineResult.Failed(OcrErrorKeys.Timeout);
                }
                switch (result.Outcome)
                {
                    case OcrEngineOutcome.Success when !string.IsNullOrWhiteSpace(result.Text):
                        return OcrResult.Success(result.Text, engine.Name, result.Confidence);

                    // A second engine may recognize a different language.
                    case OcrEngineOutcome.NoText:
                    case OcrEngineOutcome.Success:
                        noText ??= OcrResult.NoText(engine.Name);
                        break;

                    default:
                        problems.Add($"{engine.Name} — {Localize(result.Error)}");
                        break;
                }
            }

            if (noText is not null)
                return noText;
            return problems.Count == 0
                ? OcrResult.Unavailable(Localize(OcrErrorKeys.Unavailable))
                : OcrResult.Failed(string.Join("; ", problems));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !_shutdown.IsCancellationRequested)
        {
            return noText ?? OcrResult.Failed(Localize(OcrErrorKeys.Timeout));
        }
        finally
        {
            if (acquired)
                gate.Release();
        }
    }

    /// <summary>
    /// Checks the original sources as CancelAsync can signal them before linked callbacks run.
    /// </summary>
    private static void ThrowIfCancelled(CancellationToken caller, CancellationToken shutdown, CancellationToken deadline)
    {
        caller.ThrowIfCancellationRequested();
        shutdown.ThrowIfCancellationRequested();
        deadline.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// Bounds an engine attempt and preserves budget for a following engine when present
    /// </summary>
    /// <param name="engine">The backend to call</param>
    /// <param name="path">The image path supplied to the backend</param>
    /// <param name="limit">The current attempt's share, or null for the final engine</param>
    /// <param name="deadline">Cancellation for the whole recognition operation</param>
    /// <returns>The backend result, with its own timeout or exception mapped to failure</returns>
    private async Task<OcrEngineResult> TryEngineAsync(
        IOcrEngine engine, string path, TimeSpan? limit, CancellationToken deadline)
    {
        using var timer = limit is { } duration ? new CancellationTokenSource(duration, _clock) : null;
        using var attempt = timer is null ? null : CancellationTokenSource.CreateLinkedTokenSource(deadline, timer.Token);
        var token = attempt?.Token ?? deadline;
        try
        {
            token.ThrowIfCancellationRequested();
            var result = await engine.RecognizeAsync(path, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (!deadline.IsCancellationRequested)
        {
            return OcrEngineResult.Failed(OcrErrorKeys.Timeout);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return OcrEngineResult.Failed(OcrText.Describe(ex));
        }
    }

    /// <summary>
    /// Serializes diagnostics probes independently of recognition and cancels them at shutdown
    /// </summary>
    /// <param name="cancellationToken">Cancellation for the probe request</param>
    /// <returns>The readiness status of each configured engine</returns>
    public async Task<IReadOnlyList<OcrEngineStatus>> ProbeAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        await _diagnostics.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            return await ProbeEnginesAsync(linked.Token).ConfigureAwait(false);
        }
        finally
        {
            _diagnostics.Release();
        }
    }

    /// <summary>
    /// Starts shutdown once and lets concurrent disposers await the same completion
    /// </summary>
    public ValueTask DisposeAsync()
    {
        lock (_shutdown)
            return new ValueTask(_stopping ??= StopAsync());
    }

    /// <summary>
    /// Cancels queued and running work, then waits for all three slots to finish cleanup
    /// </summary>
    private async Task StopAsync()
    {
        await _shutdown.CancelAsync().ConfigureAwait(false);
        // Every slot is released only after its child has exited or exhausted the kill grace period.
        await Task.WhenAll(_interactive.WaitAsync(), _indexing.WaitAsync(), _diagnostics.WaitAsync()).ConfigureAwait(false);
        _shutdown.Dispose();
    }

    /// <summary>
    /// Probes each supported backend in priority order without recognizing an image
    /// </summary>
    /// <param name="cancellationToken">Cancellation for the probe calls</param>
    /// <returns>Readiness and any localized problem for each engine</returns>
    private async Task<IReadOnlyList<OcrEngineStatus>> ProbeEnginesAsync(CancellationToken cancellationToken)
    {
        var statuses = new List<OcrEngineStatus>(_engines.Length);
        foreach (var engine in _engines)
        {
            string? problem;
            try
            {
                problem = await engine.ProbeAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                problem = OcrText.Describe(ex);
            }

            statuses.Add(new OcrEngineStatus(
                engine.Name,
                problem is null,
                problem is null ? null : Localize(problem)));
        }
        return statuses;
    }

    /// <summary>
    /// Resolves known error tokens and retains text the localization service does not recognize
    /// </summary>
    /// <param name="tokenOrMessage">The error token or message, if present</param>
    /// <returns>The localized error or the supplied text</returns>
    private string Localize(string? tokenOrMessage)
    {
        if (string.IsNullOrWhiteSpace(tokenOrMessage))
            return _l10n[OcrErrorKeys.Failed];

        var localized = _l10n[tokenOrMessage];
        return localized == tokenOrMessage ? tokenOrMessage : localized;
    }
}
