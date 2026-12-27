using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;

namespace ClipboardPal;

internal partial class DiagnosticsWindow : Window
{
    private readonly AppDiagnostics _diagnostics;
    private readonly ILocalizationService _l10n;
    private readonly IOcrService _ocr;
    private readonly DispatcherTimer _refreshTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
    private readonly CancellationTokenSource _closed = new();
    private readonly CancellationToken _lifetime;
    private bool _probing;

    /// <summary>
    /// Creates a live, localized diagnostics view and ties refresh and probe cancellation to its window lifetime
    /// </summary>
    /// <param name="diagnostics">Source of aggregate diagnostics and report snapshots</param>
    /// <param name="l10n">Translations for the current interface language</param>
    /// <param name="ocr">OCR service used only when the user requests readiness</param>
    internal DiagnosticsWindow(AppDiagnostics diagnostics, ILocalizationService l10n, IOcrService ocr)
    {
        _diagnostics = diagnostics;
        _l10n = l10n;
        _ocr = ocr;
        _lifetime = _closed.Token;
        InitializeComponent();
        ApplyLocalization();
        Opened += (_, _) => _refreshTimer.Start();
        Closed += (_, _) =>
        {
            _refreshTimer.Stop();
            _l10n.LanguageChanged -= ApplyLocalization;
            _closed.Cancel();
            _closed.Dispose();
        };
        _refreshTimer.Tick += (_, _) => Refresh();
        _l10n.LanguageChanged += ApplyLocalization;
    }

    /// <summary>
    /// Updates interface labels and immediately refreshes values that also depend on the language
    /// </summary>
    private void ApplyLocalization()
    {
        Title = _l10n["diag.title"];
        UptimeLabel.Text = _l10n["diag.uptime"];
        MemoryLabel.Text = _l10n["diag.memory"];
        ResponsivenessLabel.Text = _l10n["diag.ui"];
        HotkeysLabel.Text = _l10n["diag.hotkeys"];
        OcrLabel.Text = _l10n["sec.ocr"];
        HistoryLabel.Text = _l10n["diag.history.title"];
        OperationsLabel.Text = _l10n["diag.operations.title"];
        EventsLabel.Text = _l10n["diag.events"];
        ProbeButton.Content = _l10n["diag.ocr.check"];
        ExportButton.Content = _l10n["diag.export"];
        CloseButton.Content = _l10n["dialog.close"];
        Refresh();
    }

    /// <summary>
    /// Renders a single diagnostics snapshot, including pending UI delays, OCR readiness and outcomes, and newest events first
    /// </summary>
    private void Refresh()
    {
        var state = _diagnostics.Snapshot();
        UptimeText.Text = FormatUptime(state.Uptime);
        MemoryText.Text = Format("diag.memory.value", state.WorkingSetBytes / (1024d * 1024)) +
            Environment.NewLine + Format("diag.managed", state.ManagedBytes / (1024d * 1024));
        ResponsivenessText.Text = state.UiLast is { } last && state.UiMax is { } max
            ? Format("diag.ui.samples", (long)last.TotalMilliseconds, (long)max.TotalMilliseconds, state.UiDelayedSamples, state.UiSamples)
            : _l10n["diag.ui.waiting"];
        if (state.UiP95 is { } p95)
        {
            ResponsivenessText.Text += Environment.NewLine + Format("diag.ui.window", state.UiWindowSamples,
                (long)p95.TotalMilliseconds);
        }
        if (state.UiPending is { } pending && pending >= AppDiagnostics.DelayThreshold)
        {
            ResponsivenessText.Text += Environment.NewLine + Format("diag.ui.pending", (long)pending.TotalMilliseconds);
        }

        HotkeysText.Text = Format("diag.hotkey.panel", HotkeyStatus(state.PanelHotkey)) + Environment.NewLine +
                           Format("diag.hotkey.screenshot", HotkeyStatus(state.ScreenshotHotkey));

        var ocrStatus = _probing ? _l10n["diag.ocr.checking"] : state.OcrProbe switch
        {
            DiagnosticOcrProbe.Completed when state.OcrEngines.Count > 0 =>
                string.Join(Environment.NewLine, state.OcrEngines.Select(engine =>
                    Format("diag.ocr.engine", EngineName(engine.Engine),
                        _l10n[engine.Ready ? "diag.status.ready" : "diag.status.unavailable"]))),
            DiagnosticOcrProbe.Completed => _l10n["diag.ocr.noengines"],
            DiagnosticOcrProbe.Failed => _l10n["diag.ocr.failed"],
            _ => _l10n["diag.ocr.unchecked"]
        };
        OcrText.Text = $"{ocrStatus}{Environment.NewLine}{Format("diag.ocr.totals", state.OcrSucceeded, state.OcrNoText, state.OcrFailed)}";

        var lastSaved = state.History.LastSuccessfulSaveAge is { } age
            ? Format("diag.history.lastSave", FormatUptime(age))
            : _l10n["diag.history.noSave"];
        HistoryText.Text = HistoryStatus(state.History.Status) + Environment.NewLine + lastSaved;

        OperationsText.Text = state.RecentOperations.Count == 0 ? _l10n["diag.operations.empty"] :
            string.Join(Environment.NewLine, state.RecentOperations.Reverse().Select(entry =>
                Format("diag.operations.item", FormatUptime(entry.SinceStart), _l10n[$"diag.stage.{entry.Stage}"],
                    _l10n[$"diag.reason.{entry.Reason}"], (long)entry.Duration.TotalMilliseconds)));

        EventsText.Text = state.RecentEvents.Count == 0 ? _l10n["diag.events.empty"] :
            string.Join(Environment.NewLine, state.RecentEvents.Reverse().Select(entry =>
                Format("diag.events.item", FormatUptime(entry.SinceStart), EventLabel(entry.Kind))));
    }

    /// <summary>
    /// Formats elapsed time in whole seconds for uptime and event timestamps
    /// </summary>
    /// <param name="uptime">Elapsed time to display</param>
    /// <returns>Duration formatted in constant time-span notation with whole seconds</returns>
    private static string FormatUptime(TimeSpan uptime) => TimeSpan.FromSeconds((long)uptime.TotalSeconds).ToString("c");

    /// <summary>Maps the history persistence reading to a localized diagnostic status.</summary>
    /// <param name="status">State reported by history persistence</param>
    /// <returns>Localized description of the current history state</returns>
    private string HistoryStatus(HistoryPersistenceStatus status) => _l10n[status switch
    {
        HistoryPersistenceStatus.NotLoaded => "diag.history.notLoaded",
        HistoryPersistenceStatus.Ready => "diag.history.ready",
        HistoryPersistenceStatus.RecoveryPreview => "diag.history.recoveryPreview",
        HistoryPersistenceStatus.LoadFailed => "diag.history.loadFailed",
        HistoryPersistenceStatus.Saved => "diag.history.saved",
        HistoryPersistenceStatus.CleaningUp => "diag.history.cleaningUp",
        HistoryPersistenceStatus.CleanupPending => "diag.history.cleanupPending",
        HistoryPersistenceStatus.WriteFailed => "diag.history.writeFailed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
    }];

    /// <summary>
    /// Maps platform hook readiness to the localized status shown beside each shortcut
    /// </summary>
    /// <param name="status">Current registration state for a hotkey</param>
    /// <returns>Localized shortcut readiness label, with an unknown label for an unrecognized status</returns>
    private string HotkeyStatus(DiagnosticHotkeyStatus status) => _l10n[status switch
    {
        DiagnosticHotkeyStatus.Ready => "diag.status.ready",
        DiagnosticHotkeyStatus.Disabled => "diag.status.disabled",
        DiagnosticHotkeyStatus.Unavailable => "diag.status.unavailable",
        _ => "diag.status.unknown"
    }];

    /// <summary>
    /// Provides the localized description for each recorded diagnostic event kind
    /// </summary>
    /// <param name="kind">Event kind stored in the diagnostic journal</param>
    /// <returns>Localized label for the recorded event category</returns>
    private string EventLabel(DiagnosticEventKind kind) => _l10n[kind switch
    {
        DiagnosticEventKind.UiDelayed => "diag.event.ui",
        DiagnosticEventKind.HotkeysChanged => "diag.event.hotkey",
        DiagnosticEventKind.OcrProbeCompleted => "diag.event.ocr.completed",
        DiagnosticEventKind.OcrProbeFailed => "diag.event.ocr.failed",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    }];

    /// <summary>
    /// Returns a display name for a known OCR backend without including machine-specific backend details
    /// </summary>
    /// <param name="engine">Backend identity reported by diagnostics</param>
    /// <returns>Product name for the specified OCR engine</returns>
    private string EngineName(DiagnosticOcrEngine engine) => engine switch
    {
        DiagnosticOcrEngine.AppleVision => "Apple Vision",
        DiagnosticOcrEngine.BuiltIn => "PP-OCRv5",
        DiagnosticOcrEngine.Windows => "Windows OCR",
        _ => throw new ArgumentOutOfRangeException(nameof(engine), engine, null)
    };

    /// <summary>
    /// Formats a translated template using the current culture
    /// </summary>
    /// <param name="key">Translation key for the format string</param>
    /// <param name="args">Values substituted into the selected template</param>
    /// <returns>Localized text with the supplied values formatted into the template</returns>
    private string Format(string key, params object[] args) => string.Format(_l10n[key], args);

    /// <summary>
    /// Runs one bounded readiness check on demand and suppresses late updates after the diagnostics window closes
    /// </summary>
    /// <param name="sender">Probe button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private async void Probe_Click(object? sender, RoutedEventArgs e)
    {
        if (_probing || _lifetime.IsCancellationRequested)
        {
            return;
        }

        _probing = true;
        ProbeButton.IsEnabled = false;
        Refresh();
        var started = _diagnostics.Timestamp();
        var reason = DiagnosticReason.Failed;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        request.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            var probe = _ocr.ProbeAsync(request.Token);
            IReadOnlyList<OcrEngineStatus> results;
            try
            {
                results = await probe.WaitAsync(request.Token);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                _ = probe.ContinueWith(
                    continuationFunction: static task => _ = task.Exception,
                    cancellationToken: CancellationToken.None,
                    continuationOptions: TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                    scheduler: TaskScheduler.Default);
                throw;
            }
            request.Token.ThrowIfCancellationRequested();
            _diagnostics.StoreOcrReadiness(results);
            reason = DiagnosticReason.Completed;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            reason = _lifetime.IsCancellationRequested ? DiagnosticReason.Cancelled : DiagnosticReason.TimedOut;
            if (reason == DiagnosticReason.TimedOut)
            {
                _diagnostics.StoreOcrReadiness(null);
            }
        }
        catch (Exception)
        {
            if (!_lifetime.IsCancellationRequested)
            {
                _diagnostics.StoreOcrReadiness(null);
            }
        }
        finally
        {
            _diagnostics.RecordOperation(DiagnosticStage.OcrProbe, reason, started);
            _probing = false;
            if (!_lifetime.IsCancellationRequested)
            {
                ProbeButton.IsEnabled = true;
                Refresh();
            }
        }
    }

    /// <summary>
    /// Prompts for a JSON destination, writes a diagnostic snapshot, and reports the result while the window remains open
    /// </summary>
    /// <param name="sender">Export button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private async void Export_Click(object? sender, RoutedEventArgs e)
    {
        ExportButton.IsEnabled = false;
        ActionStatus.Text = string.Empty;
        try
        {
            using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = _l10n["diag.export"],
                SuggestedFileName = "ClipboardPal-diagnostics.json",
                DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }]
            });
            if (file is null || _lifetime.IsCancellationRequested)
            {
                return;
            }

            // Prepare the small snapshot before opening the destination. The selected storage provider may
            // expose a non-seekable stream, so give it one complete snapshot rather than seeking on it.
            using var report = new MemoryStream();
            _diagnostics.WriteReport(report);
            report.Position = 0;
            await using (var destination = await file.OpenWriteAsync())
            {
                _lifetime.ThrowIfCancellationRequested();
                if (destination.CanSeek)
                {
                    destination.SetLength(0);
                }
                await report.CopyToAsync(destination, _lifetime);
            }
            if (!_lifetime.IsCancellationRequested)
            {
                ActionStatus.Text = _l10n["diag.export.saved"];
            }
        }
        catch (Exception)
        {
            if (!_lifetime.IsCancellationRequested)
            {
                ActionStatus.Text = _l10n["diag.export.failed"];
            }
        }
        finally
        {
            if (!_lifetime.IsCancellationRequested)
            {
                ExportButton.IsEnabled = true;
            }
        }
    }

    /// <summary>
    /// Closes the diagnostics window and lets its lifetime handlers stop refresh and cancel pending work
    /// </summary>
    /// <param name="sender">Close button that raised the event</param>
    /// <param name="e">Routed click event</param>
    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}
