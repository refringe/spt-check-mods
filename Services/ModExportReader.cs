using System.Text.Json;
using CheckMods.Models;
using CheckMods.Services.Interfaces;
using CheckMods.Utils;
using Microsoft.Extensions.Logging;

namespace CheckMods.Services;

/// <summary>
/// Reads the mod lists written by the Check Mods Export mod.
/// </summary>
public sealed class ModExportReader(ILogger<ModExportReader> logger) : IModExportReader
{
    private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <inheritdoc />
    public ModExportSnapshot? Read(string sptPath)
    {
        var server = ReadFile(SptPaths.ServerExportFile(sptPath));
        var client = ReadFile(SptPaths.ClientExportFile(sptPath));

        return server is null && client is null ? null : new ModExportSnapshot(server, client);
    }

    private ModExportFile? ReadFile(string path)
    {
        if (!File.Exists(path))
        {
            logger.LogDebug("No mod export at: {Path}", path);
            return null;
        }

        try
        {
            var export = JsonSerializer.Deserialize<ModExportFile>(File.ReadAllText(path), _jsonOptions);
            if (export is null || export.Schema != ModExportFile.SupportedSchema)
            {
                logger.LogWarning("Ignoring mod export with an unsupported schema: {Path}", path);
                return null;
            }

            logger.LogDebug("Read mod export generated at {GeneratedAt}: {Path}", export.GeneratedAt, path);
            return export;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not read mod export: {Path}", path);
            return null;
        }
    }
}
