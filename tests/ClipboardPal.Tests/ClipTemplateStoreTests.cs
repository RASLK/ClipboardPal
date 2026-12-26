using System.Text;
using ClipboardPal.Core.Services;

namespace ClipboardPal.Tests;

public sealed class ClipTemplateStoreTests
{
    /// <summary>Creates storage only on save and round-trips the exact definitions across readers and replacement.</summary>
    [Fact]
    public void ReloadsSavedDefinitionsAndReplacesOnlyTheSelectedOne()
    {
        using var profile = new ClipTemplateTestProfile();
        var store = new ClipTemplateStore(profile.FilePath);
        Assert.Empty(store.Load().Entries);
        Assert.False(File.Exists(profile.FilePath));

        var greeting = new ClipTemplateEntry("Greeting", " Bonjour {{name}}\r\n文字  ");
        var other = new ClipTemplateEntry("Signature", "{{time}} · {{clip}}");
        Assert.Equal(ClipTemplateStoreStatus.Success, store.Save(greeting).Status);
        Assert.Equal(ClipTemplateStoreStatus.Success, store.Save(other).Status);
        Assert.Equal(ClipTemplateStoreStatus.DuplicateName, store.Save(new("greeting", "new")).Status);
        Assert.Equal(ClipTemplateStoreStatus.InvalidTemplate, store.Save(new("Invalid", "{{name")).Status);
        Assert.Equal(ClipTemplateStoreStatus.InvalidTemplate, store.Save(new("Invalid", "bad \ud800")).Status);

        var reopened = new ClipTemplateStore(profile.FilePath);
        Assert.Equal(new[] { greeting, other }, reopened.Load().Entries);
        var renamed = new ClipTemplateEntry("Welcome", greeting.Body + "!");
        Assert.Equal(ClipTemplateStoreStatus.Success, store.Save(renamed, greeting).Status);
        Assert.Equal(ClipTemplateStoreStatus.Conflict, reopened.Delete(greeting).Status);
        Assert.Equal(new[] { renamed, other }, reopened.Load().Entries);
        Assert.Equal(ClipTemplateStoreStatus.Success, reopened.Delete(renamed).Status);
        Assert.Equal(other, Assert.Single(store.Load().Entries));
        Assert.Equal(profile.FilePath, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(profile.FilePath)!)));
    }

    /// <summary>Preserves the original bytes when JSON is malformed, ambiguous or has an unsupported shape.</summary>
    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[{\"Name\":\"A\",\"Name\":\"B\",\"Body\":\"Sample\"}]")]
    [InlineData("[{\"Name\":\"Valid\",\"Body\":\"Sample\",\"Version\":2}]")]
    [InlineData("[{\"Name\":\"Valid\",\"Body\":\"\\ud800\"}]")]
    public void PreservesUnreadableDefinitions(string raw)
    {
        using var profile = new ClipTemplateTestProfile();
        byte[] bytes = Encoding.UTF8.GetBytes(raw);
        File.WriteAllBytes(profile.FilePath, bytes);
        var store = new ClipTemplateStore(profile.FilePath);
        var entry = new ClipTemplateEntry("Example", "{{name}}");

        Assert.Equal(ClipTemplateStoreStatus.Unavailable, store.Load().Status);
        Assert.Equal(ClipTemplateStoreStatus.Unavailable, store.Save(entry).Status);
        Assert.Equal(ClipTemplateStoreStatus.Unavailable, store.Delete(entry).Status);
        Assert.Equal(bytes, File.ReadAllBytes(profile.FilePath));
    }

    /// <summary>Revalidates the library at save time and blocks overwriting a file corrupted after reading.</summary>
    [Fact]
    public void RefusesToOverwriteFileThatBecameUnreadable()
    {
        using var profile = new ClipTemplateTestProfile();
        var store = new ClipTemplateStore(profile.FilePath);
        var original = new ClipTemplateEntry("Initial", "plain text");
        Assert.Equal(ClipTemplateStoreStatus.Success, store.Save(original).Status);
        Assert.Equal(original, Assert.Single(store.Load().Entries));

        byte[] damaged = [.. Encoding.UTF8.GetBytes("[{\"Name\":\"A\",\"Body\":\""), 0xff, .. Encoding.UTF8.GetBytes("\"}]")];
        File.WriteAllBytes(profile.FilePath, damaged);
        Assert.Equal(ClipTemplateStoreStatus.Unavailable, store.Save(new("Changed", "new text"), original).Status);
        Assert.Equal(damaged, File.ReadAllBytes(profile.FilePath));
    }

    /// <summary>Preserves the original file and leaves no sibling files when a cancelled mutation reaches the store.</summary>
    [Fact]
    public void CancelledMutationsDoNotChangeTheLibrary()
    {
        using var profile = new ClipTemplateTestProfile();
        var store = new ClipTemplateStore(profile.FilePath);
        var original = new ClipTemplateEntry("Original", "original body");
        Assert.Equal(ClipTemplateStoreStatus.Success, store.Save(original).Status);
        var bytes = File.ReadAllBytes(profile.FilePath);
        var cancelled = new CancellationToken(canceled: true);

        Assert.Throws<OperationCanceledException>(() => store.Save(new("Changed", "updated body"), original, cancelled));
        Assert.Throws<OperationCanceledException>(() => store.Delete(original, cancelled));
        Assert.Equal(bytes, File.ReadAllBytes(profile.FilePath));
        Assert.Equal(profile.FilePath, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(profile.FilePath)!)));
    }
}

/// <summary>Gives each test a unique library with no access to the application profile.</summary>
internal sealed class ClipTemplateTestProfile : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("clipboardpal-templates-");

    public string FilePath => Path.Combine(_root.FullName, "templates.json");

    /// <summary>Removes the synthetic library and any temporary files owned by this test.</summary>
    public void Dispose() => _root.Delete(recursive: true);
}
