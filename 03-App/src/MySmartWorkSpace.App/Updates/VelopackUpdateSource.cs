using System.IO;
using System.Windows;
using Velopack;
using Velopack.Sources;

namespace MySmartWorkSpace.App.Updates;

/// <summary>Velopack release folder on the internal share (or MYSMARTWORKSPACE_UPDATE_SOURCE).</summary>
internal sealed class VelopackUpdateSource : IUpdateSource
{
    public const string DefaultShare = @"\\sdelanfiler15\pe\PE_BereichElektronik\Software Installation\mySmartWorkSpace\Latest";
    public const string SourceVariable = "MYSMARTWORKSPACE_UPDATE_SOURCE";

    private readonly UpdateManager _manager;
    private UpdateInfo? _pending;

    public VelopackUpdateSource()
    {
        var configured = Environment.GetEnvironmentVariable(SourceVariable);
        _manager = new UpdateManager(new SimpleFileSource(new DirectoryInfo(string.IsNullOrWhiteSpace(configured) ? DefaultShare : configured)));
    }

    public bool IsInstalled => _manager.IsInstalled;

    public async Task<string?> CheckAsync()
    {
        _pending = await _manager.CheckForUpdatesAsync();
        return _pending?.TargetFullRelease.Version.ToString();
    }

    public Task DownloadAsync() => _manager.DownloadUpdatesAsync(_pending ?? throw new InvalidOperationException("No update checked."));

    public void ApplyAndRestart() => _manager.ApplyUpdatesAndRestart(_pending?.TargetFullRelease ?? throw new InvalidOperationException("No update checked."));
}

internal sealed class WpfUpdatePrompt(Window owner) : IUpdatePrompt
{
    public bool ConfirmUpdate(string newVersion) =>
        new ConfirmDialog(
            Core.Localization.Loc.T("Neue Version verfügbar", "New version available"),
            Core.Localization.Loc.T(
                $"mySmartWorkSpace {newVersion} steht bereit (installiert: {AppInfo.Version}). Die App startet dabei neu, deine Daten bleiben erhalten.",
                $"mySmartWorkSpace {newVersion} is ready (installed: {AppInfo.Version}). The app restarts for the update, your data is kept."),
            Core.Localization.Loc.T("Jetzt aktualisieren", "Update now"),
            destructive: false,
            cancelText: Core.Localization.Loc.T("Später", "Later")) { Owner = owner }.ShowDialog() == true;
}
