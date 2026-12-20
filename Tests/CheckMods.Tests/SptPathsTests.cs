using CheckMods.Utils;

namespace CheckMods.Tests;

/// <summary>
/// Tests for <see cref="SptPaths"/> against the SPT 4.0 (SPT) and SPT 4.1 (SPT_Runtime) server folder layouts.
/// </summary>
public sealed class SptPathsTests : IDisposable
{
    private readonly string _sptPath = TempWorkspace.CreateDirectory("sptpaths");

    public void Dispose()
    {
        TempWorkspace.SafeDelete(_sptPath);
    }

    private string CreateServerDirectory(string name)
    {
        var directory = Path.Combine(_sptPath, name);
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, SptPaths.CoreDllName), []);
        return directory;
    }

    [Theory]
    [InlineData("SPT")]
    [InlineData("SPT_Runtime")]
    public void Finds_the_server_directory_of_either_layout(string name)
    {
        var expected = CreateServerDirectory(name);

        Assert.Equal(expected, SptPaths.FindServerDirectory(_sptPath));
        Assert.Equal(Path.Combine(expected, "user", "mods"), SptPaths.ServerModsDirectory(_sptPath));
    }

    [Fact]
    public void Prefers_the_runtime_directory_when_both_exist()
    {
        CreateServerDirectory("SPT");
        var expected = CreateServerDirectory("SPT_Runtime");

        Assert.Equal(expected, SptPaths.FindServerDirectory(_sptPath));
    }

    [Fact]
    public void Ignores_a_server_directory_without_the_core_dll()
    {
        Directory.CreateDirectory(Path.Combine(_sptPath, "SPT_Runtime"));
        var expected = CreateServerDirectory("SPT");

        Assert.Equal(expected, SptPaths.FindServerDirectory(_sptPath));
    }

    [Fact]
    public void Finds_nothing_outside_an_spt_installation()
    {
        Assert.Null(SptPaths.FindServerDirectory(_sptPath));
        Assert.Equal(Path.Combine(_sptPath, "SPT_Runtime"), SptPaths.ServerDirectory(_sptPath));
    }
}
