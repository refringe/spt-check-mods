using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IgnoreListBot;

/// <summary>Builds the bot's review comment and reads the validated entries back out of it.</summary>
public static partial class ReviewComment
{
    public const string Marker = "<!-- ignore-list-bot -->";

    private const int MaxNoteLength = 400;

    [GeneratedRegex(@"<!-- ignore-list-bot:payload (?<payload>[A-Za-z0-9+/=]+) -->")]
    private static partial Regex PayloadPattern();

    [GeneratedRegex(@"[^\p{L}\p{N} .,:;'()\-_+]")]
    private static partial Regex UnsafeCharacters();

    public static TriageOutcome Decide(bool isSuggestion, IReadOnlyCollection<EntryResult> results)
    {
        if (!isSuggestion)
        {
            return TriageOutcome.NotASuggestion;
        }

        if (results.Count == 0)
        {
            return TriageOutcome.NeedsInfo;
        }

        if (results.Any(r => r.Verdict == Verdict.Valid))
        {
            return TriageOutcome.Valid;
        }

        return results.All(r => r.Verdict == Verdict.AlreadyListed) ? TriageOutcome.Duplicate : TriageOutcome.Invalid;
    }

    public static string Build(
        TriageOutcome outcome,
        IReadOnlyCollection<EntryResult> results,
        string? reviewerNote,
        string modBaseUrl
    )
    {
        var builder = new StringBuilder();
        builder.AppendLine(Marker);
        builder.AppendLine("### Ignore list review");
        builder.AppendLine();

        if (results.Count > 0)
        {
            builder.AppendLine("| Mod | Installed | Ignored | Result |");
            builder.AppendLine("|---|---|---|---|");
            foreach (var result in results)
            {
                builder.AppendLine(Row(result, modBaseUrl));
            }

            builder.AppendLine();
        }

        builder.AppendLine(NextStep(outcome));

        var note = Sanitize(reviewerNote, MaxNoteLength);
        if (note.Length > 0)
        {
            builder.AppendLine();
            builder.AppendLine($"> AI note: {note}");
        }

        var valid = results.Where(r => r.Verdict == Verdict.Valid).Select(r => r.Entry).ToList();
        if (valid.Count > 0)
        {
            var payload = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(valid));
            builder.AppendLine();
            builder.AppendLine($"<!-- ignore-list-bot:payload {payload} -->");
        }

        return builder.ToString();
    }

    public static IReadOnlyList<SuggestionEntry> ReadPayload(string commentBody)
    {
        var match = PayloadPattern().Match(commentBody);
        if (!match.Success)
        {
            return [];
        }

        try
        {
            var json = Convert.FromBase64String(match.Groups["payload"].Value);
            return JsonSerializer.Deserialize<List<SuggestionEntry>>(json)?.Where(IssueParser.IsWellFormed).ToList()
                ?? [];
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return [];
        }
    }

    /// <summary>Reduces untrusted text to plain characters that cannot form markdown, HTML or mentions.</summary>
    public static string Sanitize(string? text, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "";
        }

        var plain = UnsafeCharacters().Replace(text, " ").Replace("www.", "www ", StringComparison.OrdinalIgnoreCase);
        plain = string.Join(' ', plain.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return plain.Length > maxLength ? plain[..maxLength] + "..." : plain;
    }

    private static string Row(EntryResult result, string modBaseUrl)
    {
        var entry = result.Entry;
        var name = Sanitize(entry.Name ?? entry.Guid ?? "Unknown mod", 80);
        var mod = entry.ApiModId > 0 ? $"[{name}]({modBaseUrl}{entry.ApiModId}/mod)" : name;
        var verdict = result.Verdict switch
        {
            Verdict.Valid => "Valid",
            Verdict.AlreadyListed => "Already listed",
            _ => $"Invalid: {result.Detail}",
        };
        return $"| {mod} | {Sanitize(entry.LocalVersion, 40)} | {Sanitize(entry.IgnoredLatestVersion, 40)} | {verdict} |";
    }

    private static string NextStep(TriageOutcome outcome)
    {
        return outcome switch
        {
            TriageOutcome.Valid =>
                "The valid entries match the Forge listing. A maintainer will review them, and adding the "
                    + "`ignore-approved` label publishes them to the community ignore list.",
            TriageOutcome.Duplicate => "Every entry is already on the community ignore list, so this issue is closed.",
            TriageOutcome.Invalid =>
                "None of the entries could be confirmed against the Forge listing. Edit the issue to correct them and "
                    + "this review runs again.",
            _ => "This looks like an ignore suggestion, but the mod and versions could not be read from it. Use the "
                + "report option inside Check Mods, which fills in the details, or edit this issue to add the "
                + "Forge mod ID, the installed version and the version being offered.",
        };
    }
}
