using Api.BoundedContexts.Authentication.Application.Queries;
using Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Models;
using Api.BoundedContexts.GameManagement.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Application.Queries;
using Api.Middleware.Exceptions;
using Api.Models;
using Api.Services;
using Api.SharedKernel.Application.Interfaces;
using Api.SharedKernel.Infrastructure.Persistence;
using MediatR;

namespace Api.BoundedContexts.GameManagement.Application.Commands.LiveSessions;

/// <summary>
/// Handles GenerateSetupChecklistCommand.
/// 1. Checks SetupWizard feature flag
/// 2. Loads session from repository
/// 3. Streams setup guide from KnowledgeBase via RAG
/// 4. Converts streamed steps into SetupChecklistData
/// 5. Sets the checklist on the session domain entity
/// </summary>
internal class GenerateSetupChecklistCommandHandler
    : ICommandHandler<GenerateSetupChecklistCommand, SetupChecklistData>
{
    private readonly ILiveSessionRepository _sessionRepository;
    private readonly IMediator _mediator;
    private readonly IFeatureFlagService _featureFlagService;
    private readonly IUnitOfWork _unitOfWork;

    public GenerateSetupChecklistCommandHandler(
        ILiveSessionRepository sessionRepository,
        IMediator mediator,
        IFeatureFlagService featureFlagService,
        IUnitOfWork unitOfWork)
    {
        _sessionRepository = sessionRepository ?? throw new ArgumentNullException(nameof(sessionRepository));
        _mediator = mediator ?? throw new ArgumentNullException(nameof(mediator));
        _featureFlagService = featureFlagService ?? throw new ArgumentNullException(nameof(featureFlagService));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
    }

    public async Task<SetupChecklistData> Handle(
        GenerateSetupChecklistCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // 1. Check feature flag
        var isEnabled = await _featureFlagService
            .IsEnabledAsync("Features:SetupWizard.Enabled")
            .ConfigureAwait(false);

        if (!isEnabled)
        {
            throw new ConflictException("Feature SetupWizard.Enabled is disabled");
        }

        // 2. Get session
        var session = await _sessionRepository
            .GetByIdAsync(command.SessionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException("LiveGameSession", command.SessionId.ToString());

        // 3. Verify session has a GameId. A free-form session (no GameId) cannot
        // generate a setup checklist — that is a precondition conflict (409), not
        // an unhandled InvalidOperationException (500). (#3263 discovery)
        if (session.GameId is null)
        {
            throw new ConflictException("Session has no associated game");
        }

        // 4. #4234: per una sessione conta l'accesso dell'host alla KB del gioco (decisione di
        // prodotto su #4206), non quello di chi chiede. Chi chiede deve pero' essere della
        // sessione: la rotta lo controlla gia' (RequireLiveSessionParticipant), qui lo si
        // ricontrolla perche' senza questo vincolo chiunque conosca l'id userebbe l'accesso
        // dell'host.
        if (!session.IsAuthorizedParticipant(command.UserId))
        {
            throw new ForbiddenException("Only session participants can generate the setup checklist");
        }

        // L'host e' l'account che possiede la sessione (CreatedByUserId), lo stesso riferimento
        // di IsAuthorizedParticipant. Il ruolo di giocatore «Host» non basta: puo' essere un ospite
        // senza account. Il suo ruolo arriva al cancello, cosi' un host admin passa come tale.
        // #5369: se l'account dell'host è stato cancellato, la guida si genera per chi la chiede, che è un partecipante
        // autorizzato: legge i PDF pubblici e i suoi, come la guida chiesta fuori dalla partita.
        var hostId = session.CreatedByUserId ?? command.UserId;
        var host = await _mediator.Send(new GetUserByIdQuery(hostId), cancellationToken).ConfigureAwait(false);

        // 5. Stream setup guide from KnowledgeBase
        var query = new StreamSetupGuideQuery(
            GameId: session.GameId.ToString()!,
            UserId: hostId,
            UserRole: host?.Role ?? "User",
            PlayerCount: command.PlayerCount);
        var steps = new List<SetupStep>();
        var components = new List<SetupComponent>();

        await foreach (var evt in _mediator.CreateStream(query, cancellationToken).ConfigureAwait(false))
        {
            if (evt.Data is StreamingSetupStep setupStep)
            {
                steps.Add(new SetupStep(
                    setupStep.step.stepNumber,
                    setupStep.step.instruction));
            }
        }

        // 5. Build checklist data
        // If no steps were streamed, provide a single fallback step
        if (steps.Count == 0)
        {
            steps.Add(new SetupStep(1, "Follow the rulebook setup instructions."));
        }

        var checklist = new SetupChecklistData(
            command.PlayerCount,
            components,
            steps);

        // 6. Set checklist on session and persist
        session.SetSetupChecklist(checklist);

        await _sessionRepository
            .UpdateAsync(session, cancellationToken)
            .ConfigureAwait(false);

        await _unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return checklist;
    }
}
