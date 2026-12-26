using Avalonia.Input;

namespace ClipboardPal.Platform;

/// <summary>Validates an OLE publication without reading text from the clipboard owner.</summary>
internal static class WindowsTextReceipt
{
    /// <summary>Requires one synchronous publication and a stable, newly owned clipboard object.</summary>
    internal static long Confirm(long before, ClipboardSource published, ClipboardSource verified, uint process,
        IAsyncDataTransfer requested, IAsyncDataTransfer? owned, bool immediate) =>
        immediate && before != ClipboardRevision.Unknown && published.IsVerified && published == verified &&
        published.Revision != before && published.OwnerProcessId == process && ReferenceEquals(requested, owned)
            ? published.Revision : ClipboardRevision.Unknown;
}

/// <summary>Identifies one published text transfer even if Avalonia reuses its X11 selection window.</summary>
internal sealed class X11FieldReceipt(Func<long> readRevision, IDisposable? observer = null) : IDisposable
{
    private IAsyncDataTransfer? _transfer;
    private long _revision = ClipboardRevision.Unknown;
    private long _generation;
    private ClipboardWriteGate? _gate;

    /// <summary>Opens a separate, short-lived observer so privacy transitions cannot reset its generation.</summary>
    internal static X11FieldReceipt? Open()
    {
        if (!OperatingSystem.IsLinux() || X11ClipboardSource.Open() is not { } source)
        {
            return null;
        }
        return new X11FieldReceipt(source.ReadGeneration, source);
    }

    /// <summary>Records the transaction while the write gate still excludes concurrent clipboard publishers.</summary>
    internal async Task PublishAsync(ClipboardWriteGate gate, Func<Task<IAsyncDataTransfer>> publish)
    {
        var before = readRevision();
        var transfer = await publish();
        var after = readRevision();
        if (before != ClipboardRevision.Unknown && after != ClipboardRevision.Unknown && before != after)
        {
            _revision = after;
            _generation = gate.Generation;
            _gate = gate;
            _transfer = transfer;
        }
    }

    /// <summary>Checks transfer identity during binding, before releasing focus to the receiving application.</summary>
    internal bool Matches(IAsyncDataTransfer? owned) => ReferenceEquals(_transfer, owned) && IsCurrent();

    /// <summary>Rechecks the local writer and server generation on the UI thread, outside any X server grab.</summary>
    internal bool IsCurrent() =>
        _transfer is not null && _gate?.CanPublish(_generation) == true && readRevision() == _revision;

    /// <summary>Closes only the observer. Avalonia keeps ownership of the published transfer.</summary>
    public void Dispose()
    {
        _transfer = null;
        observer?.Dispose();
    }
}
