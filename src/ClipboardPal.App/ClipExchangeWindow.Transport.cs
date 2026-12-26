using System.Net;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;

namespace ClipboardPal;

internal partial class ClipExchangeWindow
{
    internal Func<IReadOnlyList<IPAddress>> ListAddresses { get; set; } = LanExchange.GetLocalAddresses;
    internal Func<IPAddress, byte[], Action<string>, Func<IPAddress, CancellationToken, Task<bool>>,
        CancellationToken, Task<bool>> SendDirect { get; set; } = LanExchange.SendAsync;
    internal Func<string, CancellationToken, Task<byte[]?>> ReceiveDirect { get; set; } = LanExchange.ReceiveAsync;
    internal WebDavExchange Server { get; set; } = new();
    internal Func<bool, CancellationToken, Task<string?>>? PickFile { get; set; }

    /// <summary>Validates a destination before the password prompt and rechecks ownership at publication.</summary>
    /// <param name="token">Cancellation token for the current exchange attempt</param>
    /// <returns>Localization key for the transfer or review outcome, or null when the picker or password prompt is dismissed</returns>
    private async Task<string?> TransferAsync(CancellationToken token)
    {
        if (!PasswordProtection.IsSupported)
        {
            return "exchange.unsupported";
        }
        var channel = SelectedChannel;
        var folder = ServerFolder.Text?.Trim() ?? string.Empty;
        var user = ServerUser.Text ?? string.Empty;
        var secret = ServerSecret.Text ?? string.Empty;
        var remoteId = ObjectCode.Text?.Trim() ?? string.Empty;
        var address = LocalAddress.SelectedItem as IPAddress;
        var pairing = PairCode.Text?.Trim() ?? string.Empty;
        string? path = null;
        if (_received is null)
        {
            if (channel == Channel.Server && (!WebDavExchange.IsCollection(folder) ||
                (!Sending && !WebDavExchange.IsCode(remoteId)) || !WebDavExchange.IsValidCredentials(user, secret)))
            {
                return "exchange.fields";
            }
            if (channel == Channel.Network && (Sending ? address is null : !LanExchange.IsValidCode(pairing)))
            {
                return Sending ? "exchange.noNetwork" : "exchange.fields";
            }
            if (channel == Channel.File)
            {
                path = await (PickFile ?? ChooseFileAsync)(Sending, token);
                if (path is null)
                {
                    return null;
                }
                if (!Path.IsPathFullyQualified(path) || !CaptureDestination.HasExtension(path, "clipshare"))
                {
                    return "exchange.fields";
                }
            }
        }
        token.ThrowIfCancellationRequested();

        if (_outgoing is { } text)
        {
            var password = await AskPassword(this, _loc, true, token);
            if (password is null)
            {
                return null;
            }
            if (secret.Length > 0 && password == secret)
            {
                return "exchange.separate";
            }
            var encrypted = await Task.Run(() => ClipExchange.Pack(
                text: text,
                password: password,
                now: DateTimeOffset.UtcNow,
                token: token), token);
            token.ThrowIfCancellationRequested();
            if (!_current())
            {
                return "exchange.stopped";
            }
            switch (channel)
            {
                case Channel.File:
                    await Task.Run(() => WriteFileAsync(path!, encrypted, token), token);
                    _finished = true;
                    return "exchange.fileSaved";
                case Channel.Network:
                    var accepted = await Task.Run(() => SendDirect(address!, encrypted,
                        code => Dispatcher.UIThread.Post(() => ShowCode(code, token)), ConfirmAsync, token), token);
                    _finished = accepted;
                    return accepted ? "exchange.sent" : "exchange.declined";
                case Channel.Server:
                    var code = WebDavExchange.NewCode();
                    _transmitting = true;
                    try
                    {
                        await Server.PutAsync(
                            collection: folder,
                            code: code,
                            envelope: encrypted,
                            user: user,
                            password: secret,
                            token: token);
                    }
                    catch (HttpRequestException error) when ((int?)error.StatusCode is >= 300 and < 500)
                    {
                        // A rejection permits changing the destination. Do not offer a nonexistent file.
                        _transmitting = false;
                        throw;
                    }
                    catch (Exception)
                    {
                        // Keep the identifier for a manual check, including after a cancelled response.
                        _finished = true;
                        ShowCode(code, token);
                        throw;
                    }
                    _finished = true;
                    ShowCode(code, token);
                    return "exchange.uploaded";
                default:
                    throw new InvalidOperationException();
            }
        }

        // Retain the encrypted message for a password retry. Never fetch the same one-shot offer twice.
        var payload = _received ?? channel switch
        {
            Channel.File => await Task.Run(() => ReadFileAsync(path!, token), token),
            Channel.Network => await ReceiveDirect(pairing, token),
            Channel.Server => await Server.GetAsync(
                collection: folder,
                code: remoteId,
                user: user,
                password: secret,
                token: token),
            _ => throw new InvalidOperationException()
        };
        token.ThrowIfCancellationRequested();
        if (payload is null)
        {
            return "exchange.declined";
        }
        _received = payload;
        var input = await AskPassword(this, _loc, false, token);
        if (input is null)
        {
            return null;
        }
        var message = await Task.Run(() => ClipExchange.Unpack(
            envelope: payload,
            password: input,
            now: DateTimeOffset.UtcNow,
            token: token), token);
        token.ThrowIfCancellationRequested();
        if (!_current())
        {
            return "exchange.stopped";
        }
        _review = message;
        _received = null;
        PreviewText.Text = message.Text;
        MessageFrame.IsVisible = true;
        return "exchange.review";
    }

    /// <summary>Shows the identifier only while its owning operation is current.</summary>
    /// <param name="code">Network invitation or server object identifier available to copy</param>
    /// <param name="token">Cancellation token identifying the attempt that produced the code</param>
    private void ShowCode(string code, CancellationToken token)
    {
        if (_closed || (token.IsCancellationRequested && !_finished) || _operation?.Token != token)
        {
            return;
        }
        Offer.IsVisible = true;
        OfferHint.Text = _loc[SelectedChannel == Channel.Server ? "exchange.remote" : "exchange.invite"];
        CopyCode.Content = _loc["exchange.copyCode"];
        OutgoingCode.Text = code;
        SourceFields.IsVisible = false;
        Status.Text = null;
    }

    /// <summary>Requires a new click on the sender before any encrypted content leaves for this peer.</summary>
    /// <param name="peer">Peer address shown for sender approval</param>
    /// <param name="token">Cancellation token for the pending peer request</param>
    /// <returns>True if the sender approved the peer and the exchange still owns the request</returns>
    private async Task<bool> ConfirmAsync(IPAddress peer, CancellationToken token)
    {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_closed || !_current() || token.IsCancellationRequested || _operation is null)
            {
                answer.TrySetResult(false);
                return;
            }
            _consent = answer;
            PeerPrompt.Text = string.Format(_loc["exchange.peer"], peer);
            ApprovePeer.IsVisible = true;
            ApprovePeer.BringIntoView();
        }, DispatcherPriority.Normal, token);
        var accepted = await answer.Task.WaitAsync(token);
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _consent = null;
            ApprovePeer.IsVisible = false;
            _transmitting = accepted && !_closed && !token.IsCancellationRequested && _current();
            return _transmitting;
        }, DispatcherPriority.Normal, token);
    }

    /// <summary>Requests a local destination. The final atomic move rejects all overwrites.</summary>
    /// <param name="send">Whether to choose a destination for an export instead of an existing transfer to open</param>
    /// <param name="token">Cancellation token for waiting on the native picker</param>
    /// <returns>Local path selected by the user, or null if the picker is dismissed</returns>
    private async Task<string?> ChooseFileAsync(bool send, CancellationToken token)
    {
        var fileType = new FilePickerFileType("ClipboardPal") { Patterns = ["*.clipshare"] };
        if (send)
        {
            using var file = await CaptureDestination.AwaitPickerAsync(StorageProvider.SaveFilePickerAsync(
                new FilePickerSaveOptions
                {
                    Title = _loc["exchange.file"],
                    DefaultExtension = "clipshare",
                    SuggestedFileName = CaptureDestination.FileName("clipshare"),
                    FileTypeChoices = [fileType]
                }), token);
            return file is null ? null : file.TryGetLocalPath() ?? throw new NotSupportedException();
        }
        using var selection = await CaptureDestination.AwaitPickerAsync(PickOneAsync(), token);
        return selection is null ? null : selection.TryGetLocalPath() ?? throw new NotSupportedException();

        /// <summary>Adapts the single-file picker to the existing late-result disposal helper.</summary>
        async Task<IStorageFile?> PickOneAsync()
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = _loc["exchange.file"], AllowMultiple = false, FileTypeFilter = [fileType]
            });
            return files.FirstOrDefault();
        }
    }

    /// <summary>Stages only ciphertext and never asks the picker to replace another transfer.</summary>
    /// <param name="path">Local destination selected for this transfer</param>
    /// <param name="payload">Encrypted bytes to stage for publication</param>
    /// <param name="token">Cancellation token for writing the staged transfer</param>
    private static async Task WriteFileAsync(string path, byte[] payload, CancellationToken token)
    {
        using var source = new MemoryStream(payload, writable: false);
        await CaptureDestination.WriteLocalAsync(
            path: path,
            source: source,
            overwrite: false,
            token: token).ConfigureAwait(false);
    }

    /// <summary>Bounds reads independently of the size reported by the file system.</summary>
    /// <param name="path">Local transfer file to read</param>
    /// <param name="token">Cancellation token for the bounded read</param>
    /// <returns>Encrypted transfer bytes accepted within the exchange size limit</returns>
    private static async Task<byte[]> ReadFileAsync(string path, CancellationToken token)
    {
        await using var stream = new FileStream(
            path: path,
            mode: FileMode.Open,
            access: FileAccess.Read,
            share: FileShare.Read,
            bufferSize: 8192,
            useAsync: true);
        return await ClipExchange.ReadAsync(stream, token).ConfigureAwait(false);
    }
}
