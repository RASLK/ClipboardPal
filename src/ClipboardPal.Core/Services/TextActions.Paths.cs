namespace ClipboardPal.Core.Services;

public static partial class TextActions
{
    private const int MaxPathLength = 8192;
    private const int MaxFileUrlLength = 8 + 9 * MaxPathLength;
    private const string FileScheme = "file://";
    private static readonly char[] WindowsSeparators = ['\\', '/'];

    private enum PathKind { Posix, Drive, Unc }

    /// <summary>
    /// Parsed path boundaries for text transformations that never access the file system
    /// </summary>
    /// <param name="Kind">Path syntax used to interpret separators</param>
    /// <param name="RootLength">Length of the prefix to preserve when trimming a path</param>
    /// <param name="Host">Server portion of a UNC path, otherwise null</param>
    private readonly record struct DraftPath(PathKind Kind, int RootLength, string? Host = null);

    /// <summary>Applies an operation to path text without opening a location or resolving it against the current directory.</summary>
    private static string? TransformPath(string input, TextAction action, CancellationToken cancellationToken,
        out TextActionFailure failure)
    {
        failure = TextActionFailure.InvalidPath;
        if (action == TextAction.FileUrlToPath)
        {
            return FileUrlToPath(input, cancellationToken);
        }

        if (!TryReadPath(input, out var path))
        {
            return null;
        }

        return action == TextAction.PathToFileUrl
            ? PathToFileUrl(input, path)
            : PathPart(input, path, directory: action == TextAction.PathDirectory);
    }

    /// <summary>Identifies supported absolute path forms by their spelling instead of the host operating system.</summary>
    private static bool TryReadPath(string input, out DraftPath path)
    {
        path = default;
        if (input.Length is 0 or > MaxPathLength)
        {
            return false;
        }

        var text = input.AsSpan();
        if (text[0] == '/' && !text.StartsWith("//", StringComparison.Ordinal))
        {
            path = new(PathKind.Posix, 1);
        }
        else if (HasDriveRoot(text))
        {
            if (!IsValidWindowsTail(input[3..]))
            {
                return false;
            }

            path = new(PathKind.Drive, 3);
        }
        else if (text.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var hostLength = text[2..].IndexOfAny('\\', '/');
            if (hostLength <= 0 || !IsUncHost(text.Slice(2, hostLength)))
            {
                return false;
            }

            var shareStart = 3 + hostLength;
            var shareEnd = text[shareStart..].IndexOfAny('\\', '/');
            var shareLength = shareEnd < 0 ? text.Length - shareStart : shareEnd;
            if (shareLength == 0 || IsDotSegment(text.Slice(shareStart, shareLength)) ||
                !IsValidWindowsTail(input[shareStart..]))
            {
                return false;
            }

            path = new(PathKind.Unc, shareStart + shareLength, input.Substring(2, hostLength));
        }
        else
        {
            return false;
        }

        return !input.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029') &&
            IsWellFormedText(input);
    }

    /// <summary>Tests for a drive letter with an absolute separator.</summary>
    private static bool HasDriveRoot(ReadOnlySpan<char> input) =>
        input.Length >= 3 && char.IsAsciiLetter(input[0]) && input[1] == ':' && input[2] is '\\' or '/';

    /// <summary>Accepts plain UNC host names that can be used as URI authorities without reinterpretation.</summary>
    private static bool IsUncHost(ReadOnlySpan<char> host)
    {
        if (host.Length is 0 or > 253 || host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var range in host.Split('.'))
        {
            var label = host[range];
            if (label.Length is 0 or > 63 || !char.IsAsciiLetterOrDigit(label[0]) || !char.IsAsciiLetterOrDigit(label[^1]))
            {
                return false;
            }
            foreach (var character in label)
            {
                if (!char.IsAsciiLetterOrDigit(character) && character != '-')
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>Rejects Windows components that aliases, devices or Win32 normalization could reinterpret.</summary>
    private static bool IsValidWindowsTail(string tail)
    {
        if (tail.Length == 0)
        {
            return true;
        }
        if (tail[^1] is '\\' or '/')
        {
            tail = tail[..^1];
        }

        foreach (var part in tail.Split(WindowsSeparators))
        {
            if (IsDotSegment(part))
            {
                continue;
            }
            if (part.Length == 0 || part[^1] is ' ' or '.' || part.AsSpan().ContainsAny("<>:\"|?*") ||
                IsWindowsDeviceName(part))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Recognizes DOS device names, which remain reserved with extensions.</summary>
    private static bool IsWindowsDeviceName(string part)
    {
        var extension = part.IndexOf('.');
        var stem = extension < 0 ? part.AsSpan() : part.AsSpan(0, extension).TrimEnd(' ');
        return stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) || stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) ||
            stem.Length == 4 && (stem[..3].Equals("COM", StringComparison.OrdinalIgnoreCase) ||
                stem[..3].Equals("LPT", StringComparison.OrdinalIgnoreCase)) && stem[3] is >= '1' and <= '9' or '¹' or '²' or '³';
    }

    /// <summary>Extracts the final component or its directory while retaining the original separator spelling.</summary>
    private static string? PathPart(string input, DraftPath path, bool directory)
    {
        var text = input.AsSpan();
        var end = text.Length;
        while (end > path.RootLength && (text[end - 1] == '/' || path.Kind != PathKind.Posix && text[end - 1] == '\\'))
        {
            end--;
        }

        if (end == path.RootLength)
        {
            return null;
        }

        var separator = path.Kind == PathKind.Posix ? text[..end].LastIndexOf('/') : text[..end].LastIndexOfAny('\\', '/');
        return directory ? input[..Math.Max(path.RootLength, separator)] : input[(separator + 1)..end];
    }

    /// <summary>Rejects paths whose dot segments a file URL reader could silently resolve.</summary>
    private static bool CanCreateFileUrl(string input, DraftPath path) =>
        !FileUrlSegments(input, path).Any(part => IsDotSegment(part));

    /// <summary>Reads URL path segments in a native spelling without resolving them.</summary>
    private static string[] FileUrlSegments(string input, DraftPath path) => path.Kind switch
    {
        PathKind.Posix => input[1..].Split('/'),
        PathKind.Drive => input[3..].Split(WindowsSeparators),
        _ => input[(3 + path.Host!.Length)..].Split(WindowsSeparators)
    };

    /// <summary>Creates a file URL with UTF-8 percent escaping limited to individual path components.</summary>
    private static string? PathToFileUrl(string input, DraftPath path)
    {
        var segments = FileUrlSegments(input, path);
        if (segments.Any(part => IsDotSegment(part)))
        {
            return null;
        }

        var escaped = string.Join('/', segments.Select(part => Uri.EscapeDataString(part)));
        return path.Kind switch
        {
            PathKind.Posix => FileScheme + "/" + escaped,
            PathKind.Drive => FileScheme + "/" + input[..2] + "/" + escaped,
            _ => FileScheme + path.Host + "/" + escaped
        };
    }

    /// <summary>Decodes a file URL once, rejecting escapes that introduce separators or traversal.</summary>
    private static string? FileUrlToPath(string input, CancellationToken cancellationToken)
    {
        if (input.Length > MaxFileUrlLength || !input.StartsWith(FileScheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var remaining = input.AsSpan(FileScheme.Length);
        var pathStart = remaining.IndexOf('/');
        if (pathStart < 0 || pathStart > 0 && !IsUncHost(remaining[..pathStart]))
        {
            return null;
        }

        var path = remaining[pathStart..];
        var isDrive = pathStart == 0 && path.Length >= 3 && char.IsAsciiLetter(path[1]) && path[2] == ':';
        if (isDrive && (path.Length < 4 || path[3] != '/'))
        {
            return null;
        }

        var isWindows = isDrive || pathStart > 0;
        var segments = path[(isDrive ? 4 : 1)..].ToString().Split('/');
        for (var index = 0; index < segments.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var raw = segments[index];
            if (raw.Any(character => !IsFileUrlPathCharacter(character)))
            {
                return null;
            }

            var decoded = DecodeUrl(raw, cancellationToken);
            if (decoded is null || IsDotSegment(decoded) || decoded.Contains('/') || isWindows && decoded.Contains('\\'))
            {
                return null;
            }
            segments[index] = decoded;
        }

        var prefix = isDrive ? string.Concat(path.Slice(1, 2), @"\") :
            pathStart == 0 ? "/" : string.Concat(@"\\", remaining[..pathStart], @"\");
        var output = prefix + string.Join(isWindows ? '\\' : '/', segments);
        return TryReadPath(output, out _) ? output : null;
    }

    /// <summary>Recognizes an unescaped RFC 3986 path character or the start of a percent escape.</summary>
    private static bool IsFileUrlPathCharacter(char character) =>
        char.IsAsciiLetterOrDigit(character) || "-._~!$&'()*+,;=:@%".Contains(character);

    /// <summary>Recognizes a literal navigation component before a path is converted.</summary>
    private static bool IsDotSegment(ReadOnlySpan<char> part) => part is "." or "..";
}
