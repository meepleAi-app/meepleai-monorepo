using System.Text.Json;
using Api.BoundedContexts.KnowledgeBase.Application.Services;
using Api.BoundedContexts.KnowledgeBase.Domain.Services;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.DependencyInjection;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Scheduling;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Services;

/// <summary>
/// #5476 D5: the <c>user_id</c> of the OpenRouter JSONL file is the keyed pseudonym of <see cref="LogUserIdPseudonym"/>,
/// with the same key as the database pseudonyms. Until #5476 it was the SHA-256 of the bare id: anyone holding the
/// users table could match every line to a person.
/// </summary>
/// <remarks>The criterion is the line written to disk, read back after the logger has flushed it.</remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5476")]
public sealed class OpenRouterFileLoggerPseudonymTests : IDisposable
{
    private const string ServerKey = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";
    private static readonly Guid UserId = Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301");

    /// <summary>
    /// HMAC-SHA256 of <see cref="UserId"/> under <see cref="ServerKey"/>, first eight bytes in hex, computed outside the
    /// code under test (Python <c>hmac</c>): comparing with <see cref="LogUserIdPseudonym"/> would pass even if both were
    /// wrong in the same way.
    /// </summary>
    private const string ExpectedPseudonym = "564883b5d3fad2ec";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "meepleai-tests", "openrouter-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void TheLine_CarriesTheKeyedPseudonym()
    {
        Directory.CreateDirectory(_directory);
        using (var logger = new OpenRouterFileLogger(_directory, ServerKey))
        {
            Log(logger);
        }

        WrittenUserIds().Should().Equal(ExpectedPseudonym);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void ALoggerWithoutAKey_IsRefused(string key)
    {
        var act = () => new OpenRouterFileLogger(_directory, key);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void TheRegisteredLogger_UsesTheConfiguredKey()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            // With the CR of a file saved with CRLF: the logger must use the key the policy cleaned, the one the
            // database job uses too, not the raw value of the configuration.
            [LlmRequestLogPseudonymizationOptions.SectionName + ":Salt"] = ServerKey + "\r",
            ["OPENROUTER_LOG_PATH"] = _directory,
        }).Build());
        services.AddSingleton<IHostEnvironment>(new FakeHostEnvironment("Production"));
        services.AddKnowledgeBaseServices();

        using (var provider = services.BuildServiceProvider())
        {
            Log(provider.GetRequiredService<IOpenRouterFileLogger>());
        }

        WrittenUserIds().Should().Equal(ExpectedPseudonym);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static void Log(IOpenRouterFileLogger logger) =>
        logger.LogRequest("req-1", "model", "provider", "Manual", UserId, 10, 5, 0.001m, 120, true, false, null);

    private List<string?> WrittenUserIds() =>
        Directory.GetFiles(_directory, "openrouter-*.log")
            .SelectMany(File.ReadAllLines)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line =>
            {
                using var doc = JsonDocument.Parse(line);
                return doc.RootElement.GetProperty("Properties").GetProperty("OpenRouterRequest").GetProperty("user_id").GetString();
            })
            .ToList();

    private sealed class FakeHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;

        public string ApplicationName { get; set; } = "Api.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
