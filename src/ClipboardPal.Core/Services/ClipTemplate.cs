using System.Globalization;
using System.Text;

namespace ClipboardPal.Core.Services;

/// <summary>Describes a problem that prevents a template from producing copyable text.</summary>
public enum ClipTemplateIssue
{
    None,
    Empty,
    Syntax,
    TooLarge,
    TooManyFields,
    MissingValue,
    MissingClip
}

/// <summary>Contains the visible result and the first issue that must be resolved before copying.</summary>
public sealed record ClipTemplatePreview(string Text, ClipTemplateIssue Issue);

/// <summary>Parses and renders a local text template without accessing the clock, clipboard or file system.</summary>
public sealed class ClipTemplate
{
    public const int MaxBodyLength = 16_384;
    public const int MaxOutputLength = 131_072;

    private const int MaxFields = 24;
    private const int MaxFieldLength = 40;
    private readonly List<Part> _parts;

    /// <summary>Keeps the parsed parts and the unique input fields in first-appearance order.</summary>
    private ClipTemplate(List<Part> parts, List<string> fields)
    {
        _parts = parts;
        Fields = fields.AsReadOnly();
    }

    public IReadOnlyList<string> Fields { get; }

    /// <summary>Reads double-brace placeholders. Four opening braces render as two literal braces.</summary>
    public static ClipTemplateIssue Parse(string? body, out ClipTemplate? template)
    {
        template = null;
        if (string.IsNullOrWhiteSpace(body))
        {
            return ClipTemplateIssue.Empty;
        }
        if (body.Length > MaxBodyLength)
        {
            return ClipTemplateIssue.TooLarge;
        }

        var parts = new List<Part>();
        var fields = new List<string>();
        var position = 0;
        while (position < body.Length)
        {
            var start = body.IndexOf("{{", position, StringComparison.Ordinal);
            if (start < 0)
            {
                parts.Add(new Part(body[position..]));
                break;
            }
            if (start > position)
            {
                parts.Add(new Part(body[position..start]));
            }
            if (body.AsSpan(start).StartsWith("{{{{", StringComparison.Ordinal))
            {
                parts.Add(new Part("{{"));
                position = start + 4;
                continue;
            }

            var end = body.IndexOf("}}", start + 2, StringComparison.Ordinal);
            if (end < 0 || !IsFieldName(body.AsSpan(start + 2, end - start - 2).Trim()))
            {
                return ClipTemplateIssue.Syntax;
            }

            var name = body[(start + 2)..end].Trim();
            var kind = name.ToLowerInvariant() switch
            {
                "date" => PartKind.Date,
                "time" => PartKind.Time,
                "clip" => PartKind.Clip,
                _ => PartKind.Field
            };
            string? firstName = null;
            if (kind == PartKind.Field)
            {
                firstName = fields.Find(field => string.Equals(field, name, StringComparison.OrdinalIgnoreCase));
                if (firstName is null)
                {
                    if (fields.Count == MaxFields)
                    {
                        return ClipTemplateIssue.TooManyFields;
                    }
                    fields.Add(name);
                    firstName = name;
                }
            }
            parts.Add(new Part(body[start..(end + 2)], kind, firstName));
            position = end + 2;
        }

        template = new ClipTemplate(parts, fields);
        return ClipTemplateIssue.None;
    }

    /// <summary>Substitutes input once, and leaves each unfilled token visible in the preview.</summary>
    public ClipTemplatePreview Render(IReadOnlyDictionary<string, string> values, DateTimeOffset localTime, string? selectedText)
    {
        var output = new StringBuilder();
        var issue = ClipTemplateIssue.None;
        foreach (var part in _parts)
        {
            var value = part.Kind switch
            {
                PartKind.Date => localTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                PartKind.Time => localTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                PartKind.Clip => selectedText,
                PartKind.Field => values.GetValueOrDefault(part.Name!),
                _ => part.Text
            };
            if (string.IsNullOrEmpty(value))
            {
                if (issue == ClipTemplateIssue.None)
                {
                    issue = part.Kind == PartKind.Clip ? ClipTemplateIssue.MissingClip : ClipTemplateIssue.MissingValue;
                }
                value = part.Text;
            }
            if (value.Length > MaxOutputLength - output.Length)
            {
                return new ClipTemplatePreview(string.Empty, ClipTemplateIssue.TooLarge);
            }
            output.Append(value);
        }
        return new ClipTemplatePreview(output.ToString(), issue);
    }

    /// <summary>Accepts letters, digits, underscores and hyphens in a bounded field name.</summary>
    private static bool IsFieldName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty || name.Length > MaxFieldLength)
        {
            return false;
        }
        foreach (var character in name.EnumerateRunes())
        {
            if (!Rune.IsLetterOrDigit(character) && character.Value is not ('_' or '-'))
            {
                return false;
            }
        }
        return true;
    }

    private enum PartKind { Literal, Field, Date, Time, Clip }

    /// <summary>Identifies literal text or a substitution with its original token spelling.</summary>
    private sealed record Part(string Text, PartKind Kind = PartKind.Literal, string? Name = null);
}
