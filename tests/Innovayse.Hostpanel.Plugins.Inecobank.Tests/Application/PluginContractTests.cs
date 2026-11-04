using Hostpanel.Sdk.Plugins.Payment;
using Innovayse.Hostpanel.Plugins.Inecobank.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Innovayse.Hostpanel.Plugins.Inecobank.Tests.Application;

/// <summary>
/// Contract tests: the built plugin is exercised through the SDK's public types and the services a host offers
/// (<see cref="IConfiguration"/>, <see cref="ILogger{TCategoryName}"/>, <see cref="IHttpClientFactory"/>) and nothing
/// else, so a dependency on host internals shows up here and not in an installation.
/// </summary>
public sealed class PluginContractTests
{
    /// <summary>Builds the configuration the host hands a plugin: its own <c>integration:{id}</c> section only.</summary>
    /// <returns>The configuration.</returns>
    private static IConfiguration BuildConfiguration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["integration:inecobank:gateway_url"] = "https://testpg.example.am",
                ["integration:inecobank:username"] = "merchant-api",
                ["integration:inecobank:password"] = "secret-pw",
            })
            .Build();

    /// <summary>The plugin can be built from what a host offers a plugin constructor, the way the host builds it.</summary>
    [Fact]
    public void Plugin_IsActivatedFromConfigurationLoggerAndHttpClientFactory()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddHttpClient();
        services.AddSingleton(BuildConfiguration());
        using var provider = services.BuildServiceProvider();

        var plugin = ActivatorUtilities.CreateInstance(provider, typeof(InecobankPaymentGateway));

        plugin.Should().BeAssignableTo<IPaymentPlugin>();
        ((IPaymentPlugin)plugin).CurrencyCode.Should().Be("051");
    }

    /// <summary>The plugin asks the host for the named client that carries the host's retry and timeout policy.</summary>
    [Fact]
    public void Plugin_AsksTheHostForItsNamedHttpClient()
    {
        var factory = new RecordingHttpClientFactory();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHttpClientFactory>(factory);
        services.AddSingleton(BuildConfiguration());
        using var provider = services.BuildServiceProvider();

        ActivatorUtilities.CreateInstance(provider, typeof(InecobankPaymentGateway));

        factory.RequestedNames.Should().ContainSingle().Which.Should().Be(
            InecobankPaymentGateway.PluginId,
            "the host registers the policy under the plugin id; the plugin owns no retry or timeout of its own");
    }

    /// <summary>The plugin assembly compiles against SDK 3 and names no host assembly.</summary>
    [Fact]
    public void PluginAssembly_ReferencesTheSdkAndNoHostAssembly()
    {
        var references = typeof(InecobankPaymentGateway).Assembly.GetReferencedAssemblies();

        references.Should().Contain(reference => reference.Name == "Hostpanel.Sdk" && reference.Version!.Major == 3);
        references.Should().NotContain(reference => reference.Name!.StartsWith("Innovayse.Hostpanel", StringComparison.Ordinal));
    }
}
