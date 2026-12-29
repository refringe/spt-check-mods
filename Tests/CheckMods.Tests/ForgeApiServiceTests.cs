using System.Net;
using CheckMods.Configuration;
using CheckMods.Services;
using CheckMods.Services.Interfaces;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CheckMods.Tests;

/// <summary>
/// Tests for <see cref="ForgeApiService.GetModUpdatesAsync"/>, which batches the mods/updates request into chunks and
/// merges the results. The request is atomic: successful chunks are merged, but any chunk error fails the whole call.
/// Backed by a stub <see cref="HttpMessageHandler"/> and a pass-through rate limiter.
/// </summary>
public sealed class ForgeApiServiceTests
{
    private static readonly SemanticVersioning.Version SptVersion = new("3.0.0");

    private static ForgeResponseCache InMemoryResponseCache()
    {
        return new ForgeResponseCache(
            null,
            TimeSpan.FromMinutes(120),
            TimeProvider.System,
            NullLogger<ForgeResponseCache>.Instance
        );
    }

    private static ForgeApiService CreateService(
        Func<HttpRequestMessage, HttpResponseMessage> responder,
        ForgeResponseCache? responseCache = null
    )
    {
        var httpClient = new HttpClient(new StubHandler(responder));
        var cache = new MemoryCache(new MemoryCacheOptions());
        var options = Options.Create(new ForgeApiOptions());

        return new ForgeApiService(
            httpClient,
            new PassThroughRateLimitService(),
            cache,
            responseCache ?? InMemoryResponseCache(),
            options,
            NullLogger<ForgeApiService>.Instance
        );
    }

    private static List<(int ModId, string CurrentVersion)> Mods(params int[] ids)
    {
        return ids.Select(id => (id, "1.0.0")).ToList();
    }

    /// <summary>
    /// 51 mods spread over two chunks (50 + 1). Marker IDs 1001 (chunk 1) and 2002 (chunk 2) identify which request a
    /// stub is answering.
    /// </summary>
    private static List<(int ModId, string CurrentVersion)> TwoChunkMods()
    {
        var mods = new List<(int, string)> { (1001, "1.0.0") };
        mods.AddRange(Enumerable.Range(1, 49).Select(i => (i, "1.0.0")));
        mods.Add((2002, "1.0.0"));
        return mods;
    }

    private static bool IsSecondChunk(HttpRequestMessage request)
    {
        return Uri.UnescapeDataString(request.RequestUri!.Query).Contains("2002:");
    }

    private static HttpResponseMessage Ok(string json)
    {
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
    }

    private static HttpResponseMessage ServerError()
    {
        return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{}") };
    }

    private static string UpToDateJson(params int[] modIds)
    {
        var entries = string.Join(",", modIds.Select(id => $"{{\"mod_id\":{id},\"version\":\"1.0.0\"}}"));
        return $"{{\"success\":true,\"data\":{{\"up_to_date\":[{entries}]}}}}";
    }

    [Fact]
    public async Task Returns_not_found_for_empty_input_without_calling_the_api()
    {
        var service = CreateService(_ => throw new InvalidOperationException("no request expected"));

        var result = await service.GetModUpdatesAsync([], SptVersion);

        Assert.True(result.IsT1); // NotFound
    }

    [Fact]
    public async Task Returns_merged_data_for_a_single_chunk()
    {
        var service = CreateService(_ => Ok(UpToDateJson(1, 2, 3)));

        var result = await service.GetModUpdatesAsync(Mods(1, 2, 3), SptVersion);

        Assert.True(result.IsT0);
        Assert.Equal(3, result.AsT0.UpToDate?.Count);
    }

    [Fact]
    public async Task Merges_data_across_multiple_chunks()
    {
        var service = CreateService(req => IsSecondChunk(req) ? Ok(UpToDateJson(2002)) : Ok(UpToDateJson(1001)));

        var result = await service.GetModUpdatesAsync(TwoChunkMods(), SptVersion);

        Assert.True(result.IsT0);
        var upToDate = result.AsT0.UpToDate!;
        Assert.Equal(2, upToDate.Count);
        Assert.Contains(upToDate, m => m.ModId == 1001);
        Assert.Contains(upToDate, m => m.ModId == 2002);
    }

    [Fact]
    public async Task Surfaces_an_error_when_any_chunk_fails()
    {
        var service = CreateService(req => IsSecondChunk(req) ? ServerError() : Ok(UpToDateJson(1001)));

        var result = await service.GetModUpdatesAsync(TwoChunkMods(), SptVersion);

        Assert.True(result.IsT2); // ApiError
    }

    [Fact]
    public async Task Surfaces_an_error_when_every_chunk_fails()
    {
        var service = CreateService(_ => ServerError());

        var result = await service.GetModUpdatesAsync(TwoChunkMods(), SptVersion);

        Assert.True(result.IsT2); // ApiError
    }

    [Fact]
    public async Task Returns_not_found_when_chunks_have_no_data()
    {
        var service = CreateService(_ => Ok("{\"success\":true,\"data\":null}"));

        var result = await service.GetModUpdatesAsync(Mods(1, 2, 3), SptVersion);

        Assert.True(result.IsT1); // NotFound
    }

    [Fact]
    public async Task Dependencies_request_carries_the_spt_version()
    {
        string? query = null;
        var service = CreateService(request =>
        {
            query = Uri.UnescapeDataString(request.RequestUri!.Query);
            return Ok("{\"success\":true,\"data\":{\"5:1.0.0\":[]}}");
        });

        await service.GetModDependenciesAsync([("5", "1.0.0")], SptVersion);

        Assert.Contains("mods=5:1.0.0", query);
        Assert.Contains("spt_version=3.0.0", query);
    }

    [Fact]
    public async Task Dependencies_are_read_from_the_entry_keyed_by_the_queried_pair()
    {
        const string json =
            "{\"success\":true,\"data\":{\"5:1.0.0\":[{\"id\":9,\"guid\":\"com.author.dep\",\"name\":\"Dep\","
            + "\"slug\":\"dep\",\"latest_compatible_version\":{\"id\":42,\"version\":\"2.1.0\"},\"conflict\":false,"
            + "\"dependencies\":[]}]}}";
        var service = CreateService(_ => Ok(json));

        var result = await service.GetModDependenciesAsync([("5", "1.0.0")], SptVersion);

        var dependency = Assert.Single(result.AsT0["5:1.0.0"]);
        Assert.Equal("com.author.dep", dependency.Guid);
        Assert.Equal("2.1.0", dependency.LatestCompatibleVersion?.Version);
    }

    [Fact]
    public async Task Dependencies_of_a_mod_without_any_are_an_empty_list()
    {
        var service = CreateService(_ => Ok("{\"success\":true,\"data\":{\"5:1.0.0\":[]}}"));

        var result = await service.GetModDependenciesAsync([("5", "1.0.0")], SptVersion);

        Assert.Empty(result.AsT0["5:1.0.0"]);
    }

    [Fact]
    public async Task Dependencies_omit_a_queried_pair_the_forge_did_not_resolve()
    {
        var service = CreateService(_ => Ok("{\"success\":true,\"data\":{\"5:1.0.0\":[]}}"));

        var result = await service.GetModDependenciesAsync([("5", "1.0.0"), ("5", "9.9.9")], SptVersion);

        Assert.True(result.AsT0.ContainsKey("5:1.0.0"));
        Assert.False(result.AsT0.ContainsKey("5:9.9.9"));
    }

    [Fact]
    public async Task Dependencies_for_many_mods_are_requested_fifty_at_a_time()
    {
        List<int> modsPerRequest = [];
        var service = CreateService(request =>
        {
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            var pairs = query.Split("mods=")[1].Split('&')[0].Split(',');
            lock (modsPerRequest)
            {
                modsPerRequest.Add(pairs.Length);
            }

            var entries = string.Join(",", pairs.Select(pair => $"\"{pair}\":[]"));
            return Ok($"{{\"success\":true,\"data\":{{{entries}}}}}");
        });

        var mods = Enumerable.Range(1, 120).Select(id => (id.ToString(), "1.0.0"));
        var result = await service.GetModDependenciesAsync(mods, SptVersion);

        Assert.Equal([20, 50, 50], modsPerRequest.Order());
        Assert.Equal(120, result.AsT0.Count);
    }

    [Fact]
    public async Task Dependencies_fail_as_a_whole_when_one_request_fails()
    {
        var service = CreateService(request =>
            Uri.UnescapeDataString(request.RequestUri!.Query).Contains("mods=1:")
                ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound)
                : Ok("{\"success\":true,\"data\":{}}")
        );

        var mods = Enumerable.Range(1, 60).Select(id => (id.ToString(), "1.0.0"));
        var result = await service.GetModDependenciesAsync(mods, SptVersion);

        Assert.True(result.IsT1);
    }

    private static string GuidModJson(int id, string guid, string sptConstraint = "~3.0.0")
    {
        return $"{{\"id\":{id},\"guid\":\"{guid}\",\"name\":\"Mod {id}\",\"slug\":\"mod-{id}\",\"downloads\":0,"
            + $"\"versions\":[{{\"id\":1,\"version\":\"1.0.0\",\"spt_version_constraint\":\"{sptConstraint}\"}}]}}";
    }

    private static string GuidModsJson(params string[] mods)
    {
        return $"{{\"success\":true,\"data\":[{string.Join(",", mods)}]}}";
    }

    [Fact]
    public async Task Prefetched_guids_are_answered_without_further_requests()
    {
        var requests = 0;
        var service = CreateService(_ =>
        {
            Interlocked.Increment(ref requests);
            return Ok(GuidModsJson(GuidModJson(1, "com.a.one"), GuidModJson(2, "com.a.two", "~9.0.0")));
        });

        await service.PrefetchModsByGuidAsync(["com.a.one", "COM.A.TWO", "com.a.missing"]);
        var found = await service.GetModByGuidAsync("COM.A.ONE", SptVersion);
        var incompatible = await service.GetModByGuidAsync("com.a.two", SptVersion);
        var missing = await service.GetModByGuidAsync("com.a.missing", SptVersion);

        Assert.Equal(1, requests);
        Assert.Equal(1, found.AsT0.Id);
        Assert.Equal(2, incompatible.AsT2.Mod.Id);
        Assert.True(missing.IsT1);
    }

    [Fact]
    public async Task Guids_are_prefetched_fifty_at_a_time_in_one_filter()
    {
        List<int> guidsPerRequest = [];
        var service = CreateService(request =>
        {
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            lock (guidsPerRequest)
            {
                guidsPerRequest.Add(query.Split("filter[guid]=")[1].Split('&')[0].Split(',').Length);
            }

            Assert.Contains("per_page=50", query);
            return Ok(GuidModsJson());
        });

        await service.PrefetchModsByGuidAsync(Enumerable.Range(1, 120).Select(i => $"com.a.mod{i}"));

        Assert.Equal([20, 50, 50], guidsPerRequest.Order());
    }

    [Fact]
    public async Task Prefetch_skips_guids_it_already_holds_and_duplicates()
    {
        var requests = 0;
        var service = CreateService(_ =>
        {
            Interlocked.Increment(ref requests);
            return Ok(GuidModsJson(GuidModJson(1, "com.a.one")));
        });

        await service.PrefetchModsByGuidAsync(["com.a.one", "Com.A.One"]);
        await service.PrefetchModsByGuidAsync(["com.a.one"]);

        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task A_failed_prefetch_falls_back_to_a_single_guid_lookup()
    {
        List<string> queries = [];
        var service = CreateService(request =>
        {
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            queries.Add(query);
            return query.Contains(',') && query.Contains("com.a.two")
                ? ServerError()
                : Ok(GuidModsJson(GuidModJson(1, "com.a.one")));
        });

        await service.PrefetchModsByGuidAsync(["com.a.one", "com.a.two"]);
        var found = await service.GetModByGuidAsync("com.a.one", SptVersion);

        Assert.Equal(2, queries.Count);
        Assert.Equal(1, found.AsT0.Id);
    }

    private sealed class SavedRuns : IDisposable
    {
        private readonly string _directory = TempWorkspace.CreateDirectory("checkmods-cache");

        public List<string> Queries { get; } = [];

        public ForgeResponseCache NewRunCache(bool useSaved = true)
        {
            return new ForgeResponseCache(
                Path.Combine(_directory, "forge-cache.json"),
                TimeSpan.FromMinutes(120),
                TimeProvider.System,
                NullLogger<ForgeResponseCache>.Instance
            )
            {
                UseSaved = useSaved,
            };
        }

        public string Record(HttpRequestMessage request)
        {
            var query = Uri.UnescapeDataString(request.RequestUri!.Query);
            lock (Queries)
            {
                Queries.Add(query);
            }

            return query;
        }

        public void Dispose()
        {
            TempWorkspace.SafeDelete(_directory);
        }
    }

    private static string EchoGuids(string query)
    {
        var guids = query.Split("filter[guid]=")[1].Split('&')[0].Split(',');
        return GuidModsJson(guids.Select((guid, index) => GuidModJson(index + 1, guid)).ToArray());
    }

    private static string EchoUpToDate(string query)
    {
        var ids = query.Split("mods=")[1].Split('&')[0].Split(',').Select(pair => int.Parse(pair.Split(':')[0]));
        return UpToDateJson(ids.ToArray());
    }

    private static string EchoDependencies(string query)
    {
        var pairs = query.Split("mods=")[1].Split('&')[0].Split(',');
        var entries = string.Join(",", pairs.Select(pair => $"\"{pair}\":[]"));
        return $"{{\"success\":true,\"data\":{{{entries}}}}}";
    }

    [Fact]
    public async Task A_later_run_only_looks_up_guids_it_has_no_saved_answer_for()
    {
        using var runs = new SavedRuns();
        var firstCache = runs.NewRunCache();
        await CreateService(request => Ok(EchoGuids(runs.Record(request))), firstCache)
            .PrefetchModsByGuidAsync(["com.a.one", "com.a.two"]);
        firstCache.Save();

        var secondRun = CreateService(request => Ok(EchoGuids(runs.Record(request))), runs.NewRunCache());
        await secondRun.PrefetchModsByGuidAsync(["com.a.new", "com.a.one", "com.a.two"]);
        var saved = await secondRun.GetModByGuidAsync("com.a.two", SptVersion);

        Assert.Equal(2, runs.Queries.Count);
        Assert.Contains("filter[guid]=com.a.new&", runs.Queries[1]);
        Assert.Equal(2, saved.AsT0.Id);
    }

    [Fact]
    public async Task A_later_run_only_checks_updates_for_mods_it_has_no_saved_answer_for()
    {
        using var runs = new SavedRuns();
        var firstCache = runs.NewRunCache();
        await CreateService(request => Ok(EchoUpToDate(runs.Record(request))), firstCache)
            .GetModUpdatesAsync(Mods(1, 2), SptVersion);
        firstCache.Save();

        var result = await CreateService(request => Ok(EchoUpToDate(runs.Record(request))), runs.NewRunCache())
            .GetModUpdatesAsync(Mods(3, 1, 2), SptVersion);

        Assert.Equal(2, runs.Queries.Count);
        Assert.Contains("mods=3:1.0.0&", runs.Queries[1]);
        Assert.Equal([1, 2, 3], result.AsT0.UpToDate!.Select(mod => mod.ModId).Order());
    }

    [Fact]
    public async Task A_new_version_of_a_mod_is_not_answered_from_the_old_versions_saved_update()
    {
        using var runs = new SavedRuns();
        var firstCache = runs.NewRunCache();
        await CreateService(request => Ok(EchoUpToDate(runs.Record(request))), firstCache)
            .GetModUpdatesAsync([(1, "1.0.0")], SptVersion);
        firstCache.Save();

        await CreateService(request => Ok(EchoUpToDate(runs.Record(request))), runs.NewRunCache())
            .GetModUpdatesAsync([(1, "1.1.0")], SptVersion);

        Assert.Equal(2, runs.Queries.Count);
        Assert.Contains("mods=1:1.1.0&", runs.Queries[1]);
    }

    [Fact]
    public async Task A_later_run_only_fetches_dependencies_it_has_no_saved_answer_for()
    {
        using var runs = new SavedRuns();
        var firstCache = runs.NewRunCache();
        await CreateService(request => Ok(EchoDependencies(runs.Record(request))), firstCache)
            .GetModDependenciesAsync([("1", "1.0.0"), ("2", "1.0.0")], SptVersion);
        firstCache.Save();

        var result = await CreateService(request => Ok(EchoDependencies(runs.Record(request))), runs.NewRunCache())
            .GetModDependenciesAsync([("3", "1.0.0"), ("1", "1.0.0"), ("2", "1.0.0")], SptVersion);

        Assert.Equal(2, runs.Queries.Count);
        Assert.Contains("mods=3:1.0.0&", runs.Queries[1]);
        Assert.Equal(["1:1.0.0", "2:1.0.0", "3:1.0.0"], result.AsT0.Keys.Order());
    }

    [Fact]
    public async Task A_saved_unresolved_dependency_pair_stays_left_out()
    {
        using var runs = new SavedRuns();
        var firstCache = runs.NewRunCache();
        await CreateService(_ => Ok("{\"success\":true,\"data\":{}}"), firstCache)
            .GetModDependenciesAsync([("1", "9.9.9")], SptVersion);
        firstCache.Save();

        var result = await CreateService(
                _ => throw new InvalidOperationException("no request expected"),
                runs.NewRunCache()
            )
            .GetModDependenciesAsync([("1", "9.9.9")], SptVersion);

        Assert.Empty(result.AsT0);
    }

    [Fact]
    public async Task Fetching_fresh_results_ignores_saved_answers_and_replaces_them()
    {
        using var runs = new SavedRuns();
        var firstCache = runs.NewRunCache();
        await CreateService(request => Ok(EchoGuids(runs.Record(request))), firstCache)
            .PrefetchModsByGuidAsync(["com.a.one"]);
        firstCache.Save();

        var freshCache = runs.NewRunCache(useSaved: false);
        var freshRun = CreateService(request => Ok(EchoGuids(runs.Record(request))), freshCache);
        await freshRun.PrefetchModsByGuidAsync(["com.a.one"]);
        await freshRun.GetModByGuidAsync("com.a.one", SptVersion);

        Assert.Equal(2, runs.Queries.Count);
    }

    [Fact]
    public async Task Name_searches_and_spt_version_checks_are_saved_between_runs()
    {
        using var runs = new SavedRuns();
        HttpResponseMessage Respond(HttpRequestMessage request)
        {
            runs.Record(request);
            return Ok("{\"success\":true,\"data\":[]}");
        }

        var firstCache = runs.NewRunCache();
        var firstRun = CreateService(Respond, firstCache);
        await firstRun.SearchModsAsync("Some Mod", SptVersion);
        await firstRun.GetAllSptVersionsAsync();
        firstCache.Save();

        var secondRun = CreateService(Respond, runs.NewRunCache());
        await secondRun.SearchModsAsync("Some Mod", SptVersion);
        await secondRun.GetAllSptVersionsAsync();

        Assert.Equal(2, runs.Queries.Count);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            return Task.FromResult(responder(request));
        }
    }

    private sealed class PassThroughRateLimitService : IRateLimitService
    {
        public Action<TimeSpan>? OnPaused { get; set; }

        public Task<HttpResponseMessage> ExecuteWithRetryAsync(
            Func<Task<HttpResponseMessage>> requestFunc,
            CancellationToken cancellationToken = default
        )
        {
            return requestFunc();
        }
    }
}
