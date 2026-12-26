using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed class ClipTemplateTests
{
    private static readonly DateTimeOffset LocalTime = new(2026, 12, 27, 1, 2, 3, TimeSpan.FromHours(3));

    /// <summary>Renders ordered named fields, local time, selected text and escaped braces in one pass.</summary>
    [Fact]
    public void RendersAllSourcesWithoutInterpretingInsertedText()
    {
        var issue = ClipTemplate.Parse("{{ 客户 }} | {{Name}}/{{NAME}} | {{date}} {{TIME}} | {{clip}} | {{{{name}}", out var template);
        Assert.Equal(ClipTemplateIssue.None, issue);
        Assert.NotNull(template);
        Assert.Equal(new[] { "客户", "Name" }, template.Fields);

        var preview = template.Render(new Dictionary<string, string> { ["客户"] = "文字", ["Name"] = "{{time}}" },
            LocalTime, "line A\n{{date}}");
        Assert.Equal(ClipTemplateIssue.None, preview.Issue);
        Assert.Equal("文字 | {{time}}/{{time}} | 2026-12-27 01:02:03 | line A\n{{date}} | {{name}}", preview.Text);
    }

    /// <summary>Retains unresolved tokens for preview while reporting the first missing input.</summary>
    [Fact]
    public void ShowsUnfilledTokensAndBlocksCopy()
    {
        Assert.Equal(ClipTemplateIssue.None, ClipTemplate.Parse("{{name}}: {{clip}}", out var template));
        Assert.NotNull(template);

        var pending = template.Render(new Dictionary<string, string>(), LocalTime, "sample card");
        Assert.Equal(new ClipTemplatePreview("{{name}}: sample card", ClipTemplateIssue.MissingValue), pending);

        var noClip = template.Render(new Dictionary<string, string> { ["name"] = "sample value" }, LocalTime, null);
        Assert.Equal(new ClipTemplatePreview("sample value: {{clip}}", ClipTemplateIssue.MissingClip), noClip);
    }

    /// <summary>Rejects blank text, incomplete fields and unsupported field names before rendering.</summary>
    [Theory]
    [InlineData(" ", ClipTemplateIssue.Empty)]
    [InlineData("{{name", ClipTemplateIssue.Syntax)]
    [InlineData("{{}}", ClipTemplateIssue.Syntax)]
    [InlineData("{{bad name}}", ClipTemplateIssue.Syntax)]
    public void RejectsMalformedTemplates(string body, ClipTemplateIssue expected)
    {
        Assert.Equal(expected, ClipTemplate.Parse(body, out var template));
        Assert.Null(template);
    }

    /// <summary>Bounds editable text, distinct fields and output amplified by repeating the selected card.</summary>
    [Fact]
    public void BoundsTemplateAndExpandedText()
    {
        Assert.Equal(ClipTemplateIssue.TooLarge, ClipTemplate.Parse(new string('x', ClipTemplate.MaxBodyLength + 1), out _));
        var fields = string.Concat(Enumerable.Range(1, 25).Select(n => "{{field-" + n + "}}"));
        Assert.Equal(ClipTemplateIssue.TooManyFields, ClipTemplate.Parse(fields, out _));
        Assert.Equal(ClipTemplateIssue.None, ClipTemplate.Parse("{{clip}}{{clip}}", out var template));
        Assert.NotNull(template);
        var selected = new string('x', ClipTemplate.MaxOutputLength / 2 + 1);
        Assert.Equal(new ClipTemplatePreview(string.Empty, ClipTemplateIssue.TooLarge),
            template.Render(new Dictionary<string, string>(), LocalTime, selected));
    }
}
