using System.Security.Cryptography;

namespace MySmartWorkSpace.Tools.SetupLauncher;

/// <summary>Raised when the copied setup does not match the hash published next to it.</summary>
internal sealed class SetupHashMismatchException(string expected, string actual)
    : IOException($"Hash mismatch (expected {expected}, got {actual}).");

/// <summary>Copies the Velopack setup from the share to a local folder and verifies it.</summary>
internal static class SetupCopier
{
    public const string SetupFileName = "mySmartWorkSpaceApp-win-Setup.exe";
    public const string HashFileSuffix = ".sha256";

    private const int BufferSize = 1024 * 1024;

    /// <summary>Reads the SHA-256 published next to the setup (<c>&lt;setup&gt;.sha256</c>); null if there is none.</summary>
    public static string? ReadExpectedHash(string setupPath)
    {
        var hashFile = setupPath + HashFileSuffix;
        if (!File.Exists(hashFile))
        {
            return null;
        }

        var token = File.ReadAllText(hashFile).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return token is { Length: 64 } && token.All(Uri.IsHexDigit) ? token.ToUpperInvariant() : null;
    }

    /// <summary>
    /// Copies <paramref name="source"/> to <paramref name="target"/> and returns the SHA-256 of the copied bytes.
    /// With <paramref name="expectedHash"/> a damaged copy is deleted and reported as <see cref="SetupHashMismatchException"/>.
    /// </summary>
    public static string Copy(string source, string target, string? expectedHash, Action<long, long>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        try
        {
            string hash;
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan))
            using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, FileOptions.SequentialScan))
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                var total = input.Length;
                var buffer = new byte[BufferSize];
                long done = 0;
                progress?.Invoke(0, total);
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, read);
                    sha.AppendData(buffer, 0, read);
                    done += read;
                    progress?.Invoke(done, total);
                }

                if (done != total)
                {
                    throw new IOException($"Copy incomplete ({done} of {total} bytes).");
                }

                hash = Convert.ToHexString(sha.GetHashAndReset());
            }

            if (expectedHash is not null && !string.Equals(hash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new SetupHashMismatchException(expectedHash, hash);
            }

            return hash;
        }
        catch
        {
            TryDelete(target);
            throw;
        }
    }

    /// <summary>Removes work folders of earlier runs that were not cleaned up (e.g. after a crash).</summary>
    public static void CleanupStale(string rootFolder, TimeSpan maxAge)
    {
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(rootFolder))
            {
                if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(directory) > maxAge)
                {
                    TryDeleteDirectory(directory);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static void TryDeleteDirectory(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
