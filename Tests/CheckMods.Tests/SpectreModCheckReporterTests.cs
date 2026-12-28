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
}
