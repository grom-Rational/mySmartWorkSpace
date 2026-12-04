using MySmartWorkSpace.Core.Domain;

namespace MySmartWorkSpace.Core.Tests;

public sealed class AttachmentPolicyTests
{
    [Fact]
    public void DialogFilter_OffersOnlySupportedExtensions()
    {
        var parts = AttachmentPolicy.DialogFilter.Split('|');
        Assert.Equal(0, parts.Length % 2);

        var patterns = parts.Where((_, i) => i % 2 == 1).ToList();
        Assert.DoesNotContain(patterns, p => p.Contains("*.*", StringComparison.Ordinal));
        Assert.Equal("*.png;*.jpg;*.jpeg;*.gif;*.webp;*.pdf;*.txt;*.csv;*.md", patterns[0]);
        Assert.All(patterns.SelectMany(p => p.Split(';')), p => Assert.NotNull(AttachmentPolicy.MimeTypeFor("x" + p[1..])));
    }
}
