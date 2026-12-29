namespace CheckMods.Configuration;

/// <summary>
/// Configuration options for the Forge API service.
/// </summary>
public class ForgeApiOptions
{
    public string BaseUrl { get; set; } = "https://sp-mod.com/api/v0/";

    /// <summary>
    /// File Forge answers are kept in between runs, or null to keep them for the current run only.
    /// </summary>
    public string? CacheFilePath { get; set; } =
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SptCheckMods",
            "forge-cache.json"
        );

    /// <summary>
    /// How long, in minutes, a Forge answer is kept after it is saved.
    /// </summary>
    public int CacheLifetimeMinutes { get; set; } = 120;
}
