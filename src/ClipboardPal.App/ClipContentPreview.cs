using Avalonia.Media;
using ClipboardPal.Core.Models;

namespace ClipboardPal;

/// <summary>Recognizes visual hints from a bounded view of plain clipboard text.</summary>
internal static class ClipContentPreview
{
    private const int CodeProbeLength = 512;

    /// <summary>Classifies a card and its preview without changing the stored payload.</summary>
    internal static GlyphRole Classify(ClipItem? clip, out Color color)
    {
        color = default;
        if (clip?.IsImage == true)
        {
            return GlyphRole.ClipImage;
        }
        if (!string.IsNullOrEmpty(clip?.LinkUrl))
        {
            return GlyphRole.ClipLink;
        }
        var text = (clip?.Text).AsSpan();
        if (TryGetColor(text, out color))
        {
            return GlyphRole.ClipColor;
        }
        return LooksLikeCode(text) ? GlyphRole.ClipCode : GlyphRole.ClipText;
    }

    /// <summary>Recognizes an entire CSS RGB or RRGGBB token and expands it to opaque RGB.</summary>
    internal static bool TryGetColor(ReadOnlySpan<char> text, out Color color)
    {
        color = default;
        if (text.Length is not (4 or 7) || text[0] != '#')
        {
            return false;
        }

        var hex = 0;
        foreach (var digit in text[1..])
        {
            var value = digit switch
            {
                >= '0' and <= '9' => digit - '0',
                >= 'A' and <= 'F' => digit - 'A' + 10,
                >= 'a' and <= 'f' => digit - 'a' + 10,
                _ => -1
            };
            if (value < 0)
            {
                return false;
            }

            hex = (hex << 4) | value;
        }

        color = text.Length == 4
            ? Color.FromRgb((byte)((hex >> 8) * 17), (byte)(((hex >> 4) & 15) * 17), (byte)((hex & 15) * 17))
            : Color.FromRgb((byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);
        return true;
    }

    /// <summary>Checks leading syntax for common snippets and developer commands.</summary>
    internal static bool LooksLikeCode(ReadOnlySpan<char> text)
    {
        var sample = text[..Math.Min(text.Length, CodeProbeLength)].TrimStart();
        if (sample.StartsWith("{", StringComparison.Ordinal))
        {
            return HasJsonProperty(sample[1..].TrimStart());
        }

        var endOfLine = sample.IndexOfAny('\r', '\n');
        var line = endOfLine < 0 ? sample : sample[..endOfLine];
        if (line.Length < 3)
        {
            return false;
        }

        var startOfArguments = line.IndexOfAny(' ', '\t');
        var word = startOfArguments < 0 ? line : line[..startOfArguments];
        ReadOnlySpan<char> arguments = startOfArguments < 0 ? [] : line[startOfArguments..].TrimStart();
        var endOfVerb = arguments.IndexOfAny(' ', '\t');
        var verb = endOfVerb < 0 ? arguments : arguments[..endOfVerb];
        return word switch
        {
            "dotnet" => verb is "build" or "test" or "run" or "restore" or "publish",
            "git" => verb is "status" or "diff" or "log" or "checkout" or "switch",
            "npm" or "pnpm" or "yarn" => verb is "run" or "test" or "install" or "build",
            "cargo" => verb is "build" or "test" or "run" or "check",
            "docker" => verb is "build" or "run" or "compose" or "ps",
            "function" or "def" or "fn" => arguments.Contains('('),
            "const" or "let" or "var" => arguments.Contains('='),
            "class" or "struct" or "interface" or "namespace" => arguments.IndexOfAny('{', '(', ':') >= 0 ||
                (endOfLine >= 0 && sample[(endOfLine + 1)..].TrimStart().StartsWith("{", StringComparison.Ordinal)),
            "using" or "import" or "return" => arguments.TrimEnd().EndsWith(";", StringComparison.Ordinal),
            "#include" => arguments.Length > 2 && arguments[0] is '<' or '"',
            _ => line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("#!", StringComparison.Ordinal)
        };
    }

    /// <summary>Recognizes the first quoted property of a JSON object.</summary>
    private static bool HasJsonProperty(ReadOnlySpan<char> text)
    {
        if (text.IsEmpty || text[0] != '"')
        {
            return false;
        }

        var closingQuote = text[1..].IndexOf('"');
        return closingQuote >= 0 && text[(closingQuote + 2)..].TrimStart().StartsWith(":", StringComparison.Ordinal);
    }
}
