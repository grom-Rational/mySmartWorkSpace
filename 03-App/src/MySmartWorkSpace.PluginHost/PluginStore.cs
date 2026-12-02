using System.ComponentModel;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using MySmartWorkSpace.Core.Localization;
using MySmartWorkSpace.Plugins;

namespace MySmartWorkSpace.PluginHost;

/// <summary>Text next to the progress bar while an install or update is prepared.</summary>
internal static class BusyTexts
{
    public static string For(double progress) => progress >= 0.99
        ? Loc.T("Wird abgeschlossen …", "Finishing …")
        : Loc.T($"Wird vom Share geladen und vorbereitet … {progress * 100:0} %", $"Loading from the share and preparing … {progress * 100:0} %");
}

/// <summary>One installable plugin version on the share (<c>plugins\&lt;id&gt;\&lt;id&gt;-&lt;version&gt;.zip</c>).</summary>
public sealed class CatalogEntry(PluginManifest manifest, Version version, string zipFile) : INotifyPropertyChanged
{
    private bool _pending;
    private bool _busy;
    private double _progress;

    public event PropertyChangedEventHandler? PropertyChanged;

    public PluginManifest Manifest { get; } = manifest;

    public Version Version { get; } = version;

    public string ZipFile { get; } = zipFile;

    public string Sha256File => ZipFile + ".sha256";

    public string Id => Manifest.Id;

    public string Name => Manifest.Name;

    public string? Description => Manifest.Description;

    public string VersionText => Manifest.Version;

    /// <summary>False if the plugin needs a newer plugin interface than this app offers.</summary>
    public bool Compatible => Manifest.IsCompatible;

    /// <summary>The user chose "Install"; it takes effect at the next app start.</summary>
    public bool Pending
    {
        get => _pending;
        internal set
        {
            if (_pending != value)
            {
                _pending = value;
                Raise(nameof(Pending));
                Raise(nameof(CanInstall));
                Raise(nameof(StatusText));
            }
        }
    }

    public bool CanInstall => Compatible && !Pending && !IsBusy;

    /// <summary>An install or update is being prepared (copy, checksum, unpack); <see cref="Progress"/> runs from 0 to 1.</summary>
    public bool IsBusy
    {
        get => _busy;
        internal set
        {
            if (_busy != value)
            {
                _busy = value;
                Progress = 0;
                Raise(nameof(IsBusy));
                Raise(nameof(CanInstall));
                Raise(nameof(BusyText));
            }
        }
    }

    public double Progress
    {
        get => _progress;
        internal set
        {
            if (_progress != value)
            {
                _progress = value;
                Raise(nameof(Progress));
                Raise(nameof(BusyText));
            }
        }
    }

    public string BusyText => BusyTexts.For(Progress);

    public string StatusText => !Compatible
        ? Loc.T("Benötigt neuere App-Version", "Needs a newer app version")
        : Pending ? Loc.T("Wird nach dem Neustart installiert", "Will be installed after the restart") : string.Empty;

    public void RefreshTexts()
    {
        Raise(nameof(StatusText));
        Raise(nameof(BusyText));
    }

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// The plugin share and the staging area. Installing only prepares the files (<c>.install</c>, <c>.remove</c>);
/// <see cref="ApplyPendingChanges"/> swaps them in at the next app start, before any plugin DLL is loaded and locked.
/// </summary>
public sealed partial class PluginStore(string pluginsDirectory, string? sourceDirectory, PluginLog log)
{
    public static readonly TimeSpan DefaultScanTimeout = TimeSpan.FromSeconds(8);

    private const string PartSuffix = ".part";
    private const int MoveAttempts = 6;
    private static readonly TimeSpan MoveRetryDelay = TimeSpan.FromMilliseconds(500);
    private const int StageMoveAttempts = 20;
    private static readonly TimeSpan StageMoveRetryDelay = TimeSpan.FromMilliseconds(100);

    /// <summary>Folder of the plugin share, or null when there is none.</summary>
    public string? SourceDirectory { get; } = string.IsNullOrWhiteSpace(sourceDirectory) ? null : sourceDirectory;

    private string InstallDirectory => Path.Combine(pluginsDirectory, ".install");

    private string RemoveDirectory => Path.Combine(pluginsDirectory, ".remove");

    private string TrashDirectory => Path.Combine(pluginsDirectory, ".trash");

    /// <summary>"1.2" and "1.2.0" are the same version.</summary>
    public static bool TryParseVersion(string? text, out Version version)
    {
        if (Version.TryParse(text, out var parsed))
        {
            version = new Version(parsed.Major, parsed.Minor, Math.Max(parsed.Build, 0), Math.Max(parsed.Revision, 0));
            return true;
        }

        version = new Version(0, 0);
        return false;
    }

    /// <summary>
    /// The highest valid version of every plugin on the share, or null when the share is not reachable in time.
    /// Never throws for I/O problems: an unreachable share must not disturb the app.
    /// </summary>
    public async Task<IReadOnlyList<CatalogEntry>?> ScanAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        if (SourceDirectory is null)
        {
            return null;
        }

        try
        {
            return await Task.Run(Scan, CancellationToken.None).WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            log.Write(PluginLogLevel.Warning, "store", $"Plugin-Share nicht rechtzeitig erreichbar: {SourceDirectory}");
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Write(PluginLogLevel.Warning, "store", $"Plugin-Share nicht lesbar: {SourceDirectory}", ex);
            return null;
        }
    }

    private List<CatalogEntry>? Scan()
    {
        if (!Directory.Exists(SourceDirectory))
        {
            return null;
        }

        var result = new List<CatalogEntry>();
        foreach (var directory in Directory.EnumerateDirectories(SourceDirectory).Order(StringComparer.OrdinalIgnoreCase))
        {
            var id = Path.GetFileName(directory);
            var candidates = new List<(Version Version, string File)>();
            foreach (var file in Directory.EnumerateFiles(directory, "*.zip"))
            {
                var match = ZipNamePattern().Match(Path.GetFileName(file));
                if (match.Success && string.Equals(match.Groups["id"].Value, id, StringComparison.OrdinalIgnoreCase) && TryParseVersion(match.Groups["ver"].Value, out var version))
                {
                    candidates.Add((version, file));
                }
            }

            foreach (var (version, file) in candidates.OrderByDescending(c => c.Version))
            {
                var entry = TryCreateEntry(id, version, file);
                if (entry is not null)
                {
                    result.Add(entry);
                    break;
                }
            }
        }

        return result;
    }

    /// <summary>Null (and a log line) for a ZIP that must not be offered: no checksum yet, unreadable, or id/version do not match its path.</summary>
    private CatalogEntry? TryCreateEntry(string id, Version version, string file)
    {
        try
        {
            if (!File.Exists(file + ".sha256"))
            {
                log.Write(PluginLogLevel.Warning, "store", $"{Path.GetFileName(file)}: Prüfsummen-Datei fehlt, wird nicht angeboten.");
                return null;
            }

            using var archive = ZipFile.OpenRead(file);
            var manifest = ReadManifest(archive, out _);
            if (!string.Equals(manifest.Id, id, StringComparison.Ordinal) || !TryParseVersion(manifest.Version, out var inner) || inner != version)
            {
                log.Write(PluginLogLevel.Warning, "store", $"{Path.GetFileName(file)}: id oder Version in plugin.json passen nicht zum Dateinamen, wird nicht angeboten.");
                return null;
            }

            return new CatalogEntry(manifest, version, file);
        }
        catch (Exception ex) when (ex is PluginLoadException or InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            log.Write(PluginLogLevel.Warning, "store", $"{Path.GetFileName(file)}: nicht lesbar, wird nicht angeboten.", ex);
            return null;
        }
    }

    /// <summary>plugin.json at the root of the ZIP or inside one top-level folder (the way <c>Compress-Archive</c> packs a folder).</summary>
    private static PluginManifest ReadManifest(ZipArchive archive, out string prefix)
    {
        var entry = archive.Entries
            .Where(e => e.FullName.EndsWith(PluginManifest.FileName, StringComparison.OrdinalIgnoreCase)
                && (e.FullName.Length == PluginManifest.FileName.Length || (e.FullName.Count(c => c == '/') == 1 && e.FullName.EndsWith("/" + PluginManifest.FileName, StringComparison.OrdinalIgnoreCase))))
            .OrderBy(e => e.FullName.Length)
            .FirstOrDefault() ?? throw new PluginLoadException(Loc.T($"{PluginManifest.FileName} fehlt im ZIP.", $"{PluginManifest.FileName} is missing in the ZIP."));
        prefix = entry.FullName[..^PluginManifest.FileName.Length];
        using var reader = new StreamReader(entry.Open());
        return PluginManifest.Parse(reader.ReadToEnd());
    }

    /// <summary>
    /// Downloads the ZIP, checks its SHA-256 against the companion file and unpacks it to <c>.install\&lt;folder&gt;</c>.
    /// <paramref name="progress"/> reports 0..1 over the three steps (copy, checksum, unpack).
    /// Throws <see cref="PluginLoadException"/> with a user-readable message; nothing is left half-installed.
    /// </summary>
    public async Task StageInstallAsync(CatalogEntry entry, string folderName, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var localZip = Path.Combine(Path.GetTempPath(), $"msws-plugin-{Guid.NewGuid():N}.zip");
        var part = Path.Combine(InstallDirectory, folderName + PartSuffix);
        var steps = new ProgressSteps(progress);
        try
        {
            steps.Report(0);
            await CopyWithProgressAsync(entry.ZipFile, localZip, fraction => steps.Report(0.60 * fraction), ct).ConfigureAwait(false);
            var expected = ReadExpectedHash(entry.Sha256File);
            var actual = await HashWithProgressAsync(localZip, fraction => steps.Report(0.60 + 0.15 * fraction), ct).ConfigureAwait(false);

            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            {
                throw new PluginLoadException(Loc.T("Die Prüfsumme des Plugins stimmt nicht (Datei beschädigt oder noch im Kopiervorgang). Bitte später erneut versuchen.", "The checksum of the plugin does not match (file damaged or still being copied). Please try again later."));
            }

            Directory.CreateDirectory(InstallDirectory);
            DeleteQuietly(part);
            using (var archive = ZipFile.OpenRead(localZip))
            {
                var manifest = ReadManifest(archive, out var prefix);
                if (manifest.Id != entry.Id || manifest.Version != entry.Manifest.Version)
                {
                    throw new PluginLoadException(Loc.T("Der Inhalt des ZIPs passt nicht zu seinem Namen.", "The content of the ZIP does not match its name."));
                }

                Extract(archive, prefix, part, fraction => steps.Report(0.75 + 0.25 * fraction));
            }

            var final = Path.Combine(InstallDirectory, folderName);
            DeleteQuietly(final);
            await MoveDirectoryWithRetryAsync(part, final, ct).ConfigureAwait(false);
            DeleteFileQuietly(Path.Combine(RemoveDirectory, folderName));
            steps.Report(1);
            log.Write(PluginLogLevel.Information, entry.Id, $"Zur Installation vorbereitet: Version {entry.VersionText} (wirksam nach Neustart).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            DeleteQuietly(part);
            log.Write(PluginLogLevel.Error, entry.Id, "Installation fehlgeschlagen.", ex);
            throw new PluginLoadException(Loc.T("Das Plugin konnte nicht vom Share geladen werden: ", "The plugin could not be loaded from the share: ") + ex.Message, ex);
        }
        catch (PluginLoadException ex)
        {
            DeleteQuietly(part);
            log.Write(PluginLogLevel.Error, entry.Id, "Installation abgelehnt: " + ex.Message);
            throw;
        }
        finally
        {
            try
            {
                File.Delete(localZip);
            }
            catch (IOException)
            {
                // temp file, left over at worst
            }
        }
    }

    /// <summary>Marks the plugin folder for deletion at the next app start (its data in plugin-data stays).</summary>
    public void StageRemove(string folderName)
    {
        Directory.CreateDirectory(RemoveDirectory);
        File.WriteAllText(Path.Combine(RemoveDirectory, folderName), string.Empty);
        DeleteQuietly(Path.Combine(InstallDirectory, folderName));
    }

    /// <summary>Takes back a prepared installation or removal of the plugin folder.</summary>
    public void CancelPending(string folderName)
    {
        DeleteFileQuietly(Path.Combine(RemoveDirectory, folderName));
        DeleteQuietly(Path.Combine(InstallDirectory, folderName));
    }

    /// <summary>Swaps prepared installations in and deletes removed plugins. Call at app start, before the plugins are loaded. Never throws.</summary>
    public void ApplyPendingChanges()
    {
        var keepTrash = false;
        try
        {
            if (Directory.Exists(RemoveDirectory))
            {
                foreach (var marker in Directory.EnumerateFiles(RemoveDirectory))
                {
                    var name = Path.GetFileName(marker);
                    var target = Path.Combine(pluginsDirectory, name);
                    if (!Directory.Exists(target) || MoveToTrash(target, name) is not null)
                    {
                        File.Delete(marker);
                        log.Write(PluginLogLevel.Information, name, "Plugin entfernt.");
                    }
                }
            }

            if (Directory.Exists(InstallDirectory))
            {
                foreach (var staged in Directory.EnumerateDirectories(InstallDirectory).ToList())
                {
                    var name = Path.GetFileName(staged);
                    if (name.EndsWith(PartSuffix, StringComparison.Ordinal))
                    {
                        DeleteQuietly(staged);
                        continue;
                    }

                    keepTrash |= !InstallStaged(staged, name);
                }
            }

            // After a failed restore the trash holds the only copy of the old plugin: keep it.
            if (!keepTrash)
            {
                DeleteQuietly(TrashDirectory);
            }

            TryDeleteEmpty(InstallDirectory);
            TryDeleteEmpty(RemoveDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write(PluginLogLevel.Error, "store", "Ausstehende Plugin-Änderungen konnten nicht angewendet werden.", ex);
        }
    }

    /// <summary>False if the old version could not be put back after a failed swap (the trash must be kept then).</summary>
    private bool InstallStaged(string staged, string name)
    {
        var target = Path.Combine(pluginsDirectory, name);
        if (IsDevFolder(target))
        {
            DeleteQuietly(staged);
            log.Write(PluginLogLevel.Warning, name, "Der Ordner ist ein Entwicklungsstand (\"dev\": true) und wird nicht ersetzt.");
            return true;
        }

        string? trash = null;
        if (Directory.Exists(target))
        {
            trash = MoveToTrash(target, name);
            if (trash is null)
            {
                return true;
            }
        }

        try
        {
            Directory.Move(staged, target);
            log.Write(PluginLogLevel.Information, name, "Plugin installiert/aktualisiert.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Write(PluginLogLevel.Error, name, "Installation konnte nicht abgeschlossen werden.", ex);
            if (trash is null || Directory.Exists(target))
            {
                return true;
            }

            try
            {
                Directory.Move(trash, target);
                return true;
            }
            catch (Exception restore) when (restore is IOException or UnauthorizedAccessException)
            {
                log.Write(PluginLogLevel.Error, name, "Der vorherige Stand konnte nicht wiederhergestellt werden und bleibt in .trash.", restore);
                return false;
            }
        }
    }

    private static bool IsDevFolder(string folder)
    {
        try
        {
            return PluginManifest.Parse(File.ReadAllText(Path.Combine(folder, PluginManifest.FileName))).Dev;
        }
        catch (Exception ex) when (ex is PluginLoadException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Freshly unpacked files are briefly locked by virus scanners and the indexer, which makes the rename fail sporadically; it is retried briefly.</summary>
    private static async Task MoveDirectoryWithRetryAsync(string source, string destination, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(source, destination);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < StageMoveAttempts)
            {
                await Task.Delay(StageMoveRetryDelay, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Renaming fails while a DLL inside is still locked (the old app instance is closing), so it is retried briefly. Null = still locked.</summary>
    private string? MoveToTrash(string target, string name)
    {
        for (var attempt = 0; attempt < MoveAttempts; attempt++)
        {
            try
            {
                Directory.CreateDirectory(TrashDirectory);
                var destination = Path.Combine(TrashDirectory, name + "-" + Guid.NewGuid().ToString("N"));
                Directory.Move(target, destination);
                return destination;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == MoveAttempts - 1)
                {
                    log.Write(PluginLogLevel.Warning, name, "Der Plugin-Ordner ist gesperrt; die Änderung wird beim nächsten Start erneut versucht.", ex);
                }
                else
                {
                    Thread.Sleep(MoveRetryDelay);
                }
            }
        }

        return null;
    }

    private static string ReadExpectedHash(string file)
    {
        string text;
        try
        {
            text = File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PluginLoadException(Loc.T("Die Prüfsummen-Datei fehlt oder ist nicht lesbar.", "The checksum file is missing or unreadable."), ex);
        }

        var token = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        return Sha256Pattern().IsMatch(token)
            ? token
            : throw new PluginLoadException(Loc.T("Die Prüfsummen-Datei ist ungültig.", "The checksum file is invalid."));
    }

    private static void Extract(ZipArchive archive, string prefix, string destination, Action<double>? report = null)
    {
        var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(destination);
        var files = archive.Entries.Where(e => !e.FullName.EndsWith('/') && e.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
        var total = Math.Max(1L, files.Sum(e => e.Length));
        long done = 0;
        foreach (var entry in files)
        {
            var target = Path.GetFullPath(Path.Combine(destination, entry.FullName[prefix.Length..]));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new PluginLoadException(Loc.T("Das ZIP enthält ungültige Pfade.", "The ZIP contains invalid paths."));
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
            done += entry.Length;
            report?.Invoke((double)done / total);
        }
    }

    private static async Task CopyWithProgressAsync(string source, string destination, Action<double> report, CancellationToken ct)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
        var buffer = new byte[1024 * 1024];
        var total = Math.Max(1L, input.Length);
        long done = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            done += read;
            report((double)done / total);
        }
    }

    private static async Task<string> HashWithProgressAsync(string file, Action<double> report, CancellationToken ct)
    {
        await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        var total = Math.Max(1L, input.Length);
        long done = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            done += read;
            report((double)done / total);
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    /// <summary>Passes on whole percent steps only, so a fast copy does not flood the UI with updates.</summary>
    private sealed class ProgressSteps(IProgress<double>? target)
    {
        private int _last = -1;

        public void Report(double value)
        {
            var percent = (int)(Math.Clamp(value, 0, 1) * 100);
            if (percent != _last)
            {
                _last = percent;
                target?.Report(percent / 100.0);
            }
        }
    }

    private static void DeleteFileQuietly(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort
        }
    }

    private static void DeleteQuietly(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort; leftovers are cleaned up at the next start
        }
    }

    private static void TryDeleteEmpty(string directory)
    {
        try
        {
            if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any())
            {
                Directory.Delete(directory);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // stays until the next start
        }
    }

    [GeneratedRegex(@"^(?<id>.+)-(?<ver>\d+(?:\.\d+){1,3})\.zip$", RegexOptions.IgnoreCase)]
    private static partial Regex ZipNamePattern();

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Pattern();
}
