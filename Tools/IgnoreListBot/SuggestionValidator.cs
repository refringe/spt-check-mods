using Version = SemanticVersioning.Version;

namespace IgnoreListBot;

/// <summary>Checks suggested entries against the Forge listing and the entries already published.</summary>
public sealed class SuggestionValidator(IModCatalog catalog)
{
    public async Task<List<EntryResult>> ValidateAsync(
        IEnumerable<SuggestionEntry> entries,
        IReadOnlyCollection<SuggestionEntry> existing,
        CancellationToken cancellationToken = default
    )
    {
        var existingKeys = existing.Select(e => e.Key).ToHashSet();
        var seen = new HashSet<string>();
        var results = new List<EntryResult>();

        foreach (var entry in entries)
        {
            var result = await ValidateOneAsync(entry, existingKeys, cancellationToken);
            if (seen.Add(result.Entry.Key))
            {
                results.Add(result);
            }
        }

        return results;
    }

    private async Task<EntryResult> ValidateOneAsync(
        SuggestionEntry entry,
        HashSet<string> existingKeys,
        CancellationToken cancellationToken
    )
    {
        var mod = await ResolveModAsync(entry, cancellationToken);
        if (mod is null)
        {
            var reason =
                entry.ApiModId > 0
                    ? $"Mod {entry.ApiModId} does not exist on the Forge."
                    : "No Forge mod ID was given and the GUID did not match a Forge mod.";
            return new EntryResult(entry, Verdict.Invalid, reason);
        }

        var resolved = entry with { ApiModId = mod.Id, Name = mod.Name, Guid = mod.Guid ?? entry.Guid };

        if (
            !string.IsNullOrWhiteSpace(entry.Guid)
            && !string.IsNullOrWhiteSpace(mod.Guid)
            && !string.Equals(entry.Guid.Trim(), mod.Guid, StringComparison.OrdinalIgnoreCase)
        )
        {
            return new EntryResult(
                resolved,
                Verdict.Invalid,
                "The GUID does not match the Forge listing for this mod."
            );
        }

        if (
            !Version.TryParse(entry.LocalVersion.Trim(), true, out var local)
            || !Version.TryParse(entry.IgnoredLatestVersion.Trim(), true, out var ignored)
        )
        {
            return new EntryResult(resolved, Verdict.Invalid, "A version is not a valid semantic version.");
        }

        var published = mod.Versions.Any(v => Version.TryParse(v, true, out var candidate) && candidate == ignored);
        if (!published)
        {
            return new EntryResult(resolved, Verdict.Invalid, "The ignored version is not published on the Forge.");
        }

        if (local >= ignored)
        {
            return new EntryResult(
                resolved,
                Verdict.Invalid,
                "The installed version is not older than the ignored version."
            );
        }

        if (existingKeys.Contains(resolved.Key))
        {
            return new EntryResult(resolved, Verdict.AlreadyListed, "Already on the ignore list.");
        }

        return new EntryResult(resolved, Verdict.Valid, "Matches the Forge listing.");
    }

    private async Task<CatalogMod?> ResolveModAsync(SuggestionEntry entry, CancellationToken cancellationToken)
    {
        if (entry.ApiModId > 0)
        {
            return await catalog.GetModAsync(entry.ApiModId, cancellationToken);
        }

        return string.IsNullOrWhiteSpace(entry.Guid)
            ? null
            : await catalog.FindByGuidAsync(entry.Guid.Trim(), cancellationToken);
    }
}
