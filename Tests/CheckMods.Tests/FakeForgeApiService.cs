using CheckMods.Models;
using CheckMods.Services.Interfaces;
using OneOf;

namespace CheckMods.Tests;

/// <summary>
/// In-memory <see cref="IForgeApiService"/> test double. Only the handlers a given test needs are configured; the
/// rest return benign "not found"/empty results, and the unused endpoints throw.
/// </summary>
internal sealed class FakeForgeApiService : IForgeApiService
{
    /// <summary>Handler for GUID lookups. Defaults to NotFound. May throw to simulate an unexpected failure.</summary>
    public Func<string, OneOf<ModSearchResult, NotFound, NoCompatibleVersion, ApiError>>? OnGetModByGuid { get; set; }

    /// <summary>Handler for name searches (server and client). Defaults to an empty result list.</summary>
    public Func<string, OneOf<List<ModSearchResult>, ApiError>>? OnSearch { get; set; }

    /// <summary>Handler for the batch updates endpoint. Required by tests that call it.</summary>
    public Func<OneOf<ModUpdatesData, NotFound, ApiError>>? OnGetModUpdates { get; set; }

    /// <summary>Handler for by-ID lookups. Required by tests that call it.</summary>
    public Func<int, OneOf<ModSearchResult, NotFound, InvalidInput, ApiError>>? OnGetModById { get; set; }

    /// <summary>Handler for the dependencies endpoint, called once per requested identifier (the mod ID).</summary>
    public Func<string, OneOf<List<ModDependency>, NotFound, ApiError>>? OnGetModDependencies { get; set; }

    /// <summary>
    /// Number of dependency requests made, each of which may carry many mods.
    /// </summary>
    public int DependencyRequestCount { get; private set; }

    /// <summary>
    /// Version-aware handler for the dependencies endpoint, called once per requested (identifier, version) pair.
    /// Takes precedence over <see cref="OnGetModDependencies"/> when set.
    /// </summary>
    public Func<
        (string Identifier, string Version),
        OneOf<List<ModDependency>, NotFound, ApiError>
    >? OnGetModDependenciesVersioned { get; set; }

    /// <summary>
    /// The GUIDs passed to each prefetch call, in call order.
    /// </summary>
    public List<List<string>> PrefetchedGuids { get; } = [];

    public Task PrefetchModsByGuidAsync(IEnumerable<string> modGuids, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PrefetchedGuids.Add(modGuids.ToList());
        return Task.CompletedTask;
    }

    public Task<OneOf<ModSearchResult, NotFound, NoCompatibleVersion, ApiError>> GetModByGuidAsync(
        string modGuid,
        SemanticVersioning.Version sptVersion,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        OneOf<ModSearchResult, NotFound, NoCompatibleVersion, ApiError> result = OnGetModByGuid is not null
            ? OnGetModByGuid(modGuid)
            : new NotFound();
        return Task.FromResult(result);
    }

    public Task<OneOf<List<ModSearchResult>, ApiError>> SearchModsAsync(
        string modName,
        SemanticVersioning.Version sptVersion,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        OneOf<List<ModSearchResult>, ApiError> result = OnSearch is not null
            ? OnSearch(modName)
            : new List<ModSearchResult>();
        return Task.FromResult(result);
    }

    public Task<OneOf<List<ModSearchResult>, ApiError>> SearchClientModsAsync(
        string modName,
        SemanticVersioning.Version sptVersion,
        CancellationToken cancellationToken = default
    )
    {
        return SearchModsAsync(modName, sptVersion, cancellationToken);
    }

    public Task<OneOf<bool, InvalidSptVersion, ApiError>> ValidateSptVersionAsync(
        string sptVersion,
        CancellationToken cancellationToken = default
    )
    {
        throw new NotSupportedException();
    }

    public Task<OneOf<List<SptVersionResult>, ApiError>> GetAllSptVersionsAsync(
        CancellationToken cancellationToken = default
    )
    {
        throw new NotSupportedException();
    }

    public Task<OneOf<ModSearchResult, NotFound, InvalidInput, ApiError>> GetModByIdAsync(
        int modId,
        CancellationToken cancellationToken = default
    )
    {
        if (OnGetModById is null)
        {
            throw new NotSupportedException();
        }

        return Task.FromResult(OnGetModById(modId));
    }

    public Task<OneOf<ModUpdatesData, NotFound, ApiError>> GetModUpdatesAsync(
        IEnumerable<(int ModId, string CurrentVersion)> modUpdates,
        SemanticVersioning.Version sptVersion,
        CancellationToken cancellationToken = default
    )
    {
        if (OnGetModUpdates is null)
        {
            throw new NotSupportedException();
        }

        return Task.FromResult(OnGetModUpdates());
    }

    public Task<OneOf<IReadOnlyDictionary<string, List<ModDependency>>, ApiError>> GetModDependenciesAsync(
        IEnumerable<(string Identifier, string Version)> modVersions,
        SemanticVersioning.Version sptVersion,
        CancellationToken cancellationToken = default
    )
    {
        DependencyRequestCount++;

        var dependenciesByPair = new Dictionary<string, List<ModDependency>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (identifier, version) in modVersions)
        {
            OneOf<List<ModDependency>, NotFound, ApiError> result;
            if (OnGetModDependenciesVersioned is not null)
            {
                result = OnGetModDependenciesVersioned((identifier, version));
            }
            else if (OnGetModDependencies is not null)
            {
                result = OnGetModDependencies(identifier);
            }
            else
            {
                throw new NotSupportedException();
            }

            if (result.TryPickT2(out var error, out _))
            {
                return Task.FromResult<OneOf<IReadOnlyDictionary<string, List<ModDependency>>, ApiError>>(error);
            }

            if (result.TryPickT0(out var dependencies, out _))
            {
                dependenciesByPair[$"{identifier}:{version}"] = dependencies;
            }
        }

        return Task.FromResult<OneOf<IReadOnlyDictionary<string, List<ModDependency>>, ApiError>>(dependenciesByPair);
    }
}
