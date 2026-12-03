using System.Security.Cryptography;
using MySmartWorkSpace.Tools.SetupLauncher;

namespace MySmartWorkSpace.Core.Tests;

public sealed class SetupCopierTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void Copy_copies_the_file_reports_progress_and_returns_the_hash()
    {
        var source = WriteFile("setup.exe", 3 * 1024 * 1024 + 17);
        var target = Path.Combine(_dir.Path, "work", "setup.exe");
        var steps = new List<long>();

        var hash = SetupCopier.Copy(source, target, expectedHash: null, (done, _) => steps.Add(done), CancellationToken.None);

        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(target));
        Assert.Equal(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))), hash);
        Assert.Equal(new FileInfo(source).Length, steps[^1]);
    }

    [Fact]
    public void Copy_deletes_the_copy_and_throws_when_the_hash_does_not_match()
    {
        var source = WriteFile("setup.exe", 1000);
        var target = Path.Combine(_dir.Path, "work", "setup.exe");

        Assert.Throws<SetupHashMismatchException>(() =>
            SetupCopier.Copy(source, target, new string('0', 64), null, CancellationToken.None));

        Assert.False(File.Exists(target));
    }

    [Fact]
    public void Copy_deletes_the_partial_copy_when_cancelled()
    {
        var source = WriteFile("setup.exe", 5 * 1024 * 1024);
        var target = Path.Combine(_dir.Path, "work", "setup.exe");
        using var cancellation = new CancellationTokenSource();

        Assert.Throws<OperationCanceledException>(() =>
            SetupCopier.Copy(source, target, null, (_, _) => cancellation.Cancel(), cancellation.Token));

        Assert.False(File.Exists(target));
    }

    [Theory]
    [InlineData("{0}", true)]
    [InlineData("{0}  mySmartWorkSpaceApp-win-Setup.exe\r\n", true)]
    [InlineData("not-a-hash", false)]
    public void ReadExpectedHash_reads_the_first_token_of_the_hash_file(string content, bool valid)
    {
        var hash = new string('a', 64);
        var setup = Path.Combine(_dir.Path, SetupCopier.SetupFileName);
        File.WriteAllText(setup + SetupCopier.HashFileSuffix, string.Format(content, hash));

        Assert.Equal(valid ? hash.ToUpperInvariant() : null, SetupCopier.ReadExpectedHash(setup));
    }

    [Fact]
    public void ReadExpectedHash_is_null_without_a_hash_file() =>
        Assert.Null(SetupCopier.ReadExpectedHash(Path.Combine(_dir.Path, SetupCopier.SetupFileName)));

    [Fact]
    public void CleanupStale_removes_only_old_folders()
    {
        var old = Directory.CreateDirectory(Path.Combine(_dir.Path, "old"));
        var fresh = Directory.CreateDirectory(Path.Combine(_dir.Path, "fresh"));
        old.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-3);

        SetupCopier.CleanupStale(_dir.Path, TimeSpan.FromDays(1));

        Assert.False(Directory.Exists(old.FullName));
        Assert.True(Directory.Exists(fresh.FullName));
    }

    private string WriteFile(string name, int length)
    {
        var path = Path.Combine(_dir.Path, name);
        var bytes = new byte[length];
        new Random(42).NextBytes(bytes);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
