using System.IO;
using System.Windows;
using MySmartWorkSpace.App.Browser;

namespace MySmartWorkSpace.App.Tests;

public sealed class BrowserPlacementTests
{
    private static readonly Rect TwoMonitors = new(0, 0, 3840, 1080);

    [Fact]
    public void Load_MissingOrBrokenFile_IsDocked()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
        Assert.False(BrowserPlacement.Load(file).Undocked);
        Assert.False(BrowserPlacement.Load(null).Undocked);
        File.WriteAllText(file, "{ kaputt");
        try
        {
            Assert.False(BrowserPlacement.Load(file).Undocked);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void SaveAndLoad_RoundTrips()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "browser-window.json");
        var placement = new BrowserPlacement(true, 1920, 0, 1600, 1000, true);
        placement.Save(file);
        try
        {
            Assert.Equal(placement, BrowserPlacement.Load(file));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(file)!, true);
        }
    }

    [Fact]
    public void FitsOn_SecondMonitorPresent_True_Disconnected_False()
    {
        var onSecond = new BrowserPlacement(true, 1920, 0, 1600, 1000, false);
        Assert.True(onSecond.FitsOn(TwoMonitors));
        Assert.False(onSecond.FitsOn(new Rect(0, 0, 1920, 1080)));
    }
}
