using System.IO;

namespace MySmartWorkSpace.App.Tests;

public sealed class SingleInstanceTests
{
    [Theory]
    [InlineData]
    [InlineData("--unknown")]
    [InlineData("--restart")]
    public void AppliesTo_NormalStart_IsTrue(params string[] args) => Assert.True(SingleInstance.AppliesTo(args));

    [Theory]
    [InlineData("--veloapp-install", "1.6.0")]
    [InlineData("--veloapp-updated", "1.7.0")]
    [InlineData("--veloapp-uninstall", "1.6.0")]
    [InlineData("--smoke-test", "result.txt")]
    [InlineData("--render-icon", "x.ico")]
    [InlineData("--render-png", "x.png")]
    [InlineData("--sparky-gallery")]
    public void AppliesTo_HooksAndTools_IsFalse(params string[] args) => Assert.False(SingleInstance.AppliesTo(args));

    [Fact]
    public void NameFor_DependsOnDataFolder_NotOnCase()
    {
        var folder = Path.Combine(Path.GetTempPath(), "msw-data");
        Assert.Equal(SingleInstance.NameFor(folder), SingleInstance.NameFor(folder.ToUpperInvariant() + @"\"));
        Assert.NotEqual(SingleInstance.NameFor(folder), SingleInstance.NameFor(folder + "-other"));
        Assert.NotEqual(SingleInstance.NameFor(folder), SingleInstance.NameFor(null));
    }
}
