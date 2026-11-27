using MySmartWorkSpace.Skills.Office;

namespace MySmartWorkSpace.Skills.Tests;

public sealed class OfficeUrlResolverTests
{
    [Theory]
    [InlineData(
        "https://contoso.sharepoint.com/:x:/r/sites/Vertrieb/_layouts/15/Doc.aspx?sourcedoc=%7B1B2C3D4E-0000-4000-8000-123456789ABC%7D&file=Kunden.xlsx&action=default&mobileredirect=true",
        "https://contoso.sharepoint.com/sites/Vertrieb/_layouts/15/download.aspx?UniqueId=1b2c3d4e-0000-4000-8000-123456789abc")]
    [InlineData(
        "https://contoso-my.sharepoint.com/personal/max_contoso_com/_layouts/15/Doc.aspx?sourcedoc={1B2C3D4E-0000-4000-8000-123456789ABC}&file=Liste.xlsx",
        "https://contoso-my.sharepoint.com/personal/max_contoso_com/_layouts/15/download.aspx?UniqueId=1b2c3d4e-0000-4000-8000-123456789abc")]
    [InlineData(
        "https://contoso.sharepoint.com/sites/A/B/_layouts/15/Doc2.aspx?action=edit&sourcedoc=1b2c3d4e-0000-4000-8000-123456789abc",
        "https://contoso.sharepoint.com/sites/A/B/_layouts/15/download.aspx?UniqueId=1b2c3d4e-0000-4000-8000-123456789abc")]
    [InlineData(
        "https://contoso.sharepoint.com/sites/Vertrieb/Shared%20Documents/Kunden%202024.xlsx",
        "https://contoso.sharepoint.com/sites/Vertrieb/Shared%20Documents/Kunden%202024.xlsx?download=1")]
    [InlineData(
        "https://contoso.sharepoint.com/:x:/r/sites/Vertrieb/Shared%20Documents/Kunden.xlsx?d=w123&csf=1",
        "https://contoso.sharepoint.com/sites/Vertrieb/Shared%20Documents/Kunden.xlsx?download=1")]
    public void ResolvesSharePointUrls(string page, string expected) =>
        Assert.Equal(new Uri(expected), OfficeUrlResolver.ResolveDownloadUrl(page));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("kein link")]
    [InlineData("https://example.com/")]
    [InlineData("https://contoso.sharepoint.com/sites/A/_layouts/15/Doc.aspx?file=a.xlsx")] // no id
    [InlineData("mailto:a@b.c")]
    public void UnknownUrls_ReturnNull(string? page) => Assert.Null(OfficeUrlResolver.ResolveDownloadUrl(page));

    [Fact]
    public void FileUrls_ArePassedThrough()
    {
        var path = Path.Combine(Path.GetTempPath(), "a.xlsx");
        Assert.Equal(new Uri(path), OfficeUrlResolver.ResolveDownloadUrl(new Uri(path).AbsoluteUri));
    }

    [Theory]
    [InlineData("https://x.sharepoint.com/sites/a/_layouts/15/Doc.aspx?sourcedoc={1B2C3D4E-0000-4000-8000-123456789ABC}&file=Kunden%20Liste.xlsx", "Kunden Liste.xlsx")]
    [InlineData("https://x.sharepoint.com/sites/a/Docs/b.xlsx", "b.xlsx")]
    [InlineData("https://example.com/", null)]
    public void GuessFileName(string page, string? expected) => Assert.Equal(expected, OfficeUrlResolver.GuessFileName(page));
}
