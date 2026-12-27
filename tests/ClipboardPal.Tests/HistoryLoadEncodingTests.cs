using System.Text;
using System.Text.Json;
using ClipboardPal.Core.Models;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed partial class HistorySafetyTests
{
    /// <summary>Loads all supported encodings and preserves nested extension fields when writing a clip edit.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(65001)]
    [InlineData(1200)]
    [InlineData(1201)]
    [InlineData(12000)]
    [InlineData(12001)]
    public async Task HistoryLoadPreservesExtensionsAcrossSupportedEncodings(int codePage)
    {
        using var profile = new HistoryFixture();
        var encoding = codePage == 0 ? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false) : Encoding.GetEncoding(codePage);
        const string input = """
            /* Fixture history */
            {"SchemaVersion":3,"Metadata":{"Label":"Пример 🧪"},"i\u0074emS":[
                {"tYpe":"tExT","TEXT":"До 🧪","C\u0075stom":[{"Label":"形"}],},
            ],}
            """;
        await File.WriteAllBytesAsync(AppDataPaths.HistoryFile, [.. encoding.Preamble, .. encoding.GetBytes(input)]);
        var store = new HistoryStore();
        var clip = Assert.Single(await store.LoadAsync());
        Assert.Equal("До 🧪", clip.Text);
        Assert.Equal(ClipItemType.Text, clip.Type);

        clip.Text = "После 🧪";
        await store.SaveAsync([clip]);

        using var saved = JsonDocument.Parse(await File.ReadAllBytesAsync(AppDataPaths.HistoryFile));
        Assert.Equal(3, saved.RootElement.GetProperty("SchemaVersion").GetInt32());
        Assert.Equal("Пример 🧪", saved.RootElement.GetProperty("Metadata").GetProperty("Label").GetString());
        var entry = saved.RootElement.GetProperty("itemS")[0];
        Assert.Equal("После 🧪", entry.GetProperty("Text").GetString());
        Assert.Equal("形", entry.GetProperty("Custom")[0].GetProperty("Label").GetString());
        Assert.False(entry.TryGetProperty("TEXT", out _));
    }

    /// <summary>Keeps corrupt UTF-8 bytes intact even when they occur in skipped comments or opaque extension values.</summary>
    [Theory]
    [InlineData("[/*", "*/]")]
    [InlineData("{\"metadata\":{\"label\":\"", "\"},\"items\":[]}")]
    [InlineData("[{\"custom\":{\"label\":\"", "\"}}]")]
    public async Task HistoryLoadRejectsInvalidUtf8OutsideModeledValues(string prefix, string suffix)
    {
        using var profile = new HistoryFixture();
        var recovery = new ClipItem { Text = "recovery sample" };
        var copyBytes = JsonSerializer.SerializeToUtf8Bytes([recovery], AppJson.HistoryType);
        await File.WriteAllBytesAsync(AppDataPaths.HistoryRecoveryFile, copyBytes);
        byte[] raw = [.. Encoding.UTF8.GetBytes(prefix), 0xff, .. Encoding.UTF8.GetBytes(suffix)];
        await File.WriteAllBytesAsync(AppDataPaths.HistoryFile, raw);

        var store = new HistoryStore();
        var result = await store.LoadWithStatusAsync(CancellationToken.None);
        Assert.Equal(HistoryLoadStatus.Recovered, result.Status);
        Assert.True(result.CanRestore);
        Assert.Equal(recovery.Id, Assert.Single(result.Items).Id);
        await Assert.ThrowsAsync<IOException>(() => store.SaveAsync([]));

        Assert.Equal(raw, await File.ReadAllBytesAsync(AppDataPaths.HistoryFile));
        Assert.Equal(copyBytes, await File.ReadAllBytesAsync(AppDataPaths.HistoryRecoveryFile));
    }
}
