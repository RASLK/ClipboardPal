using Avalonia;
using Avalonia.Headless;
using ClipboardPal.Tests;

[assembly: AvaloniaTestApplication(typeof(HeadlessTestHost))]
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerTest)]

namespace ClipboardPal.Tests;

/// <summary>Uses the assembly-owned dispatcher with a newly constructed headless application for every callback.</summary>
/// <remarks>
/// Avalonia.Headless 11.3.18 can start the dispatch worker before assigning its task to the session.
/// Repeated StartNew/Dispose can therefore fail in Dispose (AvaloniaUI/Avalonia#22222). Let Avalonia
/// own its assembly session. Keep application state, services and the test cancellation token per dispatch.
/// </remarks>
internal sealed class HeadlessTestHost
{
    private static Func<Application>? _activeFactory;
    private readonly Func<Application> _factory;

    /// <summary>Keeps only a static constructor delegate, never a test instance or an initialized application.</summary>
    private HeadlessTestHost(Func<Application> factory) => _factory = factory;

    /// <summary>Chooses the isolated application for a scenario without starting a second dispatcher.</summary>
    internal static HeadlessTestHost For<T>() where T : Application, new() => new(static () => new T());

    /// <summary>Builds the shared Skia configuration. PerTest calls the application factory on every dispatch.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Application>(CreateApplication).UseSkia().WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    /// <summary>Fail explicitly if a caller bypasses the fixture and has not selected an application.</summary>
    private static Application CreateApplication() =>
        (Volatile.Read(ref _activeFactory) ?? throw new InvalidOperationException("No headless application selected."))();

    /// <summary>Runs a synchronous UI action with the same application lifetime as an asynchronous scenario.</summary>
    internal Task Dispatch(Action action, CancellationToken token) =>
        Dispatch<bool>(() =>
        {
            action();
            return Task.FromResult(true);
        }, token);

    /// <summary>Awaits callbacks without a return value instead of handing a nested task back to the test.</summary>
    internal Task Dispatch(Func<Task> action, CancellationToken token) =>
        Dispatch<bool>(async () =>
        {
            await action();
            return true;
        }, token);

    /// <summary>Wraps a synchronous value in the single dispatch path.</summary>
    internal Task<T> Dispatch<T>(Func<T> action, CancellationToken token) =>
        Dispatch<T>(() => Task.FromResult(action()), token);

    /// <summary>Owns the application selector until all of the callback's asynchronous work has returned.</summary>
    internal async Task<T> Dispatch<T>(Func<Task<T>> action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Interlocked.CompareExchange(ref _activeFactory, _factory, null) is not null)
        {
            throw new InvalidOperationException("Headless scenarios must run in the non-parallel rendering collection.");
        }
        try
        {
            // The session outlives this test. Never retain the first xUnit execution context on its worker.
            HeadlessUnitTestSession session;
            using (ExecutionContext.SuppressFlow())
            {
                session = HeadlessUnitTestSession.GetOrStartForAssembly(typeof(HeadlessTestHost).Assembly);
            }
            // Avalonia.Headless 11.3.18 stops its nested dispatcher frame on token cancellation
            // and then blocks on the callback. Its async cleanup still needs this same dispatcher.
            // Cancel the scenario cooperatively and keep pumping until all its work has returned.
            return await session.Dispatch<T>(async () =>
            {
                token.ThrowIfCancellationRequested();
                var result = await action();
                token.ThrowIfCancellationRequested();
                return result;
            }, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _activeFactory, null);
        }
    }
}
