using Api.Infrastructure.DomainEventLog;
using Api.Infrastructure.DomainEventOutbox;
using Api.SharedKernel.Domain.Interfaces;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Unit.Infrastructure.DomainEventOutbox;

/// <summary>
/// Issue #1535 T2 — resolver lookup contract. Asserts that registry aliases beat
/// CLR FullNames, that FullName resolution works for unregistered events, and
/// that unknown identifiers cleanly return null (processor maps to Failed).
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Infrastructure")]
public sealed class DomainEventTypeResolverTests
{
    private static readonly IDomainEventTypeResolver Resolver = new DomainEventTypeResolver();

    [Fact]
    public void Resolves_registered_event_by_registry_alias()
    {
        // Every alias in the registry resolves to its CLR type. Since #5327 the registry is a
        // FrozenDictionary, whose order is not the order of the source: one entry picked with First()
        // would be a different one from run to run, so all of them are checked.
        EventTypeRegistry.AliasByType.Should().NotBeEmpty(
            "the resolver tests assume the registry is non-empty (#661 already registered events)");

        foreach (var (clrType, alias) in EventTypeRegistry.AliasByType)
        {
            Resolver.Resolve(alias).Should().Be(clrType, "alias '{0}' is registered for {1}", alias, clrType.Name);
        }
    }

    [Fact]
    public void Resolves_unregistered_event_by_clr_fullname()
    {
        // Any concrete event of the Api assembly the registry does not list. This test named
        // PdfStateChangedEvent until #5327, but #2245 had registered it, so it resolved a registered
        // event by FullName and no longer covered the fallback it is named after.
        var unregisteredType = typeof(IDomainEvent).Assembly.GetTypes()
            .Where(t => typeof(IDomainEvent).IsAssignableFrom(t))
            .Where(t => t is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false })
            .Where(t => !EventTypeRegistry.AliasByType.ContainsKey(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .FirstOrDefault();

        unregisteredType.Should().NotBeNull("setup: the Api assembly has events the registry does not list");

        var resolved = Resolver.Resolve(unregisteredType!.FullName!);

        resolved.Should().Be(unregisteredType);
    }

    [Fact]
    public void Returns_null_for_unknown_alias()
    {
        Resolver.Resolve("never.registered.event").Should().BeNull();
    }

    [Fact]
    public void Returns_null_for_unknown_fullname()
    {
        Resolver.Resolve("Api.Some.Removed.Or.Renamed.Type").Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Returns_null_for_empty_or_whitespace(string input)
    {
        Resolver.Resolve(input).Should().BeNull();
    }
}
