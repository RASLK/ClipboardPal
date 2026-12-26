using System.Net;
using System.Security.Cryptography;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal;

/// <summary>One explicit, cancellable exchange. A received message always stops at a review step.</summary>
internal partial class ClipExchangeWindow : Window
{
    private enum Channel { File, Network, Server }

    private readonly ILocalizationService _loc;
    private readonly IClipboardWatcher _clipboard;
    private CancellationTokenSource? _copyOwner;
    private readonly string? _outgoing;
    private readonly Func<bool> _current;
    private readonly Func<SharedText, CancellationToken, Task<ClipImportResult>> _import;
    private CancellationTokenSource? _operation;
    private TaskCompletionSource<bool>? _consent;
    private SharedText? _review;
    private byte[]? _received;
    private bool _finished;
    private bool _closed;
    private bool _committing;
    private bool _transmitting;
    private bool Sending => _outgoing is not null;
    private Channel SelectedChannel => (Channel)Route.SelectedIndex;
    internal Task Pending { get; private set; } = Task.CompletedTask;
    internal Task PendingCodeCopy { get; private set; } = Task.CompletedTask;
    internal Func<Window, ILocalizationService, bool, CancellationToken, Task<string?>> AskPassword { get; set; }
        = PasswordPromptWindow.RequestAsync;

    /// <summary>Builds a review surface for one selected text or an empty inbox. No transport is opened here.</summary>
    /// <param name="loc">Localization service used for the exchange controls</param>
    /// <param name="text">Selected text to send, or null for a receive-only window</param>
    /// <param name="current">Callback that checks whether this window still owns the exchange</param>
    /// <param name="import">Callback that imports a message after the user reviews and approves it</param>
    /// <param name="clipboard">Clipboard access used when the user explicitly copies an exchange code</param>
    internal ClipExchangeWindow(ILocalizationService loc, string? text, Func<bool> current,
        Func<SharedText, CancellationToken, Task<ClipImportResult>> import, IClipboardWatcher clipboard)
    {
        InitializeComponent();
        _loc = loc;
        _clipboard = clipboard;
        _outgoing = text;
        _current = current;
        _import = import;
        Title = Header.Text = loc[Sending ? "exchange.out" : "exchange.in"];
        PrivacyNote.Text = loc["exchange.privacy"];
        PreviewTitle.Text = loc["exchange.preview"];
        PreviewText.Text = text;
        MessageFrame.IsVisible = Sending;
        NetworkLabel.Text = loc[Sending ? "exchange.interface" : "exchange.code"];
        HostLabel.Text = loc["exchange.folder"];
        ServerFolder.Watermark = "https://…/";
        ServerUser.Watermark = loc["exchange.user"];
        ServerSecret.Watermark = loc["exchange.secret"];
        ObjectCode.Watermark = loc["exchange.code"];
        ObjectCode.IsVisible = !Sending;
        LocalAddress.IsVisible = Sending;
        PairCode.IsVisible = !Sending;
        ApprovePeer.Content = loc["exchange.allow"];
        ChangeSource.Content = loc["exchange.changeSource"];
        ApprovePeer.IsVisible = false;
        AutomationProperties.SetName(Route, loc["exchange.route"]);
        AutomationProperties.SetName(ServerUser, ServerUser.Watermark);
        AutomationProperties.SetName(ServerSecret, ServerSecret.Watermark);
        AutomationProperties.SetName(ObjectCode, ObjectCode.Watermark);
        AutomationProperties.SetLabeledBy(PreviewText, PreviewTitle);
        AutomationProperties.SetLabeledBy(ServerFolder, HostLabel);
        AutomationProperties.SetLabeledBy(LocalAddress, NetworkLabel);
        AutomationProperties.SetLabeledBy(PairCode, NetworkLabel);
        AutomationProperties.SetLabeledBy(OutgoingCode, OfferHint);
        Route.ItemsSource = new[] { loc["exchange.file"], loc["exchange.lan"], loc["exchange.server"] };
        Route.SelectionChanged += (_, _) => SelectRoute();
        Route.SelectedIndex = 0;
        Refresh();
    }

    /// <summary>Forgets all previously entered credentials and addresses when switching channels.</summary>
    private void SelectRoute()
    {
        ServerSecret.Text = ServerUser.Text = ServerFolder.Text = ObjectCode.Text = PairCode.Text = null;
        Status.Text = null;
        ServerFields.IsVisible = SelectedChannel == Channel.Server;
        LanFields.IsVisible = SelectedChannel == Channel.Network;
        RouteHint.Text = _loc[SelectedChannel switch
        {
            Channel.Network => Sending ? "exchange.lanOut" : "exchange.lanIn",
            Channel.Server => "exchange.webHint",
            _ => Sending ? "exchange.fileOut" : "exchange.fileIn"
        }];
        if (LanFields.IsVisible && Sending)
        {
            try
            {
                var addresses = ListAddresses();
                LocalAddress.ItemsSource = addresses;
                LocalAddress.SelectedIndex = addresses.Count == 0 ? -1 : 0;
                if (addresses.Count == 0)
                {
                    Status.Text = _loc["exchange.noNetwork"];
                }
            }
            catch (Exception)
            {
                LocalAddress.ItemsSource = null;
                Status.Text = _loc["exchange.noNetwork"];
            }
        }
        Refresh();
    }

    /// <summary>Only presents valid next actions. In particular no Enter key can confirm a newly received text.</summary>
    private void Refresh()
    {
        var busy = _operation is not null;
        var ready = _review is not null;
        SourceFields.IsVisible = !_finished && !ready && _received is null && !Offer.IsVisible;
        SourceFields.IsEnabled = !busy;
        ChangeSource.IsVisible = !Sending && !_finished && !busy && (ready || _received is not null);
        DismissButton.Content = _loc[busy && !_committing ? "dialog.cancel" : "dialog.close"];
        ProceedButton.IsVisible = !_finished && !busy;
        ActionText.Text = _loc[ready ? "exchange.import" : _received is not null ? "password.open" :
            Sending ? "exchange.encrypt" : "exchange.fetch"];
    }

    /// <summary>Forgets one local receipt without contacting the source or adding a clip.</summary>
    /// <param name="sender">Control that requests a different source</param>
    /// <param name="args">Routed click event</param>
    private void ChangeSource_Click(object? sender, RoutedEventArgs args)
    {
        if (!Sending && !_closed && !_finished && _operation is null)
        {
            ForgetReceipt();
            SelectRoute();
            Route.Focus();
        }
    }

    /// <summary>Releases both a password retry and a decrypted review.</summary>
    private void ForgetReceipt()
    {
        _received = null;
        _review = null;
        PreviewText.Text = null;
        MessageFrame.IsVisible = false;
    }

    /// <summary>Only a separate user action can publish the current invitation to the system clipboard.</summary>
    /// <param name="sender">Control that requests a copy of the displayed code</param>
    /// <param name="args">Routed click event</param>
    private void CopyCode_Click(object? sender, RoutedEventArgs args)
    {
        if (!_closed && Offer.IsVisible && PendingCodeCopy.IsCompleted && _current() &&
            OutgoingCode.Text is { Length: > 0 } code)
        {
            PendingCodeCopy = CopyCodeAsync(code);
        }
    }

    /// <summary>Bounds a clipboard write independently of a peer waiting for approval.</summary>
    /// <param name="code">Invitation or server object identifier currently displayed for this transfer</param>
    private async Task CopyCodeAsync(string code)
    {
        using var owner = new CancellationTokenSource();
        _copyOwner = owner;
        CopyCode.IsEnabled = false;
        var confirmed = false;
        try
        {
            confirmed = await ClipExchange.CopyCodeAsync(_clipboard, code, owner.Token);
        }
        catch (Exception)
        {
            // Never disclose a platform error, clipboard data or the invitation in diagnostics.
        }
        finally
        {
            _copyOwner = null;
            if (!_closed)
            {
                CopyCode.IsEnabled = true;
                if (OutgoingCode.Text == code)
                {
                    CopyCode.Content = _loc[confirmed ? "exchange.copied" : "exchange.copyUnconfirmed"];
                }
            }
        }
    }

    /// <summary>Rejects repeated commands until the prior request has released all its resources.</summary>
    /// <param name="sender">Control that starts the next step of the exchange</param>
    /// <param name="args">Routed click event</param>
    private void Proceed_Click(object? sender, RoutedEventArgs args)
    {
        if (!_closed && !_finished && _operation is null && Pending.IsCompleted && _current())
        {
            Pending = ExecuteAsync();
        }
    }

    /// <summary>Performs one review transition and reports only predefined outcomes, never raw exception text.</summary>
    private async Task ExecuteAsync()
    {
        using var owner = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        _operation = owner;
        var token = owner.Token;
        Refresh();
        Status.Text = _loc["exchange.working"];
        try
        {
            string? outcome;
            if (_review is not null)
            {
                _committing = true;
                var result = await _import(_review, token);
                if (result == ClipImportResult.Expired)
                {
                    ForgetReceipt();
                }
                _finished = result is ClipImportResult.Saved or ClipImportResult.AlreadyPresent;
                outcome = result switch
                {
                    ClipImportResult.Saved => "exchange.saved",
                    ClipImportResult.AlreadyPresent => "exchange.duplicate",
                    ClipImportResult.Full => "exchange.full",
                    ClipImportResult.Expired => "exchange.expired",
                    ClipImportResult.SaveUnconfirmed => "exchange.pending",
                    _ => "exchange.blocked"
                };
            }
            else
            {
                outcome = await TransferAsync(token);
            }
            if (!_closed)
            {
                Status.Text = outcome is null ? null : _loc[outcome];
            }
        }
        catch (Exception error)
        {
            if (!_closed)
            {
                if (!Sending && !_committing && error is ExchangeExpiredException or InvalidDataException)
                {
                    ForgetReceipt();
                }
                Status.Text = _loc[error switch
                {
                    _ when _committing => "exchange.pending",
                    _ when _transmitting => "exchange.uncertain",
                    ExchangeExpiredException => "exchange.expired",
                    CryptographicException or InvalidDataException => "exchange.invalid",
                    OperationCanceledException when owner.IsCancellationRequested => "exchange.stopped",
                    OperationCanceledException or TimeoutException => "exchange.timeout",
                    ArgumentException => "exchange.fields",
                    _ => "exchange.failed"
                }];
            }
        }
        finally
        {
            _operation = null;
            _committing = _transmitting = false;
            _consent = null;
            if (!_closed)
            {
                ServerSecret.Text = null;
                ApprovePeer.IsVisible = false;
                PeerPrompt.Text = null;
                if (SelectedChannel != Channel.Server)
                {
                    _copyOwner?.Cancel();
                    Offer.IsVisible = false;
                    OutgoingCode.Text = null;
                }
                Refresh();
            }
        }
    }

    /// <summary>Unblocks only the pending peer request.</summary>
    /// <param name="sender">Control that approves the displayed peer</param>
    /// <param name="args">Routed click event</param>
    private void Approve_Click(object? sender, RoutedEventArgs args) => _consent?.TrySetResult(true);

    /// <summary>Dismisses a pending peer first, otherwise cancels the transfer or closes an idle window.</summary>
    /// <param name="sender">Control that declines or closes the current step</param>
    /// <param name="args">Routed click event</param>
    private void Dismiss_Click(object? sender, RoutedEventArgs args)
    {
        if (_consent?.TrySetResult(false) == true)
        {
            return;
        }
        if (_operation is not null && !_committing)
        {
            _operation.Cancel();
            return;
        }
        Close();
    }

    /// <summary>Escape never commits a transfer.</summary>
    /// <param name="e">Key notification checked for an unhandled Escape press</param>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape)
        {
            e.Handled = true;
            Dismiss_Click(this, new RoutedEventArgs());
        }
    }

    /// <summary>
    /// Turns a normal close during PUT into cancellation so a possibly created object remains identifiable
    /// </summary>
    /// <param name="e">Close request that may be deferred while the server outcome is unknown</param>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (e.CloseReason is WindowCloseReason.WindowClosing or WindowCloseReason.Undefined &&
            _transmitting && SelectedChannel == Channel.Server && _operation is { } owner && _current())
        {
            e.Cancel = true;
            owner.Cancel();
        }
        base.OnClosing(e);
    }

    /// <summary>Clears the preview and cancels outstanding transport work before notifying the owner.</summary>
    /// <param name="e">Window closure notification</param>
    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _copyOwner?.Cancel();
        _operation?.Cancel();
        _consent?.TrySetResult(false);
        _review = null;
        _received = null;
        ServerSecret.Text = ServerUser.Text = ServerFolder.Text = ObjectCode.Text = PairCode.Text = null;
        PreviewText.Text = OutgoingCode.Text = null;
        base.OnClosed(e);
    }
}
