using System.Net;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;
using ClipboardPal.Core.ViewModels;

namespace ClipboardPal.Tests;

public sealed partial class PanelInteractionTests
{
    /// <summary>Exchanges a selected card between independent histories without exporting any adjacent metadata.</summary>
    /// <param name="channel">File, direct peer, or WebDAV route exercised by both panels</param>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task ClipExchangeWorkflowRequiresReviewAndDoesNotPaste(int channel)
    {
        const string text = "  <strong>雪</strong>\r\nhttps://example.invalid/";
        var directory = Directory.CreateTempSubdirectory("clipshare-");
        var path = Path.Combine(directory.FullName, "sample.clipshare");
        var password = Guid.NewGuid().ToString();
        var server = new SampleShare();
        var source = SampleCards(2);
        source[1].Text = text;
        source[1].SourceApp = "Sample app";
        source[1].IsPinned = true;
        source[1].IsQueued = true;
        try
        {
            await WithPanelAsync(source, async (window, model, _, platform, token) =>
            {
                model.SelectItem(model.Items.Single(x => x.Id == source[1].Id));
                await OpenContextPaletteAsync(window, model.Loc["exchange.send"], token);
                Press(window, Key.Enter, PhysicalKey.Enter);
                var dialog = Assert.IsType<ClipExchangeWindow>(window.ExchangeWindow);
                try
                {
                    Assert.False(window.IsPanelOnScreen);
                    Assert.Equal(text, dialog.GetControl<TextBlock>("PreviewText").Text);
                    ConfigureShare(
                        dialog: dialog,
                        channel: channel,
                        server: server,
                        password: password,
                        path: path);
                    ClickExchange(dialog);
                    if (channel == 1)
                    {
                        await WaitForContextPaletteAsync(() => dialog.GetControl<Button>("ApprovePeer").IsVisible, token);
                        Assert.Null(server.Payload);
                        Assert.Contains("192.168.1.4", dialog.GetControl<TextBlock>("PeerPrompt").Text);
                        ClickExchange(dialog, "ApprovePeer");
                    }
                    await dialog.Pending.WaitAsync(token);
                    Assert.Equal(model.Loc[channel switch
                    {
                        1 => "exchange.sent",
                        2 => "exchange.uploaded",
                        _ => "exchange.fileSaved"
                    }], dialog.GetControl<TextBlock>("Status").Text);
                    Assert.Empty(platform.CopiedText);
                    Assert.Equal(0, platform.PasteCount);
                    Assert.Equal(2, model.Items.Count);
                    if (channel == 0)
                    {
                        Assert.True(File.Exists(path));
                        Assert.Single(directory.GetFiles());
                    }
                    if (channel == 2)
                    {
                        Assert.Equal(server.Code, dialog.GetControl<TextBlock>("OutgoingCode").Text);
                        ClickExchange(dialog, "CopyCode");
                        await dialog.PendingCodeCopy.WaitAsync(token);
                        Assert.Equal(server.Code, Assert.Single(platform.CopiedText));
                    }
                }
                finally
                {
                    dialog.Close();
                    await window.PendingExchange.WaitAsync(token);
                }
            }, budget: TimeSpan.FromSeconds(25));

            // A new cleared profile simulates the receiver, including an empty results page.
            await WithPanelAsync([], async (window, model, settings, platform, token) =>
            {
                settings.SaveDuplicates = true;
                settings.AutoPlainText = true;
                settings.FetchLinkPreview = true;
                await OpenContextPaletteAsync(window, model.Loc["exchange.receive"], token);
                Press(window, Key.Enter, PhysicalKey.Enter);
                var dialog = Assert.IsType<ClipExchangeWindow>(window.ExchangeWindow);
                try
                {
                    ConfigureShare(
                        dialog: dialog,
                        channel: channel,
                        server: server,
                        password: password,
                        path: path);
                    dialog.AskPassword = (_, _, _, _) => Task.FromResult<string?>(Guid.NewGuid().ToString());
                    ClickExchange(dialog);
                    await dialog.Pending.WaitAsync(token);
                    Assert.Equal(model.Loc["exchange.invalid"], dialog.GetControl<TextBlock>("Status").Text);
                    Assert.Empty(model.Items);
                    Assert.True(string.IsNullOrEmpty(dialog.GetControl<TextBlock>("PreviewText").Text));
                    dialog.AskPassword = (_, _, _, _) => Task.FromResult<string?>(password);
                    ClickExchange(dialog);
                    await dialog.Pending.WaitAsync(token);
                    Assert.Equal(text, dialog.GetControl<TextBlock>("PreviewText").Text);
                    Assert.Empty(model.Items);
                    Assert.Equal(channel == 0 ? 0 : 1, server.Reads);
                    Assert.Empty(platform.CopiedText);
                    dialog.KeyPress(
                        key: Key.Enter,
                        modifiers: RawInputModifiers.None,
                        physicalKey: PhysicalKey.Enter,
                        keySymbol: null);
                    dialog.KeyRelease(
                        key: Key.Enter,
                        modifiers: RawInputModifiers.None,
                        physicalKey: PhysicalKey.Enter,
                        keySymbol: null);
                    Assert.Empty(model.Items);

                    ClickExchange(dialog);
                    await dialog.Pending.WaitAsync(token);
                    Assert.Equal(model.Loc["exchange.saved"], dialog.GetControl<TextBlock>("Status").Text);
                    Assert.Empty(platform.CopiedText);
                    Assert.Equal(0, platform.PasteCount);
                    var item = Assert.Single(await new HistoryStore().LoadAsync(token));
                    Assert.Equal(text, item.Text);
                    Assert.NotEqual(source[1].Id, item.Id);
                    Assert.Null(item.Title);
                    Assert.Null(item.SourceApp);
                    Assert.Null(item.LinkUrl);
                    Assert.False(item.IsQueued);
                    Assert.False(item.IsPinned);
                    Assert.Equal(ClipImportResult.AlreadyPresent,
                        await model.ImportSharedTextAsync(new SharedText(Guid.NewGuid(), text, DateTimeOffset.UtcNow), token));
                    Assert.Single(model.Items);
                }
                finally
                {
                    dialog.Close();
                    await window.PendingExchange.WaitAsync(token);
                }
            }, budget: TimeSpan.FromSeconds(25));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Checks validation, recoverable rejection and an ambiguous response without issuing a second PUT.</summary>
    [Fact]
    public Task ClipExchangeWorkflowAllowsCorrectionsAndNeverRepeatsAnUncertainUpload() =>
        WithPanelAsync(SampleCards(1), async (window, model, _, platform, token) =>
        {
            await OpenContextPaletteAsync(window, model.Loc["exchange.send"], token);
            Press(window, Key.Enter, PhysicalKey.Enter);
            var dialog = Assert.IsType<ClipExchangeWindow>(window.ExchangeWindow);
            try
            {
                var server = new SampleShare();
                var password = Guid.NewGuid().ToString();
                ConfigureShare(
                    dialog: dialog,
                    channel: 2,
                    server: server,
                    password: password,
                    path: "");
                var prompts = 0;
                var requests = 0;
                dialog.AskPassword = (_, _, _, _) =>
                {
                    prompts++;
                    return Task.FromResult<string?>(password);
                };
                dialog.Server = new WebDavExchange(() => new ExchangeHandler((_, _) =>
                {
                    requests++;
                    return requests == 1
                        ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden))
                        : throw new HttpRequestException();
                }));
                var user = dialog.GetControl<TextBox>("ServerUser");
                var secret = dialog.GetControl<TextBox>("ServerSecret");
                var code = dialog.GetControl<TextBlock>("OutgoingCode");
                var route = dialog.GetControl<ComboBox>("Route");
                var status = dialog.GetControl<TextBlock>("Status");
                user.Text = "invalid:login";
                secret.Text = Guid.NewGuid().ToString();
                ClickExchange(dialog);
                await dialog.Pending.WaitAsync(token);
                Assert.Equal(0, prompts);
                Assert.Equal(0, requests);
                Assert.Equal(model.Loc["exchange.fields"], status.Text);
                Assert.False(code.IsEffectivelyVisible);
                Assert.True(route.IsEffectivelyVisible);
                user.Text = "synthetic";
                secret.Text = Guid.NewGuid().ToString();
                ClickExchange(dialog);
                await dialog.Pending.WaitAsync(token);
                Assert.Equal(1, requests);
                Assert.Equal(model.Loc["exchange.failed"], status.Text);
                Assert.False(code.IsEffectivelyVisible);
                Assert.True(route.IsEffectivelyVisible);
                secret.Text = Guid.NewGuid().ToString();
                ClickExchange(dialog);
                await dialog.Pending.WaitAsync(token);
                Assert.Equal(2, requests);
                Assert.Equal(model.Loc["exchange.uncertain"], status.Text);
                Assert.True(WebDavExchange.IsCode(code.Text));
                Assert.False(dialog.GetControl<Button>("ProceedButton").IsVisible);
                Assert.Empty(platform.CopiedText);
            }
            finally
            {
                dialog.Close();
                await window.PendingExchange.WaitAsync(token);
            }
        });

    /// <summary>
    /// Keeps the WebDAV identifier available after closing an in-flight upload with an unknown outcome
    /// </summary>
    [Fact]
    public Task ClipExchangeWorkflowCloseDuringUploadExposesTheCodeForManualVerification() =>
        WithPanelAsync(SampleCards(1), async (window, model, _, platform, token) =>
        {
            await OpenContextPaletteAsync(window, model.Loc["exchange.send"], token);
            Press(window, Key.Enter, PhysicalKey.Enter);
            var dialog = Assert.IsType<ClipExchangeWindow>(window.ExchangeWindow);
            var accepted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempts = 0;
            ConfigureShare(
                dialog: dialog,
                channel: 2,
                server: new SampleShare(),
                password: Guid.NewGuid().ToString(),
                path: "");
            dialog.Server = new WebDavExchange(() => new ExchangeHandler(async (request, ct) =>
            {
                attempts++;
                await request.Content!.ReadAsByteArrayAsync(ct);
                accepted.TrySetResult(Path.GetFileNameWithoutExtension(request.RequestUri!.LocalPath));
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                throw new InvalidOperationException();
            }));
            try
            {
                ClickExchange(dialog);
                var name = await accepted.Task.WaitAsync(token);
                dialog.Close();
                await dialog.Pending.WaitAsync(token);
                Assert.True(dialog.IsVisible);
                Assert.Equal(model.Loc["exchange.uncertain"], dialog.GetControl<TextBlock>("Status").Text);
                Assert.Equal(name, dialog.GetControl<TextBlock>("OutgoingCode").Text);
                Assert.False(dialog.GetControl<Button>("ProceedButton").IsVisible);
                Assert.Equal(1, attempts);
                Assert.Empty(platform.CopiedText);
            }
            finally
            {
                dialog.Close();
                await window.PendingExchange.WaitAsync(token);
            }
        });

    /// <summary>Releases expired receipts and lets the user abandon an encrypted retry or a valid preview.</summary>
    [Fact]
    public Task ClipExchangeWorkflowCanChooseANewReceiptWithoutImporting() =>
        WithPanelAsync([], async (window, model, _, platform, token) =>
        {
            await OpenContextPaletteAsync(window, model.Loc["exchange.receive"], token);
            Press(window, Key.Enter, PhysicalKey.Enter);
            var dialog = Assert.IsType<ClipExchangeWindow>(window.ExchangeWindow);
            try
            {
                var password = Guid.NewGuid().ToString();
                var server = new SampleShare
                {
                    Payload = ClipExchange.Pack(
                        text: "expired",
                        password: password,
                        now: DateTimeOffset.UtcNow.AddDays(-8),
                        token: token)
                };
                ConfigureShare(
                    dialog: dialog,
                    channel: 1,
                    server: server,
                    password: password,
                    path: "");
                var route = dialog.GetControl<ComboBox>("Route");
                var preview = dialog.GetControl<TextBlock>("PreviewText");
                ClickExchange(dialog);
                await dialog.Pending.WaitAsync(token);
                Assert.Equal(model.Loc["exchange.expired"], dialog.GetControl<TextBlock>("Status").Text);
                Assert.True(route.IsEffectivelyVisible);
                Assert.Null(preview.Text);
                server.Payload = ClipExchange.Pack(
                    text: "fresh",
                    password: password,
                    now: DateTimeOffset.UtcNow,
                    token: token);
                dialog.AskPassword = (_, _, _, _) => Task.FromResult<string?>(null);
                ClickExchange(dialog);
                await dialog.Pending.WaitAsync(token);
                Assert.False(route.IsEffectivelyVisible);
                ClickExchange(dialog, "ChangeSource");
                Assert.True(route.IsEffectivelyVisible);
                ConfigureShare(
                    dialog: dialog,
                    channel: 1,
                    server: server,
                    password: password,
                    path: "");
                ClickExchange(dialog);
                await dialog.Pending.WaitAsync(token);
                Assert.Equal("fresh", preview.Text);
                Assert.Equal(3, server.Reads);
                ClickExchange(dialog, "ChangeSource");
                Assert.True(route.IsEffectivelyVisible);
                Assert.Null(preview.Text);
                Assert.Empty(platform.CopiedText);
                Assert.Empty(model.Items);
            }
            finally
            {
                dialog.Close();
                await window.PendingExchange.WaitAsync(token);
            }
        });

    /// <summary>Withdrawing the card during a delayed picker closes the dialog and prevents late publication.</summary>
    [Fact]
    public Task ClipExchangeWorkflowRevokesDelayedSource() =>
        WithPanelAsync(SampleCards(1), async (window, model, _, platform, token) =>
        {
            await OpenContextPaletteAsync(window, model.Loc["exchange.send"], token);
            Press(window, Key.Enter, PhysicalKey.Enter);
            var dialog = Assert.IsType<ClipExchangeWindow>(window.ExchangeWindow);
            var late = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var prompts = 0;
            dialog.PickFile = (_, _) => late.Task;
            dialog.AskPassword = (_, _, _, _) =>
            {
                prompts++;
                return Task.FromResult<string?>(null);
            };
            ClickExchange(dialog);
            Assert.False(dialog.Pending.IsCompleted);
            model.Items.RemoveAt(0);
            Assert.False(dialog.IsVisible);
            late.SetResult(Path.Combine(AppDataPaths.Root, "unpublished.clipshare"));
            await window.PendingExchange.WaitAsync(token);
            Assert.Null(window.ExchangeWindow);
            Assert.Equal(0, prompts);
            Assert.Empty(platform.CopiedText);
            Assert.Equal(0, platform.PasteCount);
        });

    /// <summary>Disabled monitoring, full history, expired messages and cancelled requests preserve existing data.</summary>
    [Fact]
    public Task ClipExchangeWorkflowRefusesUnsafeImports() =>
        WithPanelAsync(SampleCards(1), async (_, model, settings, platform, token) =>
        {
            var existing = Assert.Single(model.Items);
            var message = new SharedText(existing.Id, "replacement", DateTimeOffset.UtcNow);
            settings.ClipboardMonitoringEnabled = false;
            Assert.Equal(ClipImportResult.Unavailable, await model.ImportSharedTextAsync(message, token));
            settings.ClipboardMonitoringEnabled = true;
            settings.Privacy.Pause(TimeSpan.FromMinutes(1));
            Assert.Equal(ClipImportResult.Unavailable, await model.ImportSharedTextAsync(message, token));
            settings.Privacy.Resume();
            Assert.Equal(ClipImportResult.Expired,
                await model.ImportSharedTextAsync(message with { CreatedUtc = DateTimeOffset.UtcNow.AddDays(-8) }, token));
            settings.MaxHistoryItems = 1;
            Assert.Equal(ClipImportResult.Full, await model.ImportSharedTextAsync(message, token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                model.ImportSharedTextAsync(message, new CancellationToken(canceled: true)));
            Assert.Same(existing, Assert.Single(model.Items));
            settings.MaxHistoryItems = 3;
            Assert.Equal(ClipImportResult.Saved, await model.ImportSharedTextAsync(message, token));
            Assert.Equal(2, model.Items.Select(c => c.Id).Distinct().Count());
            Assert.Equal("synthetic 000", existing.Text);
            Assert.Empty(platform.CopiedText);
        });

    /// <summary>Replaces only external UI, device addressing and transport at the window boundary.</summary>
    /// <param name="dialog">Exchange window whose external dependencies and route are configured</param>
    /// <param name="channel">Index of the file, direct, or WebDAV route</param>
    /// <param name="server">Synthetic peer and WebDAV endpoint shared by the test panels</param>
    /// <param name="password">Value returned by the password prompt double</param>
    /// <param name="path">Path returned by the file picker double</param>
    private static void ConfigureShare(ClipExchangeWindow dialog, int channel, SampleShare server,
        string password, string path)
    {
        dialog.AskPassword = (_, _, _, _) => Task.FromResult<string?>(password);
        dialog.PickFile = (_, _) => Task.FromResult<string?>(path);
        dialog.ListAddresses = () => [IPAddress.Parse("192.168.1.3")];
        dialog.SendDirect = async (_, bytes, offer, confirm, token) =>
        {
            offer(server.Pairing);
            if (!await confirm(IPAddress.Parse("192.168.1.4"), token))
            {
                return false;
            }
            server.Payload = bytes;
            return true;
        };
        dialog.ReceiveDirect = (_, _) =>
        {
            server.Reads++;
            return Task.FromResult(server.Payload);
        };
        dialog.Server = new WebDavExchange(() => new ExchangeHandler(server.RespondAsync));
        dialog.GetControl<ComboBox>("Route").SelectedIndex = channel;
        dialog.GetControl<TextBox>("PairCode").Text = server.Pairing;
        dialog.GetControl<TextBox>("ServerFolder").Text = "https://server.invalid/test/";
        dialog.GetControl<TextBox>("ObjectCode").Text = server.Code;
    }

    /// <summary>Raises only an action currently displayed to the user.</summary>
    /// <param name="dialog">Exchange window hosting the visible action</param>
    /// <param name="name">Name of the button to invoke</param>
    private static void ClickExchange(ClipExchangeWindow dialog, string name = "ProceedButton")
    {
        var button = dialog.GetControl<Button>(name);
        Assert.True(button.IsEffectivelyVisible && button.IsEffectivelyEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private sealed class SampleShare
    {
        public byte[]? Payload { get; set; }
        public string? Code { get; private set; }
        public string Pairing { get; } = "CP1:192.168.1.3:34567:" + new string('A', 64);
        public int Reads { get; set; }

        /// <summary>Uses the remote object code to check exact request routing on both devices.</summary>
        /// <param name="request">Upload or download request carrying the object code in its URI</param>
        /// <param name="token">Cancellation token used when reading the upload body</param>
        /// <returns>The creation status for an upload or the stored bytes for a download</returns>
        public async Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request, CancellationToken token)
        {
            var code = Path.GetFileNameWithoutExtension(request.RequestUri!.LocalPath);
            if (request.Method == HttpMethod.Put)
            {
                Code = code;
                Payload = await request.Content!.ReadAsByteArrayAsync(token);
                return new HttpResponseMessage(HttpStatusCode.Created);
            }
            Assert.Equal(Code, code);
            Reads++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload!) };
        }
    }
}
