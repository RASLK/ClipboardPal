using Avalonia.Headless;
using Avalonia.Input;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

[Collection("Feedback rendering")]
public sealed class FieldClipboardReceiptTests
{
    /// <summary>Requires OLE object identity and an unchanged verified owner on the original UI turn.</summary>
    [Fact]
    public void WindowsTextReceiptRejectsUnrelatedClipboardActivity()
    {
        var requested = new DataTransfer();
        var source = new ClipboardSource(12, 72, 43);
        Assert.Equal(12, WindowsTextReceipt.Confirm(11, source, source, 43, requested, requested, true));
        Assert.Equal(ClipboardRevision.Unknown,
            WindowsTextReceipt.Confirm(11, source, source, 43, requested, new DataTransfer(), true));
        Assert.Equal(ClipboardRevision.Unknown,
            WindowsTextReceipt.Confirm(11, source, source, 43, requested, requested, false));
        Assert.Equal(ClipboardRevision.Unknown,
            WindowsTextReceipt.Confirm(12, source, source, 43, requested, requested, true));
        Assert.Equal(ClipboardRevision.Unknown,
            WindowsTextReceipt.Confirm(11, source, source, 42, requested, requested, true));
        foreach (var other in new[] { new ClipboardSource(13, 72, 43), new ClipboardSource(12, 0, 43),
                     new ClipboardSource(12, 71, 43), new ClipboardSource(12, 72, 42) })
        {
            Assert.Equal(ClipboardRevision.Unknown,
                WindowsTextReceipt.Confirm(11, source, other, 43, requested, requested, true));
        }
    }

    /// <summary>Separates an X11 transfer from an OCR replacement even if both share a selection window.</summary>
    [Theory]
    [InlineData("writer")]
    [InlineData("server")]
    [InlineData("missing")]
    [InlineData("disposed")]
    public async Task X11RequiresTheExactTransferAndBothGenerations(string change)
    {
        var session = HeadlessTestHost.For<PanelInteractionTests.PanelApplication>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await session.Dispatch<bool>(async () =>
        {
            var gate = new ClipboardWriteGate();
            var server = 5L;
            using var receipt = new X11FieldReceipt(() => server);
            IAsyncDataTransfer? owned = null;
            await gate.RunAsync(() => receipt.PublishAsync(gate, () =>
                X11ClipboardPublication.PublishTextAsync("synthetic field", transfer =>
                {
                    if (change != "missing")
                    {
                        server++;
                    }
                    owned = transfer;
                    return Task.CompletedTask;
                }, () => Task.FromResult(owned), timeout.Token)), timeout.Token);
            Assert.NotNull(owned);
            Assert.False(receipt.Matches(new DataTransfer()));
            if (change == "missing")
            {
                Assert.False(receipt.IsCurrent());
                return true;
            }
            Assert.True(receipt.Matches(owned));
            switch (change)
            {
                case "writer":
                    await gate.RunAsync(() =>
                    {
                        Assert.False(receipt.IsCurrent());
                        return Task.CompletedTask;
                    }, timeout.Token);
                    break;
                case "server":
                    server++;
                    break;
                case "disposed":
                    receipt.Dispose();
                    break;
            }
            Assert.False(receipt.IsCurrent());
            Assert.False(receipt.Matches(owned));
            return true;
        }, CancellationToken.None);
    }
}
