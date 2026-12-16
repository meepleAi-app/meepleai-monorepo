using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.Tests.Constants;
using Xunit;
using FluentAssertions;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Domain.Entities;

/// <summary>
/// Unit tests for PlaygroundTestScenario aggregate root.
/// Issue #4396: PlaygroundTestScenario Entity + CRUD
/// </summary>
[Trait("Category", TestCategories.Unit)]
public class PlaygroundTestScenarioTests
{
    private static List<ScenarioMessage> CreateValidMessages() =>
    [
        new ScenarioMessage { Role = "user", Content = "What are the rules for Catan?" }
    ];

    [Fact]
    public void Create_WithValidInput_ReturnsScenario()
    {
        // Arrange & Act
        var scenario = PlaygroundTestScenario.Create(
            "Test Scenario",
            "A test description",
            ScenarioCategory.Greeting,
            CreateValidMessages(),
            Guid.NewGuid());

        // Assert
        scenario.Id.Should().NotBe(Guid.Empty);
        scenario.Name.Should().Be("Test Scenario");
        scenario.Description.Should().Be("A test description");
        scenario.Category.Should().Be(ScenarioCategory.Greeting);
        scenario.Messages.Should().ContainSingle();
        scenario.IsActive.Should().BeTrue();
        scenario.ExpectedOutcome.Should().BeNull();
        scenario.AgentDefinitionId.Should().BeNull();
        scenario.Tags.Should().BeEmpty();
    }

    [Fact]
    public void Create_WithAllFields_SetsProperties()
    {
        var agentId = Guid.NewGuid();
        var createdBy = Guid.NewGuid();
        var tags = new List<string> { "rules", "catan" };

        var scenario = PlaygroundTestScenario.Create(
            "Full Scenario",
            "Full description",
            ScenarioCategory.RulesQuery,
            CreateValidMessages(),
            createdBy,
            "Should answer with setup rules",
            agentId,
            tags);

        scenario.Name.Should().Be("Full Scenario");
        scenario.Category.Should().Be(ScenarioCategory.RulesQuery);
        scenario.ExpectedOutcome.Should().Be("Should answer with setup rules");
        scenario.AgentDefinitionId.Should().Be(agentId);
        scenario.CreatedBy.Should().Be(createdBy);
        scenario.Tags.Count.Should().Be(2);
        scenario.Tags.Should().Contain("rules");
    }

    [Fact]
    public void Create_TrimsWhitespace()
    {
        var scenario = PlaygroundTestScenario.Create(
            "  Trimmed Name  ",
            "  Trimmed Description  ",
            ScenarioCategory.Custom,
            CreateValidMessages(),
            Guid.NewGuid(),
            "  Trimmed Outcome  ");

        scenario.Name.Should().Be("Trimmed Name");
        scenario.Description.Should().Be("Trimmed Description");
        scenario.ExpectedOutcome.Should().Be("Trimmed Outcome");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithInvalidName_ThrowsArgumentException(string? name)
    {
        Action act = () =>
            PlaygroundTestScenario.Create(
                name!, "desc", ScenarioCategory.Greeting,
                CreateValidMessages(), Guid.NewGuid());
        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithInvalidDescription_ThrowsArgumentException(string? description)
    {
        Action act = () =>
            PlaygroundTestScenario.Create(
                "Name", description!, ScenarioCategory.Greeting,
                CreateValidMessages(), Guid.NewGuid());
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Create_WithNullMessages_ThrowsArgumentNullException()
    {
        Action act = () =>
            PlaygroundTestScenario.Create(
                "Name", "Desc", ScenarioCategory.Greeting,
                null!, Guid.NewGuid());
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Create_WithEmptyMessages_ThrowsArgumentException()
    {
        Action act = () =>
            PlaygroundTestScenario.Create(
                "Name", "Desc", ScenarioCategory.Greeting,
                new List<ScenarioMessage>(), Guid.NewGuid());
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Update_ChangesProperties()
    {
        var scenario = PlaygroundTestScenario.Create(
            "Original", "Original desc", ScenarioCategory.Greeting,
            CreateValidMessages(), Guid.NewGuid());

        var newMessages = new List<ScenarioMessage>
        {
            new() { Role = "user", Content = "New question" },
            new() { Role = "assistant", Content = "New answer" }
        };

        scenario.Update(
            "Updated", "Updated desc", ScenarioCategory.MultiTurn,
            newMessages, "Expected output", new List<string> { "tag1" });

        scenario.Name.Should().Be("Updated");
        scenario.Description.Should().Be("Updated desc");
        scenario.Category.Should().Be(ScenarioCategory.MultiTurn);
        scenario.Messages.Count.Should().Be(2);
        scenario.ExpectedOutcome.Should().Be("Expected output");
        scenario.Tags.Should().ContainSingle();
        scenario.UpdatedAt.Should().NotBeNull();
    }

    [Fact]
    public void Update_WithInvalidName_ThrowsArgumentException()
    {
        var scenario = PlaygroundTestScenario.Create(
            "Name", "Desc", ScenarioCategory.Greeting,
            CreateValidMessages(), Guid.NewGuid());

        Action act = () =>
            scenario.Update("", "Desc", ScenarioCategory.Greeting,
                CreateValidMessages(), null, null);
        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Deactivate_SetsIsActiveFalse()
    {
        var scenario = PlaygroundTestScenario.Create(
            "Name", "Desc", ScenarioCategory.Greeting,
            CreateValidMessages(), Guid.NewGuid());
        scenario.IsActive.Should().BeTrue();

        scenario.Deactivate();

        scenario.IsActive.Should().BeFalse();
        scenario.UpdatedAt.Should().NotBeNull();
    }

    [Fact]
    public void Activate_SetsIsActiveTrue()
    {
        var scenario = PlaygroundTestScenario.Create(
            "Name", "Desc", ScenarioCategory.Greeting,
            CreateValidMessages(), Guid.NewGuid());
        scenario.Deactivate();
        scenario.IsActive.Should().BeFalse();

        scenario.Activate();

        scenario.IsActive.Should().BeTrue();
    }

    [Fact]
    public void BindToAgent_SetsAgentDefinitionId()
    {
        var scenario = PlaygroundTestScenario.Create(
            "Name", "Desc", ScenarioCategory.Greeting,
            CreateValidMessages(), Guid.NewGuid());
        var agentId = Guid.NewGuid();

        scenario.BindToAgent(agentId);

        scenario.AgentDefinitionId.Should().Be(agentId);
        scenario.UpdatedAt.Should().NotBeNull();
    }

    [Fact]
    public void UnbindFromAgent_ClearsAgentDefinitionId()
    {
        var scenario = PlaygroundTestScenario.Create(
            "Name", "Desc", ScenarioCategory.Greeting,
            CreateValidMessages(), Guid.NewGuid(),
            agentDefinitionId: Guid.NewGuid());
        scenario.AgentDefinitionId.Should().NotBeNull();

        scenario.UnbindFromAgent();

        scenario.AgentDefinitionId.Should().BeNull();
        scenario.UpdatedAt.Should().NotBeNull();
    }

    [Fact]
    public void Messages_WithEmptyJson_ReturnsEmptyList()
    {
        var scenario = PlaygroundTestScenario.Create(
            "Name", "Desc", ScenarioCategory.Greeting,
            CreateValidMessages(), Guid.NewGuid());

        // The Messages property should return the deserialized list
        scenario.Messages.Should().NotBeNull();
        scenario.Messages.Should().ContainSingle();
        scenario.Messages[0].Role.Should().Be("user");
    }

    [Fact]
    public void Tags_WithNullInput_ReturnsEmptyList()
    {
        var scenario = PlaygroundTestScenario.Create(
            "Name", "Desc", ScenarioCategory.Greeting,
            CreateValidMessages(), Guid.NewGuid(),
            tags: null);

        scenario.Tags.Should().NotBeNull();
        scenario.Tags.Should().BeEmpty();
    }

    [Fact]
    public void ScenarioCategory_HasExpectedValues()
    {
        ((int)ScenarioCategory.Greeting).Should().Be(0);
        ((int)ScenarioCategory.RulesQuery).Should().Be(1);
        ((int)ScenarioCategory.Recommendation).Should().Be(2);
        ((int)ScenarioCategory.MultiTurn).Should().Be(3);
        ((int)ScenarioCategory.EdgeCase).Should().Be(4);
        ((int)ScenarioCategory.StressTest).Should().Be(5);
        ((int)ScenarioCategory.RagValidation).Should().Be(6);
        ((int)ScenarioCategory.Custom).Should().Be(7);
    }

    // #5387: Update checked only the name. A direct request could save an empty list, a role outside the three, an
    // undefined category, an empty description: the same rules as Create now.
    public static TheoryData<string, List<ScenarioMessage>?, ScenarioCategory, string> RefusedUpdates => new()
    {
        { "no messages", [], ScenarioCategory.RulesQuery, "A description" },
        { "a null message", [null!], ScenarioCategory.RulesQuery, "A description" },
        // With a user message beside it: alone, the role would be refused as "no user message", not as unknown.
        { "an unknown role", [new ScenarioMessage { Role = "narrator", Content = "Once upon a time" }, new ScenarioMessage { Role = "user", Content = "And then?" }], ScenarioCategory.RulesQuery, "A description" },
        { "an empty message", [new ScenarioMessage { Role = "user", Content = "  " }], ScenarioCategory.RulesQuery, "A description" },
        { "an undefined category", CreateValidMessages(), (ScenarioCategory)99, "A description" },
        { "an empty description", CreateValidMessages(), ScenarioCategory.RulesQuery, " " },
        { "no user message", [new ScenarioMessage { Role = "system", Content = "Answer briefly" }], ScenarioCategory.RulesQuery, "A description" },
    };

    [Theory]
    [MemberData(nameof(RefusedUpdates))]
    [Trait("Issue", "5387")]
    public void Update_RefusesWhatCreateRefuses(string what, List<ScenarioMessage>? messages, ScenarioCategory category, string description)
    {
        var scenario = PlaygroundTestScenario.Create("Test Scenario", "A test description", ScenarioCategory.Greeting, CreateValidMessages(), Guid.NewGuid());

        scenario.Invoking(s => s.Update("Test Scenario", description, category, messages!, null, null))
            .Should().Throw<ArgumentException>(what);
        scenario.Description.Should().Be("A test description", "a refused update changes nothing");
    }

    [Fact]
    [Trait("Issue", "5387")]
    public void Create_RefusesAnUndefinedCategory_AndAnUnknownRole()
    {
        var create = (ScenarioCategory category, string role) => PlaygroundTestScenario.Create(
            "Test Scenario", "A description", category,
            [new ScenarioMessage { Role = role, Content = "Hi" }, new ScenarioMessage { Role = "user", Content = "Hi" }], Guid.NewGuid());

        create.Invoking(c => c((ScenarioCategory)99, "user")).Should().Throw<ArgumentException>();
        create.Invoking(c => c(ScenarioCategory.Greeting, "narrator")).Should().Throw<ArgumentException>();
    }

    [Fact]
    [Trait("Issue", "5387")]
    public void ANullTag_IsRefused_OnCreateAndUpdate()
    {
        var scenario = PlaygroundTestScenario.Create("Test Scenario", "A test description", ScenarioCategory.Greeting, CreateValidMessages(), Guid.NewGuid());

        scenario.Invoking(s => s.Update("Test Scenario", "A test description", ScenarioCategory.Greeting, CreateValidMessages(), null, ["rules", null!]))
            .Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => PlaygroundTestScenario.Create(
                "Test Scenario", "A test description", ScenarioCategory.Greeting, CreateValidMessages(), Guid.NewGuid(), tags: ["rules", null!]))
            .Should().Throw<ArgumentException>();
    }

    [Fact]
    [Trait("Issue", "5387")]
    public void Create_RefusesAScenarioWithoutAUserMessage()
    {
        FluentActions.Invoking(() => PlaygroundTestScenario.Create(
                "Test Scenario", "A test description", ScenarioCategory.Greeting,
                [new ScenarioMessage { Role = "assistant", Content = "Hello" }], Guid.NewGuid()))
            .Should().Throw<ArgumentException>().WithMessage("*user message*");
    }

    [Fact]
    [Trait("Issue", "5387")]
    public void Roles_AreStoredLowercase()
    {
        var scenario = PlaygroundTestScenario.Create(
            "Test Scenario", "A description", ScenarioCategory.Greeting,
            [new ScenarioMessage { Role = " System ", Content = "Be brief" }, new ScenarioMessage { Role = "USER", Content = "Hi" }],
            Guid.NewGuid());

        scenario.Messages.Select(m => m.Role).Should().Equal("system", "user");
    }
}
