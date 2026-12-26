using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using ClipboardPal.Core.Models;

namespace ClipboardPal.Core.Services;

/// <summary>Counts clips and distinct referenced pictures in one completed history archive operation.</summary>
/// <param name="ClipCount">Number of history entries included in the operation</param>
/// <param name="ImageCount">Number of distinct referenced PNGs included in the operation</param>
public readonly record struct HistoryArchiveSummary(int ClipCount, int ImageCount)
{
    /// <summary>Counts exported list memberships omitted because their clips are absent from saved history.</summary>
    public int OmittedMembershipCount { get; init; }
}

/// <summary>Copies persisted history, clip lists, and pictures between separate local profiles.</summary>
public static partial class HistoryArchive
{
    /// <summary>A picture's local path or staged filename and its existing content hash, when recognized.</summary>
    /// <param name="Path">Absolute source PNG path on export or generated filename on restore</param>
    /// <param name="ContentHash">Recognized hexadecimal SHA-256 digest when supplied by history</param>
    private readonly record struct ArchiveImage(string Path, string? ContentHash = null);

    private const string HistoryName = "history.json";
    private const string ImagesName = "images";
    private const int MaxClips = 200_000;
    private const FileAttributes LinkOrDevice = FileAttributes.ReparsePoint | FileAttributes.Device;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();
    private static readonly EnumerationOptions ProfilePngs = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        MatchCasing = MatchCasing.CaseInsensitive
    };

    /// <summary>Writes saved history, clip lists, and referenced pictures to a new archive file.</summary>
    /// <param name="profileRoot">The source profile directory.</param>
    /// <param name="archivePath">The unused destination file outside the source profile.</param>
    /// <param name="cancellationToken">Cancellation observed before publication.</param>
    /// <param name="validateImage">Optional pixel validation. Read from position zero and leave the stream open.</param>
    /// <returns>Published clip and distinct image counts, with the number of omitted list memberships</returns>
    public static Task<HistoryArchiveSummary> ExportAsync(string profileRoot, string archivePath,
        CancellationToken cancellationToken = default, Action<Stream, CancellationToken>? validateImage = null) =>
        Task.Run(() => ExportCoreAsync(
            profileRoot: profileRoot,
            archivePath: archivePath,
            cancellationToken: cancellationToken,
            validateImage: validateImage), cancellationToken);

    /// <summary>Validates an archive and publishes a complete profile at a previously unused path.</summary>
    /// <param name="archivePath">The portable archive file.</param>
    /// <param name="newProfileRoot">The final, unused profile directory.</param>
    /// <param name="cancellationToken">Cancellation observed before publication.</param>
    /// <param name="validateImage">Optional pixel validation. Read from position zero and leave the stream open.</param>
    /// <returns>Counts of clips and distinct images in the new profile</returns>
    public static Task<HistoryArchiveSummary> RestoreAsync(string archivePath, string newProfileRoot,
        CancellationToken cancellationToken = default, Action<Stream, CancellationToken>? validateImage = null) =>
        Task.Run(() => RestoreCoreAsync(
            archivePath: archivePath,
            newProfileRoot: newProfileRoot,
            cancellationToken: cancellationToken,
            validateImage: validateImage), cancellationToken);

    /// <summary>Writes a password-protected backup without storing an unencrypted intermediate archive.</summary>
    /// <param name="profileRoot">Directory containing the saved history and its companion files</param>
    /// <param name="archivePath">Unused archive filename outside the source profile</param>
    /// <param name="password">Password used to encrypt and authenticate the archive</param>
    /// <param name="cancellationToken">Cancellation token observed before publication</param>
    /// <param name="validateImage">Optional pixel validator that reads from position zero and leaves the stream open</param>
    /// <returns>Published clip and distinct image counts, with the number of omitted list memberships</returns>
    public static Task<HistoryArchiveSummary> ExportProtectedAsync(string profileRoot, string archivePath, string password,
        CancellationToken cancellationToken = default, Action<Stream, CancellationToken>? validateImage = null)
    {
        ArgumentNullException.ThrowIfNull(password);
        return Task.Run(() => ExportCoreAsync(
            profileRoot: profileRoot,
            archivePath: archivePath,
            cancellationToken: cancellationToken,
            validateImage: validateImage,
            password: password), cancellationToken);
    }

    /// <summary>Authenticates a protected backup and publishes a complete profile at an unused path.</summary>
    /// <param name="archivePath">File containing the protected archive</param>
    /// <param name="newProfileRoot">Unused directory path where the verified profile will be published</param>
    /// <param name="password">Password used to authenticate and decrypt the archive</param>
    /// <param name="cancellationToken">Cancellation token observed before publishing the profile</param>
    /// <param name="validateImage">Optional pixel validator that reads from position zero and leaves the stream open</param>
    /// <returns>Counts of clips and distinct images in the new profile</returns>
    public static Task<HistoryArchiveSummary> RestoreProtectedAsync(string archivePath, string newProfileRoot, string password,
        CancellationToken cancellationToken = default, Action<Stream, CancellationToken>? validateImage = null)
    {
        ArgumentNullException.ThrowIfNull(password);
        return Task.Run(() => RestoreCoreAsync(
            archivePath: archivePath,
            newProfileRoot: newProfileRoot,
            cancellationToken: cancellationToken,
            validateImage: validateImage,
            password: password), cancellationToken);
    }

    /// <summary>Identifies the protected format for the password prompt. Restore checks the format again.</summary>
    /// <param name="archivePath">Archive file selected for restore</param>
    /// <param name="cancellationToken">Cancellation token for reading the format prefix</param>
    /// <returns>True when the file begins with the supported protected archive prefix</returns>
    public static Task<bool> IsPasswordProtectedAsync(string archivePath, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            await using var file = OpenFile(Path.GetFullPath(archivePath), ProtectedHeader.Length, MaxProtectedArchiveBytes);
            var prefix = new byte[ProtectedHeader.Length];
            await file.ReadExactlyAsync(prefix, cancellationToken).ConfigureAwait(false);
            return prefix.AsSpan().SequenceEqual(ProtectedHeader);
        }, cancellationToken);

    /// <summary>Stages an archive beside its destination and commits only after rechecking both source records.</summary>
    /// <param name="profileRoot">Directory containing the saved history and its companion files</param>
    /// <param name="archivePath">Unused archive filename outside the source profile</param>
    /// <param name="cancellationToken">Cancellation token observed during staging and before publication</param>
    /// <param name="validateImage">Optional pixel validator that reads from position zero and leaves the stream open</param>
    /// <param name="password">Password for a protected export, or null for a plain archive</param>
    /// <returns>Published clip and distinct image counts, with the number of omitted list memberships</returns>
    private static async Task<HistoryArchiveSummary> ExportCoreAsync(string profileRoot, string archivePath,
        CancellationToken cancellationToken, Action<Stream, CancellationToken>? validateImage, string? password = null)
    {
        profileRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileRoot));
        archivePath = Path.GetFullPath(archivePath);
        var archiveRelativeToProfile = Path.GetRelativePath(profileRoot, archivePath);
        if (!Path.IsPathRooted(archiveRelativeToProfile) &&
            !archiveRelativeToProfile.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new IOException("Choose an archive destination outside the source profile.");
        }

        var archiveParent = RequireUnusedDestination(archivePath);
        var original = await ReadPrimaryAsync(profileRoot, cancellationToken).ConfigureAwait(false);
        var originalLists = await ReadProfileClipListsAsync(profileRoot, cancellationToken).ConfigureAwait(false);
        var history = original is null ? new HistoryDocument() : ParseHistory(original);
        var (listRecord, omittedMemberships) = PrepareExportLists(
            original: originalLists,
            history: history,
            hasPrimary: original is not null,
            cancellationToken: cancellationToken);
        var imageDirectory = Path.Combine(profileRoot, ImagesName);
        var sources = GetArchiveImages(history, imageDirectory, cancellationToken);
        using var portableJson = new MemoryStream();
        await WriteBoundedHistoryAsync(history, portableJson, cancellationToken).ConfigureAwait(false);
        var portableBytes = portableJson.GetBuffer().AsMemory(0, (int)portableJson.Length);
        CheckPortableJson(portableBytes.Span, cancellationToken);
        var stage = StagePath(archiveParent);
        var staged = false;
        try
        {
            await using (var file = CreateFile(stage))
            {
                staged = true;
                using var encrypted = password is null ? null :
                    await ProtectedArchiveStream.OpenWriteAsync(file, password, cancellationToken).ConfigureAwait(false);
                Stream output = encrypted is null ? file : encrypted;
                var header = listRecord is null ? HeaderV1.ToArray() : HeaderV2.ToArray();
                await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
                await WriteRecordAsync(output, portableBytes, cancellationToken).ConfigureAwait(false);
                if (listRecord is not null)
                {
                    await WriteRecordAsync(output, listRecord, cancellationToken).ConfigureAwait(false);
                }
                foreach (var source in sources)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    CheckPlainDirectory(imageDirectory);
                    await using var input = OpenFile(source.Path, MinPngBytes, MaxPngBytes);
                    var length = (int)input.Length;
                    await WriteLengthAsync(output, length, cancellationToken).ConfigureAwait(false);
                    var digest = await CopyPngAsync(
                        input: input,
                        output: output,
                        length: length,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    VerifyImageHash(source.ContentHash, digest);
                    if (input.Length != length)
                    {
                        throw new IOException("A history picture changed while being archived.");
                    }
                    if (validateImage is not null)
                    {
                        input.Position = 0;
                        validateImage(input, cancellationToken);
                    }
                    await output.WriteAsync(digest, cancellationToken).ConfigureAwait(false);
                }
                if (encrypted is not null)
                {
                    await encrypted.CompleteWriteAsync(cancellationToken).ConfigureAwait(false);
                }
                file.Flush(flushToDisk: true);
            }

            var currentLists = await ReadProfileClipListsAsync(profileRoot, cancellationToken).ConfigureAwait(false);
            if ((originalLists is null) != (currentLists is null) || !originalLists.AsSpan().SequenceEqual(currentLists))
            {
                throw new IOException("Saved clip lists changed while the archive was being created.");
            }
            var current = await ReadPrimaryAsync(profileRoot, cancellationToken).ConfigureAwait(false);
            if ((original is null) != (current is null) || !original.AsSpan().SequenceEqual(current))
            {
                throw new IOException("Saved history changed while the archive was being created.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(stage, archivePath, overwrite: false);
            staged = false;
            return new HistoryArchiveSummary(history.Items.Count, sources.Count) { OmittedMembershipCount = omittedMemberships };
        }
        finally
        {
            if (staged)
            {
                DeleteStage(stage, directory: false);
            }
        }
    }

    /// <summary>Checks every record before renaming a sibling staging directory into place.</summary>
    /// <param name="archivePath">Archive file to validate and extract</param>
    /// <param name="newProfileRoot">Unused destination for the complete restored profile</param>
    /// <param name="cancellationToken">Cancellation token observed during staging and before publication</param>
    /// <param name="validateImage">Optional pixel validator that reads from position zero and leaves the stream open</param>
    /// <param name="password">Password for a protected archive, or null for a plain archive</param>
    /// <returns>Counts of clips and distinct images in the new profile</returns>
    private static async Task<HistoryArchiveSummary> RestoreCoreAsync(string archivePath, string newProfileRoot,
        CancellationToken cancellationToken, Action<Stream, CancellationToken>? validateImage, string? password = null)
    {
        newProfileRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(newProfileRoot));
        var parent = RequireUnusedDestination(newProfileRoot);
        await using var file = OpenFile(Path.GetFullPath(archivePath), HeaderV1.Length, MaxProtectedArchiveBytes);
        var header = new byte[HeaderV1.Length];
        await file.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var isProtected = header.AsSpan().SequenceEqual(ProtectedHeader);
        if (isProtected && password is null)
        {
            throw new InvalidDataException("A password is required for this history archive.");
        }
        if (!isProtected && (password is not null || file.Length > MaxArchiveBytes))
        {
            throw new InvalidDataException("The selected history archive format or length is invalid.");
        }
        using var decrypted = password is null ? null :
            await ProtectedArchiveStream.OpenReadAsync(
                file: file,
                prefix: header,
                password: password,
                token: cancellationToken).ConfigureAwait(false);
        Stream input = decrypted is null ? file : decrypted;
        if (decrypted is not null)
        {
            await input.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        }
        var hasLists = header.AsSpan().SequenceEqual(HeaderV2);
        if (!hasLists && !header.AsSpan().SequenceEqual(HeaderV1))
        {
            throw new InvalidDataException("The history archive format or version is unsupported.");
        }
        var portableBytes = await ReadRecordAsync(input, MaxHistoryBytes, cancellationToken).ConfigureAwait(false);
        CheckPortableJson(portableBytes, cancellationToken);
        var history = ParseHistory(portableBytes);
        byte[]? listRecord = null;
        if (hasLists)
        {
            listRecord = await ReadRecordAsync(input, ClipListStore.MaxFileLength, cancellationToken).ConfigureAwait(false);
            ValidateRestoredLists(listRecord, history, cancellationToken);
        }
        var images = GetRestoredImages(history, cancellationToken);
        await CheckRepeatExportAsync(history, input.Length - portableBytes.Length, cancellationToken).ConfigureAwait(false);

        var stage = StagePath(parent);
        CreatePrivateDirectory(stage, requirePrivateAcl: isProtected);
        var staged = true;
        try
        {
            var newImagesDirectory = Path.Combine(newProfileRoot, ImagesName);
            await using (var primary = CreateFile(Path.Combine(stage, HistoryName)))
            {
                await WriteBoundedHistoryAsync(
                    history: history,
                    destination: primary,
                    cancellationToken: cancellationToken,
                    rebaseImage: path => Path.Combine(newImagesDirectory, Path.GetFileName(path))).ConfigureAwait(false);
                primary.Flush(flushToDisk: true);
            }

            var stagedImages = Path.Combine(stage, ImagesName);
            CreatePrivateDirectory(stagedImages);
            foreach (var image in images)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var length = await ReadLengthAsync(
                    input: input,
                    minimum: MinPngBytes,
                    maximum: MaxPngBytes,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                var path = Path.Combine(stagedImages, image.Path);
                await using (var output = CreateFile(path))
                {
                    var digest = await CopyPngAsync(
                        input: input,
                        output: output,
                        length: length,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    await VerifyDigestAsync(input, digest, cancellationToken).ConfigureAwait(false);
                    VerifyImageHash(image.ContentHash, digest);
                    output.Flush(flushToDisk: true);
                }
                if (validateImage is not null)
                {
                    await using var stagedImage = OpenFile(path, length, length);
                    validateImage(stagedImage, cancellationToken);
                }
            }
            if (input.Position != input.Length)
            {
                throw new InvalidDataException("The history archive has unreferenced data.");
            }
            if (decrypted is not null)
            {
                await decrypted.CompleteReadAsync(cancellationToken).ConfigureAwait(false);
            }

            await WriteProfileSettingsAsync(stage, history, cancellationToken).ConfigureAwait(false);
            if (listRecord is not null)
            {
                await WriteVerifiedProfileFileAsync(Path.Combine(stage, ClipListStore.FileName), listRecord, cancellationToken)
                    .ConfigureAwait(false);
            }

            RequireUnusedDestination(newProfileRoot);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(stage, newProfileRoot);
            staged = false;
            return new HistoryArchiveSummary(history.Items.Count, images.Count);
        }
        finally
        {
            if (staged)
            {
                DeleteStage(stage, directory: true);
            }
        }
    }

    /// <summary>Starts the new profile with conservative collection policies and verifies the settings on disk.</summary>
    /// <param name="stage">Unpublished profile directory that receives the generated settings</param>
    /// <param name="history">Restored history used to size capacity and determine whether trash needs review</param>
    /// <param name="cancellationToken">Cancellation token for writing and verifying the settings file</param>
    private static async Task WriteProfileSettingsAsync(string stage, HistoryDocument history, CancellationToken cancellationToken)
    {
        var liveClips = history.Items.Count(static item => !item.IsInTrash);
        var settings = new AppSettings
        {
            SchemaVersion = AppDataPaths.CurrentSchemaVersion,
            ClipboardMonitoringEnabled = false,
            SkipTrash = false,
            FetchLinkPreview = false,
            HistoryRetention = HistoryRetention.Forever,
            RestoredTrashReviewUntilUtc = history.Items.Count > liveClips ? DateTime.MaxValue : null
        };
        settings.MaxHistoryItems = Math.Max(settings.MaxHistoryItems, liveClips + 100);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(settings, AppJson.SettingsType);
        await WriteVerifiedProfileFileAsync(Path.Combine(stage, "settings.json"), bytes, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes and reads back exact bytes at a fixed filename in the staged profile.</summary>
    /// <param name="path">Unused file path inside the staged profile</param>
    /// <param name="bytes">Exact serialized bytes expected in the read-back check</param>
    /// <param name="cancellationToken">Cancellation token for writing and reading back the file</param>
    private static async Task WriteVerifiedProfileFileAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        await using (var output = CreateFile(path))
        {
            await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            output.Flush(flushToDisk: true);
        }
        await using var readback = OpenFile(path, bytes.Length, bytes.Length);
        var actual = new byte[bytes.Length];
        await readback.ReadExactlyAsync(actual, cancellationToken).ConfigureAwait(false);
        if (!actual.AsSpan().SequenceEqual(bytes))
        {
            throw new IOException("A restored profile file failed its read-back check.");
        }
    }

    /// <summary>Reads the primary or recognizes an empty profile without evidence of missing saved data.</summary>
    /// <param name="root">Profile root containing the primary history and any evidence of prior data</param>
    /// <param name="cancellationToken">Cancellation token for reading the primary history</param>
    /// <returns>Primary history bytes, or null when the primary is absent and no checked recovery data exists</returns>
    private static async Task<byte[]?> ReadPrimaryAsync(string root, CancellationToken cancellationToken)
    {
        CheckPlainDirectory(root);
        var primary = Path.Combine(root, HistoryName);
        if (FindAttributes(primary) is not null)
        {
            await using var stream = OpenFile(primary, 2, MaxHistoryBytes);
            var bytes = new byte[(int)stream.Length];
            await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            if (stream.Length != bytes.Length)
            {
                throw new IOException("Saved history changed while being read.");
            }
            return bytes;
        }

        var backups = Path.Combine(root, "backups");
        var images = Path.Combine(root, ImagesName);
        if ((CheckPlainDirectory(backups, allowMissing: true) && FindAttributes(Path.Combine(backups, "history-last-good.json")) is not null) ||
            (CheckPlainDirectory(images, allowMissing: true) && Directory.EnumerateFileSystemEntries(images, "*.png", ProfilePngs).Any()))
        {
            throw new IOException("The primary history is missing from a profile with saved data.");
        }
        return null;
    }

    /// <summary>Uses the normal history parser and its legacy encodings, preserving unrecognized fields.</summary>
    /// <param name="bytes">Saved history bytes in a supported legacy or current representation</param>
    /// <returns>Parsed history with recognized and preserved extension fields, within the clip count limit</returns>
    private static HistoryDocument ParseHistory(byte[] bytes)
    {
        try
        {
            var history = HistoryStore.Parse(bytes);
            if (history.Items.Count > MaxClips)
            {
                throw new InvalidDataException("The history has too many clips for one archive.");
            }
            return history;
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The history JSON is invalid.", error);
        }
    }

    /// <summary>Replaces immediate profile PNG references with sequential portable names and returns their sources.</summary>
    /// <param name="history">Parsed history whose source PNG references are replaced with portable references</param>
    /// <param name="imagesDirectory">Absolute directory allowed to contain the referenced source PNGs</param>
    /// <param name="cancellationToken">Cancellation token for scanning clip references</param>
    /// <returns>Distinct source PNGs in first-reference order, with recognized hashes where supplied</returns>
    private static List<ArchiveImage> GetArchiveImages(HistoryDocument history, string imagesDirectory,
        CancellationToken cancellationToken)
    {
        var sources = new List<ArchiveImage>();
        var indices = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in history.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (GetImageReference(item) is not { } path)
            {
                continue;
            }
            var filename = Path.GetFileName(path);
            if (!Path.IsPathFullyQualified(path) || Path.GetDirectoryName(path) != imagesDirectory ||
                !Path.GetExtension(filename).Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                filename.Contains(':') || filename.Contains('\\') || filename.Contains('/') ||
                filename.IndexOfAny(InvalidFileNameChars) >= 0)
            {
                throw new InvalidDataException("A history picture does not refer to a PNG in the source profile.");
            }
            if (!indices.TryGetValue(filename, out var index))
            {
                index = sources.Count;
                indices.Add(filename, index);
                sources.Add(new ArchiveImage(Path.Combine(imagesDirectory, filename)));
            }
            TrackImageHash(sources, index, item.Hash);
            item.ImagePath = ImagesName + "/" + ImageName(index);
        }
        return sources;
    }

    /// <summary>Accepts only canonical image IDs in first-reference order.</summary>
    /// <param name="history">Portable history containing canonical references to the following PNG records</param>
    /// <param name="cancellationToken">Cancellation token for scanning clip references</param>
    /// <returns>Distinct generated PNG filenames in first-reference order, with recognized hashes where supplied</returns>
    private static List<ArchiveImage> GetRestoredImages(HistoryDocument history, CancellationToken cancellationToken)
    {
        var images = new List<ArchiveImage>();
        var indices = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var item in history.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (GetImageReference(item) is not { } image)
            {
                continue;
            }
            if (!indices.TryGetValue(image, out var index))
            {
                index = images.Count;
                var name = ImageName(index);
                if (!string.Equals(image, ImagesName + "/" + name, StringComparison.Ordinal))
                {
                    throw new InvalidDataException("The archive contains an invalid picture reference.");
                }
                indices.Add(image, index);
                images.Add(new ArchiveImage(name));
            }
            TrackImageHash(images, index, item.Hash);
        }
        return images;
    }

    /// <summary>Retains the hash used by ClipboardPal for captured PNGs and accepts older unknown hash formats.</summary>
    /// <param name="images">Image records in archive order</param>
    /// <param name="index">Index of the record to check or update</param>
    /// <param name="hash">Hash from a history item, used only when it represents a hexadecimal SHA-256 digest</param>
    private static void TrackImageHash(List<ArchiveImage> images, int index, string? hash)
    {
        if (hash is null || hash.Length != SHA256.HashSizeInBytes * 2 || !hash.All(Uri.IsHexDigit))
        {
            return;
        }
        var image = images[index];
        if (image.ContentHash is { } known && !string.Equals(known, hash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("History contains conflicting hashes for the same picture.");
        }
        images[index] = image with { ContentHash = hash };
    }

    /// <summary>Refuses a PNG whose bytes differ from the content saved in the history record.</summary>
    /// <param name="knownHash">Recognized digest recorded in the history, or null when no comparison is available</param>
    /// <param name="actual">Digest calculated from the actual PNG bytes</param>
    private static void VerifyImageHash(string? knownHash, byte[] actual)
    {
        if (knownHash is not null && !string.Equals(knownHash, Convert.ToHexString(actual), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("A history picture differs from its stored content hash.");
        }
    }

    /// <summary>Rejects missing image references and paths attached to non-image clips.</summary>
    /// <param name="item">History item whose type and image path must agree</param>
    /// <returns>Image reference for a picture clip, or null for a clip without an image</returns>
    private static string? GetImageReference(ClipItem item)
    {
        if (item.Type == ClipItemType.Image ? string.IsNullOrEmpty(item.ImagePath) : item.ImagePath is not null)
        {
            throw new InvalidDataException("History contains an inconsistent picture reference.");
        }
        return item.ImagePath;
    }

    /// <summary>Generates a filename that has the same interpretation on all profile filesystems.</summary>
    /// <param name="index">Zero-based index in the portable image order</param>
    /// <returns>Invariant PNG filename with a numeric stem padded to at least six digits</returns>
    private static string ImageName(int index) => FormattableString.Invariant($"{index:D6}.png");

    /// <summary>Checks that publication cannot target an existing file, directory, or link.</summary>
    /// <param name="path">Intended archive filename or restored profile path</param>
    /// <returns>Existing plain parent directory for sibling staging</returns>
    private static string RequireUnusedDestination(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (parent is null || FindAttributes(path) is not null)
        {
            throw new IOException("The history archive destination already exists or is invalid.");
        }
        CheckPlainDirectory(parent);
        return parent;
    }

    /// <summary>Distinguishes optional absence from a path that refers to a link or other incompatible entry.</summary>
    /// <param name="path">Directory path whose filesystem attributes are checked</param>
    /// <param name="allowMissing">True when an absent directory is acceptable</param>
    /// <returns>True for an existing plain directory, or false for permitted absence</returns>
    private static bool CheckPlainDirectory(string path, bool allowMissing = false)
    {
        var attributes = FindAttributes(path);
        if (attributes is null && allowMissing)
        {
            return false;
        }
        if (attributes is null || (attributes.Value & (FileAttributes.Directory | LinkOrDevice)) != FileAttributes.Directory)
        {
            throw new IOException("An archive directory is missing or is not a plain directory.");
        }
        return true;
    }

    /// <summary>Reads path attributes without treating inaccessible or linked entries as absent.</summary>
    /// <param name="path">Filesystem entry to inspect, including a possible link</param>
    /// <returns>Entry attributes, or null when the path or its parent is missing</returns>
    private static FileAttributes? FindAttributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    /// <summary>Opens a bounded regular file from the selected filesystem location.</summary>
    /// <param name="path">Archive or profile input file to open for reading</param>
    /// <param name="minimum">Inclusive lower bound on the file length in bytes</param>
    /// <param name="maximum">Inclusive upper bound on the file length in bytes</param>
    /// <returns>Open asynchronous read stream owned by the caller</returns>
    private static FileStream OpenFile(string path, int minimum, long maximum)
    {
        var info = new FileInfo(path);
        var attributes = FindAttributes(path);
        if (attributes is null || (attributes.Value & (FileAttributes.Directory | LinkOrDevice)) != 0)
        {
            throw new IOException("An archive input is missing or is not a regular file.");
        }
        if (info.Length < minimum || info.Length > maximum)
        {
            throw new InvalidDataException("An archive input has an invalid length.");
        }

        var stream = new FileStream(
            path: path,
            mode: FileMode.Open,
            access: FileAccess.Read,
            share: FileShare.Read,
            bufferSize: BufferSize,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            if (stream.Length < minimum || stream.Length > maximum)
            {
                throw new InvalidDataException("An archive input has an invalid length.");
            }
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Allocates a new file without following a link or replacing an existing entry.</summary>
    /// <param name="path">Unused path for a staged file</param>
    /// <returns>Open asynchronous write stream owned by the caller</returns>
    private static FileStream CreateFile(string path)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = BufferSize,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = PrivateFile;
        }
        return new FileStream(path, options);
    }

    /// <summary>Creates a directory with private Unix permissions and, when requested, a private Windows ACL.</summary>
    /// <param name="path">Directory path where unpublished files will be staged</param>
    /// <param name="requirePrivateAcl">True to set an ACL for the current Windows user instead of inheriting the parent ACL</param>
    private static void CreatePrivateDirectory(string path, bool requirePrivateAcl = false)
    {
        if (OperatingSystem.IsWindows())
        {
            if (requirePrivateAcl)
            {
                using var identity = WindowsIdentity.GetCurrent();
                var user = identity.User ?? throw new IOException("The current Windows user cannot own the protected archive stage.");
                var security = new DirectorySecurity();
                security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                security.AddAccessRule(new FileSystemAccessRule(
                    identity: user,
                    fileSystemRights: FileSystemRights.FullControl,
                    inheritanceFlags: InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    propagationFlags: PropagationFlags.None,
                    type: AccessControlType.Allow));
                security.CreateDirectory(path);
            }
            else
            {
                Directory.CreateDirectory(path);
            }
        }
        else
        {
            Directory.CreateDirectory(path, PrivateFile | UnixFileMode.UserExecute);
        }
    }

    /// <summary>Chooses a staging name on the destination volume so publication needs only a rename.</summary>
    /// <param name="parent">Parent directory on the destination volume</param>
    /// <returns>Random sibling name for the unpublished file or directory</returns>
    private static string StagePath(string parent) => Path.Combine(parent, $".clipboardpal-{Guid.NewGuid():N}.tmp");

    /// <summary>Removes unpublished staging data without hiding the original operation error.</summary>
    /// <param name="path">Path of the unpublished staging entry</param>
    /// <param name="directory">True for recursive directory cleanup, or false for a staged file</param>
    private static void DeleteStage(string path, bool directory)
    {
        try
        {
            if (directory)
            {
                Directory.Delete(path, recursive: true);
            }
            else
            {
                File.Delete(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
