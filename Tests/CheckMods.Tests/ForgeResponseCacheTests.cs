using CheckMods.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace CheckMods.Tests;

/// <summary>
/// Tests for <see cref="ForgeResponseCache"/>: answers kept for the run, saved between runs, and their lifetime.
/// </summary>
public sealed class ForgeResponseCacheTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(120);

    private readonly string _directory = TempWorkspace.CreateDirectory("checkmods-response-cache");
    private readonly ManualTimeProvider _time = new(Start);

    private string CacheFile
    {
        get { return Path.Combine(_directory, "forge-cache.json"); }
    }

    public void Dispose()
    {
        TempWorkspace.SafeDelete(_directory);
    }

    private ForgeResponseCache NewRun()
    {
        return new ForgeResponseCache(CacheFile, Lifetime, _time, NullLogger<ForgeResponseCache>.Instance);
    }

    private ForgeResponseCache SavedRunWith(string key, string? value)
    {
        var firstRun = NewRun();
        firstRun.Set(key, value);
        firstRun.Save();
        return NewRun();
    }

    private sealed record Answer(int Id, List<string> Names);

    [Fact]
    public void An_answer_stored_in_this_run_can_be_read_back()
    {
        var cache = NewRun();

        cache.Set("key", new Answer(7, ["a", "b"]));

        Assert.True(cache.TryGet("KEY", out Answer? answer));
        Assert.Equal(7, answer!.Id);
        Assert.Equal(["a", "b"], answer.Names);
    }

    [Fact]
    public void A_stored_null_is_an_answer()
    {
        var cache = SavedRunWith("key", null);

        Assert.True(cache.TryGet("key", out string? value));
        Assert.Null(value);
    }

    [Fact]
    public void A_missing_key_has_no_answer()
    {
        Assert.False(NewRun().TryGet("key", out string? _));
    }

    [Fact]
    public void A_saved_answer_is_read_by_a_later_run_within_its_lifetime()
    {
        var cache = SavedRunWith("key", "value");
        _time.Advance(TimeSpan.FromMinutes(119));

        Assert.True(cache.TryGet("key", out string? value));
        Assert.Equal("value", value);
    }

    [Fact]
    public void A_saved_answer_is_not_read_once_its_lifetime_has_passed()
    {
        var cache = SavedRunWith("key", "value");
        _time.Advance(Lifetime);

        Assert.False(cache.TryGet("key", out string? _));
        Assert.Null(cache.GetSavedSummary());
    }

    [Fact]
    public void Reading_a_saved_answer_does_not_extend_its_lifetime()
    {
        var secondRun = SavedRunWith("key", "value");
        _time.Advance(TimeSpan.FromMinutes(100));
        secondRun.TryGet("key", out string? _);
        secondRun.Save();
        _time.Advance(TimeSpan.FromMinutes(30));

        Assert.False(NewRun().TryGet("key", out string? _));
    }

    [Fact]
    public void Saved_answers_are_hidden_when_fresh_results_are_wanted()
    {
        var cache = SavedRunWith("key", "value");
        cache.UseSaved = false;

        Assert.False(cache.TryGet("key", out string? _));

        cache.Set("key", "fresh");

        Assert.True(cache.TryGet("key", out string? value));
        Assert.Equal("fresh", value);
    }

    [Fact]
    public void The_summary_counts_saved_answers_and_gives_the_oldest_time()
    {
        var firstRun = NewRun();
        firstRun.Set("one", "1");
        _time.Advance(TimeSpan.FromMinutes(10));
        firstRun.Set("two", "2");
        firstRun.Save();
        _time.Advance(TimeSpan.FromMinutes(5));
        var secondRun = NewRun();
        secondRun.Set("three", "3");

        var summary = secondRun.GetSavedSummary();

        Assert.Equal(new(2, Start, Lifetime), summary);
    }

    [Fact]
    public void There_is_no_summary_without_saved_answers()
    {
        var cache = NewRun();
        cache.Set("key", "value");

        Assert.Null(cache.GetSavedSummary());
    }

    [Fact]
    public void An_unreadable_cache_file_is_treated_as_empty()
    {
        File.WriteAllText(CacheFile, "{ not json");

        var cache = NewRun();

        Assert.Null(cache.GetSavedSummary());
        Assert.False(cache.TryGet("key", out string? _));
    }

    [Fact]
    public void A_saved_answer_of_another_shape_is_not_read()
    {
        var cache = SavedRunWith("key", "text");

        Assert.False(cache.TryGet("key", out Answer? _));
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow()
        {
            return _now;
        }

        public void Advance(TimeSpan by)
        {
            _now += by;
        }
    }
}
