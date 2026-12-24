using System.Text.RegularExpressions;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.EmbeddingProviders;
using Api.Extensions;
using Api.Tests.Architecture;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Infrastructure.EmbeddingProviders;

/// <summary>
/// #5469: un ambiente che sceglie un provider di embedding tolto non parte. Prima di #5469 <c>OpenRouterSmall</c> o
/// <c>OpenRouterLarge</c>, come provider o come ripiego, mandavano i testi a OpenRouter senza rimozione dei dati
/// personali; e la configurazione si leggeva solo alla prima richiesta, quindi un valore sbagliato si scopriva lì.
/// </summary>
/// <remarks>
/// Le opzioni si registrano con <c>AddVectorSearchServices(configuration)</c>, come in <c>Program.cs</c>. Un errore di
/// binding non è una <see cref="OptionsValidationException"/>: all'avvio esce come l'eccezione del binder, con la chiave
/// nel messaggio.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5469")]
public sealed class EmbeddingConfigurationBindingTests
{
    private const string ProviderKey = EmbeddingConfiguration.SectionName + ":Provider";
    private const string FallbackKey = EmbeddingConfiguration.SectionName + ":FallbackProvider";

    private static readonly string[] Keys = [ProviderKey, FallbackKey];

    private static readonly Regex ProviderVariable = new(
        @"Embedding__(?<key>FallbackProvider|Provider)\s*[:=]\s*[""']?(?<value>[A-Za-z0-9]+)",
        RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture,
        TimeSpan.FromSeconds(1));

    /// <summary>I provider tolti da #5469, per nome e per il numero che avevano prima.</summary>
    public static TheoryData<string, string> RemovedProviderNames() => Combine("OpenRouterLarge", "OpenRouterSmall", "HuggingFaceBgeM3");

    public static TheoryData<string, string> RemovedProviderNumbers() => Combine("0", "1", "4");

    /// <summary>I provider rimasti, per nome e per numero, con il valore che devono dare.</summary>
    public static TheoryData<string, string, EmbeddingProviderType> LocalProviders()
    {
        var data = new TheoryData<string, string, EmbeddingProviderType>();
        foreach (var key in Keys)
        {
            data.Add(key, "OllamaNomic", EmbeddingProviderType.OllamaNomic);
            data.Add(key, "OllamaMxbai", EmbeddingProviderType.OllamaMxbai);
            data.Add(key, "External", EmbeddingProviderType.External);
            data.Add(key, "2", EmbeddingProviderType.OllamaNomic);
            data.Add(key, "3", EmbeddingProviderType.OllamaMxbai);
            data.Add(key, "5", EmbeddingProviderType.External);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(RemovedProviderNames))]
    public void ARemovedProvider_DoesNotBind(string key, string value)
    {
        using var services = BuildServices(new Dictionary<string, string?> { [key] = value });

        var act = () => services.GetRequiredService<IOptions<EmbeddingConfiguration>>().Value;

        act.Should().Throw<InvalidOperationException>().WithMessage($"*'{key}'*");
    }

    /// <summary>
    /// Il binder accetta un numero anche se nessun membro lo porta. Il numero di un provider tolto deve fallire la
    /// validazione, non arrivare alla factory come un valore che nessun ramo conosce.
    /// </summary>
    [Theory]
    [MemberData(nameof(RemovedProviderNumbers))]
    public void TheNumberOfARemovedProvider_FailsTheValidation(string key, string value)
    {
        using var services = BuildServices(new Dictionary<string, string?> { [key] = value });

        var act = () => services.GetRequiredService<IOptions<EmbeddingConfiguration>>().Value;

        act.Should().Throw<OptionsValidationException>()
            .Which.OptionsType.Should().Be<EmbeddingConfiguration>();
    }

    /// <summary>Un valore che non è mai stato un provider: isola <c>ValidateOnStart</c>, perché non si legava neanche prima.</summary>
    [Fact]
    public async Task AValueThatWasNeverAProvider_StopsTheStartup()
    {
        using var host = BuildHost(new Dictionary<string, string?> { [ProviderKey] = "NotAProvider" });

        var act = () => host.StartAsync(TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage($"*'{ProviderKey}'*");
    }

    /// <summary>Un provider tolto: isola la rimozione, perché prima si legava e l'host partiva.</summary>
    [Fact]
    public async Task ARemovedProvider_StopsTheStartup()
    {
        using var host = BuildHost(new Dictionary<string, string?> { [FallbackKey] = "OpenRouterSmall" });

        var act = () => host.StartAsync(TestContext.Current.CancellationToken);

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage($"*'{FallbackKey}'*");
    }

    [Theory]
    [MemberData(nameof(LocalProviders))]
    public async Task ALocalProvider_BindsAndStarts(string key, string value, EmbeddingProviderType expected)
    {
        using var host = BuildHost(new Dictionary<string, string?> { [key] = value });

        await host.StartAsync(TestContext.Current.CancellationToken);

        var config = host.Services.GetRequiredService<IOptions<EmbeddingConfiguration>>().Value;
        (key == ProviderKey ? config.Provider : config.FallbackProvider).Should().Be(expected);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// I numeri sono fissi: un ambiente che scrive il provider come numero continua a ottenere lo stesso provider, e il
    /// numero di un provider tolto non viene riusato.
    /// </summary>
    [Fact]
    public void TheProviderNumbers_AreFixed()
    {
        Enum.GetValues<EmbeddingProviderType>().Select(v => (v.ToString(), (int)v)).Should().Equal(
            ("OllamaNomic", 2),
            ("OllamaMxbai", 3),
            ("External", 5));
    }

    /// <summary>
    /// Ogni provider scritto nei file di configurazione del repository fa partire l'host: <c>appsettings*.json</c> sopra
    /// <c>appsettings.json</c>, e le variabili <c>Embedding__Provider</c> ed <c>Embedding__FallbackProvider</c> dei file
    /// compose e degli env di <c>infra/</c>.
    /// </summary>
    [Fact]
    public async Task EveryProviderInTheRepositoryConfiguration_Starts()
    {
        var root = SourceScanner.FindRepoRoot()!.FullName;
        var apiDir = Path.Combine(root, "apps", "api", "src", "Api");
        var settingsFiles = 0;
        var infraVariables = 0;

        foreach (var file in Directory.EnumerateFiles(apiDir, "appsettings*.json"))
        {
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
            builder.Configuration.AddJsonFile(Path.Combine(apiDir, "appsettings.json")).AddJsonFile(file);
            builder.Services.AddVectorSearchServices(builder.Configuration);
            using var host = builder.Build();

            var act = () => host.StartAsync(TestContext.Current.CancellationToken);
            await act.Should().NotThrowAsync($"{Path.GetFileName(file)} must start");
            await host.StopAsync(TestContext.Current.CancellationToken);
            settingsFiles++;
        }

        var infraFiles = Directory.EnumerateFiles(Path.Combine(root, "infra"), "compose*.yml")
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "infra", "env")));
        foreach (var file in infraFiles)
        {
            foreach (Match match in ProviderVariable.Matches(File.ReadAllText(file)))
            {
                var key = EmbeddingConfiguration.SectionName + ":" + match.Groups["key"].Value;
                var value = match.Groups["value"].Value;
                using var host = BuildHost(new Dictionary<string, string?> { [key] = value });

                var act = () => host.StartAsync(TestContext.Current.CancellationToken);
                await act.Should().NotThrowAsync($"{Path.GetFileName(file)} sets {key}={value}");
                await host.StopAsync(TestContext.Current.CancellationToken);
                infraVariables++;
            }
        }

        settingsFiles.Should().BeGreaterThan(1, "the scan must find the appsettings files, or this proves nothing");
        infraVariables.Should().BePositive("the scan must find Embedding__Provider in infra/, or this proves nothing");
    }

    private static TheoryData<string, string> Combine(params string[] values)
    {
        var data = new TheoryData<string, string>();
        foreach (var key in Keys)
        {
            foreach (var value in values)
            {
                data.Add(key, value);
            }
        }

        return data;
    }

    private static ServiceProvider BuildServices(Dictionary<string, string?> values)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddVectorSearchServices(configuration);
        return services.BuildServiceProvider();
    }

    private static IHost BuildHost(Dictionary<string, string?> values)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Production" });
        builder.Configuration.AddInMemoryCollection(values);
        builder.Services.AddVectorSearchServices(builder.Configuration);
        return builder.Build();
    }
}
