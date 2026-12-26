using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Benchmarks.History;

/// <summary>Creates synthetic clips and checks storage and literal-search results with independent expected IDs.</summary>
internal static class Fixture
{
    private static readonly JsonSerializerOptions CompactJson = new(AppJson.HistoryType.Options)
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly JsonTypeInfo<ClipItem> ClipJson =
        (JsonTypeInfo<ClipItem>)CompactJson.GetTypeInfo(typeof(ClipItem));
    private static readonly JsonSerializerOptions SearchJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Creates an ordered 90% text and 10% image metadata fixture with stable IDs and timestamps.</summary>
    public static ClipItem[] Create(int count, string imagesDirectory)
    {
        var imagePath = Path.Combine(imagesDirectory, "fixture.png");
        File.WriteAllBytes(imagePath, Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVR4nGNgAAIAAAUAAen63NgAAAAASUVORK5CYII="));

        var clips = new ClipItem[count];
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var index = 0; index < count; index++)
        {
            var isImage = index % 10 == 1;
            var hasLink = index % 10 == 2;
            var created = start.AddSeconds(index);
            clips[index] = new ClipItem
            {
                Id = Id(index),
                Type = isImage ? ClipItemType.Image : ClipItemType.Text,
                Text = isImage ? null : $"Sample {index:D6}\nСинтетический текст {new string('x', 160 + index % 80)}",
                ImagePath = isImage ? imagePath : null,
                Hash = $"synthetic-{index:D6}",
                CreatedAt = created,
                SourceApp = index % 19 == 0 ? null : $"App {index % 7}",
                OcrText = !isImage ? null : index % 20 == 1 ? "Sample OCR\nТекст изображения" : "",
                FullImageOcrText = isImage ? "Full image OCR — synthetic" : null,
                LinkUrl = hasLink ? $"https://example.invalid/fixture/{index}" : null,
                LinkPreviewTitle = hasLink ? "Link preview" : null,
                LinkPreviewDescription = hasLink ? "Preview description" : null,
                IsInTrash = index % 13 == 0,
                TrashedAt = index % 13 == 0 ? created.AddMinutes(2) : null,
                Title = index % 3 == 0 ? $"Clip {index:D6}" : null,
                IsPinned = index % 17 == 0,
                IsQueued = index % 23 == 0,
                QueuedAt = index % 23 == 0 ? created.AddMinutes(1) : null
            };
        }

        clips[0].Text = "prefix xМосКваy suffix";
        clips[1].OcrText = "xРАсПозНаНоy";
        clips[1].FullImageOcrText = "xПаНОраМАy";
        clips[1].OcrStatus = OcrStatus.Running;
        clips[1].OcrError = "Transient error";
        clips[1].OcrConfidence = 0.75f;
        clips[2].LinkPreviewTitle = "xСВязНоy";
        clips[2].LinkPreviewDescription = "descriptionmarker";
        clips[3].Title = "symbols %_'\nline";
        clips[4].Title = "fieldend";
        clips[4].SourceApp = "fieldstart";
        clips[5].Title = "";
        clips[5].DraftTitle = "Temporary draft";
        clips[5].IsSelected = true;
        return clips;
    }

    /// <summary>Uses the application's persisted item schema for a compact SQLite row payload.</summary>
    public static string Serialize(ClipItem item) => JsonSerializer.Serialize(item, ClipJson);

    /// <summary>Recreates an actual ClipItem from a persisted row.</summary>
    public static ClipItem Deserialize(string payload) =>
        JsonSerializer.Deserialize(payload, ClipJson) ?? throw new JsonException("Missing SQLite payload.");

    /// <summary>Keeps searchable fields separate so substring matching cannot join adjacent fields.</summary>
    public static string SerializeSearchFields(ClipItem item) =>
        JsonSerializer.Serialize(SearchFields(item).Select(field => field?.ToUpperInvariant()), SearchJson);

    /// <summary>Verifies every persisted item and its position, along with selected transient properties.</summary>
    public static void Verify(IReadOnlyList<ClipItem> expected, IReadOnlyList<ClipItem> actual)
    {
        Benchmark.Require(expected.Count == actual.Count, "History round-trip count differs.");
        for (var index = 0; index < expected.Count; index++)
        {
            var before = expected[index];
            var after = actual[index];
            if (before.Id != after.Id || before.Type != after.Type || before.Hash != after.Hash ||
                before.Text != after.Text || before.ImagePath != after.ImagePath ||
                before.CreatedAt.ToBinary() != after.CreatedAt.ToBinary() || before.SourceApp != after.SourceApp ||
                before.OcrText != after.OcrText || before.FullImageOcrText != after.FullImageOcrText ||
                before.LinkUrl != after.LinkUrl || before.LinkPreviewTitle != after.LinkPreviewTitle ||
                before.LinkPreviewDescription != after.LinkPreviewDescription || before.IsInTrash != after.IsInTrash ||
                before.TrashedAt?.ToBinary() != after.TrashedAt?.ToBinary() || before.Title != after.Title ||
                before.IsPinned != after.IsPinned || before.IsQueued != after.IsQueued ||
                before.QueuedAt?.ToBinary() != after.QueuedAt?.ToBinary())
            {
                throw new BenchmarkFailure($"History round-trip differs at position {index}.");
            }
        }
        Benchmark.Require(actual[1].OcrStatus == OcrStatus.None && actual[1].OcrError is null &&
            actual[1].OcrConfidence is null && actual[5].DraftTitle is null && !actual[5].IsSelected,
            "A transient property survived persistence.");
    }

    /// <summary>Checks expected IDs after JSON materialization and via the SQLite SQL predicate.</summary>
    public static int VerifySearch(IReadOnlyList<ClipItem> history, SqliteHistory sqlite, int updatedPosition)
    {
        (string Query, Guid[] Ids)[] cases =
        [
            ("оскв", [Id(0)]),
            ("аспознан", [Id(1)]),
            ("анорам", [Id(1)]),
            ("вязн", [Id(2)]),
            ("%_'\nli", [Id(3)]),
            ("fieldendfieldstart", []),
            ("descriptionmarker", []),
            ("absentmarker", []),
            ("single edit marker", [Id(updatedPosition)]),
            ("snapshot marker", [])
        ];
        foreach (var (query, ids) in cases)
        {
            var jsonMatches = history.Where(item => SearchFields(item)
                .Any(field => field?.Contains(query, StringComparison.OrdinalIgnoreCase) == true))
                .Select(item => item.Id);
            Benchmark.Require(ids.SequenceEqual(jsonMatches) && ids.SequenceEqual(sqlite.FindLiteral(query)),
                "A literal search returned unexpected clip IDs.");
        }
        return cases.Length;
    }

    /// <summary>Derives a stable ID from the position in the deterministic fixture.</summary>
    private static Guid Id(int index) => new(index + 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>Uses the literal text fields and the default English image label from history search.</summary>
    private static string?[] SearchFields(ClipItem item) =>
    [
        item.Text, item.OcrText, item.FullImageOcrText, item.DisplayTitle, item.SourceApp, item.LinkUrl,
        item.LinkPreviewTitle, item.Type == ClipItemType.Image ? "Image" : null
    ];
}
