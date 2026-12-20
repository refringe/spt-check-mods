using System.Text.Json;
using System.Text.RegularExpressions;

namespace IgnoreListBot;

/// <summary>Reads ignore list entries from the fenced JSON blocks of an issue body.</summary>
public static partial class IssueParser
{
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    [GeneratedRegex(@"```[a-zA-Z0-9]*\s*\n(?<json>.*?)```", RegexOptions.Singleline)]
    private static partial Regex FencedBlock();

    public static IReadOnlyList<SuggestionEntry> Parse(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return [];
        }

        var entries = new List<SuggestionEntry>();
        foreach (Match match in FencedBlock().Matches(body))
        {
            entries.AddRange(ParseBlock(match.Groups["json"].Value));
        }

        return entries.Where(IsWellFormed).DistinctBy(e => e.Key).ToList();
    }

    public static bool IsWellFormed(SuggestionEntry entry)
    {
        return entry.ApiModId > 0
            && !string.IsNullOrWhiteSpace(entry.LocalVersion)
            && !string.IsNullOrWhiteSpace(entry.IgnoredLatestVersion);
    }

    // Accepts an array of entries, a single entry, or a whole ignored-updates.json document.
    private static IEnumerable<SuggestionEntry> ParseBlock(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(
                json,
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }
            );
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("ignored", out var ignored))
            {
                root = ignored;
            }

            return root.ValueKind switch
            {
                JsonValueKind.Array => root.Deserialize<List<SuggestionEntry?>>(_jsonOptions)
                    ?.OfType<SuggestionEntry>()
                    .ToList()
                    ?? [],
                JsonValueKind.Object => root.Deserialize<SuggestionEntry>(_jsonOptions) is { } single ? [single] : [],
                _ => [],
            };
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
