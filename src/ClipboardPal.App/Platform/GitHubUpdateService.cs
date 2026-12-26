using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClipboardPal.Core.Abstractions;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Platform;

/// <summary>Downloads and verifies the matching GitHub Release package before handing off to its platform installer.</summary>
public sealed class GitHubUpdateService : IUpdateService
{
    private const string Repo = "RASLK/ClipboardPal";
    private const string Releases = "https://github.com/" + Repo + "/releases";
    private const long MaxPackageBytes = 512L * 1024 * 1024;
    private static readonly Guid MsiPackageClass = new("000c1084-0000-0000-c000-000000000046");
    private static readonly HttpClient Http = CreateClient();

    private readonly string _updatesDirectory;
    private readonly Func<Task> _quitForUpdate;
    private readonly HttpClient _http;
    private readonly Func<string?> _assetSuffix;
    private readonly Action<string, string> _launchInstaller;
    private readonly TimeSpan _downloadTimeout;
    private int _installing;

    /// <summary>
    /// Uses the profile's updates directory and the platform installer with a five-minute download budget
    /// </summary>
    /// <param name="store">The history store that supplies the profile root</param>
    /// <param name="quitForUpdate">The shutdown callback used after installer launch</param>
    public GitHubUpdateService(HistoryStore store, Func<Task> quitForUpdate)
        : this(Path.Combine(store.RootDirectory, "updates"), quitForUpdate, Http, CurrentAssetSuffix,
            LaunchInstaller, TimeSpan.FromMinutes(5))
    {
    }

    /// <summary>
    /// Configures the metadata and download client and the callbacks used to hand off a verified update
    /// </summary>
    /// <param name="updatesDirectory">The root under which each download gets a private directory</param>
    /// <param name="quitForUpdate">Requests orderly application exit after handoff</param>
    /// <param name="http">The HTTP client used for release requests</param>
    /// <param name="assetSuffix">Detects the package suffix for the running installation</param>
    /// <param name="launchInstaller">Starts the installer with the verified package path and version</param>
    /// <param name="downloadTimeout">The deadline shared by checksum and package downloads</param>
    internal GitHubUpdateService(string updatesDirectory, Func<Task> quitForUpdate, HttpClient http,
        Func<string?> assetSuffix, Action<string, string> launchInstaller, TimeSpan downloadTimeout)
    {
        _updatesDirectory = updatesDirectory;
        _quitForUpdate = quitForUpdate;
        _http = http;
        _assetSuffix = assetSuffix;
        _launchInstaller = launchInstaller;
        _downloadTimeout = downloadTimeout;
    }

    /// <summary>
    /// Creates the shared release client with bounded responses and ClipboardPal's version in the User-Agent
    /// </summary>
    /// <returns>The configured GitHub release client</returns>
    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ClipboardPal", CurrentVersion().ToString(3)));
        return client;
    }

    /// <summary>
    /// Reads the executing assembly version for comparison with published packages
    /// </summary>
    /// <returns>The normalized application version</returns>
    private static Version CurrentVersion() =>
        NormalizeVersion(typeof(GitHubUpdateService).Assembly.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>
    /// Normalizes release comparisons to the three fields shared with installer metadata
    /// </summary>
    /// <param name="version">The application or release version</param>
    /// <returns>The major, minor, and nonnegative build fields</returns>
    private static Version NormalizeVersion(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0));

    /// <summary>
    /// Checks the latest GitHub release and offers automatic installation only when both expected assets are present
    /// </summary>
    /// <param name="cancellationToken">Cancellation for the release metadata request</param>
    /// <returns>The release metadata and the matching download when available</returns>
    public async Task<UpdateCheck> CheckAsync(CancellationToken cancellationToken = default)
    {
        var json = await _http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest", cancellationToken)
            .ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? string.Empty;
        var version = tag.TrimStart('v', 'V');
        var latest = Version.TryParse(version, out var parsed) ? NormalizeVersion(parsed) : new Version(0, 0, 0);
        var releaseUrl = root.TryGetProperty("html_url", out var url) && url.GetString() is { } candidate &&
            candidate.StartsWith(Releases + "/tag/", StringComparison.Ordinal) ? candidate : Releases;

        var suffix = _assetSuffix();
        var name = suffix is null || parsed is null ? null : $"ClipboardPal-{version}{suffix}";
        if (name is null ||
            !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array ||
            !HasAsset(assets, tag, name) || !HasAsset(assets, tag, name + ".sha256sum"))
        {
            return new UpdateCheck(CurrentVersion(), latest, tag, releaseUrl, null, null);
        }

        return new UpdateCheck(CurrentVersion(), latest, tag, releaseUrl, name, AssetUrl(tag, name));
    }

    /// <summary>
    /// Accepts a release asset only when both its name and canonical download URL match
    /// </summary>
    /// <param name="assets">The release's asset array</param>
    /// <param name="tag">The release tag</param>
    /// <param name="name">The exact expected asset name</param>
    /// <returns>True when a matching asset is listed</returns>
    private static bool HasAsset(JsonElement assets, string tag, string name)
    {
        var expectedUrl = AssetUrl(tag, name);
        return assets.EnumerateArray().Any(asset => asset.ValueKind == JsonValueKind.Object &&
            asset.TryGetProperty("name", out var assetName) && assetName.ValueKind == JsonValueKind.String &&
            assetName.ValueEquals(name) && asset.TryGetProperty("browser_download_url", out var url) &&
            url.ValueKind == JsonValueKind.String && url.ValueEquals(expectedUrl));
    }

    /// <summary>
    /// Constructs the repository's download URL without trusting a URL from release metadata
    /// </summary>
    /// <param name="tag">The release tag</param>
    /// <param name="name">The asset name</param>
    /// <returns>The canonical URL with the path components escaped independently</returns>
    private static string AssetUrl(string tag, string name) =>
        $"{Releases}/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(name)}";

    /// <summary>
    /// Selects the expected package for the running architecture and the detected installation type
    /// </summary>
    /// <returns>The supported installer suffix, or null for a portable or unsupported installation</returns>
    private static string? CurrentAssetSuffix()
    {
        var architecture = RuntimeInformation.ProcessArchitecture;
        if (OperatingSystem.IsWindows())
        {
            return AssetSuffix(OSPlatform.Windows, architecture, IsWindowsMsiInstall());
        }
        if (OperatingSystem.IsMacOS())
        {
            return AssetSuffix(OSPlatform.OSX, architecture, CurrentMacAppBundle() is not null);
        }
        return OperatingSystem.IsLinux()
            ? AssetSuffix(OSPlatform.Linux, architecture, CurrentAppImage() is not null)
            : null;
    }

    /// <summary>
    /// Maps a supported packaged installation to its published installer filename suffix
    /// </summary>
    /// <param name="platform">The running operating system</param>
    /// <param name="architecture">The running process architecture</param>
    /// <param name="packaged">Whether the executable is an installed, updatable package</param>
    /// <returns>The exact installer suffix, or null when no package applies</returns>
    internal static string? AssetSuffix(OSPlatform platform, Architecture architecture, bool packaged) =>
        packaged ? (platform, architecture) switch
        {
            (var os, Architecture.X64) when os == OSPlatform.Windows => "-win64.msi",
            (var os, Architecture.X86) when os == OSPlatform.Windows => "-win32.msi",
            (var os, Architecture.Arm64) when os == OSPlatform.OSX => "-macos-arm64.dmg",
            (var os, Architecture.X64) when os == OSPlatform.OSX => "-macos-intel.dmg",
            (var os, Architecture.X64) when os == OSPlatform.Linux => "-linux-x64.AppImage",
            _ => null
        } : null;

    /// <summary>
    /// Recognizes an MSI installation by the apphost's expected path under Program Files
    /// </summary>
    /// <returns>True when the executable matches one of the packaged MSI paths</returns>
    private static bool IsWindowsMsiInstall()
    {
        // The single-file bundle may extract to a separate directory. Match the MSI's installed apphost.
        var executable = Environment.ProcessPath;
        return executable is not null && new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
            .Select(Environment.GetFolderPath)
            .Any(root => root.Length > 0 && executable.Equals(
                Path.Combine(root, "ClipboardPal", "ClipboardPal.exe"), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Checks the current AppImage path before allowing an in-place Linux update
    /// </summary>
    /// <returns>The existing absolute AppImage path, or null when unavailable</returns>
    private static string? CurrentAppImage()
    {
        var path = Environment.GetEnvironmentVariable("APPIMAGE");
        return path is not null && Path.IsPathFullyQualified(path) && File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Serializes update attempts, verifies the downloaded package, and hands it off before requesting an orderly quit
    /// </summary>
    /// <param name="update">The checked release and its selected asset</param>
    /// <param name="progress">The optional download percentage callback</param>
    /// <param name="cancellationToken">Cancellation for checksum and package verification before handoff</param>
    public async Task InstallAsync(UpdateCheck update, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        var version = update.TagName.TrimStart('v', 'V');
        var suffix = _assetSuffix();
        var name = $"ClipboardPal-{version}{suffix}";
        if (suffix is null || !Version.TryParse(version, out var latest) || NormalizeVersion(latest) <= CurrentVersion() ||
            update.AssetName != name || update.AssetUrl != AssetUrl(update.TagName, name))
        {
            throw new InvalidOperationException("No release package matches this installation.");
        }

        if (Interlocked.Exchange(ref _installing, 1) != 0)
        {
            throw new InvalidOperationException("An update is already in progress.");
        }

        string? directory = null;
        var handedOff = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_downloadTimeout);
            var expectedHash = await ReadChecksumAsync(update.AssetUrl + ".sha256sum", name, timeout.Token)
                .ConfigureAwait(false);

            directory = Path.Combine(_updatesDirectory, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var destination = Path.Combine(directory, name);
            await DownloadAsync(update.AssetUrl, destination, suffix, expectedHash, progress, timeout.Token)
                .ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();

            _launchInstaller(destination, version);
            handedOff = true;
            await _quitForUpdate().ConfigureAwait(false);
        }
        // The installer owns the package directory after launch, including cleanup and rollback
        finally
        {
            if (!handedOff)
            {
                if (directory is not null)
                {
                    try { Directory.Delete(directory, recursive: true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                Volatile.Write(ref _installing, 0);
            }
        }
    }

    /// <summary>
    /// Opens a validated release page in the system browser and falls back to the project's release list
    /// </summary>
    /// <param name="update">The checked release whose page should be opened</param>
    public void OpenReleasePage(UpdateCheck update)
    {
        var url = update.ReleaseUrl.StartsWith(Releases + "/tag/", StringComparison.Ordinal) ? update.ReleaseUrl : Releases;
        var startInfo = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(url) { UseShellExecute = true }
            : new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open")
            {
                ArgumentList = { url },
                UseShellExecute = false
            };
        Process.Start(startInfo)?.Dispose();
    }

    /// <summary>
    /// Reads a small checksum sidecar and verifies that it names the exact package
    /// </summary>
    /// <param name="url">The canonical checksum asset URL</param>
    /// <param name="name">The expected package filename</param>
    /// <param name="ct">Cancellation for the sidecar download</param>
    /// <returns>The 32-byte expected SHA-256 digest</returns>
    private async Task<byte[]> ReadChecksumAsync(string url, string name, CancellationToken ct)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(4096, ct).ConfigureAwait(false);
        var line = (await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).TrimEnd('\r', '\n');
        var hash = new byte[32];

        // sha256sum emits "<hash>  <name>" or "<hash> *<name>" for binary mode.
        if (line.Length != 66 + name.Length || line[64] != ' ' || line[65] is not (' ' or '*') ||
            !line.AsSpan(66).SequenceEqual(name) ||
            Convert.FromHexString(line.AsSpan(0, 64), hash, out _, out _) != System.Buffers.OperationStatus.Done)
        {
            throw new InvalidDataException("The update checksum file does not describe this package.");
        }

        return hash;
    }

    /// <summary>
    /// Streams a size-bounded download into a partial file and renames it only after checksum and format validation
    /// </summary>
    /// <param name="url">The canonical package asset URL</param>
    /// <param name="destination">The final path in the update directory</param>
    /// <param name="suffix">The expected installer filename suffix</param>
    /// <param name="expectedHash">The digest from the checksum sidecar</param>
    /// <param name="progress">The optional percentage callback when size is known</param>
    /// <param name="ct">Cancellation shared with the checksum request</param>
    private async Task DownloadAsync(string url, string destination, string suffix, byte[] expectedHash,
        IProgress<int>? progress, CancellationToken ct)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        if (total is <= 0 or > MaxPackageBytes)
        {
            throw new InvalidDataException("The update package size is invalid.");
        }

        var partial = destination + ".part";
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using (var target = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        await using (var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        {
            var buffer = new byte[81920];
            long done = 0;
            int read;
            var lastPercent = -1;
            while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                done += read;
                if (done > MaxPackageBytes || done > total)
                {
                    throw new InvalidDataException("The update package exceeded the expected size.");
                }

                digest.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                if (total is > 0)
                {
                    var percent = (int)(done * 100 / total.Value);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        progress?.Report(percent);
                    }
                }
            }

            if (done == 0 || (total.HasValue && done != total.Value) ||
                !digest.GetHashAndReset().AsSpan().SequenceEqual(expectedHash))
            {
                throw new InvalidDataException("The update download is incomplete or its SHA-256 checksum does not match.");
            }
        }

        ct.ThrowIfCancellationRequested();
        using (var file = File.OpenRead(partial))
        {
            if (!HasPackageFormat(file, suffix))
            {
                throw new InvalidDataException("The update package does not match the expected installer format.");
            }
        }

        File.Move(partial, destination);
    }

    /// <summary>
    /// Checks the downloaded file's structural markers for its expected installer format
    /// </summary>
    /// <param name="file">The open package stream</param>
    /// <param name="suffix">The package suffix selected for this installation</param>
    /// <returns>True when the expected format checks pass</returns>
    internal static bool HasPackageFormat(Stream file, string suffix) => suffix switch
    {
        "-linux-x64.AppImage" => IsX64AppImage(file),
        "-macos-arm64.dmg" or "-macos-intel.dmg" => IsDiskImage(file),
        "-win64.msi" or "-win32.msi" => IsWindowsInstaller(file),
        _ => false
    };

    /// <summary>
    /// Checks the x64 ELF and Type 2 AppImage headers and locates the SquashFS signature within the file
    /// </summary>
    /// <param name="file">The downloaded AppImage stream</param>
    /// <returns>True when the expected header and payload checks pass</returns>
    private static bool IsX64AppImage(Stream file)
    {
        const int elfHeaderSize = 64;
        const int sectionHeaderSize = 64;
        Span<byte> header = stackalloc byte[elfHeaderSize];
        if (file.Length < elfHeaderSize || !ReadAt(file, 0, header) ||
            !header.StartsWith("\u007fELF\u0002\u0001\u0001"u8) || !header.Slice(8, 3).SequenceEqual("AI\u0002"u8) ||
            BinaryPrimitives.ReadUInt16LittleEndian(header[16..]) is not (2 or 3) || // ET_EXEC or ET_DYN
            BinaryPrimitives.ReadUInt16LittleEndian(header[18..]) != 62) // EM_X86_64
        {
            return false;
        }

        var sectionOffset = BinaryPrimitives.ReadUInt64LittleEndian(header[40..]);
        var sectionCount = BinaryPrimitives.ReadUInt16LittleEndian(header[60..]);
        if (sectionOffset < elfHeaderSize || sectionCount == 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(header[58..]) != sectionHeaderSize ||
            !FitsInFile(sectionOffset, (ulong)sectionCount * sectionHeaderSize, file.Length))
        {
            return false;
        }

        // The Type 2 runtime locates SquashFS after the section table and the last section.
        var tableEnd = sectionOffset + (ulong)sectionCount * sectionHeaderSize;
        if (!ReadAt(file, (long)tableEnd - sectionHeaderSize, header))
        {
            return false;
        }
        var lastOffset = BinaryPrimitives.ReadUInt64LittleEndian(header[24..]);
        var lastLength = BinaryPrimitives.ReadUInt64LittleEndian(header[32..]);
        if (!FitsInFile(lastOffset, lastLength, file.Length))
        {
            return false;
        }

        var payloadOffset = Math.Max(tableEnd, lastOffset + lastLength);
        return FitsInFile(payloadOffset, 96, file.Length) && // SquashFS superblock size
            ReadAt(file, (long)payloadOffset, header[..4]) && header[..4].SequenceEqual("hsqs"u8);
    }

    /// <summary>
    /// Checks the DMG trailer and verifies that its declared data and property-list ranges precede it
    /// </summary>
    /// <param name="file">The downloaded disk image stream</param>
    /// <returns>True when the expected trailer and range checks pass</returns>
    private static bool IsDiskImage(Stream file)
    {
        Span<byte> trailer = stackalloc byte[512];
        var trailerOffset = file.Length - trailer.Length;
        if (trailerOffset <= 0 || !ReadAt(file, trailerOffset, trailer) || !trailer.StartsWith("koly"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(trailer[8..]) != trailer.Length)
        {
            return false;
        }

        var dataOffset = BinaryPrimitives.ReadUInt64BigEndian(trailer[24..]);
        var dataLength = BinaryPrimitives.ReadUInt64BigEndian(trailer[32..]);
        var plistOffset = BinaryPrimitives.ReadUInt64BigEndian(trailer[216..]);
        var plistLength = BinaryPrimitives.ReadUInt64BigEndian(trailer[224..]);
        return dataLength > 0 && plistLength > 0 && FitsInFile(dataOffset, dataLength, trailerOffset) &&
            FitsInFile(plistOffset, plistLength, trailerOffset);
    }

    /// <summary>
    /// Checks the compound file's sector metadata and root storage identity for a Windows Installer database
    /// </summary>
    /// <param name="file">The downloaded MSI stream</param>
    /// <returns>True when the structural checks and expected class ID match</returns>
    private static bool IsWindowsInstaller(Stream file)
    {
        Span<byte> header = stackalloc byte[512];
        ReadOnlySpan<byte> compoundMagic = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
        if (file.Length < header.Length || !ReadAt(file, 0, header) || !header.StartsWith(compoundMagic) ||
            BinaryPrimitives.ReadUInt16LittleEndian(header[28..]) != 0xfffe)
        {
            return false;
        }

        var sectorSize = (BinaryPrimitives.ReadUInt16LittleEndian(header[26..]),
            BinaryPrimitives.ReadUInt16LittleEndian(header[30..])) switch
        {
            (3, 9) => 512,
            (4, 12) => 4096,
            _ => 0
        };
        if (sectorSize == 0 || file.Length % sectorSize != 0)
        {
            return false;
        }

        var sectors = file.Length / sectorSize - 1;
        var fatCount = BinaryPrimitives.ReadUInt32LittleEndian(header[44..]);
        var firstDirectory = BinaryPrimitives.ReadUInt32LittleEndian(header[48..]);
        var firstFat = BinaryPrimitives.ReadUInt32LittleEndian(header[76..]);
        if (fatCount == 0 || fatCount >= sectors || firstDirectory >= sectors || firstFat >= sectors || firstDirectory == firstFat)
        {
            return false;
        }

        // The first directory entry must be root storage with the Windows Installer package CLSID.
        var rootEntry = header[..128];
        return ReadAt(file, (1L + firstDirectory) * sectorSize, rootEntry) && rootEntry[66] == 5 &&
            new Guid(rootEntry.Slice(80, 16)) == MsiPackageClass;
    }

    /// <summary>
    /// Validates an unsigned file range without overflowing by adding the offset and size
    /// </summary>
    /// <param name="offset">The proposed start offset</param>
    /// <param name="size">The proposed byte count</param>
    /// <param name="length">The known file length</param>
    /// <returns>True when the entire range lies within the file</returns>
    private static bool FitsInFile(ulong offset, ulong size, long length) =>
        offset <= (ulong)length && size <= (ulong)length - offset;

    /// <summary>
    /// Seeks to a package offset and reads exactly the requested span when available
    /// </summary>
    /// <param name="file">The seekable package stream</param>
    /// <param name="offset">The offset to read from</param>
    /// <param name="destination">The buffer to fill</param>
    /// <returns>True when the buffer was filled</returns>
    private static bool ReadAt(Stream file, long offset, Span<byte> destination)
    {
        file.Position = offset;
        return file.ReadAtLeast(destination, destination.Length, throwOnEndOfStream: false) == destination.Length;
    }

    /// <summary>
    /// Starts the platform handoff process that waits for ClipboardPal to exit before replacing it
    /// </summary>
    /// <param name="package">The verified installer package</param>
    /// <param name="version">The version expected by the native installer script</param>
    private static void LaunchInstaller(string package, string version)
    {
        ProcessStartInfo startInfo;
        if (OperatingSystem.IsWindows())
        {
            startInfo = WindowsInstaller(package, version);
        }
        else if (OperatingSystem.IsMacOS())
        {
            var architecture = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x86_64";
            startInfo = ShellInstaller(package, CurrentMacAppBundle(), MacInstaller);
            startInfo.ArgumentList.Add(version);
            startInfo.ArgumentList.Add(architecture);
        }
        else if (OperatingSystem.IsLinux())
        {
            startInfo = ShellInstaller(package, CurrentAppImage(), LinuxInstaller);
        }
        else
        {
            throw new PlatformNotSupportedException();
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("The update installer could not be started.");
    }

    /// <summary>
    /// Configures Windows PowerShell to check MSI metadata and start the Windows Installer transaction after shutdown
    /// </summary>
    /// <param name="package">The verified MSI path</param>
    /// <param name="version">The release version expected in MSI metadata</param>
    /// <returns>The process configuration for the Windows handoff</returns>
    private static ProcessStartInfo WindowsInstaller(string package, string version)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var command = Convert.ToBase64String(Encoding.Unicode.GetBytes(WindowsInstallerScript));
        return new ProcessStartInfo
        {
            FileName = Path.Combine(windows, "WindowsPowerShell", "v1.0", "powershell.exe"),
            ArgumentList = { "-NoProfile", "-NonInteractive", "-EncodedCommand", command },
            Environment =
            {
                ["CLIPBOARDPAL_INSTALLER_PID"] = Environment.ProcessId.ToString(),
                ["CLIPBOARDPAL_INSTALLER_PACKAGE"] = package,
                ["CLIPBOARDPAL_INSTALLER_EXECUTABLE"] = Environment.ProcessPath!,
                ["CLIPBOARDPAL_INSTALLER_VERSION"] = NormalizeVersion(Version.Parse(version)).ToString(3),
                ["CLIPBOARDPAL_INSTALLER_PLATFORM"] = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? "x64" : "Intel",
            },
            CreateNoWindow = true,
            UseShellExecute = false
        };
    }

    // Check version and platform using Windows Installer itself before applying the MSI
    private const string WindowsInstallerScript =
        """
        $package = $env:CLIPBOARDPAL_INSTALLER_PACKAGE
        $exe = $env:CLIPBOARDPAL_INSTALLER_EXECUTABLE
        $ErrorActionPreference = 'Stop'
        function Test-PackageMetadata {
            $engine = $database = $summary = $view = $record = $null
            try {
                $engine = New-Object -ComObject WindowsInstaller.Installer
                $database = $engine.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $engine, @($package, 0))
                $summary = $database.GetType().InvokeMember('SummaryInformation', 'GetProperty', $null, $database, @(0))
                $template = $summary.GetType().InvokeMember('Property', 'GetProperty', $null, $summary, @(7))
                $platform = ($template -split ';', 2)[0]
                if (!$platform) { $platform = 'Intel' }
                if ($platform -ne $env:CLIPBOARDPAL_INSTALLER_PLATFORM) { return $false }

                $query = 'SELECT `Value` FROM `Property` WHERE `Property` = ''ProductVersion'''
                $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @($query))
                [void]$view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
                $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
                $actual = [Version]$record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(1))
                # Windows Installer compares the first three ProductVersion fields.
                return $actual.ToString(3) -eq $env:CLIPBOARDPAL_INSTALLER_VERSION
            } catch {
                return $false
            } finally {
                foreach ($entry in @($record, $view, $summary, $database, $engine)) {
                    if ($null -ne $entry) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($entry) }
                }
            }
        }
        try {
            $app = Get-Process -Id $env:CLIPBOARDPAL_INSTALLER_PID -ErrorAction SilentlyContinue
            if ($app -and !$app.WaitForExit(30000)) { exit 1 }

            if (!(Test-PackageMetadata)) {
                if (Test-Path -LiteralPath $exe -PathType Leaf) { Start-Process -FilePath $exe }
                exit 1
            }

            $arguments = '/i "{0}" /passive /norestart' -f $package
            $installer = Start-Process -FilePath "$env:SystemRoot\System32\msiexec.exe" -ArgumentList $arguments -PassThru
            # The Windows Installer owns this transaction. Interrupting it can prevent rollback.
            $installer.WaitForExit()
            if ($installer.ExitCode -notin 1641, 3010 -and (Test-Path -LiteralPath $exe -PathType Leaf)) {
                Start-Process -FilePath $exe
            }
            exit $installer.ExitCode
        } finally {
            Remove-Item -LiteralPath (Split-Path -LiteralPath $package) -Recurse -Force -ErrorAction SilentlyContinue
        }
        """;

    // The shell installers wait for the captured app PID before replacing its executable
    private const string WaitForAppExit =
        """
        PID="$1"; PACKAGE="$2"; TARGET="$3"
        WORK="${PACKAGE%/*}"
        wait_for_exit() {
            local i=0
            while kill -0 "$PID" 2>/dev/null; do
                [ "$i" -lt 150 ] || return 1
                sleep 0.2
                i=$((i + 1))
            done
        }
        """;

    // Stage an adjacent bundle and keep the previous one available if replacement fails
    private const string MacInstaller =
        """
        STAGE=""; MNT=""; STOPPED=0; REPLACED=0
        cleanup() {
            local status=$?
            if [ "$status" -ne 0 ] && [ "$STOPPED" -eq 1 ]; then
                if [ -n "$STAGE" ] && [ -d "$STAGE/previous.app" ]; then
                    if { [ "$REPLACED" -eq 0 ] || mv "$TARGET" "$STAGE/failed.app"; } &&
                       mv "$STAGE/previous.app" "$TARGET"; then
                        open "$TARGET"
                    fi
                else
                    open "$TARGET"
                fi
            fi
            if [ -n "$MNT" ]; then
                hdiutil detach "$MNT" -quiet 2>/dev/null
                rmdir "$MNT" 2>/dev/null
            fi
            # Retain the old bundle at its staging path if rollback itself failed.
            if [ -n "$STAGE" ] && { [ "$status" -eq 0 ] || [ ! -d "$STAGE/previous.app" ]; }; then
                rm -rf "$STAGE"
            fi
            rm -f "$PACKAGE" "$WORK/apply-update.sh"
            rmdir "$WORK" 2>/dev/null
        }
        trap cleanup EXIT
        wait_for_exit || exit 1
        STOPPED=1
        STAGE=$(mktemp -d "$TARGET.update.XXXXXX") || exit 1
        MNT="$WORK/mount"
        mkdir "$MNT" || exit 1
        hdiutil attach -nobrowse -readonly -quiet -mountpoint "$MNT" "$PACKAGE" </dev/null || exit 1
        SOURCE="$MNT/ClipboardPal.app"
        [ -x "$SOURCE/Contents/MacOS/ClipboardPal" ] || exit 1
        VERSION=$(/usr/libexec/PlistBuddy -c 'Print :CFBundleShortVersionString' "$SOURCE/Contents/Info.plist") || exit 1
        [ "$VERSION" = "$4" ] || exit 1
        /usr/bin/codesign --verify --strict --architecture "$5" "$SOURCE" || exit 1
        ditto "$SOURCE" "$STAGE/next.app" || exit 1
        hdiutil detach "$MNT" -quiet || exit 1
        rmdir "$MNT"
        MNT=""
        mv "$TARGET" "$STAGE/previous.app" || exit 1
        mv "$STAGE/next.app" "$TARGET" || exit 1
        REPLACED=1
        open "$TARGET" || exit 1
        """;

    // Keep an adjacent rollback copy until the replacement process survives its startup check
    private const string LinuxInstaller =
        """
        NEW=""; OLD=""; STOPPED=0; REPLACED=0
        cleanup() {
            local status=$?
            if [ "$status" -ne 0 ] && [ "$STOPPED" -eq 1 ]; then
                if [ "$REPLACED" -eq 1 ] && ! mv -fT -- "$OLD" "$TARGET"; then
                    OLD="" # Keep the backup if rollback itself failed.
                else
                    nohup "$TARGET" >/dev/null 2>&1 &
                fi
            fi
            [ -z "$NEW" ] || rm -f -- "$NEW"
            [ -z "$OLD" ] || rm -f -- "$OLD"
            rm -f -- "$PACKAGE" "$WORK/apply-update.sh"
            rmdir -- "$WORK" 2>/dev/null
        }
        trap cleanup EXIT
        wait_for_exit || exit 1
        STOPPED=1
        NEW=$(mktemp -- "$TARGET.update.XXXXXX") || exit 1
        OLD="$NEW.previous"
        cp -- "$PACKAGE" "$NEW" && chmod +x "$NEW" || exit 1
        ln -- "$TARGET" "$OLD" 2>/dev/null || cp -p -- "$TARGET" "$OLD" || exit 1
        # Both paths are on the target filesystem, so the replacement is a rename.
        mv -fT -- "$NEW" "$TARGET" || exit 1
        REPLACED=1
        nohup "$TARGET" >/dev/null 2>&1 &
        child=$!
        sleep 1
        kill -0 "$child" 2>/dev/null || exit 1
        """;

    /// <summary>
    /// Writes the shared wait logic and platform installer to the package directory and prepares its Bash invocation
    /// </summary>
    /// <param name="package">The verified package path</param>
    /// <param name="target">The current installed application path</param>
    /// <param name="scriptBody">The platform-specific installer script</param>
    /// <returns>The process configuration for the shell installer</returns>
    private static ProcessStartInfo ShellInstaller(string package, string? target, string scriptBody)
    {
        if (target is null)
        {
            throw new InvalidOperationException("The installed application could not be located.");
        }

        var script = Path.Combine(Path.GetDirectoryName(package)!, "apply-update.sh");
        File.WriteAllText(script, WaitForAppExit + "\n" + scriptBody);
        return new ProcessStartInfo
        {
            FileName = "/bin/bash",
            ArgumentList = { script, Environment.ProcessId.ToString(), package, target },
            UseShellExecute = false
        };
    }

    /// <summary>Walks up from the apphost, which stays in the bundle during single-file extraction.</summary>
    private static string? CurrentMacAppBundle()
    {
        var directory = Path.GetDirectoryName(Environment.ProcessPath);
        while (!string.IsNullOrEmpty(directory))
        {
            if (directory.EndsWith(".app", StringComparison.OrdinalIgnoreCase) && Directory.Exists(directory))
            {
                return directory;
            }
            directory = Path.GetDirectoryName(directory);
        }
        return null;
    }
}
