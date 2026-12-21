using Api.BoundedContexts.KnowledgeBase.Application.Commands.PlaygroundTestScenario;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Npgsql;
using Xunit;

namespace Api.Tests.BoundedContexts.KnowledgeBase.Application.Commands;

/// <summary>
/// #5387 — two saves of the same name at the same moment both pass the check before the save; the unique index refuses
/// the second, and that refusal is the same 409 as the check's, not a 500. Here the check finds the name free and the
/// save is refused, which is what the second of the two sees.
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5387")]
public sealed class PlaygroundScenarioNameRaceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Create_AUniqueViolationAtTheSave_IsTheNameTaken409()
    {
        var repository = RepositoryWhoseSaveIsRefusedWith("23505");
        var handler = new CreatePlaygroundTestScenarioCommandHandler(
            repository.Object, NullLogger<CreatePlaygroundTestScenarioCommandHandler>.Instance);

        var refused = await handler.Invoking(h => h.Handle(Create(), Ct)).Should().ThrowAsync<ConflictException>();

        refused.Which.ErrorCode.Should().Be(CreatePlaygroundTestScenarioCommandHandler.NameTakenCode);
        refused.Which.InnerException.Should().BeOfType<DbUpdateException>();
    }

    [Fact]
    public async Task Update_AUniqueViolationAtTheSave_IsTheNameTaken409()
    {
        var repository = RepositoryWhoseSaveIsRefusedWith("23505");
        var scenario = PlaygroundTestScenario.Create("Catan setup", "How the board is set up", ScenarioCategory.Custom, UserMessage(), Guid.NewGuid());
        repository.Setup(r => r.GetByIdAsync(scenario.Id, It.IsAny<CancellationToken>())).ReturnsAsync(scenario);
        var handler = new UpdatePlaygroundTestScenarioCommandHandler(
            repository.Object, NullLogger<UpdatePlaygroundTestScenarioCommandHandler>.Instance);

        var refused = await handler.Invoking(h => h.Handle(Update(scenario.Id), Ct)).Should().ThrowAsync<ConflictException>();

        refused.Which.ErrorCode.Should().Be(CreatePlaygroundTestScenarioCommandHandler.NameTakenCode);
    }

    [Fact]
    public async Task AnotherDatabaseFailure_IsNotTakenForANameConflict()
    {
        var repository = RepositoryWhoseSaveIsRefusedWith("57P01");
        var handler = new CreatePlaygroundTestScenarioCommandHandler(
            repository.Object, NullLogger<CreatePlaygroundTestScenarioCommandHandler>.Instance);

        await handler.Invoking(h => h.Handle(Create(), Ct)).Should().ThrowAsync<DbUpdateException>();
    }

    private static Mock<IPlaygroundTestScenarioRepository> RepositoryWhoseSaveIsRefusedWith(string sqlState)
    {
        var refusal = new DbUpdateException("save refused", new PostgresException("refused", "ERROR", "ERROR", sqlState));
        var repository = new Mock<IPlaygroundTestScenarioRepository>();
        repository.Setup(r => r.NameIsTakenAsync(It.IsAny<string>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);
        repository.Setup(r => r.AddAsync(It.IsAny<PlaygroundTestScenario>(), It.IsAny<CancellationToken>())).ThrowsAsync(refusal);
        repository.Setup(r => r.UpdateAsync(It.IsAny<PlaygroundTestScenario>(), It.IsAny<CancellationToken>())).ThrowsAsync(refusal);
        return repository;
    }

    private static List<ScenarioMessage> UserMessage() => [new ScenarioMessage { Role = "user", Content = "How do I set up the board?" }];

    private static CreatePlaygroundTestScenarioCommand Create() =>
        new(Name: "Catan setup", Description: "How the board is set up", Category: ScenarioCategory.Custom, Messages: UserMessage(), CreatedBy: Guid.NewGuid());

    private static UpdatePlaygroundTestScenarioCommand Update(Guid id) =>
        new(Id: id, Name: "Catan setup", Description: "How the board is set up", Category: ScenarioCategory.Custom, Messages: UserMessage());
}
