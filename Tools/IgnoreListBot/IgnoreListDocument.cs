using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace IgnoreListBot;

/// <summary>Reads, merges and writes the published ignore list JSON.</summary>
public static class IgnoreListDocument
{
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static List<SuggestionEntry> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        var file = JsonSerializer.Deserialize<IgnoreListFile>(json, _jsonOptions);
        return file?.Ignored?.Where(IssueParser.IsWellFormed).ToList() ?? [];
    }

    public static string Serialize(IEnumerable<SuggestionEntry> entries)
    {
        var sorted = entries
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.ApiModId)
            .ThenBy(e => e.LocalVersion, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.IgnoredLatestVersion, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return JsonSerializer
                .Serialize(new IgnoreListFile(SchemaVersion, sorted), _jsonOptions)
                .ReplaceLineEndings("\n") + "\n";
    }

    /// <summary>Returns the existing entries plus every addition whose key is not already present.</summary>
    public static List<SuggestionEntry> Merge(
        IEnumerable<SuggestionEntry> existing,
        IEnumerable<SuggestionEntry> additions,
        out int added
    )
    {
        var merged = existing.ToList();
        var keys = merged.Select(e => e.Key).ToHashSet();
        added = 0;
        foreach (var entry in additions)
        {
            if (keys.Add(entry.Key))
            {
                merged.Add(entry);
                added++;
            }
        }

        return merged;
    }
}
