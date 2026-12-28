using CheckMods.Models;

namespace CheckMods.Services.Interfaces;

/// <summary>
/// Reads the mod lists written by the Check Mods Export mod.
/// </summary>
public interface IModExportReader
{
    /// <summary>
    /// Reads the server and client exports of an SPT installation.
    /// </summary>
    /// <param name="sptPath">Path to the SPT installation directory.</param>
    /// <returns>The exports found, or null when neither side has a usable export.</returns>
    ModExportSnapshot? Read(string sptPath);
}
