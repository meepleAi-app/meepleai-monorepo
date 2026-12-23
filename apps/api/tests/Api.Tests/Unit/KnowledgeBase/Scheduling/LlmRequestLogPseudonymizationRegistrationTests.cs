using Api.BoundedContexts.KnowledgeBase.Infrastructure.DependencyInjection;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Scheduling;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Api.Tests.Unit.KnowledgeBase.Scheduling;

/// <summary>
/// #5476 D5: the key of the log pseudonyms reaches the options from configuration, and a server without it does not
/// start. Before #5476 the options were registered without a bind, so no configuration could change the salt written
/// in the source.
/// </summary>
/// <remarks>
/// <c>Program.cs</c> calls <c>AddKnowledgeBaseServices()</c> with no configuration, so these tests do the same: a
/// bind guarded by <c>configuration != null</c> would be inert in production and green here if the tests passed one.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5476")]
public sealed class LlmRequestLogPseudonymizationRegistrationTests
{
    private const string ServerKey = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";
    private const string SaltKey = LlmRequestLogPseudonymizationOptions.SectionName + ":Salt";

    [Fact]
    public void TheConfiguredKey_ReachesTheOptions()
    {
        using var provider = BuildProvider("Production", new Dictionary<string, string?> { [SaltKey] = ServerKey });

        provider.GetRequiredService<IOptions<LlmRequestLogPseudonymizationOptions>>().Value.Salt.Should().Be(ServerKey);
    }

    [Fact]
    public void TheConfiguredKey_ReachesTheOptions_WithoutTheWhitespaceAtItsEnds()
    {
        // The CR of a file saved with CRLF does not reach the options. That the registered logger reads the key from
        // here is pinned by OpenRouterFileLoggerPseudonymTests.TheRegisteredLogger_UsesTheConfiguredKey.
        using var provider = BuildProvider("Production", new Dictionary<string, string?> { [SaltKey] = ServerKey + "\r" });

        provider.GetRequiredService<IOptions<LlmRequestLogPseudonymizationOptions>>().Value.Salt.Should().Be(ServerKey);
    }

    [Fact]
    public void AServerWithoutTheKey_FailsTheStartupValidation()
    {
        using var provider = BuildProvider("Production");

        var act = () => provider.GetRequiredService<IStartupValidator>().Validate();

        act.Should().Throw<OptionsValidationException>()
            .Where(e => e.OptionsType == typeof(LlmRequestLogPseudonymizationOptions));
    }

    [Fact]
    public void ADevelopmentHostWithoutTheKey_UsesTheDevelopmentKey()
    {
        using var provider = BuildProvider("Development");

        provider.GetRequiredService<IStartupValidator>().Validate();
        provider.GetRequiredService<IOptions<LlmRequestLogPseudonymizationOptions>>().Value.Salt
            .Should().Be(LlmRequestLogPseudonymizationOptions.DevelopmentSalt);
    }

    [Fact]
    public async Task TheHost_RefusesToStart_InProductionWithoutTheKey()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Services.AddLogPseudonymizationKey();
        using var host = builder.Build();

        var act = () => host.StartAsync(TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<OptionsValidationException>();
    }

    [Fact]
    public async Task TheHost_Starts_InProductionWithTheKey()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { [SaltKey] = ServerKey });
        builder.Services.AddLogPseudonymizationKey();
        using var host = builder.Build();

        await host.StartAsync(TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);

        host.Services.GetRequiredService<IOptions<LlmRequestLogPseudonymizationOptions>>().Value.Salt.Should().Be(ServerKey);
    }

    private static ServiceProvider BuildProvider(string environment, IDictionary<string, string?>? settings = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(
            new ConfigurationBuilder().AddInMemoryCollection(settings ?? new Dictionary<string, string?>()).Build());
        services.AddSingleton<IHostEnvironment>(new FakeHostEnvironment(environment));

        services.AddKnowledgeBaseServices();

        return services.BuildServiceProvider();
    }

    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;

        public string ApplicationName { get; set; } = "Api.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
