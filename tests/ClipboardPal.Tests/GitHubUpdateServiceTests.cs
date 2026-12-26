using System.Buffers.Binary;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Platform;

namespace ClipboardPal.Tests;

public sealed class GitHubUpdateServiceTests : IDisposable
{
    private const string Release = "https://github.com/RASLK/ClipboardPal/releases";
    private const string LatestApi = "https://api.github.com/repos/RASLK/ClipboardPal/releases/latest";
    private const string Tag = "v42.7.9";
    private const string LinuxSuffix = "-linux-x64.AppImage";
    private const string Package = "ClipboardPal-42.7.9-linux-x64.AppImage";
    private const string PackageUrl = $"{Release}/download/{Tag}/{Package}";
    private const string ChecksumUrl = PackageUrl + ".sha256sum";
    private static readonly byte[] Contents = AppImageHeaders();
    private static readonly string Hash = Convert.ToHexString(SHA256.HashData(Contents)).ToLowerInvariant();
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("clipboardpal-update-test-");

    /// <summary>
    /// Checks the packaged asset suffix against the running OS, architecture, and installation type
    /// </summary>
    /// <param name="os">Runtime OS name</param>
    /// <param name="architecture">Architecture of the running process</param>
    /// <param name="packaged">Whether this installation uses packages</param>
    /// <param name="suffix">Expected suffix, or null when automatic installation is unavailable</param>
    [Theory]
    [InlineData("WINDOWS", Architecture.X64, true, "-win64.msi")]
    [InlineData("WINDOWS", Architecture.X86, true, "-win32.msi")]
    [InlineData("WINDOWS", Architecture.Arm64, true, null)]
    [InlineData("OSX", Architecture.Arm64, true, "-macos-arm64.dmg")]
    [InlineData("OSX", Architecture.X64, true, "-macos-intel.dmg")]
    [InlineData("OSX", Architecture.X86, true, null)]
    [InlineData("LINUX", Architecture.X64, true, "-linux-x64.AppImage")]
    [InlineData("LINUX", Architecture.Arm64, true, null)]
    [InlineData("LINUX", Architecture.X64, false, null)]
    [InlineData("WINDOWS", Architecture.X64, false, null)]
    [InlineData("OSX", Architecture.Arm64, false, null)]
    public void PackageMatchesTheRunningArchitectureAndInstallation(string os, Architecture architecture, bool packaged, string? suffix)
    {
        Assert.Equal(suffix, GitHubUpdateService.AssetSuffix(OSPlatform.Create(os), architecture, packaged));
    }

    /// <summary>
    /// Supplies a synthetic release with distractor assets and checks that automatic installation selects the matching version and package
    /// </summary>
    [Fact]
    public async Task CheckIgnoresOtherVersionsArchitecturesAndPortableAssets()
    {
        using var http = Client(
            (LatestApi, () => ReleaseResponse(
                ("ClipboardPal-42.7.8-linux-x64.AppImage", $"{Release}/download/v42.7.8/ClipboardPal-42.7.8-linux-x64.AppImage"),
                ("ClipboardPal-42.7.9-win64.msi", $"{Release}/download/{Tag}/ClipboardPal-42.7.9-win64.msi"),
                ("ClipboardPal-42.7.9-linux-x64.zip", $"{Release}/download/{Tag}/ClipboardPal-42.7.9-linux-x64.zip"),
                (Package, PackageUrl), (Package + ".sha256sum", ChecksumUrl))));
        var service = Service(http);

        var check = await service.CheckAsync();

        Assert.True(check.UpdateAvailable);
        Assert.True(check.CanAutoInstall);
        Assert.Equal(Package, check.AssetName);
        Assert.Equal(PackageUrl, check.AssetUrl);
        Assert.Equal(Version.Parse("42.7.9"), check.Latest);
        Assert.Equal($"{Release}/tag/{Tag}", check.ReleaseUrl);
    }

    /// <summary>
    /// Preserves the release page for a manual update when the automatic package and checksum cannot be used
    /// </summary>
    /// <param name="hasChecksum">Whether the release contains the package checksum</param>
    /// <param name="badPackageUrl">Whether the package URL points outside the expected release</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task CheckPreservesManualUpgradeWhenTheMatchingPairIsUnusable(bool hasChecksum, bool badPackageUrl)
    {
        var assets = new List<(string, string)> { (Package, badPackageUrl ? "https://example.invalid/package" : PackageUrl) };
        if (hasChecksum)
        {
            assets.Add((Package + ".sha256sum", badPackageUrl ? ChecksumUrl : "https://example.invalid/checksum"));
        }

        using var http = Client((LatestApi, () => ReleaseResponse(assets.ToArray())));
        var result = await Service(http).CheckAsync();

        Assert.True(result.UpdateAvailable);
        Assert.False(result.CanAutoInstall);
        Assert.Null(result.AssetName);
        Assert.Null(result.AssetUrl);
    }

    /// <summary>
    /// Checks that the installer callback gets the verified file before the quit callback, using temporary storage and stubbed HTTP
    /// </summary>
    [Fact]
    public async Task AVerifiedPackageIsPassedToTheInstallerBeforeQuitting()
    {
        using var http = Client(
            (ChecksumUrl, () => Reply(new StringContent($"{Hash} *{Package}\r\n"))),
            (PackageUrl, () => Reply(new ByteArrayContent(Contents))));
        var events = new List<string>();
        var service = Service(http, package =>
        {
            Assert.Equal(Package, Path.GetFileName(package));
            Assert.Equal(Contents, File.ReadAllBytes(package));
            Assert.False(File.Exists(package + ".part"));
            events.Add("install");
        }, () => events.Add("quit"));

        await service.InstallAsync(Update());

        Assert.Equal(new[] { "install", "quit" }, events);
        Assert.Single(_root.EnumerateDirectories());
    }

    /// <summary>
    /// Rejects mismatched asset metadata before making a request or creating a download directory
    /// </summary>
    /// <param name="name">Untrusted asset name</param>
    /// <param name="url">Untrusted asset URL</param>
    [Theory]
    [InlineData("ClipboardPal-42.7.9-win64.msi", PackageUrl)]
    [InlineData("../ClipboardPal-42.7.9-linux-x64.AppImage", PackageUrl)]
    [InlineData(Package, "https://example.invalid/ClipboardPal-42.7.9-linux-x64.AppImage")]
    public async Task InstallRejectsMismatchedAssetsBeforeAnyRequest(string name, string url)
    {
        using var http = Client();
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(http).InstallAsync(Update() with
        {
            AssetName = name,
            AssetUrl = url
        }));
        Assert.Empty(_root.EnumerateFileSystemInfos());
    }

    /// <summary>
    /// Rejects invalid checksum records before requesting the package or writing a partial file
    /// </summary>
    /// <param name="variant">Kind of malformed or mismatched checksum response</param>
    [Theory]
    [InlineData("wrong-file")]
    [InlineData("malformed")]
    [InlineData("extra-record")]
    public async Task InvalidChecksumStopsBeforeDownloadingThePackage(string variant)
    {
        var checksum = variant switch
        {
            "wrong-file" => $"{Hash}  ClipboardPal-42.7.9-win64.msi",
            "malformed" => $"not-a-checksum  {Package}",
            "extra-record" => $"{Hash}  {Package}\n{Hash}  another-package",
            _ => throw new ArgumentOutOfRangeException(nameof(variant))
        };
        using var http = Client((ChecksumUrl, () => Reply(new StringContent(checksum))));

        await Assert.ThrowsAsync<InvalidDataException>(() => Service(http).InstallAsync(Update()));
        Assert.Empty(_root.EnumerateFileSystemInfos());
    }

    /// <summary>
    /// Stops on a missing checksum response and leaves temporary storage empty
    /// </summary>
    [Fact]
    public async Task MissingChecksumStopsBeforeDownloadingThePackage()
    {
        using var http = Client((ChecksumUrl, () => new HttpResponseMessage(HttpStatusCode.NotFound)));

        await Assert.ThrowsAsync<HttpRequestException>(() => Service(http).InstallAsync(Update()));
        Assert.Empty(_root.EnumerateFileSystemInfos());
    }

    /// <summary>
    /// Checks that a hash mismatch removes the partial file and a later valid download can succeed
    /// </summary>
    [Fact]
    public async Task IncorrectHashCleansThePartialFileAndAllowsRetry()
    {
        var corrupt = Contents.ToArray();
        corrupt[0] ^= 0xFF;
        var requests = 0;
        using var http = Client(
            (ChecksumUrl, () => Reply(new StringContent($"{Hash}  {Package}\n"))),
            (PackageUrl, () => Reply(new ByteArrayContent(++requests == 1 ? corrupt : Contents))));
        string? handedOff = null;
        var service = Service(http, package => handedOff = package, () => { });

        await Assert.ThrowsAsync<InvalidDataException>(() => service.InstallAsync(Update()));
        Assert.Null(handedOff);
        Assert.Empty(_root.EnumerateFileSystemInfos());

        await service.InstallAsync(Update());
        Assert.NotNull(handedOff);
    }

    /// <summary>
    /// Blocks a stubbed response body until the download deadline and checks that temporary files are removed
    /// </summary>
    [Fact]
    public async Task StalledPackageBodyTimesOutAndCleansThePartialFile()
    {
        using var stream = new StalledStream();
        using var http = Client(
            (ChecksumUrl, () => Reply(new StringContent($"{Hash}  {Package}\n"))),
            (PackageUrl, () => Reply(new StreamContent(stream))));
        var service = Service(http, timeout: TimeSpan.FromSeconds(1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.InstallAsync(Update()));

        Assert.True(stream.ReadStarted);
        Assert.Empty(_root.EnumerateFileSystemInfos());
    }

    /// <summary>
    /// Injects an installer startup exception and checks that the verified download is deleted
    /// </summary>
    [Fact]
    public async Task InstallerStartupFailureCleansTheVerifiedDownload()
    {
        using var http = Client(
            (ChecksumUrl, () => Reply(new StringContent($"{Hash}  {Package}\n"))),
            (PackageUrl, () => Reply(new ByteArrayContent(Contents))));
        var service = Service(http, _ => throw new IOException("Synthetic startup failure"));

        await Assert.ThrowsAsync<IOException>(() => service.InstallAsync(Update()));
        Assert.Empty(_root.EnumerateFileSystemInfos());
    }

    /// <summary>
    /// Serves unrelated bytes with a valid matching checksum and verifies they never reach the installer
    /// </summary>
    /// <param name="suffix">Installer format required by the chosen asset suffix</param>
    [Theory]
    [InlineData(LinuxSuffix)]
    [InlineData("-macos-arm64.dmg")]
    [InlineData("-macos-intel.dmg")]
    [InlineData("-win64.msi")]
    [InlineData("-win32.msi")]
    public async Task MatchingChecksumDoesNotAllowUnrelatedContentToReachTheInstaller(string suffix)
    {
        var update = Update(suffix);
        var unrelated = Encoding.UTF8.GetBytes("SYNTHETIC_NOT_AN_INSTALLER");
        var hash = Convert.ToHexString(SHA256.HashData(unrelated));
        using var http = Client(
            (update.AssetUrl + ".sha256sum", () => Reply(new StringContent($"{hash}  {update.AssetName}\n"))),
            (update.AssetUrl!, () => Reply(new ByteArrayContent(unrelated))));
        var service = Service(http, suffix: suffix);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => service.InstallAsync(update));

        Assert.Contains("expected installer format", error.Message, StringComparison.Ordinal);
        Assert.Empty(_root.EnumerateFileSystemInfos());
    }

    /// <summary>
    /// Checks AppImage format recognition using synthetic ELF headers and invalid architecture and section offsets
    /// </summary>
    [Fact]
    public void AppImageValidationRejectsOtherArchitecturesAndAnOutOfBoundsSectionTable()
    {
        var headers = AppImageHeaders();
        Assert.True(HasFormat(headers, LinuxSuffix));
        Assert.False(HasFormat(headers[..^1], LinuxSuffix));

        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(18), 183); // EM_AARCH64
        Assert.False(HasFormat(headers, LinuxSuffix));

        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(18), 62);
        BinaryPrimitives.WriteUInt64LittleEndian(headers.AsSpan(40), ulong.MaxValue);
        Assert.False(HasFormat(headers, LinuxSuffix));
    }

    /// <summary>
    /// Checks that only a disk image with a complete and bounded UDIF trailer is accepted
    /// </summary>
    /// <param name="suffix">macOS package suffix used to select the format validator</param>
    [Theory]
    [InlineData("-macos-arm64.dmg")]
    [InlineData("-macos-intel.dmg")]
    public void DiskImageValidationRequiresABoundedUdifTrailer(string suffix)
    {
        var headers = new byte[640];
        var trailer = headers.AsSpan(128);
        "koly"u8.CopyTo(trailer);
        BinaryPrimitives.WriteUInt32BigEndian(trailer[8..], 512);
        BinaryPrimitives.WriteUInt64BigEndian(trailer[32..], 64);
        BinaryPrimitives.WriteUInt64BigEndian(trailer[216..], 64);
        BinaryPrimitives.WriteUInt64BigEndian(trailer[224..], 64);
        Assert.True(HasFormat(headers, suffix));
        Assert.False(HasFormat(headers[..^1], suffix));

        BinaryPrimitives.WriteUInt64BigEndian(trailer[224..], ulong.MaxValue);
        Assert.False(HasFormat(headers, suffix));
    }

    /// <summary>
    /// Checks MSI format recognition by varying compound-file layout and corrupting the class and sector data
    /// </summary>
    /// <param name="suffix">Windows package suffix under test</param>
    /// <param name="formatVersion">Compound-file format major version</param>
    /// <param name="sectorShift">Power of two defining the compound-file sector size</param>
    [Theory]
    [InlineData("-win64.msi", 3, 9)]
    [InlineData("-win32.msi", 4, 12)]
    public void MsiValidationRequiresTheInstallerClassAndBoundedSectors(string suffix, ushort formatVersion, ushort sectorShift)
    {
        var sectorSize = 1 << sectorShift;
        var headers = new byte[3 * sectorSize];
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(headers, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(26), formatVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(28), 0xfffe);
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(30), sectorShift);
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(44), 1); // FAT sector count
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(76), 1); // First FAT sector
        headers[sectorSize + 66] = 5; // Root directory entry in sector 0
        var classId = headers.AsSpan(sectorSize + 80, 16);
        var installerClass = new Guid("000c1084-0000-0000-c000-000000000046");
        installerClass.TryWriteBytes(classId);
        Assert.True(HasFormat(headers, suffix));
        Assert.False(HasFormat(headers[..^1], suffix));

        classId.Clear();
        Assert.False(HasFormat(headers, suffix));

        installerClass.TryWriteBytes(classId);
        BinaryPrimitives.WriteUInt32LittleEndian(headers.AsSpan(48), uint.MaxValue);
        Assert.False(HasFormat(headers, suffix));
    }

    /// <summary>
    /// Assembles only the ELF and SquashFS structures used by the AppImage format check
    /// </summary>
    private static byte[] AppImageHeaders()
    {
        // The handoff callback is never a real installer. Model an ELF64 header, its last section
        // table entry, and the SquashFS superblock read by this check.
        var headers = new byte[64 + 64 + 96];
        "\u007fELF\u0002\u0001\u0001"u8.CopyTo(headers);
        "AI\u0002"u8.CopyTo(headers.AsSpan(8));
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(16), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(18), 62);
        BinaryPrimitives.WriteUInt64LittleEndian(headers.AsSpan(40), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(58), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(headers.AsSpan(60), 1);
        "hsqs"u8.CopyTo(headers.AsSpan(128));
        return headers;
    }

    /// <summary>
    /// Runs the package format detector against a read-only in-memory fixture
    /// </summary>
    /// <param name="file">Synthetic package bytes</param>
    /// <param name="suffix">Suffix identifying the expected platform format</param>
    private static bool HasFormat(byte[] file, string suffix)
    {
        using var stream = new MemoryStream(file);
        return GitHubUpdateService.HasPackageFormat(stream, suffix);
    }

    /// <summary>
    /// Builds an updater with local storage and callbacks so the fixture never starts an actual installer
    /// </summary>
    /// <param name="http">Client serving only registered fixture requests</param>
    /// <param name="install">Optional callback inspecting the installer input</param>
    /// <param name="quit">Optional callback observing application shutdown</param>
    /// <param name="timeout">Download timeout override for deadline tests</param>
    /// <param name="suffix">Package suffix reported for the current installation</param>
    private GitHubUpdateService Service(HttpClient http, Action<string>? install = null, Action? quit = null,
        TimeSpan? timeout = null, string suffix = LinuxSuffix) =>
        new(_root.FullName, () =>
        {
            Assert.NotNull(quit);
            quit();
            return Task.CompletedTask;
        }, http, () => suffix,
            (path, _) => (install ?? throw new InvalidOperationException("Unexpected installer handoff"))(path),
            timeout ?? TimeSpan.FromSeconds(10));

    /// <summary>
    /// Creates consistent update metadata for the fixture release
    /// </summary>
    /// <param name="suffix">Suffix selecting the synthetic package and its verification format</param>
    private static UpdateCheck Update(string suffix = LinuxSuffix)
    {
        var name = "ClipboardPal-42.7.9" + suffix;
        return new UpdateCheck(new Version(2, 0, 3), new Version(42, 7, 9), Tag,
            $"{Release}/tag/{Tag}", name, $"{Release}/download/{Tag}/{name}");
    }

    /// <summary>
    /// Builds a successful fixture HTTP response around the supplied body
    /// </summary>
    /// <param name="content">Content returned by the registered endpoint</param>
    private static HttpResponseMessage Reply(HttpContent content) => new(HttpStatusCode.OK) { Content = content };

    /// <summary>
    /// Serializes release metadata and the given assets in the shape expected by the updater
    /// </summary>
    /// <param name="assets">Synthetic release asset names and URLs</param>
    private static HttpResponseMessage ReleaseResponse(params (string Name, string Url)[] assets) =>
        Reply(new StringContent(JsonSerializer.Serialize(new
        {
            tag_name = Tag,
            html_url = $"{Release}/tag/{Tag}",
            assets = assets.Select(asset => new { name = asset.Name, browser_download_url = asset.Url })
        })));

    /// <summary>
    /// Creates an HTTP client whose handler fails on unexpected endpoints
    /// </summary>
    /// <param name="endpoints">Endpoint URLs and response factories</param>
    private static HttpClient Client(params (string Url, Func<HttpResponseMessage> Respond)[] endpoints) =>
        new(new StubHandler(endpoints.ToDictionary(endpoint => endpoint.Url, endpoint => endpoint.Respond)));

    /// <summary>
    /// Deletes the temporary updater root and every test download below it
    /// </summary>
    public void Dispose() => _root.Delete(recursive: true);

    /// <summary>
    /// Stores response factories for the test's allowed requests
    /// </summary>
    /// <param name="endpoints">Map keyed by absolute request URI</param>
    private sealed class StubHandler(Dictionary<string, Func<HttpResponseMessage>> endpoints) : HttpMessageHandler
    {
        /// <summary>
        /// Returns the registered response and fails on unexpected HTTP traffic
        /// </summary>
        /// <param name="request">HTTP request produced by the service</param>
        /// <param name="cancellationToken">Cancellation token unused by immediate fixture responses</param>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.True(endpoints.TryGetValue(request.RequestUri!.AbsoluteUri, out var respond), "Unexpected HTTP request.");
            return Task.FromResult(respond());
        }
    }

    private sealed class StalledStream : MemoryStream
    {
        public bool ReadStarted { get; private set; }

        /// <summary>
        /// Creates a nonempty stream whose async reads can stall after HTTP headers are accepted
        /// </summary>
        public StalledStream()
        {
            WriteByte(42);
            Position = 0;
        }

        /// <summary>
        /// Signals that body reading started and waits until canceled without producing a byte
        /// </summary>
        /// <param name="buffer">Destination buffer from the downloader</param>
        /// <param name="cancellationToken">Download token controlling the stalled read</param>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted = true;
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }
}
