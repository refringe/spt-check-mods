using System.Text.Json.Serialization;

namespace IgnoreListBot;

/// <summary>One mod version pair proposed for, or stored in, the community ignore list.</summary>
public sealed record SuggestionEntry(
    [property: JsonPropertyName("apiModId")] int ApiModId,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("guid")] string? Guid,
    [property: JsonPropertyName("localVersion")] string LocalVersion,
    [property: JsonPropertyName("ignoredLatestVersion")] string IgnoredLatestVersion
)
{
    [JsonIgnore]
    public string Key
    {
        get { return $"{ApiModId}|{LocalVersion}|{IgnoredLatestVersion}".ToLowerInvariant(); }
    }
}

/// <summary>The published ignore list document.</summary>
public sealed record IgnoreListFile(
    [property: JsonPropertyName("schemaVersion")] int SchemaVersion,
    [property: JsonPropertyName("ignored")] List<SuggestionEntry> Ignored
);

public enum Verdict
{
    Valid,
    AlreadyListed,
    Invalid,
}

public sealed record EntryResult(SuggestionEntry Entry, Verdict Verdict, string Detail);

/// <summary>A mod as listed on the Forge, with every published version string.</summary>
public sealed record CatalogMod(int Id, string Name, string? Guid, IReadOnlyList<string> Versions);

public interface IModCatalog
{
    Task<CatalogMod?> GetModAsync(int modId, CancellationToken cancellationToken = default);

    Task<CatalogMod?> FindByGuidAsync(string guid, CancellationToken cancellationToken = default);
}

public enum TriageOutcome
{
    NotASuggestion,
    NeedsInfo,
    Valid,
    Duplicate,
    Invalid,
}
