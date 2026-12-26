using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Platform;

/// <summary>These are the only commands a secondary launcher may send to the desktop owner.</summary>
internal enum DesktopCommand : byte
{
    Background,
    Panel,
    Settings,
    Screenshot,
    Status
}

internal enum ActivationResult : byte
{
    Unconfirmed,
    Accepted,
    Busy,
    Disabled,
    Stopping,
    ProfileUnavailable
}

[Flags]
internal enum DesktopState : byte
{
    None = 0,
    Panel = 1,
    Settings = 2,
    Capture = 4,
    Hook = 8,
    ScreenshotEnabled = 16,
    MonitoringEnabled = 32,
    Paused = 64,
    PanelActive = 128
}

/// <summary>Reports a dispatch result. Acceptance of a capture does not imply a successful save.</summary>
/// <param name="Result">Outcome acknowledged by the desktop dispatcher</param>
/// <param name="State">State flags returned for a status query</param>
internal readonly record struct ActivationReply(ActivationResult Result, DesktopState State = DesktopState.None)
{
    /// <summary>Produce fixed CLI text, never echo data received from a pipe or a user profile.</summary>
    /// <param name="command">Command that produced this reply</param>
    /// <returns>Fixed terminal message for the caller</returns>
    internal string Describe(DesktopCommand command) => Result switch
    {
        ActivationResult.Accepted when command == DesktopCommand.Status =>
            $"ClipboardPal running. Panel={State.HasFlag(DesktopState.Panel)} Settings={State.HasFlag(DesktopState.Settings)} " +
            $"Capture={State.HasFlag(DesktopState.Capture)} KeyboardHook={State.HasFlag(DesktopState.Hook)} " +
            $"ScreenshotEnabled={State.HasFlag(DesktopState.ScreenshotEnabled)} " +
            $"MonitoringEnabled={State.HasFlag(DesktopState.MonitoringEnabled)} Paused={State.HasFlag(DesktopState.Paused)}",
        ActivationResult.Accepted => "ClipboardPal accepted the command.",
        ActivationResult.Busy => "ClipboardPal is busy with a capture.",
        ActivationResult.Disabled => "Screenshot capture is disabled in ClipboardPal settings.",
        ActivationResult.Stopping => "ClipboardPal is shutting down.",
        ActivationResult.ProfileUnavailable =>
            "ClipboardPal could not load settings.json. Monitoring is off. Check the file, permissions and app version, then restart.",
        _ => "The running ClipboardPal instance did not confirm the command."
    };
}

/// <summary>The absolute deadline travels with the command all the way to the UI thread.</summary>
/// <param name="Command">Requested desktop action</param>
/// <param name="Deadline">Last valid monotonic tick for the command</param>
internal readonly record struct ActivationRequest(DesktopCommand Command, long Deadline)
{
    /// <summary>A suspended process can resume its UI before cancellation callbacks have had a chance to run.</summary>
    /// <param name="handle">UI handler invoked only for a current request</param>
    /// <param name="token">Cancellation requested by the activation listener</param>
    /// <returns>Dispatch reply or an unconfirmed result if the request expired</returns>
    internal ActivationReply Deliver(Func<DesktopCommand, ActivationReply> handle, CancellationToken token) =>
        token.IsCancellationRequested || Environment.TickCount64 >= Deadline ? default : handle(Command);
}

/// <summary>Identifies the selected profile and its short, versioned local activation pipe.</summary>
internal static class DesktopLaunch
{
    // Both the launcher and the listener use the identity established before any profile files are created.
    private static readonly Lazy<string> Profile = new(() => ProfileKey(AppDataPaths.Root));
    internal static string CurrentProfileKey => Profile.Value;

    /// <summary>Identify the same directory through link aliases, including an as-yet uncreated leaf.</summary>
    /// <param name="root">Selected profile directory</param>
    /// <returns>Stable key for the resolved path</returns>
    internal static string ProfileKey(string root)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var physical = ResolveDirectory(new DirectoryInfo(path));
        return HistoryStore.Sha256Text(OperatingSystem.IsWindows() ? physical.ToUpperInvariant() : physical);
    }

    /// <summary>Resolve existing ancestors first. Do not create a directory during a status query.</summary>
    /// <param name="directory">Directory whose existing ancestors may be aliases</param>
    /// <returns>Physical path with missing descendants appended in order</returns>
    private static string ResolveDirectory(DirectoryInfo directory)
    {
        var missing = new Stack<string>();
        while (!directory.Exists && directory.Parent is { } parent)
        {
            missing.Push(directory.Name);
            directory = parent;
        }
        var path = OperatingSystem.IsWindows() ? ResolveWindowsLinks(directory) : RealPath(directory.FullName);
        while (missing.TryPop(out var segment))
        {
            path = Path.Combine(path, segment);
        }
        return path;
    }

    /// <summary>Process each directory component, since a junction may also be above the profile itself.</summary>
    /// <param name="directory">Existing Windows directory to resolve</param>
    /// <returns>Path after following junctions and symbolic links</returns>
    private static string ResolveWindowsLinks(DirectoryInfo directory)
    {
        var root = directory.Root.FullName;
        var resolved = root;
        foreach (var segment in directory.FullName[root.Length..].Split(Path.DirectorySeparatorChar,
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var next = new DirectoryInfo(Path.Combine(resolved, segment));
            resolved = next.ResolveLinkTarget(true)?.FullName ?? next.FullName;
        }
        return resolved;
    }

    /// <summary>Resolve symbolic links and filesystem casing with the operating system's own path semantics.</summary>
    /// <param name="path">Existing Unix directory to resolve</param>
    /// <returns>Canonical path or the original spelling if the system could not resolve it</returns>
    private static string RealPath(string path)
    {
        var result = realpath(path, 0);
        if (result == 0)
        {
            return path;
        }
        try
        {
            return Marshal.PtrToStringUTF8(result) ?? path;
        }
        finally
        {
            free(result);
        }
    }

    /// <summary>Request a heap-allocated canonical name for an existing POSIX directory.</summary>
    /// <param name="path">Existing UTF-8 path</param>
    /// <param name="resolved">Output buffer, or zero to allocate one</param>
    /// <returns>Canonical path buffer or zero on failure</returns>
    [DllImport("libc")]
    private static extern nint realpath([MarshalAs(UnmanagedType.LPUTF8Str)] string path, nint resolved);

    /// <summary>Release the buffer allocated by realpath.</summary>
    /// <param name="buffer">Buffer returned by realpath</param>
    [DllImport("libc")]
    private static extern void free(nint buffer);

    /// <summary>Separate user namespaces even when two users refer to the same shared directory.</summary>
    /// <returns>Effective Unix user identifier</returns>
    [DllImport("libc")]
    private static extern uint geteuid();

    /// <summary>Share a short name across the Unix ownership directory and same-user socket.</summary>
    /// <param name="key">Canonical profile key</param>
    /// <returns>Effective user ID and the stable prefix of the profile hash</returns>
    internal static string UnixIdentity(string key) => $"{geteuid()}-{key[..24]}";

    /// <summary>Use a short absolute socket name independent of the launching terminal's temporary directory.</summary>
    /// <param name="key">Profile identity shared by both processes</param>
    /// <returns>Local pipe name for the current user and profile</returns>
    internal static string PipeName(string key) => OperatingSystem.IsWindows()
        ? $"cp1-{key[..24]}"
        : $"/tmp/clipboardpal-{UnixIdentity(key)}.sock";

    /// <summary>A status probe is always read-only. Keep the existing precedence of UI flags.</summary>
    /// <param name="args">Application arguments after the executable name</param>
    /// <returns>Highest-priority recognized desktop command</returns>
    internal static DesktopCommand Parse(string[] args)
    {
        if (args.Contains("--status", StringComparer.OrdinalIgnoreCase))
        {
            return DesktopCommand.Status;
        }
        if (args.Contains("--show-panel", StringComparer.OrdinalIgnoreCase))
        {
            return DesktopCommand.Panel;
        }
        if (args.Contains("--settings", StringComparer.OrdinalIgnoreCase))
        {
            return DesktopCommand.Settings;
        }
        return args.Contains("--screenshot", StringComparer.OrdinalIgnoreCase)
            ? DesktopCommand.Screenshot : DesktopCommand.Background;
    }

    /// <summary>Opening a launcher must not end a recording, replace OCR or toggle a visible panel off.</summary>
    /// <param name="command">Requested desktop action</param>
    /// <param name="state">Current state flags for this desktop</param>
    /// <param name="stopping">Whether the application has begun shutdown</param>
    /// <param name="showPanel">Opens the history panel</param>
    /// <param name="showSettings">Opens the settings window</param>
    /// <param name="startCapture">Starts the screenshot editor</param>
    /// <returns>Dispatch outcome and any requested state flags</returns>
    internal static ActivationReply Dispatch(DesktopCommand command, DesktopState state, bool stopping,
        Action showPanel, Action showSettings, Action startCapture)
    {
        if (stopping)
        {
            return new(ActivationResult.Stopping);
        }
        if (command == DesktopCommand.Status)
        {
            return new(ActivationResult.Accepted, state);
        }
        if (state.HasFlag(DesktopState.Capture))
        {
            return new(ActivationResult.Busy);
        }
        switch (command)
        {
            case DesktopCommand.Panel:
                if (!state.HasFlag(DesktopState.PanelActive))
                {
                    showPanel();
                }
                break;
            case DesktopCommand.Settings:
                showSettings();
                break;
            case DesktopCommand.Screenshot when !state.HasFlag(DesktopState.ScreenshotEnabled):
                return new(ActivationResult.Disabled);
            case DesktopCommand.Screenshot:
                startCapture();
                break;
            default:
                return default;
        }
        return new(ActivationResult.Accepted);
    }
}

/// <summary>
/// One local connection carries one fixed-size request and reply. No clipboard payload, arbitrary argument,
/// file path or caller-supplied text can enter the desktop process. Only the current user can connect.
/// </summary>
internal sealed class DesktopActivation : IAsyncDisposable
{
    // Allow time for cold framework initialization, but never perform a late action after a blocked UI recovers.
    private const int RequestMs = 3000;
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    /// <summary>Start a single sequential listener, independent of the Avalonia synchronization context.</summary>
    /// <param name="name">Local endpoint for this user and profile</param>
    /// <param name="dispatch">Cancellable handoff to the UI owner</param>
    internal DesktopActivation(string name, Func<ActivationRequest, CancellationToken, Task<ActivationReply>> dispatch)
    {
        _loop = Task.Run(() => ServeAsync(name, dispatch, _stop.Token));
    }

    /// <summary>Connect until the owner is ready. Never repeat a command after the first write.</summary>
    /// <param name="name">Activation endpoint of the existing desktop</param>
    /// <param name="command">Action requested by the secondary process</param>
    /// <param name="cancellationToken">Token that aborts connection or reply processing</param>
    /// <returns>Acknowledged outcome or an unconfirmed result when delivery cannot be verified</returns>
    internal static async Task<ActivationReply> ForwardAsync(string name, DesktopCommand command,
        CancellationToken cancellationToken = default)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(RequestMs);
        var expires = Environment.TickCount64 + RequestMs;
        try
        {
            await using var pipe = new NamedPipeClientStream(
                serverName: ".",
                pipeName: name,
                direction: PipeDirection.InOut,
                options: Options,
                impersonationLevel: TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(RequestMs, limit.Token).ConfigureAwait(false);
            byte[] request = new byte[9];
            request[0] = (byte)command;
            BinaryPrimitives.WriteInt64LittleEndian(request.AsSpan(1), expires);
            await pipe.WriteAsync(request, limit.Token).ConfigureAwait(false);
            var reply = new byte[2];
            await pipe.ReadExactlyAsync(reply, limit.Token).ConfigureAwait(false);
            var result = (ActivationResult)reply[0];
            return Enum.IsDefined(result) ? new(result, (DesktopState)reply[1]) : default;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return default;
        }
    }

    /// <summary>Own the endpoint until shutdown. A bad or abandoned request must not strand the next client.</summary>
    /// <param name="name">Name on which to listen for same-user clients</param>
    /// <param name="dispatch">Handoff to the UI owner</param>
    /// <param name="stop">Desktop shutdown token</param>
    private static async Task ServeAsync(string name, Func<ActivationRequest, CancellationToken, Task<ActivationReply>> dispatch,
        CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(
                    pipeName: name,
                    direction: PipeDirection.InOut,
                    maxNumberOfServerInstances: 1,
                    transmissionMode: PipeTransmissionMode.Byte,
                    options: Options);
                // Keep the native listening socket alive. Disposing it after a request drops
                // clients that connected while the previous action was on the UI thread.
                while (!stop.IsCancellationRequested)
                {
                    await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    limit.CancelAfter(RequestMs);
                    try
                    {
                        await ReplyAsync(pipe, dispatch, limit).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is IOException or OperationCanceledException)
                    {
                        // This client disconnected or its request expired. Continue serving the queue.
                    }
                    finally
                    {
                        pipe.Disconnect();
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Avoid a tight retry loop if the native endpoint is temporarily unavailable.
                if (!stop.IsCancellationRequested)
                {
                    await Task.Delay(100, stop).ConfigureAwait(false);
                }
            }
        }
    }

    /// <summary>Bound time in the pipe and the UI queue by the originating process's monotonic deadline.</summary>
    /// <param name="pipe">Connected activation stream</param>
    /// <param name="dispatch">Cancellable desktop handler</param>
    /// <param name="limit">Request deadline linked to desktop shutdown</param>
    private static async Task ReplyAsync(Stream pipe, Func<ActivationRequest, CancellationToken, Task<ActivationReply>> dispatch,
        CancellationTokenSource limit)
    {
        var packet = new byte[9];
        await pipe.ReadExactlyAsync(packet, limit.Token).ConfigureAwait(false);
        var command = (DesktopCommand)packet[0];
        var request = new ActivationRequest(command, BinaryPrimitives.ReadInt64LittleEndian(packet.AsSpan(1)));
        var remaining = request.Deadline - Environment.TickCount64;
        ActivationReply reply = default;
        if (remaining is > 0 and <= RequestMs && command is >= DesktopCommand.Panel and <= DesktopCommand.Status)
        {
            limit.CancelAfter((int)remaining);
            reply = await dispatch(request, limit.Token).WaitAsync(limit.Token).ConfigureAwait(false);
        }
        await pipe.WriteAsync(new byte[] { (byte)reply.Result, (byte)reply.State }, limit.Token).ConfigureAwait(false);
    }

    /// <summary>Cancel a pending connection, read or UI dispatch before releasing the profile lock.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        try
        {
            await _loop.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // Shutdown can interrupt the retry delay.
        }
        finally
        {
            _stop.Dispose();
        }
    }
}
