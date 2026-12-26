using System.Runtime.CompilerServices;

namespace ClipboardPal.Tests;

internal static class TestProfile
{
    /// <summary>
    /// Sets an isolated temporary data directory before services resolve their profile root and schedules cleanup at process exit
    /// </summary>
    [ModuleInitializer]
    internal static void Initialize()
    {
        // AppDataPaths resolves the profile once. Set it before any service is constructed.
        var directory = Directory.CreateTempSubdirectory("clipboardpal-tests-");
        Environment.SetEnvironmentVariable("CLIPBOARDPAL_DATA_DIR", directory.FullName);
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { directory.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
    }
}
