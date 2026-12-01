using System.IO;
using MySmartWorkSpace.App.Updates;

namespace MySmartWorkSpace.App.Tests;

public sealed class UpdateServiceTests
{
    private sealed class FakeSource : IUpdateSource
    {
        public bool IsInstalled { get; init; } = true;
        public Func<Task<string?>> Check { get; init; } = () => Task.FromResult<string?>(null);
        public bool Downloaded { get; private set; }
        public bool Applied { get; private set; }

        Task<string?> IUpdateSource.CheckAsync() => Check();

        public Task DownloadAsync()
        {
            Downloaded = true;
            return Task.CompletedTask;
        }

        public void ApplyAndRestart() => Applied = true;
    }

    private sealed class FakePrompt(bool answer) : IUpdatePrompt
    {
        public string? AskedVersion { get; private set; }

        public bool ConfirmUpdate(string newVersion)
        {
            AskedVersion = newVersion;
            return answer;
        }
    }

    private static UpdateService Create(FakeSource source, FakePrompt prompt) => new(source, prompt, TimeSpan.FromMilliseconds(200));

    [Fact]
    public async Task NotInstalled_DoesNotCheck()
    {
        var checkCalled = false;
        var source = new FakeSource { IsInstalled = false, Check = () => { checkCalled = true; return Task.FromResult<string?>("2.0.0"); } };

        Assert.Equal(UpdateOutcome.NotInstalled, await Create(source, new FakePrompt(true)).RunAsync());
        Assert.False(checkCalled);
    }

    [Fact]
    public async Task UpToDate_DoesNotAsk()
    {
        var prompt = new FakePrompt(true);

        Assert.Equal(UpdateOutcome.UpToDate, await Create(new FakeSource(), prompt).RunAsync());
        Assert.Null(prompt.AskedVersion);
    }

    [Fact]
    public async Task NewVersion_Confirmed_DownloadsAndApplies()
    {
        var source = new FakeSource { Check = () => Task.FromResult<string?>("2.0.0") };
        var prompt = new FakePrompt(true);

        Assert.Equal(UpdateOutcome.Applied, await Create(source, prompt).RunAsync());
        Assert.Equal("2.0.0", prompt.AskedVersion);
        Assert.True(source.Downloaded);
        Assert.True(source.Applied);
    }

    [Fact]
    public async Task NewVersion_Declined_ChangesNothing()
    {
        var source = new FakeSource { Check = () => Task.FromResult<string?>("2.0.0") };

        Assert.Equal(UpdateOutcome.Declined, await Create(source, new FakePrompt(false)).RunAsync());
        Assert.False(source.Downloaded);
        Assert.False(source.Applied);
    }

    [Fact]
    public async Task ShareUnreachable_IsSilent()
    {
        var source = new FakeSource { Check = () => throw new IOException("share offline") };

        Assert.Equal(UpdateOutcome.Unavailable, await Create(source, new FakePrompt(true)).RunAsync());
        Assert.False(source.Applied);
    }

    [Fact]
    public async Task ShareHangs_TimesOut()
    {
        var source = new FakeSource { Check = async () => { await Task.Delay(TimeSpan.FromSeconds(30)); return "2.0.0"; } };

        Assert.Equal(UpdateOutcome.Unavailable, await Create(source, new FakePrompt(true)).RunAsync());
    }
}
