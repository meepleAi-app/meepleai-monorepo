using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.SharedKernel.Domain.Entities;
using Api.SharedKernel.Domain.Exceptions;
using Api.SharedKernel.Domain.Validation;

namespace Api.BoundedContexts.GameManagement.Domain.Entities;

/// <summary>
/// Entity representing a player participating in a live game session.
/// Supports both registered users and guest players.
/// </summary>
internal sealed class LiveSessionPlayer : Entity<Guid>
{
    // #5150: the limit of every step a player's name goes through, the start included.
    private const int MaxDisplayNameLength = PlayerNameLimit.MaxLength;
    private const int MaxAvatarUrlLength = 500;

#pragma warning disable CS8618
    private LiveSessionPlayer() : base()
#pragma warning restore CS8618
    {
    }

    internal LiveSessionPlayer(
        Guid id,
        Guid liveGameSessionId,
        Guid? userId,
        string displayName,
        PlayerColor color,
        PlayerRole role,
        DateTime joinedAt,
        string? avatarUrl = null,
        Guid? teamId = null) : base(id)
    {
        if (id == Guid.Empty)
            throw new ValidationException("Player ID cannot be empty");

        if (liveGameSessionId == Guid.Empty)
            throw new ValidationException("Session ID cannot be empty");

        if (string.IsNullOrWhiteSpace(displayName))
            throw new ValidationException("Player display name cannot be empty");

        var trimmedName = displayName.Trim();
        if (trimmedName.Length > MaxDisplayNameLength)
            throw new ValidationException($"Player display name cannot exceed {MaxDisplayNameLength} characters");

        if (avatarUrl != null)
        {
            var trimmedUrl = avatarUrl.Trim();
            if (trimmedUrl.Length > MaxAvatarUrlLength)
                throw new ValidationException($"Avatar URL cannot exceed {MaxAvatarUrlLength} characters");
            avatarUrl = trimmedUrl;
        }

        LiveGameSessionId = liveGameSessionId;
        UserId = userId;
        DisplayName = trimmedName;
        AvatarUrl = avatarUrl;
        Color = color;
        Role = role;
        TeamId = teamId;
        TotalScore = 0;
        CurrentRank = 0;
        JoinedAt = joinedAt;
        IsActive = true;
    }

    public Guid LiveGameSessionId { get; private set; }

    /// <summary>
    /// L'account a cui il posto è collegato: è la colonna che dà diritti (accesso alla partita, il <c>PlayRecord</c> alla
    /// chiusura, il partecipante del tracciamento, il nome del profilo sulle pagine pubbliche, i compagni recenti).
    /// <c>null</c> per un ospite, e per un posto proposto a un account che non ha ancora accettato (#5368).
    /// </summary>
    public Guid? UserId { get; private set; }

    /// <summary>
    /// #5368: l'account a cui chi ha creato la partita ha proposto il posto, finché non risponde. La proposta sta fuori da
    /// <see cref="UserId"/> apposta: ogni lettore che guarda <see cref="UserId"/> la esclude senza saperne nulla, quindi
    /// un lettore dimenticato resta chiuso. Fino all'accettazione il posto è un ospite col solo nome.
    /// </summary>
    public Guid? ProposedUserId { get; private set; }

    /// <summary>Quando il posto è stato proposto a <see cref="ProposedUserId"/>; <c>null</c> senza proposta.</summary>
    public DateTime? ProposedAt { get; private set; }

    /// <summary>Il posto aspetta la risposta dell'account proposto (#5368).</summary>
    public bool AwaitsConfirmation => ProposedUserId.HasValue;

    /// <summary>
    /// #5368: l'account che ha rifiutato questo posto; <c>null</c> se nessuno l'ha rifiutato. Resta anche quando il posto
    /// viene tolto dal tavolo: chi ha creato la partita non lo ripropone alla stessa persona
    /// (<see cref="LiveGameSession.SeatProposalDeclinedErrorCode"/>). Una chiusura o un posto tolto prima della risposta
    /// non sono un rifiuto, e non lo scrivono.
    /// </summary>
    public Guid? DeclinedByUserId { get; private set; }

    /// <summary>
    /// #5447: quando l'account di <see cref="UserId"/> ha acconsentito a sedere qui: accettando la proposta
    /// (<see cref="AcceptProposal"/>) o collegando sé stesso (<see cref="LiveGameSession.AddPlayer"/> con
    /// <c>linkedByTheAccount</c>). <c>null</c> per un ospite, e per un posto collegato da altri senza chiederlo: ogni posto
    /// collegato a un altro account prima di #5368, e quelli che oggi collega un mittente interno (l'avvio di una serata).
    /// È ciò che distingue un'accettazione da un collegamento diretto: dopo l'accettazione la proposta si cancella, e
    /// <see cref="UserId"/> da solo non dice chi l'ha scritto. La ricerca degli utenti conta come «abbiamo giocato
    /// insieme» solo un posto con questo segno (<c>PlayerFindability</c>).
    /// </summary>
    public DateTime? ConsentedAt { get; private set; }

    public string DisplayName { get; private set; }
    public string? AvatarUrl { get; private set; }
    public PlayerColor Color { get; private set; }
    public PlayerRole Role { get; private set; }
    public Guid? TeamId { get; private set; }
    public int TotalScore { get; private set; }
    public int CurrentRank { get; private set; }
    public DateTime JoinedAt { get; private set; }
    public bool IsActive { get; private set; }

    internal void UpdateScore(int totalScore, int rank)
    {
        TotalScore = totalScore;
        CurrentRank = rank;
    }

    internal void AssignToTeam(Guid? teamId)
    {
        TeamId = teamId;
    }

    internal void ChangeRole(PlayerRole newRole)
    {
        Role = newRole;
    }

    internal void Deactivate()
    {
        IsActive = false;
        // #5368: un posto tolto dal tavolo non si può più accettare.
        ClearProposal();
    }

    /// <summary>#5368: propone il posto, che resta un ospite, all'account <paramref name="userId"/>.</summary>
    internal void Propose(Guid userId, DateTime proposedAt)
    {
        if (userId == Guid.Empty)
            throw new ValidationException("Proposed user ID cannot be empty");

        if (UserId.HasValue)
            throw new DomainException("A seat linked to an account cannot be proposed to another one");

        ProposedUserId = userId;
        ProposedAt = proposedAt;
    }

    /// <summary>
    /// #5368: l'account proposto accetta. Il posto si collega a lui e prende <paramref name="displayName"/>, il nome del
    /// profilo che il server ha già reso unico al tavolo. #5447: l'accettazione resta scritta in <see cref="ConsentedAt"/>.
    /// </summary>
    internal void AcceptProposal(string displayName, DateTime acceptedAt)
    {
        if (ProposedUserId is not { } proposed)
            throw new DomainException("The seat has no pending proposal");

        UpdateDisplayName(displayName);
        UserId = proposed;
        ConsentedAt = acceptedAt;
        ClearProposal();
    }

    /// <summary>
    /// #5447: l'account di <see cref="UserId"/> ha collegato sé stesso a questo posto, quindi ha acconsentito a sedere qui.
    /// </summary>
    internal void RecordOwnLink(DateTime linkedAt)
    {
        if (UserId is null)
            throw new DomainException("A guest seat has no account to consent");

        ConsentedAt = linkedAt;
    }

    /// <summary>#5447: ricostruisce dal database il consenso dell'account (il mapper); non solleva eventi.</summary>
    internal void RestoreConsent(DateTime? consentedAt)
    {
        ConsentedAt = UserId.HasValue ? consentedAt : null;
    }

    /// <summary>
    /// #5368: l'account proposto rifiuta. Il posto resta un ospite col suo nome, e ricorda chi l'ha rifiutato
    /// (<see cref="DeclinedByUserId"/>).
    /// </summary>
    internal void DeclineProposal()
    {
        if (ProposedUserId is not { } proposed)
            throw new DomainException("The seat has no pending proposal");

        DeclinedByUserId = proposed;
        ClearProposal();
    }

    /// <summary>#5368: la proposta cade (chiusura della partita, posto tolto); il posto resta un ospite.</summary>
    internal void ClearProposal()
    {
        ProposedUserId = null;
        ProposedAt = null;
    }

    /// <summary>Ricostruisce dal database la proposta in attesa e il rifiuto (il mapper); non solleva eventi.</summary>
    internal void RestoreProposal(Guid? proposedUserId, DateTime? proposedAt, Guid? declinedByUserId)
    {
        ProposedUserId = proposedUserId;
        ProposedAt = proposedUserId.HasValue ? proposedAt : null;
        DeclinedByUserId = declinedByUserId;
    }

    internal void Activate()
    {
        IsActive = true;
    }

    internal void UpdateDisplayName(string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            throw new ValidationException("Player display name cannot be empty");

        var trimmed = displayName.Trim();
        if (trimmed.Length > MaxDisplayNameLength)
            throw new ValidationException($"Player display name cannot exceed {MaxDisplayNameLength} characters");

        DisplayName = trimmed;
    }

    internal void UpdateColor(PlayerColor color)
    {
        Color = color;
    }
}
