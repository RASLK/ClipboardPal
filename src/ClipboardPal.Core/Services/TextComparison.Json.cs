using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ClipboardPal.Core.Services;

public static partial class TextComparison
{
    private enum JsonIssue
    {
        Invalid,
        DuplicateKey,
        ExponentOutOfRange
    }

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Compares JSON structure, ignoring object order while keeping array order and exact numeric equality.</summary>
    private static TextComparisonResult CompareJson(string first, string second, CancellationToken cancellationToken)
    {
        using var left = ReadJson(first, out var leftIssue, cancellationToken);
        if (left is null)
        {
            return new(FailureStatus(leftIssue, first: true), []);
        }
        using var right = ReadJson(second, out var rightIssue, cancellationToken);
        if (right is null)
        {
            return new(FailureStatus(rightIssue, first: false), []);
        }

        List<TextDifference> differences = [];
        var complete = CompareJsonValue(left.RootElement, right.RootElement, "$", differences, cancellationToken);
        return Finish(differences, complete);
    }

    /// <summary>Attributes a JSON validation failure to its input when the side helps explain the problem.</summary>
    private static TextComparisonStatus FailureStatus(JsonIssue issue, bool first) => issue switch
    {
        JsonIssue.Invalid => first ? TextComparisonStatus.InvalidFirstJson : TextComparisonStatus.InvalidSecondJson,
        JsonIssue.DuplicateKey => first ? TextComparisonStatus.DuplicateFirstJsonKey : TextComparisonStatus.DuplicateSecondJsonKey,
        JsonIssue.ExponentOutOfRange => TextComparisonStatus.JsonExponentOutOfRange,
        _ => throw new ArgumentOutOfRangeException(nameof(issue))
    };

    /// <summary>Validates strict JSON and transfers document ownership only on success.</summary>
    private static JsonDocument? ReadJson(string text, out JsonIssue issue, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        issue = JsonIssue.Invalid;
        JsonDocument? document = null;
        var complete = false;
        try
        {
            StrictUtf8.GetByteCount(text);
            document = JsonDocument.Parse(text);
            if (ValidateJson(document.RootElement, cancellationToken) is { } problem)
            {
                issue = problem;
                return null;
            }
            complete = true;
            return document;
        }
        catch (Exception ex) when (ex is JsonException or EncoderFallbackException or InvalidOperationException)
        {
            // Reading a parsed name or string can still detect invalid escaped Unicode.
            return null;
        }
        finally
        {
            if (!complete)
            {
                document?.Dispose();
            }
        }
    }

    /// <summary>Checks duplicate names, string escapes and supported numeric exponents in every subtree.</summary>
    private static JsonIssue? ValidateJson(JsonElement element, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in element.EnumerateObject())
                {
                    if (!names.Add(property.Name))
                    {
                        return JsonIssue.DuplicateKey;
                    }
                    if (ValidateJson(property.Value, cancellationToken) is { } problem)
                    {
                        return problem;
                    }
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    if (ValidateJson(item, cancellationToken) is { } problem)
                    {
                        return problem;
                    }
                }
                break;
            case JsonValueKind.String:
                _ = element.GetString();
                break;
            case JsonValueKind.Number:
                // .NET's exact numeric comparison adjusts the Int32 exponent by the significant digit count.
                // Leave room for those adjustments so valid JSON cannot overflow during comparison.
                const int maxExponent = int.MaxValue - 2 * MaxInputLength;
                var number = element.GetRawText().AsSpan();
                var exponentStart = number.IndexOfAny('e', 'E');
                if (exponentStart >= 0 && (!int.TryParse(number[(exponentStart + 1)..], NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var exponent) || exponent is < -maxExponent or > maxExponent))
                {
                    return JsonIssue.ExponentOutOfRange;
                }
                break;
        }
        return null;
    }

    /// <summary>Recurses into matching containers and records type or primitive value changes at their locations.</summary>
    private static bool CompareJsonValue(JsonElement first, JsonElement second, string location,
        List<TextDifference> differences, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (first.ValueKind == second.ValueKind)
        {
            switch (first.ValueKind)
            {
                case JsonValueKind.Object:
                    return CompareJsonObject(first, second, location, differences, cancellationToken);
                case JsonValueKind.Array:
                    return CompareJsonArray(first, second, location, differences, cancellationToken);
                default:
                    if (JsonElement.DeepEquals(first, second))
                    {
                        return true;
                    }
                    break;
            }
        }
        return AddJsonChange(location, first, second, differences);
    }

    /// <summary>Matches properties by name, showing first-source changes before properties added by the second source.</summary>
    private static bool CompareJsonObject(JsonElement first, JsonElement second, string location,
        List<TextDifference> differences, CancellationToken cancellationToken)
    {
        var remaining = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in second.EnumerateObject())
        {
            cancellationToken.ThrowIfCancellationRequested();
            remaining.Add(property.Name, property.Value);
        }
        foreach (var property in first.EnumerateObject())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = property.Name;
            var path = ChildPath(location, name);
            var complete = remaining.Remove(name, out var counterpart)
                ? CompareJsonValue(property.Value, counterpart, path, differences, cancellationToken)
                : AddJsonChange(path, property.Value, null, differences);
            if (!complete)
            {
                return false;
            }
        }
        if (remaining.Count == 0)
        {
            return true;
        }
        foreach (var property in second.EnumerateObject())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = property.Name;
            if (remaining.ContainsKey(name) && !AddJsonChange(ChildPath(location, name), null, property.Value, differences))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Matches array elements by index and records values present on only one side.</summary>
    private static bool CompareJsonArray(JsonElement first, JsonElement second, string location,
        List<TextDifference> differences, CancellationToken cancellationToken)
    {
        var left = first.EnumerateArray();
        var right = second.EnumerateArray();
        var count = Math.Max(first.GetArrayLength(), second.GetArrayLength());
        for (var index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hasFirst = left.MoveNext();
            var hasSecond = right.MoveNext();
            var path = ChildPath(location, index.ToString(CultureInfo.InvariantCulture));
            var complete = hasFirst && hasSecond
                ? CompareJsonValue(left.Current, right.Current, path, differences, cancellationToken)
                : AddJsonChange(path, hasFirst ? left.Current : null, hasSecond ? right.Current : null, differences);
            if (!complete)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Displays a root-relative path with JSON Pointer escapes and a bounded preview length.</summary>
    private static string ChildPath(string parent, string key)
    {
        if (parent.Length >= MaxPreviewLength)
        {
            return Limit(parent + "/", MaxPreviewLength);
        }
        var segment = Limit(key, MaxPreviewLength).Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
        return Preview(parent + "/" + segment);
    }

    /// <summary>Records a structural difference while the result still has room for another change.</summary>
    private static bool AddJsonChange(string path, JsonElement? first, JsonElement? second, List<TextDifference> differences)
    {
        if (differences.Count == MaxDifferences)
        {
            return false;
        }
        differences.Add(new(first is null ? null : path, first is null ? null : Preview(first.Value.GetRawText()),
            second is null ? null : path, second is null ? null : Preview(second.Value.GetRawText())));
        return true;
    }
}
