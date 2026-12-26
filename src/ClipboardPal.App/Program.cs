using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Threading;
using ClipboardPal.Core.Services;
using ClipboardPal.Platform;
using ClipboardPal.Platform.Ocr;

namespace ClipboardPal;

internal static class Program
{
    /// <summary>
    /// Dispatches command-line OCR modes before native startup and gives each user profile a single desktop instance
    /// </summary>
    /// <param name="args">Application arguments selecting desktop or OCR behavior</param>
    [STAThread]
    public static void Main(string[] args)
    {
        if (args is [OnnxOcrEngine.WorkerArgument])
        {
            OnnxOcrEngine.RunWorker();
            return;
        }

        // Console diagnostics, before any window exists: "OCR does nothing" is otherwise a
        // silent failure with no way for a user to tell a missing model from a missing language
        // pack. Prints one line per engine and exits.
        if (args.Contains("--ocr-doctor", StringComparer.OrdinalIgnoreCase))
        {
            var sample = args
                .SkipWhile(static a => !a.Equals("--ocr-doctor", StringComparison.OrdinalIgnoreCase))
                .Skip(1)
                .FirstOrDefault(static a => !a.StartsWith('-'));
            RunOcrDoctor(sample);
            return;
        }

        using var instance = ClaimDesktopOrForward(DesktopLaunch.Parse(args));
        if (instance is null)
        {
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            LogFatal("UnhandledException", e.ExceptionObject as Exception);

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            LogFatal("UnobservedTaskException", e.Exception);
            e.SetObserved();
        };

        try
        {
            X11Paste.PrepareClipboard();
            BuildAvaloniaApp()
                .LogToTrace()
                .StartWithClassicDesktopLifetime(args, lifetime =>
                {
                    lifetime.Startup += (_, _) =>
                    {
                        Dispatcher.UIThread.UnhandledException += (_, ue) =>
                        {
                            LogFatal("UIUnhandledException", ue.Exception);
                            ue.Handled = true;
                        };
                    };
                });
        }
        catch (Exception ex)
        {
            LogFatal("Main", ex);
            throw;
        }
    }

    /// <summary>Keep status and secondary launches outside desktop logging, which can create profile files.</summary>
    /// <param name="command">Operation selected before starting a desktop</param>
    /// <returns>A lifetime handle only for an authorized first desktop</returns>
    private static IDisposable? ClaimDesktopOrForward(DesktopCommand command)
    {
        string profile;
        try
        {
            profile = DesktopLaunch.CurrentProfileKey;
            var ownership = new DesktopOwner(profile, Environment.GetFolderPath(
                Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify));
            if (command == DesktopCommand.Status)
            {
                if (!ownership.IsRunning())
                {
                    WriteLaunchResult("ClipboardPal is not running.");
                    Environment.ExitCode = 1;
                    return null;
                }
            }
            else if (ownership.TryAcquire() is { } owner)
            {
                return owner;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            // Ambiguous ownership must not create another writer or turn a failed probe into an absent result.
            WriteLaunchResult("ClipboardPal could not verify ownership of this profile.");
            Environment.ExitCode = 2;
            return null;
        }
        if (command == DesktopCommand.Background)
        {
            WriteLaunchResult("ClipboardPal is already running. Use --show-panel, --settings, --screenshot or --status.");
        }
        else
        {
            Forward(profile, command);
        }
        return null;
    }

    /// <summary>A secondary launcher has no dispatcher or desktop services. Wait only for its bounded reply.</summary>
    /// <param name="profile">Key of the desktop that should receive the command</param>
    /// <param name="command">Requested desktop action</param>
    private static void Forward(string profile, DesktopCommand command)
    {
        var reply = DesktopActivation.ForwardAsync(DesktopLaunch.PipeName(profile), command).GetAwaiter().GetResult();
        WriteLaunchResult(reply.Describe(command));
        Environment.ExitCode = reply.Result switch
        {
            ActivationResult.Accepted => 0,
            ActivationResult.Unconfirmed => 2,
            _ => 3
        };
    }

    /// <summary>Allow a Windows GUI executable to answer its invoking terminal without opening a new console.</summary>
    /// <param name="message">Fixed message for the invoking terminal</param>
    internal static void WriteLaunchResult(string message)
    {
        if (OperatingSystem.IsWindows() && GetStdHandle(-11) is 0 or -1)
        {
            AttachConsole(uint.MaxValue);
        }
        Console.WriteLine(message);
    }

    /// <summary>Check for a preexisting standard output handle, including redirection.</summary>
    /// <param name="standardHandle">Windows standard stream identifier</param>
    /// <returns>Current native handle or an absent or invalid handle marker</returns>
    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int standardHandle);

    /// <summary>Join the initiating console only for an explicit CLI response.</summary>
    /// <param name="processId">Process owning the requested console</param>
    /// <returns>True if the console was attached</returns>
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(uint processId);

    /// <summary>
    /// Configures Avalonia platform detection, fonts, and background-style macOS startup
    /// </summary>
    /// <returns>Builder configured for the current desktop platform</returns>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // A tray utility has no business owning a Dock icon or a menu bar. Without this,
            // macOS shows Avalonia's default application menu, whose English "Quit" sits next
            // to ours and quits by a different route.
            .With(new MacOSPlatformOptions { ShowInDock = false })
            .AfterPlatformServicesSetup(_ =>
            {
                if (OperatingSystem.IsMacOS())
                {
                    MacStartupActivation.PreserveForegroundDuringLaunch();
                }
            })
            .WithInterFont();

    /// <summary>
    /// Probes each OCR backend independently and optionally recognizes a sample image
    /// </summary>
    /// <param name="samplePath">Optional image to actually recognize, so the report covers the
    /// whole path and not just whether each engine can start.</param>
    private static void RunOcrDoctor(string? samplePath)
    {
        Console.WriteLine($"ClipboardPal OCR diagnostics — base directory: {AppContext.BaseDirectory}");

        // Every engine is exercised on its own: the chain hides everything behind whichever
        // backend answers first, and a broken fallback stays broken until the first one is gone.
        foreach (var engine in PlatformOcrService.CreateEngines())
        {
            var problem = engine.ProbeAsync(CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine(problem is null
                ? $"  [ok]   {engine.Name}"
                : $"  [fail] {engine.Name}: {problem}");

            if (samplePath is null || problem is not null)
            {
                continue;
            }

            var attempt = engine.RecognizeAsync(samplePath, CancellationToken.None).GetAwaiter().GetResult();
            var preview = attempt.Text is { Length: > 0 } t
                ? (t.Length > 160 ? t[..160].ReplaceLineEndings(" ") + "…" : t.ReplaceLineEndings(" "))
                : attempt.Error ?? "-";
            Console.WriteLine($"         → {attempt.Outcome} · {preview}");
        }
    }

    /// <summary>
    /// Records the exception type and source in the local crash log without copying exception messages or data
    /// </summary>
    /// <param name="source">Failure source label used in the log</param>
    /// <param name="ex">Exception whose root type is recorded, if available</param>
    private static void LogFatal(string source, Exception? ex)
    {
        try
        {
            var dir = AppDataPaths.Root;
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "crash.log");
            var failure = ex?.GetBaseException().GetType().Name ?? "Unknown";
            var line = $"[{DateTime.Now:O}] {source} {failure}";
            File.AppendAllText(path, line + Environment.NewLine);
            Debug.WriteLine(line);
        }
        catch
        {
            // ignore logging failures
        }
    }
}
