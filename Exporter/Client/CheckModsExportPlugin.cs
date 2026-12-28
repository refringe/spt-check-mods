using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using BepInEx;
using BepInEx.Unity.IL2CPP;

namespace CheckModsExport.Client;

/// <summary>Writes the list of plugins BepInEx loaded to a file Check Mods reads.</summary>
[BepInPlugin("com.refringe.checkmods", "CheckModsExport", "1.4.0")]
public class CheckModsExportPlugin : BasePlugin
{
    private const int Schema = 1;
    private const string ExportFileName = "client-export.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    public override void Load()
    {
        IL2CPPChainloader.Instance.Finished += Export;
    }

    private void Export()
    {
        try
        {
            var plugins = IL2CPPChainloader
                .Instance.Plugins.Values.Where(plugin => plugin.Instance != null)
                .Select(Describe)
                .ToList();

            var export = new
            {
                Schema,
                GeneratedAt = DateTimeOffset.UtcNow,
                Plugins = plugins,
            };

            var exportPath = Path.Combine(
                Path.GetDirectoryName(typeof(CheckModsExportPlugin).Assembly.Location),
                ExportFileName
            );
            File.WriteAllText(exportPath, JsonSerializer.Serialize(export, JsonOptions));
            Log.LogInfo($"Exported {plugins.Count} loaded plugins for Check Mods.");
        }
        catch (Exception ex)
        {
            Log.LogError($"Failed to export the loaded plugins: {ex}");
        }
    }

    private static object Describe(PluginInfo plugin)
    {
        var assembly = plugin.Instance.GetType().Assembly;
        return new
        {
            Guid = plugin.Metadata.GUID,
            plugin.Metadata.Name,
            Version = plugin.Metadata.Version.ToString(),
            FilePath = Path.GetRelativePath(Paths.GameRootPath, plugin.Location),
            AssemblyName = assembly.GetName().Name,
            References = assembly.GetReferencedAssemblies().Select(reference => reference.Name).ToList(),
        };
    }
}
