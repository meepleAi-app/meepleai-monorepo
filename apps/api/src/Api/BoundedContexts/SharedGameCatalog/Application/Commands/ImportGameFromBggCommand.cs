using Api.SharedKernel.Application.Interfaces;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Commands;

/// <summary>
/// Command to import a board game from BoardGameGeek into the SharedGameCatalog.
/// Creates a new SharedGame in Draft status with metadata fetched from BGG API.
/// </summary>
/// <param name="BggId">BoardGameGeek game ID to import</param>
/// <param name="UserId">ID of the user performing the import (will be set as CreatedBy). <c>null</c> è il sistema
/// (#5515): la coda d'import passa <c>null</c> quando chi ha messo il gioco in coda ha cancellato l'account, e l'import
/// procede con il gioco senza autore. Non è mai <see cref="Guid.Empty"/>. Le rotte HTTP passano sempre l'utente.</param>
/// <param name="AutoPublish">When true, immediately quick-publishes the game after creation</param>
public record ImportGameFromBggCommand(int BggId, Guid? UserId, bool AutoPublish = false) : ICommand<Guid>;
