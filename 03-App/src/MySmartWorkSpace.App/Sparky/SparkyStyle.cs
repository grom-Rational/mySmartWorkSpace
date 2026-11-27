namespace MySmartWorkSpace.App.Sparky;

/// <summary>The Sparky design used in the app (splash, start screen, chat avatar).</summary>
public static class SparkyStyle
{
    /// <summary>Chosen design; MYSMARTWORKSPACE_SPARKY=Funke|Tropfen|Bot|Blase overrides it for trying out.</summary>
    public static SparkyVariant Current { get; } =
        Enum.TryParse<SparkyVariant>(Environment.GetEnvironmentVariable("MYSMARTWORKSPACE_SPARKY"), ignoreCase: true, out var v) ? v : SparkyVariant.Funke;
}
