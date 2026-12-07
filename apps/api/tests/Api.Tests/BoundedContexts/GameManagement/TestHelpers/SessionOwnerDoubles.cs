using Api.BoundedContexts.GameManagement.Domain.Entities;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Moq;

namespace Api.Tests.BoundedContexts.GameManagement.TestHelpers;

/// <summary>
/// Issue #5236 — i gestori dello stato di gioco (e del ledger) chiedono a
/// <see cref="IGameSessionRepository"/> chi ha creato la sessione prima di leggere o scrivere lo stato.
/// Questo doppio conosce UNA sessione, creata da <c>ownerId</c> (NULL = senza proprietario): ogni altro
/// id è una sessione inesistente.
/// </summary>
internal static class SessionOwnerDoubles
{
    /// <summary>Il creatore delle sessioni dei test: il chiamante a cui il gestore deve rispondere.</summary>
    public static Guid Creator => GameSessionBuilder.DefaultCreatedByUserId;

    /// <summary>Un utente autenticato che non è il creatore.</summary>
    public static readonly Guid Stranger = Guid.Parse("22222222-2222-2222-2222-222222222222");

    public static Mock<IGameSessionRepository> RepositoryWith(Guid gameSessionId, Guid? ownerId)
    {
        var mock = new Mock<IGameSessionRepository>();
        GameSession session = new GameSessionBuilder()
            .WithId(gameSessionId)
            .WithCreatedByUserId(ownerId)
            .Build();
        mock.Setup(r => r.GetByIdAsync(gameSessionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(session);
        return mock;
    }
}
