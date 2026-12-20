using System.Net;
using System.Text.Json;
using CheckMods.Configuration;
using CheckMods.Services;
using IgnoreListBot;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace CheckMods.Tests;

public class IgnoreListBotTests
{
    private sealed class FakeCatalog(params CatalogMod[] mods) : IModCatalog
    {
        public Task<CatalogMod?> GetModAsync(int modId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(mods.FirstOrDefault(m => m.Id == modId));
        }

        public Task<CatalogMod?> FindByGuidAsync(string guid, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(
                mods.FirstOrDefault(m => string.Equals(m.Guid, guid, StringComparison.OrdinalIgnoreCase))
            );
        }
    }

    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        }
    }

    private static readonly CatalogMod _someMod = new(1234, "Some Mod", "com.author.somemod", ["1.2.4", "1.2.3"]);

    private static SuggestionEntry Entry(
        int id = 1234,
        string local = "1.2.3",
        string ignored = "1.2.4",
        string? guid = "com.author.somemod"
    )
    {
        return new SuggestionEntry(id, "Reported Name", guid, local, ignored);
    }

    private static async Task<EntryResult> ValidateAsync(SuggestionEntry entry, params SuggestionEntry[] existing)
    {
        var results = await new SuggestionValidator(new FakeCatalog(_someMod)).ValidateAsync([entry], existing);
        return Assert.Single(results);
    }

    [Fact]
    public void Parse_reads_the_issue_form_json_block()
    {
        const string Body = """
            ### Ignored Versions

            ```json
            [
              { "apiModId": 1234, "name": "Some Mod", "guid": "com.author.somemod", "localVersion": "1.2.3", "ignoredLatestVersion": "1.2.4" },
              { "apiModId": 0, "localVersion": "1.0.0", "ignoredLatestVersion": "1.0.1" }
            ]
            ```

            ### Additional Context

            Files are identical.
            """;

        var entry = Assert.Single(IssueParser.Parse(Body));

        Assert.Equal(1234, entry.ApiModId);
        Assert.Equal("1.2.4", entry.IgnoredLatestVersion);
    }

    [Fact]
    public void Parse_reads_a_pasted_ignored_updates_file()
    {
        const string Body = """
            ```
            { "schemaVersion": 1, "ignored": [ { "apiModId": 7, "localVersion": "1.0.0", "ignoredLatestVersion": "1.0.1" } ] }
            ```
            """;

        Assert.Equal(7, Assert.Single(IssueParser.Parse(Body)).ApiModId);
    }

    [Theory]
    [InlineData("No JSON here at all.")]
    [InlineData("```json\n{ not json\n```")]
    [InlineData("```json\n\"just a string\"\n```")]
    public void Parse_returns_nothing_for_bodies_without_entries(string body)
    {
        Assert.Empty(IssueParser.Parse(body));
    }

    [Fact]
    public async Task Validate_accepts_a_published_newer_version_and_uses_the_forge_name()
    {
        var result = await ValidateAsync(Entry());

        Assert.Equal(Verdict.Valid, result.Verdict);
        Assert.Equal("Some Mod", result.Entry.Name);
    }

    [Fact]
    public async Task Validate_resolves_a_missing_mod_id_from_the_guid()
    {
        var result = await ValidateAsync(Entry(id: 0, guid: "COM.Author.SomeMod"));

        Assert.Equal(Verdict.Valid, result.Verdict);
        Assert.Equal(1234, result.Entry.ApiModId);
    }

    [Theory]
    [InlineData(999, "1.2.3", "1.2.4", "com.author.somemod")]
    [InlineData(1234, "1.2.3", "1.2.4", "com.other.mod")]
    [InlineData(1234, "1.2.3", "9.9.9", "com.author.somemod")]
    [InlineData(1234, "1.2.4", "1.2.4", "com.author.somemod")]
    [InlineData(1234, "1.2.4", "1.2.3", "com.author.somemod")]
    [InlineData(1234, "banana", "1.2.4", "com.author.somemod")]
    [InlineData(0, "1.2.3", "1.2.4", null)]
    public async Task Validate_rejects_entries_that_do_not_match_the_forge(
        int id,
        string local,
        string ignored,
        string? guid
    )
    {
        var result = await ValidateAsync(Entry(id, local, ignored, guid));

        Assert.Equal(Verdict.Invalid, result.Verdict);
    }

    [Fact]
    public async Task Validate_flags_entries_already_on_the_list()
    {
        var result = await ValidateAsync(Entry(), Entry());

        Assert.Equal(Verdict.AlreadyListed, result.Verdict);
    }

    [Fact]
    public void Decide_maps_results_to_outcomes()
    {
        var valid = new EntryResult(Entry(), Verdict.Valid, "");
        var listed = new EntryResult(Entry(), Verdict.AlreadyListed, "");
        var invalid = new EntryResult(Entry(), Verdict.Invalid, "");

        Assert.Equal(TriageOutcome.NotASuggestion, ReviewComment.Decide(false, [valid]));
        Assert.Equal(TriageOutcome.NeedsInfo, ReviewComment.Decide(true, []));
        Assert.Equal(TriageOutcome.Valid, ReviewComment.Decide(true, [invalid, valid]));
        Assert.Equal(TriageOutcome.Duplicate, ReviewComment.Decide(true, [listed]));
        Assert.Equal(TriageOutcome.Invalid, ReviewComment.Decide(true, [listed, invalid]));
    }

    [Fact]
    public void Review_comment_round_trips_only_the_valid_entries()
    {
        var valid = new EntryResult(Entry(), Verdict.Valid, "ok");
        var invalid = new EntryResult(Entry(id: 5), Verdict.Invalid, "nope");

        var body = ReviewComment.Build(TriageOutcome.Valid, [valid, invalid], "Looks fine.", "https://example.test/");

        Assert.Contains(ReviewComment.Marker, body);
        Assert.Equal(valid.Entry, Assert.Single(ReviewComment.ReadPayload(body)));
    }

    [Fact]
    public void Review_comment_strips_markup_from_untrusted_text()
    {
        var hostile = new EntryResult(
            Entry() with
            {
                Name = "Evil | [x](http://bad) <!-- --> @everyone",
            },
            Verdict.Invalid,
            "nope"
        );

        var body = ReviewComment.Build(
            TriageOutcome.Invalid,
            [hostile],
            "@maintainer run `rm` <script>",
            "https://example.test/"
        );
        var visible = body.Replace(ReviewComment.Marker, "");

        Assert.DoesNotContain("@", visible);
        Assert.DoesNotContain("<", visible);
        Assert.DoesNotContain("://", visible.Replace("https://example.test/", ""));
        Assert.Empty(ReviewComment.ReadPayload(body));
    }

    [Fact]
    public void Merge_adds_only_new_entries()
    {
        var merged = IgnoreListDocument.Merge([Entry()], [Entry(), Entry(ignored: "1.2.5")], out var added);

        Assert.Equal(1, added);
        Assert.Equal(2, merged.Count);
    }

    [Fact]
    public async Task Published_list_is_readable_by_the_app()
    {
        var json = IgnoreListDocument.Serialize([Entry(), Entry(id: 2, guid: null)]);
        var client = new RemoteIgnoreFileClient(
            new HttpClient(new StubHandler(json)),
            Options.Create(new IgnoredUpdateOptions { RemoteUrl = "https://example.test/list.json" }),
            NullLogger<RemoteIgnoreFileClient>.Instance
        );

        var entries = await client.FetchAsync();

        Assert.Equal(2, entries!.Count);
        Assert.Contains(entries, e => e.ApiModId == 1234 && e.IgnoredLatestVersion == "1.2.4");
        Assert.Equal(2, IgnoreListDocument.Parse(json).Count);
    }

    [Fact]
    public async Task Empty_list_is_read_by_the_app_as_an_empty_list()
    {
        var json = IgnoreListDocument.Serialize([]);
        var client = new RemoteIgnoreFileClient(
            new HttpClient(new StubHandler(json)),
            Options.Create(new IgnoredUpdateOptions()),
            NullLogger<RemoteIgnoreFileClient>.Instance
        );

        var entries = await client.FetchAsync();

        Assert.NotNull(entries);
        Assert.Empty(entries);
    }

    [Fact]
    public void App_fetches_the_list_from_the_path_the_bot_publishes_to()
    {
        Assert.Equal(
            $"https://raw.githubusercontent.com/refringe/spt-check-mods/{BotOptions.DefaultListBranch}/{BotOptions.DefaultListPath}",
            new IgnoredUpdateOptions().RemoteUrl
        );
    }

    [Fact]
    public void Empty_list_serializes_to_a_valid_document()
    {
        using var document = JsonDocument.Parse(IgnoreListDocument.Serialize([]));

        Assert.Equal(1, document.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(JsonValueKind.Array, document.RootElement.GetProperty("ignored").ValueKind);
    }
}
