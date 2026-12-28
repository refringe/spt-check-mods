using CheckMods.Extensions;
using CheckMods.Models;
using CheckMods.Services;
using CheckMods.Services.Interfaces;
using CheckMods.Utils;
using Microsoft.Extensions.DependencyInjection;

namespace CheckMods.Tests;

public sealed class ModExportTests : IDisposable
{
    private readonly string _sptPath = TempWorkspace.CreateDirectory("checkmods-export");
    private readonly ServiceProvider _services = new ServiceCollection().AddCheckModsServices().BuildServiceProvider();

    public void Dispose()
    {
        _services.Dispose();
        TempWorkspace.SafeDelete(_sptPath);
    }

    [Fact]
    public void Read_returns_null_when_no_export_exists()
    {
        var reader = _services.GetRequiredService<IModExportReader>();

        Assert.Null(reader.Read(_sptPath));
    }

    [Fact]
    public void Read_returns_the_side_that_has_an_export()
    {
        WriteExport(
            SptPaths.ServerExportFile(_sptPath),
            """
            {
                "schema": 1,
                "generatedAt": "2026-12-24T10:00:00+00:00",
                "serverMods": [
                    {
                        "guid": "com.author.servermod",
                        "name": "ServerMod",
                        "author": "Author",
                        "version": "1.2.3",
                        "sptVersion": "~5.0.0",
                        "filePath": "SPT_Runtime/user/mods/Author-ServerMod/ServerMod.dll"
                    }
                ]
            }
            """
        );
        var reader = _services.GetRequiredService<IModExportReader>();

        var snapshot = reader.Read(_sptPath);

        Assert.NotNull(snapshot);
        Assert.Null(snapshot.Client);
        Assert.Single(snapshot.Server!.ServerMods);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero), snapshot.OldestGeneratedAt);
    }

    [Theory]
    [InlineData("""{ "schema": 2, "generatedAt": "2026-12-24T10:00:00+00:00", "plugins": [] }""")]
    [InlineData("not json")]
    public void Read_ignores_an_export_it_cannot_use(string content)
    {
        WriteExport(SptPaths.ClientExportFile(_sptPath), content);
        var reader = _services.GetRequiredService<IModExportReader>();

        Assert.Null(reader.Read(_sptPath));
    }

    [Fact]
    public void LoadServerMods_maps_the_exported_metadata()
    {
        var export = new ModExportFile
        {
            Schema = ModExportFile.SupportedSchema,
            ServerMods =
            [
                new ExportedServerMod
                {
                    Guid = "com.author.servermod",
                    Name = "ServerMod",
                    Author = "Author",
                    Version = "1.2.3",
                    SptVersion = "~5.0.0",
                    FilePath = Path.Combine("SPT_Runtime", "user", "mods", "Author-ServerMod", "ServerMod.dll"),
                },
            ],
        };
        var scanner = _services.GetRequiredService<IModScannerService>();

        var mod = Assert.Single(scanner.LoadServerMods(export, _sptPath));

        Assert.True(mod.IsServerMod);
        Assert.Equal("com.author.servermod", mod.Guid);
        Assert.Equal("1.2.3", mod.LocalVersion);
        Assert.Equal("~5.0.0", mod.LocalSptVersion);
        Assert.StartsWith(Path.GetFullPath(_sptPath), mod.FilePath);
    }

    [Fact]
    public void LoadClientMods_groups_related_plugins_and_skips_spt_plugins()
    {
        var export = new ModExportFile
        {
            Schema = ModExportFile.SupportedSchema,
            Plugins =
            [
                Plugin("com.author.bigmod", "BigMod", Path.Combine("BigMod", "BigMod.dll"), "BigMod"),
                Plugin(
                    "com.author.bigmod.extras",
                    "BigModExtras",
                    Path.Combine("BigMod", "Extras.dll"),
                    "Extras",
                    "BigMod"
                ),
                Plugin("com.other.loose", "LooseMod", "LooseMod.dll", "LooseMod"),
                Plugin(
                    "com.sptushonka.core",
                    "SPT Core",
                    Path.Combine("sptushonka", "SPTushonka.Core.dll"),
                    "SPTushonka.Core"
                ),
            ],
        };
        var scanner = _services.GetRequiredService<IModScannerService>();

        var mods = scanner.LoadClientMods(export, _sptPath);

        Assert.Equal(2, mods.Count);
        var bigMod = Assert.Single(mods, mod => mod.Guid == "com.author.bigmod");
        Assert.Contains("com.author.bigmod.extras", bigMod.AlternateGuids);
        Assert.Contains(mods, mod => mod.Guid == "com.other.loose");
        Assert.All(mods, mod => Assert.False(mod.IsServerMod));
    }

    private static ExportedPlugin Plugin(
        string guid,
        string name,
        string pathUnderPlugins,
        string assemblyName,
        params string[] references
    )
    {
        return new ExportedPlugin
        {
            Guid = guid,
            Name = name,
            Version = "1.0.0",
            FilePath = Path.Combine("BepInEx", "plugins", pathUnderPlugins),
            AssemblyName = assemblyName,
            References = references.ToList(),
        };
    }

    private static void WriteExport(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    [Theory]
    [InlineData(20, "just now")]
    [InlineData(60, "1 minute ago")]
    [InlineData(45 * 60, "45 minutes ago")]
    [InlineData(3600, "1 hour ago")]
    [InlineData(5 * 3600, "5 hours ago")]
    [InlineData(3 * 86400, "3 days ago")]
    public void DescribeAge_UsesLargestWholeUnit(int seconds, string expected)
    {
        Assert.Equal(expected, SpectreModCheckReporter.DescribeAge(TimeSpan.FromSeconds(seconds)));
    }
}
