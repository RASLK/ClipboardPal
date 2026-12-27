using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Services;

namespace ClipboardPal;

/// <summary>Shows differences between two immutable snapshots in their selection order.</summary>
internal partial class TextComparisonWindow : Window
{
    private readonly string _first;
    private readonly string _second;
    private readonly ILocalizationService _l10n;
    private CancellationTokenSource? _request;
    private bool _open;

    /// <summary>Creates a read-only comparison window for the first and second selected texts.</summary>
    public TextComparisonWindow(string first, string second, ILocalizationService l10n)
    {
        _first = first;
        _second = second;
        _l10n = l10n;
        InitializeComponent();
        Title = Header.Text = l10n["tools.compare.title"];
        FirstHeader.Text = l10n["tools.compare.first"];
        SecondHeader.Text = l10n["tools.compare.second"];
        CloseButton.Content = l10n["dialog.close"];
        AutomationProperties.SetName(ModeChoice, l10n["tools.compare.mode"]);
        AutomationProperties.SetName(Differences, l10n["tools.compare.result"]);
        ModeChoice.ItemsSource = new[] { l10n["tools.compare.lines"], l10n["tools.compare.json"] };
        ModeChoice.SelectedIndex = 0;
        Opened += async (_, _) =>
        {
            _open = true;
            ModeChoice.Focus();
            await CompareAsync();
        };
        Closed += (_, _) =>
        {
            _open = false;
            _request?.Cancel();
        };
    }

    /// <summary>Restarts the comparison when the user changes the interpretation of both sources.</summary>
    private async void Mode_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_open)
        {
            await CompareAsync();
        }
    }

    /// <summary>Runs a cancellable comparison and publishes only the result for the current mode.</summary>
    private async Task CompareAsync()
    {
        _request?.Cancel();
        using var request = new CancellationTokenSource();
        _request = request;
        var mode = ModeChoice.SelectedIndex == 1 ? TextComparisonMode.Json : TextComparisonMode.Lines;
        ModeHint.Text = _l10n[mode == TextComparisonMode.Json ? "tools.compare.jsonHint" : "tools.compare.linesHint"];
        Differences.ItemsSource = null;
        Status.Text = _l10n["tools.compare.working"];
        RunButton.Content = _l10n["dialog.cancel"];
        RunButton.IsVisible = true;
        var token = request.Token;
        try
        {
            var result = await Task.Run(() => TextComparison.Compare(_first, _second, mode, token), token);
            token.ThrowIfCancellationRequested();
            if (_open && ReferenceEquals(_request, request))
            {
                ShowResult(result);
                RunButton.IsVisible = false;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (_open && ReferenceEquals(_request, request))
            {
                Status.Text = _l10n["tools.compare.cancelled"];
                RunButton.Content = _l10n["tools.compare.retry"];
            }
        }
        finally
        {
            if (ReferenceEquals(_request, request))
            {
                _request = null;
            }
        }
    }

    /// <summary>Renders bounded comparison details and a localized explanation of the result.</summary>
    private void ShowResult(TextComparisonResult result)
    {
        Differences.ItemsSource = result.Differences;
        Status.Text = result.Status switch
        {
            TextComparisonStatus.Equal => _l10n["tools.compare.equal"],
            TextComparisonStatus.Different => string.Format(
                _l10n[result.HasMoreDifferences ? "tools.compare.partial" : "tools.compare.different"], result.Differences.Count),
            TextComparisonStatus.InputTooLarge => string.Format(_l10n["tools.compare.large"], TextComparison.MaxInputLength),
            TextComparisonStatus.TooManyLinePairs => _l10n["tools.compare.complex"],
            TextComparisonStatus.InvalidFirstJson => _l10n["tools.compare.invalidFirst"],
            TextComparisonStatus.InvalidSecondJson => _l10n["tools.compare.invalidSecond"],
            TextComparisonStatus.DuplicateFirstJsonKey => _l10n["tools.compare.duplicateFirst"],
            TextComparisonStatus.DuplicateSecondJsonKey => _l10n["tools.compare.duplicateSecond"],
            TextComparisonStatus.JsonExponentOutOfRange => _l10n["tools.compare.exponent"],
            _ => throw new ArgumentOutOfRangeException(nameof(result))
        };
    }

    /// <summary>Cancels a running comparison or starts it again after cancellation.</summary>
    private async void Run_Click(object? sender, RoutedEventArgs e)
    {
        if (_request is { } active)
        {
            active.Cancel();
        }
        else if (_open)
        {
            await CompareAsync();
        }
    }

    /// <summary>Dismisses the window and cancels pending comparison work.</summary>
    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Allows Escape to dismiss the window when it reaches the root.</summary>
    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }
}
