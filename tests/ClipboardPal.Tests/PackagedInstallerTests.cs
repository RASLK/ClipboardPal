using System.Runtime.InteropServices;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

/// <summary>Checks release artifacts against the running updater without launching an installer.</summary>
public sealed class PackagedInstallerTests
{
    private const string RootVariable = "CLIPBOARDPAL_RELEASE_PACKAGES";

    /// <summary>
    /// Exercises the client's actual installer selection and file probes after the five packaging jobs finish.
    /// </summary>
    [ReleasePackagesFact]
    public void UpdaterAcceptsEveryPackagedInstaller()
    {
        var root = Environment.GetEnvironmentVariable(RootVariable)!;
        var version = Version.Parse(Environment.GetEnvironmentVariable("CLIPBOARDPAL_RELEASE_VERSION")!);
        var platforms = new[]
        {
            (OSPlatform.Windows, Architecture.X86),
            (OSPlatform.Windows, Architecture.X64),
            (OSPlatform.OSX, Architecture.X64),
            (OSPlatform.OSX, Architecture.Arm64),
            (OSPlatform.Linux, Architecture.X64)
        };
        var checkedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (platform, architecture) in platforms)
        {
            var suffix = GitHubUpdateService.AssetSuffix(platform, architecture, packaged: true);
            Assert.NotNull(suffix);
            var expected = $"ClipboardPal-{version.ToString(3)}{suffix}";
            Assert.True(checkedNames.Add(expected), $"Duplicate installer selection for {expected}");
            var path = Assert.Single(Directory.EnumerateFiles(root, expected, SearchOption.AllDirectories));
            using var package = File.OpenRead(path);
            Assert.True(GitHubUpdateService.HasPackageFormat(package, suffix), $"Updater rejected {expected}");
        }
        Assert.Equal(5, checkedNames.Count);
    }

    private sealed class ReleasePackagesFactAttribute : FactAttribute
    {
        /// <summary>Includes the installer check only when the release jobs provide the actual packages.</summary>
        public ReleasePackagesFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(RootVariable)))
            {
                Skip = "Requires all five release packaging artifacts.";
            }
        }
    }
}
