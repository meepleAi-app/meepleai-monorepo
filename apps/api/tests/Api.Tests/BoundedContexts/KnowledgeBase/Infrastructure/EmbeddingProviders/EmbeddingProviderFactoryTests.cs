using Api.BoundedContexts.KnowledgeBase.Infrastructure.EmbeddingProviders;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.EmbeddingProviders.Providers;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;
using Api.Tests.Constants;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Infrastructure.EmbeddingProviders;

/// <summary>
/// Unit tests for EmbeddingProviderFactory.
/// ADR-016 Phase 2: Multi-provider embedding abstraction.
/// Tests factory creation, primary/fallback provider selection, and error handling.
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class EmbeddingProviderFactoryTests : IDisposable
{
    private readonly Mock<IHttpClientFactory> _httpClientFactoryMock;
    private readonly Mock<ILoggerFactory> _loggerFactoryMock;
    private readonly HttpClient _defaultHttpClient;
    private bool _disposed;

    public EmbeddingProviderFactoryTests()
    {
        _httpClientFactoryMock = new Mock<IHttpClientFactory>();
        _loggerFactoryMock = new Mock<ILoggerFactory>();
        _defaultHttpClient = new HttpClient();

        // Setup default HTTP client
        _httpClientFactoryMock
            .Setup(x => x.CreateClient(It.IsAny<string>()))
            .Returns(_defaultHttpClient);

        // Setup logger factory to return null loggers (safe for testing)
        _loggerFactoryMock
            .Setup(x => x.CreateLogger(It.IsAny<string>()))
            .Returns(Mock.Of<ILogger>());
    }

    /// <summary>
    /// FIX: Dispose HttpClient to prevent socket exhaustion in test suites.
    /// </summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!_disposed && disposing)
        {
            _defaultHttpClient.Dispose();
            _disposed = true;
        }
    }
    [Fact]
    public void Constructor_WithValidDependencies_CreatesInstance()
    {
        // Arrange
        var config = CreateDefaultConfiguration();

        // Act
        var factory = new EmbeddingProviderFactory(
            _httpClientFactoryMock.Object,
            _loggerFactoryMock.Object,
            Options.Create(config));

        // Assert
        factory.Should().NotBeNull();
    }

    [Fact]
    public void Constructor_WithNullHttpClientFactory_ThrowsArgumentNullException()
    {
        // Arrange
        var config = CreateDefaultConfiguration();

        // Act
        Action act = () => new EmbeddingProviderFactory(
            null!,
            _loggerFactoryMock.Object,
            Options.Create(config));

        // Assert
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("httpClientFactory");
    }

    [Fact]
    public void Constructor_WithNullLoggerFactory_ThrowsArgumentNullException()
    {
        // Arrange
        var config = CreateDefaultConfiguration();

        // Act
        Action act = () => new EmbeddingProviderFactory(
            _httpClientFactoryMock.Object,
            null!,
            Options.Create(config));

        // Assert
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("loggerFactory");
    }

    [Fact]
    public void Constructor_WithNullConfiguration_ThrowsArgumentNullException()
    {
        // Act
        Action act = () => new EmbeddingProviderFactory(
            _httpClientFactoryMock.Object,
            _loggerFactoryMock.Object,
            null!);

        // Assert
        act.Should().Throw<ArgumentNullException>()
            .WithParameterName("config");
    }
    [Fact]
    public void GetPrimaryProvider_WithExternalConfig_ReturnsExternalProvider()
    {
        // Arrange
        var config = CreateDefaultConfiguration();
        config.Provider = EmbeddingProviderType.External;

        var factory = new EmbeddingProviderFactory(
            _httpClientFactoryMock.Object,
            _loggerFactoryMock.Object,
            Options.Create(config));

        // Act
        var provider = factory.GetPrimaryProvider();

        // Assert
        provider.Should().BeOfType<HttpEmbeddingProvider>();
        provider.ProviderName.Should().Be("External");
        _httpClientFactoryMock.Verify(x => x.CreateClient("EmbeddingService"), Times.Once);
    }

    [Theory]
    [InlineData(EmbeddingProviderType.OllamaNomic)]
    [InlineData(EmbeddingProviderType.OllamaMxbai)]
    public void GetPrimaryProvider_WithOllamaConfig_ReturnsOllamaProvider(EmbeddingProviderType providerType)
    {
        // Arrange
        var config = CreateDefaultConfiguration();
        config.Provider = providerType;
        config.OllamaUrl = "http://localhost:11434";

        var factory = new EmbeddingProviderFactory(
            _httpClientFactoryMock.Object,
            _loggerFactoryMock.Object,
            Options.Create(config));

        // Act
        var provider = factory.GetPrimaryProvider();

        // Assert
        provider.Should().NotBeNull();
        provider.ProviderName.Should().Be("Ollama");
    }

    /// <summary>
    /// #5469: the numbers of the removed providers (0, 1, 4) bind but carry no member. The startup validation stops them
    /// first; if one got here anyway, the factory refuses it instead of creating a provider.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    public void CreateProvider_WithTheNumberOfARemovedProvider_Throws(int removed)
    {
        // Arrange
        var factory = new EmbeddingProviderFactory(
            _httpClientFactoryMock.Object,
            _loggerFactoryMock.Object,
            Options.Create(CreateDefaultConfiguration()));

        // Act
        var act = () => factory.CreateProvider((EmbeddingProviderType)removed);

        // Assert
        act.Should().Throw<ArgumentException>().WithParameterName("type");
        _httpClientFactoryMock.Verify(x => x.CreateClient(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public void GetPrimaryProvider_CalledMultipleTimes_ReturnsProviderWithSameConfiguration()
    {
        // Arrange
        var config = CreateDefaultConfiguration();
        config.Provider = EmbeddingProviderType.OllamaNomic;

        var factory = new EmbeddingProviderFactory(
            _httpClientFactoryMock.Object,
            _loggerFactoryMock.Object,
            Options.Create(config));

        // Act
        var provider1 = factory.GetPrimaryProvider();
        var provider2 = factory.GetPrimaryProvider();

        // Assert - Factory creates new instances but with same configuration
        provider1.ProviderName.Should().Be(provider2.ProviderName);
        provider1.ModelName.Should().Be(provider2.ModelName);
        provider1.Dimensions.Should().Be(provider2.Dimensions);
    }
    [Fact]
    public void GetFallbackProvider_WithFallbackConfigured_ReturnsFallbackProvider()
    {
        // Arrange
        var config = CreateDefaultConfiguration();
        config.Provider = EmbeddingProviderType.OllamaNomic;
        config.FallbackProvider = EmbeddingProviderType.External;

        var factory = new EmbeddingProviderFactory(
            _httpClientFactoryMock.Object,
            _loggerFactoryMock.Object,
            Options.Create(config));

        // Act
        var fallbackProvider = factory.GetFallbackProvider();

        // Assert
        fallbackProvider.Should().NotBeNull();
        fallbackProvider!.ProviderName.Should().Be("External");
    }

    [Fact]
    public void GetFallbackProvider_WithNoFallbackConfigured_ReturnsNull()
    {
        // Arrange
        var config = CreateDefaultConfiguration();
        config.Provider = EmbeddingProviderType.OllamaNomic;
        config.FallbackProvider = null;

        var factory = new EmbeddingProviderFactory(
            _httpClientFactoryMock.Object,
            _loggerFactoryMock.Object,
            Options.Create(config));

        // Act
        var fallbackProvider = factory.GetFallbackProvider();

        // Assert
        fallbackProvider.Should().BeNull();
    }

    [Fact]
    public void GetFallbackProvider_WithFallbackDisabled_ReturnsNull()
    {
        // Arrange
        var config = CreateDefaultConfiguration();
        config.Provider = EmbeddingProviderType.OllamaNomic;
        config.FallbackProvider = EmbeddingProviderType.External;
        config.EnableFallback = false;

        var factory = new EmbeddingProviderFactory(
            _httpClientFactoryMock.Object,
            _loggerFactoryMock.Object,
            Options.Create(config));

        // Act
        var fallbackProvider = factory.GetFallbackProvider();

        // Assert
        fallbackProvider.Should().BeNull();
    }
    [Theory]
    [InlineData(EmbeddingProviderType.OllamaNomic, 768)]
    [InlineData(EmbeddingProviderType.OllamaMxbai, 1024)]
    [InlineData(EmbeddingProviderType.External, 1024)]
    public void GetPrimaryProvider_ReturnsCorrectDimensions(
        EmbeddingProviderType providerType,
        int expectedDimensions)
    {
        // Arrange
        var config = CreateDefaultConfiguration();
        config.Provider = providerType;

        var factory = new EmbeddingProviderFactory(
            _httpClientFactoryMock.Object,
            _loggerFactoryMock.Object,
            Options.Create(config));

        // Act
        var provider = factory.GetPrimaryProvider();

        // Assert
        provider.Dimensions.Should().Be(expectedDimensions);
    }

    [Theory]
    [InlineData(EmbeddingProviderType.OllamaNomic, "nomic-embed-text")]
    [InlineData(EmbeddingProviderType.OllamaMxbai, "mxbai-embed-large")]
    [InlineData(EmbeddingProviderType.External, "intfloat/multilingual-e5-large")]
    public void GetPrimaryProvider_ReturnsCorrectModelName(
        EmbeddingProviderType providerType,
        string expectedModelName)
    {
        // Arrange
        var config = CreateDefaultConfiguration();
        config.Provider = providerType;

        var factory = new EmbeddingProviderFactory(
            _httpClientFactoryMock.Object,
            _loggerFactoryMock.Object,
            Options.Create(config));

        // Act
        var provider = factory.GetPrimaryProvider();

        // Assert
        provider.ModelName.Should().Be(expectedModelName);
    }
    [Theory]
    [InlineData(EmbeddingProviderType.OllamaNomic)]
    [InlineData(EmbeddingProviderType.External)]
    public void GetPrimaryProvider_WithCustomDimensions_UsesConfiguredDimensions(EmbeddingProviderType providerType)
    {
        // Arrange
        var config = CreateDefaultConfiguration();
        config.Provider = providerType;
        config.Dimensions = 512; // Override the provider default

        var factory = new EmbeddingProviderFactory(
            _httpClientFactoryMock.Object,
            _loggerFactoryMock.Object,
            Options.Create(config));

        // Act
        var provider = factory.GetPrimaryProvider();

        // Assert
        provider.Dimensions.Should().Be(512);
    }

    [Theory]
    [InlineData(EmbeddingProviderType.OllamaMxbai)]
    [InlineData(EmbeddingProviderType.External)]
    public void GetPrimaryProvider_WithCustomModel_UsesConfiguredModel(EmbeddingProviderType providerType)
    {
        // Arrange
        var config = CreateDefaultConfiguration();
        config.Provider = providerType;
        config.Model = "custom-model-name";

        var factory = new EmbeddingProviderFactory(
            _httpClientFactoryMock.Object,
            _loggerFactoryMock.Object,
            Options.Create(config));

        // Act
        var provider = factory.GetPrimaryProvider();

        // Assert
        provider.ModelName.Should().Be("custom-model-name");
    }
    private static EmbeddingConfiguration CreateDefaultConfiguration()
    {
        return new EmbeddingConfiguration
        {
            Provider = EmbeddingProviderType.OllamaNomic,
            BatchSize = 10,
            MaxRetries = 3,
            TimeoutSeconds = 60,
            EnableFallback = true,
            OllamaUrl = "http://localhost:11434"
        };
    }
}
