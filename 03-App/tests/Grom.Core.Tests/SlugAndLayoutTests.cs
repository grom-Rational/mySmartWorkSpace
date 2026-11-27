using Grom.Core.Persistence;

namespace Grom.Core.Tests;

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
}
