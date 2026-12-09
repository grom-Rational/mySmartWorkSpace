namespace MySmartWorkSpace.App.Tests;

public sealed class EarlySplashTests
{
    [Theory]
    [InlineData]
    [InlineData("--unknown")]
    public void ShouldShow_NormalStart_IsTrue(params string[] args) => Assert.True(EarlySplash.ShouldShow(args));

    [Theory]
    [InlineData("--veloapp-install", "1.6.0")]
    [InlineData("--veloapp-updated", "1.7.0")]
    [InlineData("--veloapp-uninstall", "1.6.0")]
    [InlineData("--smoke-test", "result.txt")]
    [InlineData("--render-icon", "x.ico")]
    [InlineData("--render-png", "x.png")]
    [InlineData("--render-splash", "x.bin")]
    [InlineData("--sparky-gallery")]
    public void ShouldShow_HooksAndTools_IsFalse(params string[] args) => Assert.False(EarlySplash.ShouldShow(args));
}
