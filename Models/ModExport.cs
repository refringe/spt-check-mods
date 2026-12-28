namespace CheckMods.Models;

/// <summary>
/// One side of the mod list written by the Check Mods Export mod while SPT is running.
/// </summary>
public sealed class ModExportFile
{
    public const int SupportedSchema = 1;

    public int Schema { get; init; }

    public DateTimeOffset GeneratedAt { get; init; }

    public List<ExportedServerMod> ServerMods { get; init; } = [];

    public List<ExportedPlugin> Plugins { get; init; } = [];
}

/// <summary>
/// A server mod the SPT server reported as loaded.
/// </summary>
public sealed class ExportedServerMod
{
    public string Guid { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Author { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    public string? SptVersion { get; init; }

    /// <summary>
    /// Path of the mod's DLL, relative to the SPT installation.
    /// </summary>
    public string FilePath { get; init; } = string.Empty;
}

/// <summary>
/// A client plugin BepInEx reported as loaded.
/// </summary>
public sealed class ExportedPlugin
{
    public string Guid { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public string Version { get; init; } = string.Empty;

    /// <summary>
    /// Path of the plugin's DLL, relative to the SPT installation.
    /// </summary>
    public string FilePath { get; init; } = string.Empty;

    public string? AssemblyName { get; init; }

    public List<string> References { get; init; } = [];
}

/// <summary>
/// The exports found in an SPT installation; a side that has no usable export is null.
/// </summary>
/// <param name="Server">The server mods export.</param>
/// <param name="Client">The client plugins export.</param>
public sealed record ModExportSnapshot(ModExportFile? Server, ModExportFile? Client)
{
    /// <summary>
    /// The time of the oldest export in the snapshot.
    /// </summary>
    public DateTimeOffset OldestGeneratedAt
    {
        get { return new[] { Server?.GeneratedAt, Client?.GeneratedAt }.OfType<DateTimeOffset>().Min(); }
    }
}
