using CheckMods.Extensions;
using CheckMods.Services.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace CheckMods.Tests;

/// <summary>
/// Tests that the service container can build every registered service.
/// </summary>
public sealed class ServiceRegistrationTests
{
    [Fact]
    public void Every_registered_service_can_be_constructed()
    {
        var services = new ServiceCollection();
        services.AddCheckModsServices();

        using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true }
        );

        Assert.NotNull(provider.GetRequiredService<IApplicationService>());
        Assert.NotNull(provider.GetRequiredService<IIgnoredUpdateWorkflow>());
    }
}
