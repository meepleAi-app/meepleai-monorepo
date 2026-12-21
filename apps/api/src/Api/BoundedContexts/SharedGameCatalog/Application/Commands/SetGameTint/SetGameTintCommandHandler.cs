using Api.BoundedContexts.SharedGameCatalog.Application.Services;
using Api.BoundedContexts.SharedGameCatalog.Domain.Repositories;
using Api.Middleware.Exceptions;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;

namespace Api.BoundedContexts.SharedGameCatalog.Application.Commands.SetGameTint;

/// <summary>
/// #5305: salva la tinta scelta per un gioco del catalogo, poi svuota la cache del dettaglio e delle liste,
/// come <c>SetRagPublicAccessCommandHandler</c>.
/// </summary>
internal sealed class SetGameTintCommandHandler : ICommandHandler<SetGameTintCommand>
{
    private readonly ISharedGameRepository _sharedGameRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ISharedGameCacheInvalidator _cacheInvalidator;
    private readonly ILogger<SetGameTintCommandHandler> _logger;

    public SetGameTintCommandHandler(
        ISharedGameRepository sharedGameRepository,
        IUnitOfWork unitOfWork,
        ISharedGameCacheInvalidator cacheInvalidator,
        ILogger<SetGameTintCommandHandler> logger)
    {
        _sharedGameRepository = sharedGameRepository ?? throw new ArgumentNullException(nameof(sharedGameRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _cacheInvalidator = cacheInvalidator ?? throw new ArgumentNullException(nameof(cacheInvalidator));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task Handle(SetGameTintCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var game = await _sharedGameRepository.GetByIdAsync(command.SharedGameId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException($"SharedGame {command.SharedGameId} not found");

        game.SetTintOverride(command.Tint);
        _sharedGameRepository.Update(game);
        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Dopo il salvataggio, mai prima: vedi ISharedGameCacheInvalidator.
        await _cacheInvalidator.EvictDetailAndListAsync(command.SharedGameId, cancellationToken).ConfigureAwait(false);

        _logger.LogInformation(
            "Set tint of SharedGame {SharedGameId} to {Tint}",
            command.SharedGameId, command.Tint?.ToString() ?? "automatic");
    }
}
