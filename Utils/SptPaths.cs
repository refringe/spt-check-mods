namespace CheckMods.Utils;

/// <summary>
/// Resolves the server paths of an SPT installation, whose server folder is SPT_Runtime from SPT 4.1 and SPT before.
/// </summary>
public static class SptPaths
{
    public const string CoreDllName = "SPTarkov.Server.Core.dll";

    public const string ExportModGuid = "com.refringe.checkmods";

    private const string ExportServerModFolder = "Refringe-CheckModsExport";
    private const string ExportPluginFolder = "CheckModsExport";

    private static readonly string[] _serverDirectoryNames = ["SPT_Runtime", "SPT"];

    /// <summary>
    /// Finds the server folder that holds the SPT core DLL, or null when the path is not an SPT installation.
    /// </summary>
    /// <param name="sptPath">The root of the SPT installation.</param>
    public static string? FindServerDirectory(string sptPath)
    {
        return _serverDirectoryNames
            .Select(name => Path.Combine(sptPath, name))
            .FirstOrDefault(directory => File.Exists(Path.Combine(directory, CoreDllName)));
    }

    /// <summary>
    /// Gets the server folder of the installation, falling back to the newest folder name when none is found.
    /// </summary>
    /// <param name="sptPath">The root of the SPT installation.</param>
    public static string ServerDirectory(string sptPath)
    {
        return FindServerDirectory(sptPath) ?? Path.Combine(sptPath, _serverDirectoryNames[0]);
    }

    /// <summary>
    /// Gets the folder that server mods are installed into.
    /// </summary>
    /// <param name="sptPath">The root of the SPT installation.</param>
    public static string ServerModsDirectory(string sptPath)
    {
        return Path.Combine(ServerDirectory(sptPath), "user", "mods");
    }

    /// <summary>
    /// Gets the file the Check Mods Export server mod writes its loaded mod list to.
    /// </summary>
    /// <param name="sptPath">The root of the SPT installation.</param>
    public static string ServerExportFile(string sptPath)
    {
        return Path.Combine(ServerModsDirectory(sptPath), ExportServerModFolder, "server-export.json");
    }

    /// <summary>
    /// Gets the file the Check Mods Export client plugin writes its loaded plugin list to.
    /// </summary>
    /// <param name="sptPath">The root of the SPT installation.</param>
    public static string ClientExportFile(string sptPath)
    {
        return Path.Combine(sptPath, "BepInEx", "plugins", ExportPluginFolder, "client-export.json");
    }
}
