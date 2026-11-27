using MySmartWorkSpace.Core.Persistence;

namespace MySmartWorkSpace.Core.Tests;

public class SlugTests
{
    [Theory]
    [InlineData("Hello World", "hello-world")]
    [InlineData("  Rechnung prüfen & buchen! ", "rechnung-pruefen-buchen")]
    [InlineData("Straße", "strasse")]
    [InlineData("Café crème", "cafe-creme")]
    [InlineData("---", "entry")]
    [InlineData("a/b\\c:d", "a-b-c-d")]
    public void From_ProducesSafeIdentifiers(string input, string expected) =>
        Assert.Equal(expected, Slug.From(input));

    [Fact]
    public void From_TruncatesWithoutTrailingDash()
    {
        var slug = Slug.From(new string('a', 10) + " " + new string('b', 100), 11);
        Assert.Equal("aaaaaaaaaa", slug);
    }
}

public class DataLayoutTests
{
    [Theory]
    [InlineData("..")]
    [InlineData("../evil")]
    [InlineData("a\\b")]
    [InlineData("")]
    public void RejectsPathTraversal(string id)
    {
        var layout = new DataLayout(Path.GetTempPath());
        Assert.ThrowsAny<ArgumentException>(() => layout.Project(id));
    }

    [Fact]
    public void BuildsExpectedPaths()
    {
        var layout = new DataLayout(@"C:\data");
        Assert.Equal(@"C:\data\projects\p1\memory", layout.Memory("p1"));
        Assert.Equal(@"C:\data\projects\p1\chats\t1", layout.Chat("p1", "t1"));
        Assert.Equal(@"C:\data\copilot", layout.CopilotDirectory);
    }

    [Fact]
    public void MigrateLegacy_MovesOldDataFolder_Once()
    {
        using var dir = new TempDir();
        var legacy = Path.Combine(dir.Path, "Grom");
        var root = Path.Combine(dir.Path, "mySmartWorkSpace");
        Directory.CreateDirectory(Path.Combine(legacy, "projects", "p1"));

        Assert.Equal(root, DataLayout.MigrateLegacy(root, legacy));
        Assert.True(Directory.Exists(Path.Combine(root, "projects", "p1")));
        Assert.False(Directory.Exists(legacy));

        Directory.CreateDirectory(legacy); // a stale old folder never overwrites the new one
        Assert.Equal(root, DataLayout.MigrateLegacy(root, legacy));
        Assert.True(Directory.Exists(Path.Combine(root, "projects", "p1")));
    }

    [Fact]
    public void MigrateLegacy_NothingToMigrate_UsesNewFolder()
    {
        using var dir = new TempDir();
        var root = Path.Combine(dir.Path, "mySmartWorkSpace");
        Assert.Equal(root, DataLayout.MigrateLegacy(root, Path.Combine(dir.Path, "Grom")));
    }
}
