using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using CheckMods.Configuration;
using CheckMods.Models;
using CheckMods.Services.Interfaces;
using CheckMods.Utils;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OneOf;

namespace CheckMods.Services;

/// <summary>
/// Service for interacting with the Forge API with rate limiting. Handles mod searching, version validation, and data
/// retrieval.
/// </summary>
public sealed partial class ForgeApiService(
    HttpClient httpClient,
    IRateLimitService rateLimitService,
    IMemoryCache cache,
    IForgeResponseCache responseCache,
    IOptions<ForgeApiOptions> options,
    ILogger<ForgeApiService> logger
) : IForgeApiService
{
    private readonly ForgeApiOptions _options = options.Value;

    /// <summary>
    /// Maximum number of mods sent in a single batch updates request.
    /// </summary>
    private const int MaxModsPerUpdateRequest = 50;

    /// <summary>
    /// Maximum number of GUIDs sent in a single GUID lookup request.
    /// </summary>
    private const int MaxGuidsPerLookupRequest = 50;

    /// <summary>
    /// Maximum number of mods sent in a single dependencies request.
    /// </summary>
    private const int MaxModsPerDependenciesRequest = 50;

    private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Cache lifetime for API responses.
    /// </summary>
    private static readonly MemoryCacheEntryOptions _cacheEntryOptions = new()
    {
        AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10),
    };

    /// <summary>
    /// A cached HTTP response: the status code and body text from a completed request.
    /// </summary>
    private sealed record CachedResponse(HttpStatusCode StatusCode, string Body)
    {
        public bool IsSuccessStatusCode
        {
            get { return (int)StatusCode is >= 200 and < 300; }
        }
    }

    /// <summary>
    /// A cached GUID lookup: the mod published under the GUID, or null when the Forge has none.
    /// </summary>
    private sealed record CachedGuidLookup(ModSearchResult? Mod);

    /// <summary>
    /// A cached update check for one mod version: the category the Forge placed it in, or none.
    /// </summary>
    private sealed record CachedModUpdate(
        SafeToUpdateMod? SafeToUpdate,
        BlockedUpdateMod? Blocked,
        UpToDateMod? UpToDate,
        IncompatibleMod? Incompatible
    );

    /// <summary>
    /// Cached dependencies of one mod version, or null when the Forge did not resolve the version.
    /// </summary>
    private sealed record CachedDependencies(List<ModDependency>? Dependencies);

    private static string GuidCacheKey(string modGuid)
    {
        return $"guid:{modGuid}";
    }

    private static string UpdateCacheKey(int modId, string version, SemanticVersioning.Version sptVersion)
    {
        return $"update:{sptVersion}:{modId}:{version}";
    }

    private static string DependenciesCacheKey(string identifier, string version, SemanticVersioning.Version sptVersion)
    {
        return $"dependencies:{sptVersion}:{identifier}:{version}";
    }

    /// <summary>
    /// Issues a rate-limited GET request and returns its status code and body. Successful (2xx) and NotFound (404)
    /// responses are cached by URL; server errors are not cached.
    /// </summary>
    /// <param name="url">The request URL, which doubles as the cache key.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <param name="keepBetweenRuns">Whether a successful response is also kept for later runs.</param>
    private async Task<CachedResponse> GetJsonAsync(
        string url,
        CancellationToken cancellationToken,
        bool keepBetweenRuns = false
    )
    {
        if (cache.TryGetValue(url, out CachedResponse? cached) && cached is not null)
        {
            logger.LogDebug("Cache hit: GET {Url}", url);
            return cached;
        }

        if (keepBetweenRuns && responseCache.TryGet($"url:{url}", out CachedResponse? saved) && saved is not null)
        {
            logger.LogDebug("Saved answer used: GET {Url}", url);
            return saved;
        }

        logger.LogDebug("API Request: GET {Url}", url);
        var response = await rateLimitService.ExecuteWithRetryAsync(
            () => httpClient.GetAsync(url, cancellationToken),
            cancellationToken
        );

        var statusCode = response.StatusCode;
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        response.Dispose();

        var result = new CachedResponse(statusCode, body);
        if (result.IsSuccessStatusCode || statusCode == HttpStatusCode.NotFound)
        {
            cache.Set(url, result, _cacheEntryOptions);
        }

        if (keepBetweenRuns && result.IsSuccessStatusCode)
        {
            responseCache.Set($"url:{url}", result);
        }

        return result;
    }

    /// <summary>
    /// A regular expression to convert camelCase strings to space-separated words.
    /// </summary>
    [GeneratedRegex(@"(?<!^)(?<![\p{Lu}])(?=[\p{Lu}])|(?<=[\p{Ll}])(?=[\p{Lu}])")]
    private static partial Regex ConvertCamelCaseRegex();

    /// <summary>
    /// Converts camelCase strings to space-separated words. Handles special cases like
    /// all-uppercase strings (MOAR, SPT, API).
    /// </summary>
    /// <param name="input">The camelCase string to convert.</param>
    private static string ConvertCamelCaseToSpaces(string input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return input;
        }

        // Handle special cases where the entire string is uppercase (like "MOAR")
        if (input.All(c => !char.IsLetter(c) || char.IsUpper(c)))
        {
            return input;
        }

        return ConvertCamelCaseRegex().Replace(input, " ").Trim();
    }

    /// <summary>
    /// Validates that an SPT version exists in the Forge API.
    /// </summary>
    /// <param name="sptVersion">The SPT version to validate.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>
    /// One of:
    /// - bool (true): The SPT version is valid
    /// - InvalidSptVersion: The SPT version does not exist
    /// - ApiError: An error occurred during validation
    /// </returns>
    public async Task<OneOf<bool, InvalidSptVersion, ApiError>> ValidateSptVersionAsync(
        string sptVersion,
        CancellationToken cancellationToken = default
    )
    {
        logger.LogDebug("Validating SPT version: {SptVersion}", sptVersion);

        try
        {
            var escapedVersion = Uri.EscapeDataString(sptVersion);
            var url = $"{_options.BaseUrl}spt/versions?filter[spt_version]={escapedVersion}";

            var response = await GetJsonAsync(url, cancellationToken, keepBetweenRuns: true);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogError("SPT version validation failed: {StatusCode}", response.StatusCode);
                return new ApiError($"API returned status {response.StatusCode}", (int)response.StatusCode);
            }

            var apiResponse = JsonSerializer.Deserialize<SptVersionApiResponse>(response.Body, _jsonOptions);

            var isValid =
                apiResponse is { Success: true, Data: not null } && apiResponse.Data.Any(v => v.Version == sptVersion);

            if (!isValid)
            {
                logger.LogWarning("SPT version {SptVersion} not found in Forge API", sptVersion);
                return new InvalidSptVersion();
            }

            logger.LogDebug("SPT version {SptVersion} validated successfully", sptVersion);
            return true;
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "Network error during SPT version validation");
            return new ApiError("Network error occurred", Exception: ex);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Failed to parse SPT version validation response");
            return new ApiError("Failed to parse API response", Exception: ex);
        }
    }

    /// <summary>
    /// Retrieves all available SPT versions from the Forge API.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>List of all available SPT versions or an error.</returns>
    public async Task<OneOf<List<SptVersionResult>, ApiError>> GetAllSptVersionsAsync(
        CancellationToken cancellationToken = default
    )
    {
        logger.LogDebug("Fetching all SPT versions from Forge API");

        try
        {
            var url = $"{_options.BaseUrl}spt/versions?sort=-version&per_page=15";

            var response = await GetJsonAsync(url, cancellationToken, keepBetweenRuns: true);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogError("Failed to fetch SPT versions: {StatusCode}", response.StatusCode);
                return new ApiError($"API returned status {response.StatusCode}", (int)response.StatusCode);
            }

            var apiResponse = JsonSerializer.Deserialize<SptVersionApiResponse>(response.Body, _jsonOptions);

            return apiResponse is { Success: true, Data: not null } ? apiResponse.Data : [];
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "Network error during SPT versions fetch");
            return new ApiError("Network error occurred", Exception: ex);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Failed to parse SPT versions response");
            return new ApiError("Failed to parse API response", Exception: ex);
        }
    }

    /// <summary>
    /// Searches for server mods using the Forge API search results.
    /// </summary>
    /// <param name="modName">The name of the mod to search for.</param>
    /// <param name="sptVersion">The SPT version to filter by.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>List of matching mod search results or an error.</returns>
    public async Task<OneOf<List<ModSearchResult>, ApiError>> SearchModsAsync(
        string modName,
        SemanticVersioning.Version sptVersion,
        CancellationToken cancellationToken = default
    )
    {
        logger.LogDebug("Searching for server mod: {ModName}", modName);

        var searchQuery = ConvertCamelCaseToSpaces(modName);
        return await SearchModsInternalAsync(searchQuery, sptVersion, cancellationToken);
    }

    /// <summary>
    /// Searches for client mods using the Forge API.
    /// </summary>
    /// <param name="modName">The name of the client mod to search for.</param>
    /// <param name="sptVersion">The SPT version to filter by.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>List of matching client mod search results or an error.</returns>
    public async Task<OneOf<List<ModSearchResult>, ApiError>> SearchClientModsAsync(
        string modName,
        SemanticVersioning.Version sptVersion,
        CancellationToken cancellationToken = default
    )
    {
        logger.LogDebug("Searching for client mod: {ModName}", modName);

        var searchQuery = ConvertCamelCaseToSpaces(modName);
        return await SearchModsInternalAsync(searchQuery, sptVersion, cancellationToken);
    }

    /// <summary>
    /// Retrieves a specific mod by its ID from the Forge API.
    /// </summary>
    /// <param name="modId">The ID of the mod to retrieve.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The mod search result or an error type.</returns>
    public async Task<OneOf<ModSearchResult, NotFound, InvalidInput, ApiError>> GetModByIdAsync(
        int modId,
        CancellationToken cancellationToken = default
    )
    {
        logger.LogDebug("Getting mod by ID: {ModId}", modId);

        if (modId <= 0)
        {
            logger.LogWarning("Invalid mod ID: {ModId}", modId);
            return new InvalidInput("modId", "Mod ID must be greater than 0");
        }

        try
        {
            var url = $"{_options.BaseUrl}mod/{modId}?include=versions,source_code_links";

            var response = await GetJsonAsync(url, cancellationToken, keepBetweenRuns: true);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new NotFound();
            }

            if (!response.IsSuccessStatusCode)
            {
                return new ApiError($"API returned status {response.StatusCode}", (int)response.StatusCode);
            }

            using var jsonDoc = JsonDocument.Parse(response.Body);

            if (
                !jsonDoc.RootElement.TryGetProperty("success", out var successElement)
                || !successElement.GetBoolean()
                || !jsonDoc.RootElement.TryGetProperty("data", out var dataElement)
            )
            {
                return new NotFound();
            }

            var result = JsonSerializer.Deserialize<ModSearchResult>(dataElement.GetRawText(), _jsonOptions);
            if (result is null)
            {
                return new NotFound();
            }

            return result;
        }
        catch (HttpRequestException ex)
        {
            return new ApiError("Network error occurred", Exception: ex);
        }
        catch (JsonException ex)
        {
            return new ApiError("Failed to parse API response", Exception: ex);
        }
    }

    /// <summary>
    /// Retrieves a mod by its GUID from the Forge API.
    /// </summary>
    /// <param name="modGuid">The GUID of the mod (e.g., "com.author.modname").</param>
    /// <param name="sptVersion">The SPT version to filter by.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>The mod search result or an error type.</returns>
    public async Task<OneOf<ModSearchResult, NotFound, NoCompatibleVersion, ApiError>> GetModByGuidAsync(
        string modGuid,
        SemanticVersioning.Version sptVersion,
        CancellationToken cancellationToken = default
    )
    {
        logger.LogDebug("Getting mod by GUID: {ModGuid}", modGuid);

        if (string.IsNullOrWhiteSpace(modGuid))
        {
            logger.LogDebug("Empty GUID provided");
            return new NotFound();
        }

        if (responseCache.TryGet(GuidCacheKey(modGuid), out CachedGuidLookup? prefetched) && prefetched is not null)
        {
            logger.LogDebug("Stored GUID lookup used: {ModGuid}", modGuid);
            return prefetched.Mod is null ? new NotFound() : ClassifyGuidMatch(prefetched.Mod, sptVersion);
        }

        try
        {
            // filter[guid] is case-insensitive, so the GUID is sent verbatim.
            var url =
                $"{_options.BaseUrl}mods?filter[guid]={Uri.EscapeDataString(modGuid)}&include=versions,source_code_links";

            var response = await GetJsonAsync(url, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return new ApiError($"API returned status {response.StatusCode}", (int)response.StatusCode);
            }

            var apiResponse = JsonSerializer.Deserialize<ModSearchApiResponse>(response.Body, _jsonOptions);

            if (apiResponse is not { Success: true, Data: not null })
            {
                return new NotFound();
            }

            var match = apiResponse.Data.FirstOrDefault();
            responseCache.Set(GuidCacheKey(modGuid), new CachedGuidLookup(match));

            return match is null ? new NotFound() : ClassifyGuidMatch(match, sptVersion);
        }
        catch (HttpRequestException ex)
        {
            return new ApiError("Network error occurred", Exception: ex);
        }
        catch (JsonException ex)
        {
            return new ApiError("Failed to parse API response", Exception: ex);
        }
    }

    /// <summary>
    /// Returns a GUID-matched mod, or marks it as having no version compatible with the SPT version.
    /// </summary>
    private static OneOf<ModSearchResult, NotFound, NoCompatibleVersion, ApiError> ClassifyGuidMatch(
        ModSearchResult result,
        SemanticVersioning.Version sptVersion
    )
    {
        if (result.Versions is not { Count: > 0 })
        {
            return result;
        }

        var hasCompatibleVersion = result.Versions.Any(v => SemVer.SatisfiesRange(v.SptVersionConstraint, sptVersion));

        return hasCompatibleVersion ? result : new NoCompatibleVersion(result);
    }

    /// <summary>
    /// Looks up many GUIDs in as few API calls as possible and stores each result for later single GUID lookups.
    /// </summary>
    /// <param name="modGuids">The GUIDs to look up.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    public async Task PrefetchModsByGuidAsync(
        IEnumerable<string> modGuids,
        CancellationToken cancellationToken = default
    )
    {
        var pendingGuids = modGuids
            .Where(guid => !string.IsNullOrWhiteSpace(guid) && !guid.Contains(','))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(guid => !responseCache.TryGet<CachedGuidLookup>(GuidCacheKey(guid), out _))
            .ToList();

        if (pendingGuids.Count == 0)
        {
            return;
        }

        logger.LogDebug("Prefetching {GuidCount} mod GUIDs", pendingGuids.Count);

        await Task.WhenAll(
            pendingGuids
                .Chunk(MaxGuidsPerLookupRequest)
                .Select(chunk => PrefetchGuidChunkAsync(chunk, cancellationToken))
        );
    }

    /// <summary>
    /// Looks up a single chunk of GUIDs and caches a result for each, leaving the cache untouched on failure.
    /// </summary>
    private async Task PrefetchGuidChunkAsync(IReadOnlyList<string> chunk, CancellationToken cancellationToken)
    {
        try
        {
            var guidsParam = string.Join(",", chunk.Select(Uri.EscapeDataString));
            var url =
                $"{_options.BaseUrl}mods?filter[guid]={guidsParam}&include=versions,source_code_links&per_page={MaxGuidsPerLookupRequest}";

            var response = await GetJsonAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogDebug("GUID prefetch failed: {StatusCode}", response.StatusCode);
                return;
            }

            var apiResponse = JsonSerializer.Deserialize<ModSearchApiResponse>(response.Body, _jsonOptions);
            if (apiResponse is not { Success: true, Data: not null })
            {
                return;
            }

            var modsByGuid = apiResponse
                .Data.Where(mod => !string.IsNullOrWhiteSpace(mod.Guid))
                .GroupBy(mod => mod.Guid!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);

            foreach (var guid in chunk)
            {
                responseCache.Set(GuidCacheKey(guid), new CachedGuidLookup(modsByGuid.GetValueOrDefault(guid)));
            }
        }
        catch (HttpRequestException ex)
        {
            logger.LogDebug(ex, "Network error during GUID prefetch");
        }
        catch (JsonException ex)
        {
            logger.LogDebug(ex, "Failed to parse GUID prefetch response");
        }
    }

    /// <summary>
    /// Internal method for searching mods with shared logic between server and client mod searches.
    /// </summary>
    /// <param name="searchQuery">The processed search query.</param>
    /// <param name="sptVersion">The SPT version to filter by.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>List of matching mod search results or an error.</returns>
    private async Task<OneOf<List<ModSearchResult>, ApiError>> SearchModsInternalAsync(
        string searchQuery,
        SemanticVersioning.Version sptVersion,
        CancellationToken cancellationToken = default
    )
    {
        try
        {
            var url =
                $"{_options.BaseUrl}mods?query={Uri.EscapeDataString(searchQuery)}&filter[spt_version]={sptVersion}&include=versions,source_code_links&per_page=50";

            var response = await GetJsonAsync(url, cancellationToken, keepBetweenRuns: true);

            if (!response.IsSuccessStatusCode)
            {
                return new ApiError($"API returned status {response.StatusCode}", (int)response.StatusCode);
            }

            var apiResponse = JsonSerializer.Deserialize<ModSearchApiResponse>(response.Body, _jsonOptions);

            return apiResponse is { Success: true, Data: not null } ? apiResponse.Data : [];
        }
        catch (HttpRequestException ex)
        {
            return new ApiError("Network error occurred", Exception: ex);
        }
        catch (JsonException ex)
        {
            return new ApiError("Failed to parse API response", Exception: ex);
        }
    }

    /// <summary>
    /// Retrieves batch update information for multiple mods in a single API call.
    /// </summary>
    /// <param name="modUpdates">Collection of mod ID and current version pairs to check.</param>
    /// <param name="sptVersion">The SPT version to check compatibility against.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>Categorized update information for the requested mods or an error.</returns>
    public async Task<OneOf<ModUpdatesData, NotFound, ApiError>> GetModUpdatesAsync(
        IEnumerable<(int ModId, string CurrentVersion)> modUpdates,
        SemanticVersioning.Version sptVersion,
        CancellationToken cancellationToken = default
    )
    {
        var modList = modUpdates.Distinct().ToList();
        if (modList.Count == 0)
        {
            return new NotFound();
        }

        var safeToUpdate = new List<SafeToUpdateMod>();
        var blocked = new List<BlockedUpdateMod>();
        var upToDate = new List<UpToDateMod>();
        var incompatible = new List<IncompatibleMod>();
        var anyData = false;

        void Collect(CachedModUpdate update)
        {
            if (update.SafeToUpdate is not null)
            {
                safeToUpdate.Add(update.SafeToUpdate);
            }

            if (update.Blocked is not null)
            {
                blocked.Add(update.Blocked);
            }

            if (update.UpToDate is not null)
            {
                upToDate.Add(update.UpToDate);
            }

            if (update.Incompatible is not null)
            {
                incompatible.Add(update.Incompatible);
            }
        }

        // Mods with a stored answer are left out of the request.
        var pendingMods = new List<(int ModId, string CurrentVersion)>();
        foreach (var mod in modList)
        {
            var key = UpdateCacheKey(mod.ModId, mod.CurrentVersion, sptVersion);
            if (responseCache.TryGet(key, out CachedModUpdate? stored) && stored is not null)
            {
                Collect(stored);
                anyData = true;
            }
            else
            {
                pendingMods.Add(mod);
            }
        }

        var chunks = pendingMods.Chunk(MaxModsPerUpdateRequest).ToList();
        var chunkResults = await Task.WhenAll(
            chunks.Select(chunk => GetModUpdatesChunkAsync(chunk, sptVersion, cancellationToken))
        );

        foreach (var (chunk, chunkResult) in chunks.Zip(chunkResults))
        {
            // A single chunk error fails the whole call.
            if (chunkResult.TryPickT2(out var error, out _))
            {
                logger.LogDebug(
                    "A mod-updates chunk failed ({Error}); failing the batch update request",
                    error.Message
                );
                return error;
            }

            if (!chunkResult.TryPickT0(out var data, out _))
            {
                continue;
            }

            anyData = true;
            foreach (var mod in chunk)
            {
                var update = new CachedModUpdate(
                    data.SafeToUpdate?.FirstOrDefault(u => u.ModId == mod.ModId),
                    data.Blocked?.FirstOrDefault(u => u.ModId == mod.ModId),
                    data.UpToDate?.FirstOrDefault(u => u.ModId == mod.ModId),
                    data.Incompatible?.FirstOrDefault(u => u.ModId == mod.ModId)
                );
                responseCache.Set(UpdateCacheKey(mod.ModId, mod.CurrentVersion, sptVersion), update);
                Collect(update);
            }
        }

        if (!anyData)
        {
            // Every chunk succeeded but none carried data: report a clean miss.
            return new NotFound();
        }

        return new ModUpdatesData(safeToUpdate, blocked, upToDate, incompatible);
    }

    /// <summary>
    /// Retrieves batch update information for a single chunk of mods.
    /// </summary>
    private async Task<OneOf<ModUpdatesData, NotFound, ApiError>> GetModUpdatesChunkAsync(
        IReadOnlyList<(int ModId, string CurrentVersion)> chunk,
        SemanticVersioning.Version sptVersion,
        CancellationToken cancellationToken
    )
    {
        try
        {
            // Build mods query parameter as comma-separated "id:version" pairs
            var modsParam = string.Join(",", chunk.Select(m => $"{m.ModId}:{Uri.EscapeDataString(m.CurrentVersion)}"));

            var url = $"{_options.BaseUrl}mods/updates?mods={modsParam}&spt_version={sptVersion}";

            var response = await GetJsonAsync(url, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return new ApiError($"API returned status {response.StatusCode}", (int)response.StatusCode);
            }

            var apiResponse = JsonSerializer.Deserialize<ModUpdatesApiResponse>(response.Body, _jsonOptions);

            if (apiResponse?.Success != true || apiResponse.Data is null)
            {
                return new NotFound();
            }

            return apiResponse.Data;
        }
        catch (HttpRequestException ex)
        {
            return new ApiError("Network error occurred", Exception: ex);
        }
        catch (JsonException ex)
        {
            return new ApiError("Failed to parse API response", Exception: ex);
        }
    }

    /// <summary>
    /// Retrieves dependency information for multiple mods, batching them into as few API calls as possible.
    /// </summary>
    /// <param name="modVersions">Collection of identifier (mod ID or GUID) and version pairs.</param>
    /// <param name="sptVersion">The SPT version to resolve dependency versions against.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>Dependencies keyed by "identifier:version", omitting pairs the Forge did not resolve, or an error.</returns>
    public async Task<OneOf<IReadOnlyDictionary<string, List<ModDependency>>, ApiError>> GetModDependenciesAsync(
        IEnumerable<(string Identifier, string Version)> modVersions,
        SemanticVersioning.Version sptVersion,
        CancellationToken cancellationToken = default
    )
    {
        var dependenciesByPair = new Dictionary<string, List<ModDependency>>(StringComparer.OrdinalIgnoreCase);

        // Pairs with a stored answer are left out of the request.
        var pendingPairs = new List<(string Identifier, string Version)>();
        foreach (var pair in modVersions.Distinct())
        {
            var key = DependenciesCacheKey(pair.Identifier, pair.Version, sptVersion);
            if (!responseCache.TryGet(key, out CachedDependencies? stored) || stored is null)
            {
                pendingPairs.Add(pair);
            }
            else if (stored.Dependencies is not null)
            {
                dependenciesByPair[$"{pair.Identifier}:{pair.Version}"] = stored.Dependencies;
            }
        }

        var chunks = pendingPairs.Chunk(MaxModsPerDependenciesRequest).ToList();
        var chunkResults = await Task.WhenAll(
            chunks.Select(chunk => GetModDependenciesChunkAsync(chunk, sptVersion, cancellationToken))
        );

        foreach (var (chunk, chunkResult) in chunks.Zip(chunkResults))
        {
            // A single chunk error fails the whole call.
            if (chunkResult.TryPickT1(out var error, out var chunkData))
            {
                logger.LogDebug(
                    "A mod-dependencies chunk failed ({Error}); failing the batch dependencies request",
                    error.Message
                );
                return error;
            }

            var resolved = new Dictionary<string, List<ModDependency>>(chunkData, StringComparer.OrdinalIgnoreCase);
            foreach (var (identifier, version) in chunk)
            {
                var dependencies = resolved.GetValueOrDefault($"{identifier}:{version}");
                responseCache.Set(
                    DependenciesCacheKey(identifier, version, sptVersion),
                    new CachedDependencies(dependencies)
                );

                if (dependencies is not null)
                {
                    dependenciesByPair[$"{identifier}:{version}"] = dependencies;
                }
            }
        }

        return dependenciesByPair;
    }

    /// <summary>
    /// Retrieves dependency information for a single chunk of mods.
    /// </summary>
    private async Task<OneOf<Dictionary<string, List<ModDependency>>, ApiError>> GetModDependenciesChunkAsync(
        IReadOnlyList<(string Identifier, string Version)> chunk,
        SemanticVersioning.Version sptVersion,
        CancellationToken cancellationToken
    )
    {
        try
        {
            // Build mods query parameter as comma-separated "identifier:version" pairs
            var modsParam = string.Join(
                ",",
                chunk.Select(m => $"{Uri.EscapeDataString(m.Identifier)}:{Uri.EscapeDataString(m.Version)}")
            );

            var url = $"{_options.BaseUrl}mods/dependencies?mods={modsParam}&spt_version={sptVersion}";

            var response = await GetJsonAsync(url, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return new ApiError($"API returned status {response.StatusCode}", (int)response.StatusCode);
            }

            var apiResponse = JsonSerializer.Deserialize<ModDependenciesApiResponse>(response.Body, _jsonOptions);

            if (apiResponse?.Success != true || apiResponse.Data is null)
            {
                return new Dictionary<string, List<ModDependency>>();
            }

            return apiResponse.Data;
        }
        catch (HttpRequestException ex)
        {
            return new ApiError("Network error occurred", Exception: ex);
        }
        catch (JsonException ex)
        {
            return new ApiError("Failed to parse API response", Exception: ex);
        }
    }
}
