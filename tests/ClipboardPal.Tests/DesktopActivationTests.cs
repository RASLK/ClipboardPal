using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class DesktopActivationTests
{
    /// <summary>Old shortcut flags retain their precedence and a status probe never opens a window.</summary>
    [Fact]
    public void ParseKeepsBackgroundStartSeparateFromExplicitActions()
    {
        Assert.Equal(DesktopCommand.Background, DesktopLaunch.Parse([]));
        Assert.Equal(DesktopCommand.Background, DesktopLaunch.Parse(["--unknown"]));
        Assert.Equal(DesktopCommand.Panel, DesktopLaunch.Parse(["--screenshot", "--settings", "--SHOW-panel"]));
        Assert.Equal(DesktopCommand.Settings, DesktopLaunch.Parse(["--ScreenShot", "--settings"]));
        Assert.Equal(DesktopCommand.Screenshot, DesktopLaunch.Parse(["--screenshot"]));
        Assert.Equal(DesktopCommand.Status, DesktopLaunch.Parse(["--show-panel", "--status"]));
    }

    /// <summary>Every command that could disturb a capture must be refused until the editor releases ownership.</summary>
    [Fact]
    public void DispatchNeverInterruptsCaptureOrShutdown()
    {
        var calls = new List<string>();
        // Record only the action chosen by the real command dispatcher.
        ActivationReply Send(DesktopCommand command, DesktopState state, bool stopping = false) =>
            DesktopLaunch.Dispatch(
                command: command,
                state: state,
                stopping: stopping,
                showPanel: () => calls.Add("panel"),
                showSettings: () => calls.Add("settings"),
                startCapture: () => calls.Add("capture"));

        foreach (var command in new[] { DesktopCommand.Panel, DesktopCommand.Settings, DesktopCommand.Screenshot })
        {
            Assert.Equal(ActivationResult.Busy, Send(command, DesktopState.Capture).Result);
            Assert.Equal(ActivationResult.Stopping, Send(command, DesktopState.ScreenshotEnabled, true).Result);
        }
        Assert.Equal(ActivationResult.Disabled, Send(DesktopCommand.Screenshot, DesktopState.None).Result);
        Assert.Equal(DesktopState.Capture, Send(DesktopCommand.Status, DesktopState.Capture).State);
        // A hot edge or a launcher can repeat while focus belongs to the command palette.
        Assert.Equal(ActivationResult.Accepted, Send(DesktopCommand.Panel, DesktopState.Panel | DesktopState.PanelActive).Result);
        Assert.Empty(calls);
        Assert.Equal(ActivationResult.Accepted, Send(DesktopCommand.Panel, DesktopState.None).Result);
        Assert.Equal(ActivationResult.Accepted, Send(DesktopCommand.Settings, DesktopState.Settings).Result);
        Assert.Equal(ActivationResult.Accepted, Send(DesktopCommand.Screenshot, DesktopState.ScreenshotEnabled).Result);
        Assert.Equal(["panel", "settings", "capture"], calls);
    }

    /// <summary>Cancellation callbacks may be queued behind the UI that handles the command.</summary>
    [Fact]
    public void ExpiredRequestsAreRejectedEvenWithAnUncancelledToken()
    {
        var calls = 0;
        var expired = new ActivationRequest(DesktopCommand.Screenshot, Environment.TickCount64 - 1);
        var result = expired.Deliver(_ =>
        {
            calls++;
            return new ActivationReply(ActivationResult.Accepted);
        }, CancellationToken.None);
        Assert.Equal(0, calls);
        Assert.Equal(ActivationResult.Unconfirmed, result.Result);
    }

    /// <summary>Two aliases of the same writable Unix profile must share its owner before and after creation.</summary>
    [Fact]
    public void DirectoryAliasesShareTheSameProfileOwner()
    {
        if (OperatingSystem.IsWindows())
        {
            // A normal Windows developer session cannot necessarily create symlinks.
            Assert.Equal(DesktopLaunch.ProfileKey("C:\\Profile"), DesktopLaunch.ProfileKey("C:\\PROFILE"));
            return;
        }
        var sandbox = Directory.CreateTempSubdirectory("clipboardpal-alias-");
        try
        {
            var actual = sandbox.CreateSubdirectory("actual");
            var link = Directory.CreateSymbolicLink(Path.Combine(sandbox.FullName, "alias"), actual.FullName);
            var key = DesktopLaunch.ProfileKey(Path.Combine(actual.FullName, "profile"));
            var other = Path.Combine(link.FullName, "profile");
            Assert.Equal(key, DesktopLaunch.ProfileKey(other));
            Directory.CreateDirectory(other);
            Assert.Equal(key, DesktopLaunch.ProfileKey(other));
        }
        finally
        {
            sandbox.Delete(recursive: true);
        }
    }

    /// <summary>Verify the real current-user transport, including two independent profiles and a reconnect.</summary>
    [Fact]
    public async Task IsolatedListenersOnlyReceiveTheirOwnCommands()
    {
        var first = NewEndpoint();
        var second = NewEndpoint();
        var commands = new List<DesktopCommand>();
        await using var a = new DesktopActivation(first, (command, _) =>
        {
            commands.Add(command.Command);
            return Task.FromResult(new ActivationReply(ActivationResult.Accepted, DesktopState.Hook));
        });
        await using var b = new DesktopActivation(second, (_, _) =>
            Task.FromResult(new ActivationReply(ActivationResult.Busy)));
        Assert.Equal(ActivationResult.Accepted, (await DesktopActivation.ForwardAsync(first, DesktopCommand.Panel)).Result);
        Assert.Equal(ActivationResult.Busy, (await DesktopActivation.ForwardAsync(second, DesktopCommand.Panel)).Result);
        Assert.Equal(DesktopState.Hook, (await DesktopActivation.ForwardAsync(first, DesktopCommand.Status)).State);
        Assert.Equal([DesktopCommand.Panel, DesktopCommand.Status], commands);
    }

    /// <summary>The native listener must survive closing a previous stream with another request in the accept queue.</summary>
    [Fact]
    public async Task ConcurrentLaunchersEachGetOneReply()
    {
        var name = NewEndpoint();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        await using var server = new DesktopActivation(name, async (_, token) =>
        {
            if (Interlocked.Increment(ref count) == 1)
            {
                entered.SetResult();
                await release.Task.WaitAsync(token);
            }
            return new ActivationReply(ActivationResult.Accepted);
        });
        var first = DesktopActivation.ForwardAsync(name, DesktopCommand.Status);
        await entered.Task.WaitAsync(limit.Token);
        var second = DesktopActivation.ForwardAsync(name, DesktopCommand.Panel);
        await Task.Delay(100, limit.Token);
        release.SetResult();
        Assert.All(await Task.WhenAll(first, second).WaitAsync(limit.Token),
            result => Assert.Equal(ActivationResult.Accepted, result.Result));
        Assert.Equal(2, count);
    }

    /// <summary>Reject expired or malformed packets and serve a later request normally.</summary>
    [Fact]
    public async Task InvalidRequestsNeverReachTheDispatcher()
    {
        var name = NewEndpoint();
        var count = 0;
        await using var server = new DesktopActivation(name, (_, _) =>
        {
            Interlocked.Increment(ref count);
            return Task.FromResult(new ActivationReply(ActivationResult.Accepted));
        });
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        foreach (var (command, offset) in new[] { (1, -1), (255, 2000), (0, 2000), (3, 90000) })
        {
            await using var pipe = new NamedPipeClientStream(
                serverName: ".",
                pipeName: name,
                direction: PipeDirection.InOut,
                options: PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(limit.Token);
            var buffer = new byte[9];
            buffer[0] = (byte)command;
            BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(1), Environment.TickCount64 + offset);
            await pipe.WriteAsync(buffer, limit.Token);
            var response = new byte[2];
            await pipe.ReadExactlyAsync(response, limit.Token);
            Assert.Equal(new byte[2], response);
        }
        Assert.Equal(0, count);
        Assert.Equal(ActivationResult.Accepted, (await DesktopActivation.ForwardAsync(name, DesktopCommand.Panel)).Result);
        Assert.Equal(1, count);
    }

    /// <summary>Shutdown interrupts queued work, unblocks its client and releases the endpoint for the next process.</summary>
    [Fact]
    public async Task StoppingTheOwnerReleasesAQueuedRequest()
    {
        var name = NewEndpoint();
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new DesktopActivation(name, async (_, token) =>
        {
            started.TrySetResult(token);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new ActivationReply(ActivationResult.Accepted);
        });
        var pending = DesktopActivation.ForwardAsync(name, DesktopCommand.Panel);
        CancellationToken request;
        try
        {
            request = await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        }
        Assert.True(request.IsCancellationRequested);
        Assert.Equal(ActivationResult.Unconfirmed, (await pending).Result);
        await using var next = new DesktopActivation(name, (_, _) =>
            Task.FromResult(new ActivationReply(ActivationResult.Accepted)));
        Assert.Equal(ActivationResult.Accepted, (await DesktopActivation.ForwardAsync(name, DesktopCommand.Panel)).Result);
    }

    /// <summary>Exercise the actual secondary executable with a synthetic owner. Status has no UI startup path.</summary>
    [Fact]
    public async Task StatusIsReadOnlyAndWorksAcrossProcesses()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ClipboardPal-status-{Guid.NewGuid():N}");
        var key = DesktopLaunch.ProfileKey(root);
        Assert.Equal(key, DesktopLaunch.ProfileKey(root + Path.DirectorySeparatorChar));
        var absent = await ReadStatusAsync(root);
        Assert.Equal(1, absent.ExitCode);
        Assert.Equal("ClipboardPal is not running.", absent.Output);
        using var owner = new Mutex(
            initiallyOwned: false,
            name: $"ClipboardPal.{key}",
            options: DesktopLaunch.OwnerOptions,
            createdNew: out var created);
        Assert.True(created);
        await using var server = new DesktopActivation(DesktopLaunch.PipeName(key), (command, _) =>
            Task.FromResult(command.Command == DesktopCommand.Status
                ? new ActivationReply(ActivationResult.Accepted, DesktopState.Paused | DesktopState.Hook)
                : default));
        var running = await ReadStatusAsync(root);
        Assert.Equal(0, running.ExitCode);
        Assert.Contains("KeyboardHook=True", running.Output);
        Assert.Contains("Paused=True", running.Output);
        Assert.DoesNotContain(root, running.Output);
        Assert.False(Directory.Exists(root));
    }

    /// <summary>Run only the console status probe. Drain both streams without reporting arbitrary output.</summary>
    /// <param name="root">Isolated profile path passed to the status process</param>
    /// <returns>Status process exit code and trimmed standard output</returns>
    private static async Task<(int ExitCode, string Output)> ReadStatusAsync(string root)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            ArgumentList = { typeof(DesktopLaunch).Assembly.Location, "--status" }
        };
        start.Environment["CLIPBOARDPAL_DATA_DIR"] = root;
        if (!OperatingSystem.IsWindows())
        {
            start.Environment["TMPDIR"] = "/tmp";
        }
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await process.WaitForExitAsync(limit.Token);
            var diagnostics = await error.WaitAsync(limit.Token);
            if (process.ExitCode is not (0 or 1 or 2 or 3))
            {
                // Report only allowlisted categories. Exception messages may contain a private path.
                string[] markers =
                [
                    "System.Threading.Mutex", "DesktopLaunch.ProfileKey", "DesktopLaunch.ResolveDirectory",
                    "System.UnauthorizedAccessException", "System.IO.IOException", "System.TypeInitializationException",
                    "System.DllNotFoundException", "System.BadImageFormatException", "System.IO.FileNotFoundException",
                    "System.PlatformNotSupportedException", "System.ArgumentException", "System.InvalidOperationException",
                    "System.IO.DirectoryNotFoundException", "System.Security.Cryptography", "System.Console",
                    "System.Globalization", "System.Net.Sockets", "AppleCrypto", "dotnet", "hostfxr", "hostpolicy",
                    "dyld", "SIGABRT", "Unhandled exception", "Failed to create CoreCLR"
                ];
                var categories = markers.Where(value => diagnostics.Contains(value, StringComparison.Ordinal));
                throw new InvalidOperationException($"Status probe exited with {process.ExitCode} ({string.Join(", ", categories)}).");
            }
            return (process.ExitCode, (await output.WaitAsync(limit.Token)).Trim());
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
            }
        }
    }

    /// <summary>Use the same bounded name as the app without reading or creating a user profile.</summary>
    /// <returns>Pipe name derived from a unique synthetic profile identity</returns>
    private static string NewEndpoint() =>
        DesktopLaunch.PipeName(DesktopLaunch.ProfileKey(Guid.NewGuid().ToString("N")));
}
