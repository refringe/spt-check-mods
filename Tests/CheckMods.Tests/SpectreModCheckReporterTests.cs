using CheckMods.Models;
using CheckMods.Services;

namespace CheckMods.Tests;

/// <summary>
/// Tests for <see cref="SpectreModCheckReporter"/>'s URL safety guard. A URL embedded in a Spectre [link=...] tag
/// must not contain the markup delimiters '[' or ']', or rendering throws and aborts the run.
/// </summary>
public sealed class SpectreModCheckReporterTests
{
    [Theory]
    [InlineData("https://sp-mod.com/mod/123/cool-mod")]
    [InlineData("https://example.com/path?query=1&x=2")]
    public void IsLinkUrlSafe_accepts_normal_urls(string url)
    {
        Assert.True(SpectreModCheckReporter.IsLinkUrlSafe(url));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://example.com/a[b")]
    [InlineData("https://example.com/a]b")]
    [InlineData("[red]not a url[/]")]
    public void IsLinkUrlSafe_rejects_empty_or_markup_breaking_urls(string? url)
    {
        Assert.False(SpectreModCheckReporter.IsLinkUrlSafe(url));
    }

    [Fact]
    public void A_newer_install_highlights_the_current_version_and_not_the_latest()
    {
        var mod = new Mod
        {
            Guid = "com.author.coolmod",
            FilePath = "mods/CoolMod.dll",
            IsServerMod = true,
            LocalName = "Cool Mod",
            LocalAuthor = "Author",
            LocalVersion = "3.0.0",
        };
        mod.UpdateFromApiMatch(
            new ModSearchResult(
                Id: 2471,
                HubId: null,
                Name: "Cool Mod",
                Slug: "cool-mod",
                Teaser: null,
                Thumbnail: null,
                Downloads: 0,
                SourceCodeLinks: null,
                DetailUrl: null,
                Owner: null,
                Versions: [new ModVersion(1, null, "2.1.0", null, null, "~4.1.0", null, 0, null, null, null)]
            )
        );
        mod.UpdateFromNewestForgeVersion();

        Assert.Equal("[blue]3.0.0[/]", SpectreModCheckReporter.FormatCurrentVersionDisplay(mod));
        Assert.Equal("2.1.0", SpectreModCheckReporter.FormatVersionDisplay(mod));
    }

    [Theory]
    [InlineData(35, "Try again in about 35 minutes (after 13:35).")]
    [InlineData(1, "Try again in about 1 minute (after 13:01).")]
    [InlineData(60, "Try again in about 1 hour (after 14:00).")]
    [InlineData(135, "Try again in about 2 hours and 15 minutes (after 15:15).")]
    public void Retry_advice_gives_the_wait_and_the_local_time(int minutes, string expected)
    {
        var now = new DateTimeOffset(2026, 12, 29, 13, 0, 0, TimeSpan.FromHours(-5));
        var retryAt = now.AddMinutes(minutes).ToUniversalTime();

        Assert.Equal(expected, InInvariantCulture(() => SpectreModCheckReporter.FormatRetryAdvice(retryAt, now)));
    }

    [Fact]
    public void Retry_advice_rounds_a_partial_minute_up()
    {
        var now = new DateTimeOffset(2026, 12, 29, 13, 0, 0, TimeSpan.Zero);

        var advice = InInvariantCulture(() => SpectreModCheckReporter.FormatRetryAdvice(now.AddSeconds(2110), now));

        Assert.Equal("Try again in about 36 minutes (after 13:35).", advice);
    }

    [Fact]
    public void Retry_advice_includes_the_date_when_the_wait_ends_on_another_day()
    {
        var now = new DateTimeOffset(2026, 12, 29, 23, 30, 0, TimeSpan.Zero);

        var advice = InInvariantCulture(() => SpectreModCheckReporter.FormatRetryAdvice(now.AddHours(1), now));

        Assert.Equal("Try again in about 1 hour (after 12/30/2026 00:30).", advice);
    }

    [Fact]
    public void Saved_results_notice_gives_their_age_lifetime_and_the_cost_of_fresh_results()
    {
        var now = new DateTimeOffset(2026, 12, 29, 13, 0, 0, TimeSpan.Zero);
        var summary = new CheckMods.Services.Interfaces.ForgeCacheSummary(
            40,
            now.AddMinutes(-35),
            TimeSpan.FromMinutes(120)
        );

        var notice = SpectreModCheckReporter.FormatSavedResultsNotice(summary, now);

        Assert.Equal(
            "Check Mods saved the Forge's answers within the last 35 minutes and keeps them for 120 minutes.",
            notice[0]
        );
        Assert.Contains(notice, line => line.Contains("request allowance"));
    }

    private static string InInvariantCulture(Func<string> format)
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            return format();
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }
}
