namespace MySmartWorkSpace.App.Updates;

/// <summary>Where updates come from (Velopack release folder); replaced by a fake in tests.</summary>
internal interface IUpdateSource
{
    /// <summary>False when the app is not installed by the setup (ZIP, dev build): no update check.</summary>
    bool IsInstalled { get; }

    /// <summary>Returns the version of a newer release, or null if up to date.</summary>
    Task<string?> CheckAsync();

    Task DownloadAsync();

    void ApplyAndRestart();
}

internal interface IUpdatePrompt
{
    /// <summary>Asks the user whether to update now. Returns true to update.</summary>
    bool ConfirmUpdate(string newVersion);
}

internal enum UpdateOutcome
{
    NotInstalled,
    UpToDate,
    Declined,
    Applied,
    Unavailable,
}

/// <summary>
/// Checks the release share once at startup and offers a newer version.
/// Never throws: an unreachable or broken share must not disturb the start of the app.
/// </summary>
internal sealed class UpdateService(IUpdateSource source, IUpdatePrompt prompt, TimeSpan checkTimeout)
{
    public async Task<UpdateOutcome> RunAsync()
    {
        if (!source.IsInstalled)
        {
            return UpdateOutcome.NotInstalled;
        }

        try
        {
            // A dead network share can block file access; the timeout keeps the app responsive.
            var check = source.CheckAsync();
            if (await Task.WhenAny(check, Task.Delay(checkTimeout)) != check)
            {
                return UpdateOutcome.Unavailable;
            }

            var newVersion = await check;
            if (newVersion is null)
            {
                return UpdateOutcome.UpToDate;
            }

            if (!prompt.ConfirmUpdate(newVersion))
            {
                return UpdateOutcome.Declined;
            }

            await source.DownloadAsync();
            source.ApplyAndRestart();
            return UpdateOutcome.Applied;
        }
        catch (Exception)
        {
            return UpdateOutcome.Unavailable;
        }
    }
}
