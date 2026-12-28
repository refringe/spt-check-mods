using System.Reflection;
using System.Text.Json;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Spt.Mod;

namespace CheckModsExport;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.refringe.checkmods";
    public string Name { get; init; } = "CheckModsExport";
    public string Author { get; init; } = "Refringe";
    public List<string>? Contributors { get; init; }
    public SemanticVersioning.Version Version { get; init; } = new("1.4.0");
    public SemanticVersioning.Range SptVersion { get; init; } = new("~5.0.0");
    public bool HasPrepatcher { get; init; }

    public List<string>? Incompatibilities { get; init; }
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
    public string? Url { get; init; } = "https://github.com/refringe/spt-check-mods";
    public string License { get; init; } = "MIT";
}

/// <summary>Writes the list of server mods the SPT server loaded to a file Check Mods reads.</summary>
[Injectable(InjectionType.Singleton, TypePriority = OnLoadOrder.SaveCallbacks - 1)]
public class ServerModExporter(
    ISptLogger<ServerModExporter> logger,
    IReadOnlyList<SptMod> loadedMods,
    ModHelper modHelper
) : IOnLoad
{
    private const int Schema = 1;
    private const string ExportFileName = "server-export.json";
    private const string SptRootFromModFolder = "../../../..";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public async Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var modFolder = modHelper.GetAbsolutePathToModFolder(Assembly.GetExecutingAssembly());
            var sptRoot = Path.GetFullPath(Path.Combine(modFolder, SptRootFromModFolder));

            var export = new
            {
                Schema,
                GeneratedAt = DateTimeOffset.UtcNow,
                ServerMods = loadedMods.Select(mod => Describe(mod, sptRoot)).ToList(),
            };

            var exportPath = Path.Combine(modFolder, ExportFileName);
            await File.WriteAllTextAsync(exportPath, JsonSerializer.Serialize(export, JsonOptions), cancellationToken);
            logger.Success($"[CheckModsExport] Exported {export.ServerMods.Count} loaded server mods for Check Mods.");
        }
        catch (Exception ex)
        {
            logger.Error($"[CheckModsExport] Failed to export the loaded server mods: {ex.Message}");
        }
    }

    private static object Describe(SptMod mod, string sptRoot)
    {
        var metadata = mod.ModMetadata;
        return new
        {
            Guid = metadata.ModGuid,
            metadata.Name,
            metadata.Author,
            Version = metadata.Version.ToString(),
            SptVersion = metadata.SptVersion.ToString(),
            FilePath = Path.GetRelativePath(sptRoot, FindDll(mod)),
        };
    }

    /// <summary>Returns the path of the DLL that declares the mod's metadata.</summary>
    private static string FindDll(SptMod mod)
    {
        var assembly = mod.ModMetadata.GetType().Assembly;
        if (!string.IsNullOrEmpty(assembly.Location))
        {
            return assembly.Location;
        }

        return Path.Combine(mod.Directory, $"{assembly.GetName().Name}.dll");
    }
}
