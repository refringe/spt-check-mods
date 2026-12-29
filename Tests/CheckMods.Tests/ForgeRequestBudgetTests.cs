using CheckMods.Models;
using CheckMods.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace CheckMods.Tests;

/// <summary>
/// Tests for <see cref="ForgeRequestBudget"/>: the per-minute and per-day allowances and the history kept between runs.
/// </summary>
public sealed class ForgeRequestBudgetTests : IDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"checkmods-budget-{Guid.NewGuid():N}");
    private readonly ManualTimeProvider _time = new(Start);

    private string HistoryFile
    {
        get { return Path.Combine(_directory, "forge-requests.log"); }
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private ForgeRequestBudget CreateBudget(int perMinute, int perDay = 1000, bool persisted = false)
    {
        return new ForgeRequestBudget(perMinute, perDay, persisted ? HistoryFile : null, _time, NullLogger.Instance);
    }

    [Fact]
    public void Allows_requests_up_to_the_minute_allowance()
    {
        var budget = CreateBudget(perMinute: 3);

        Assert.All(Enumerable.Range(0, 3), _ => Assert.Equal(TimeSpan.Zero, budget.Reserve()));
    }

    [Fact]
    public void Asks_for_a_wait_until_the_oldest_request_leaves_the_minute()
    {
        var budget = CreateBudget(perMinute: 2);
        budget.Reserve();
        _time.Advance(TimeSpan.FromSeconds(10));
        budget.Reserve();
        _time.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(TimeSpan.FromSeconds(45), budget.Reserve());
    }

    [Fact]
    public void Allows_a_request_again_once_the_wait_has_passed()
    {
        var budget = CreateBudget(perMinute: 1);
        budget.Reserve();

        _time.Advance(budget.Reserve());

        Assert.Equal(TimeSpan.Zero, budget.Reserve());
    }

    [Fact]
    public void A_refused_request_is_not_counted()
    {
        var budget = CreateBudget(perMinute: 1);
        budget.Reserve();
        budget.Reserve();
        budget.Reserve();

        _time.Advance(TimeSpan.FromSeconds(60));

        Assert.Equal(TimeSpan.Zero, budget.Reserve());
    }

    [Fact]
    public void Counts_requests_made_by_an_earlier_run()
    {
        var firstRun = CreateBudget(perMinute: 2, persisted: true);
        firstRun.Reserve();
        firstRun.Reserve();
        _time.Advance(TimeSpan.FromSeconds(20));

        var secondRun = CreateBudget(perMinute: 2, persisted: true);

        Assert.Equal(TimeSpan.FromSeconds(40), secondRun.Reserve());
    }

    [Fact]
    public void Stops_with_the_retry_time_when_the_daily_allowance_is_used_up()
    {
        var budget = CreateBudget(perMinute: 100, perDay: 2);
        budget.Reserve();
        _time.Advance(TimeSpan.FromHours(1));
        budget.Reserve();
        _time.Advance(TimeSpan.FromHours(1));

        var exception = Assert.Throws<ForgeRateLimitedException>(() => budget.Reserve());

        Assert.Equal(Start.AddHours(24), exception.RetryAt);
    }

    [Fact]
    public void Forgets_requests_older_than_a_day()
    {
        var budget = CreateBudget(perMinute: 100, perDay: 1, persisted: true);
        budget.Reserve();
        _time.Advance(TimeSpan.FromHours(24));

        Assert.Equal(TimeSpan.Zero, CreateBudget(perMinute: 100, perDay: 1, persisted: true).Reserve());
        Assert.Single(File.ReadAllLines(HistoryFile));
    }

    [Fact]
    public void Ignores_unreadable_and_future_history_lines()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllLines(HistoryFile, ["not a number", "", Start.AddHours(5).UtcTicks.ToString(), "-5"]);

        var budget = CreateBudget(perMinute: 1, persisted: true);

        Assert.Equal(TimeSpan.Zero, budget.Reserve());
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
