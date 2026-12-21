using Api.BoundedContexts.SessionTracking.Application.Commands;
using Api.BoundedContexts.SessionTracking.Application.Queries;
using Api.BoundedContexts.SessionTracking.Domain.Entities;
using Api.BoundedContexts.SessionTracking.Domain.Repositories;
using Api.BoundedContexts.SessionTracking.Domain.Services;
using Api.BoundedContexts.SessionTracking.Domain.ValueObjects;
using Api.BoundedContexts.SessionTracking.Infrastructure.Services;
using Api.Middleware.Exceptions;
using Api.Services.ImageProcessing;
using Api.Services.Pdf;
using Api.Tests.Constants;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Api.Tests.BoundedContexts.SessionTracking.Application.Handlers;

/// <summary>
/// #5485 (2/2): le istantanee di visione (creare, elencare, leggere lo stato estratto) e le tre letture dei mazzi
/// (elenco, mano, scarti) chiedevano solo un utente autenticato. Chiunque avesse l'id di una sessione poteva caricarne
/// foto consumandone la quota, leggerne le foto e lo stato estratto, e leggere la mano nascosta di ogni giocatore.
/// <para>
/// I gestori girano con la <see cref="SessionAccessGuard"/> VERA su una <see cref="Session"/> vera, come in
/// <see cref="AskSessionAgentAccessGuardTests"/>: i casi sono l'attacco, non un'affermazione su cosa il gestore chiama.
/// Le regole della guardia (un ospite non combacia, un chiamante vuoto è rifiutato) le prova già quella classe; qui si
/// prova che ogni gestore la chiama, con il chiamante vero, prima di leggere o scrivere qualunque cosa.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "SessionTracking")]
[Trait("Issue", "5485")]
public sealed class VisionAndDeckReadAccessGuardTests
{
    private readonly Guid _ownerId = Guid.NewGuid();
    private readonly Guid _memberId = Guid.NewGuid();
    private readonly Session _session;
    private readonly SessionDeck _deck;
    private readonly Guid _memberSeat;

    private readonly Mock<ISessionRepository> _sessions = new();
    private readonly Mock<IVisionSnapshotRepository> _snapshots = new();
    private readonly Mock<ISessionDeckRepository> _decks = new();
    private readonly Mock<IImagePreprocessor> _preprocessor = new();
    private readonly Mock<IBlobStorageService> _blobs = new();

    public VisionAndDeckReadAccessGuardTests()
    {
        _session = Session.Create(_ownerId, Guid.NewGuid(), SessionType.GameSpecific);
        _session.AddParticipant(ParticipantInfo.Create("B", false, 2), _memberId);
        _session.AddParticipant(ParticipantInfo.Create("Ospite", false, 3));
        _memberSeat = _session.Participants.Single(p => p.UserId == _memberId).Id;
        _sessions.Setup(r => r.GetByIdAsync(_session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_session);

        _deck = SessionDeck.CreateStandardDeck(_session.Id, "Mazzo");
        _deck.DrawCards(_memberSeat, 2);
        _decks.Setup(r => r.GetByIdAsync(_deck.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_deck);
        _decks.Setup(r => r.GetBySessionIdAsync(_session.Id, It.IsAny<CancellationToken>())).ReturnsAsync([_deck]);

        _snapshots.Setup(r => r.GetBySessionIdAsync(_session.Id, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        _snapshots.Setup(r => r.CountBySessionIdAsync(_session.Id, It.IsAny<CancellationToken>())).ReturnsAsync(0);
        _preprocessor.Setup(p => p.ProcessAsync(It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<ImageProcessingOptions?>()))
            .ReturnsAsync(new ProcessedImage([1, 2, 3], "image/jpeg", 64, 64, 3));
        _blobs.Setup(b => b.StoreAsync(
                It.IsAny<Stream>(), It.IsAny<string>(), It.IsAny<BlobCategory>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BlobStorageResult(true, "file-id", "vision-snapshots/x/file-id_a.jpg", 3));
    }

    private static readonly string[] Requests =
    [
        "vision-create", "vision-list", "vision-game-state", "decks", "hand", "discard",
    ];

    public static TheoryData<string> AllRequests() => new(Requests);

    public static TheoryData<string, string> AllRequestsForOwnerAndMember()
    {
        var data = new TheoryData<string, string>();
        foreach (var request in Requests)
        {
            data.Add(request, "owner");
            data.Add(request, "member");
        }

        return data;
    }

    private ISessionAccessGuard TheRealGuard() => new SessionAccessGuard(_sessions.Object);

    private Task Send(string request, Guid sessionId, Guid caller)
    {
        var ct = TestContext.Current.CancellationToken;
        var guard = TheRealGuard();
        return request switch
        {
            "vision-create" => new CreateVisionSnapshotCommandHandler(
                    guard, _snapshots.Object, _preprocessor.Object, _blobs.Object,
                    new Mock<ILogger<CreateVisionSnapshotCommandHandler>>().Object)
                .Handle(new CreateVisionSnapshotCommand(
                    sessionId, caller, 1, "plancia", [new VisionSnapshotImageUpload([1, 2, 3], "image/png", "a.png")]), ct),
            "vision-list" => new GetVisionSnapshotsQueryHandler(guard, _snapshots.Object, _blobs.Object)
                .Handle(new GetVisionSnapshotsQuery(sessionId, caller), ct),
            "vision-game-state" => new GetLatestGameStateQueryHandler(guard, _snapshots.Object)
                .Handle(new GetLatestGameStateQuery(sessionId, caller), ct),
            "decks" => new GetSessionDecksQueryHandler(guard, _decks.Object)
                .Handle(new GetSessionDecksQuery { SessionId = sessionId, RequestedBy = caller }, ct),
            "hand" => new GetPlayerHandQueryHandler(guard, _decks.Object)
                .Handle(new GetPlayerHandQuery { SessionId = sessionId, DeckId = _deck.Id, ParticipantId = _memberSeat, RequestedBy = caller }, ct),
            "discard" => new GetDiscardPileQueryHandler(guard, _decks.Object)
                .Handle(new GetDiscardPileQuery { SessionId = sessionId, DeckId = _deck.Id, RequestedBy = caller }, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(request), request, "unknown request"),
        };
    }

    /// <summary>Nessuna lettura di istantanee o mazzi, nessuna immagine elaborata, nessun blob scritto.</summary>
    private void NothingWasReadOrStored()
    {
        _snapshots.VerifyNoOtherCalls();
        _decks.VerifyNoOtherCalls();
        _preprocessor.VerifyNoOtherCalls();
        _blobs.VerifyNoOtherCalls();
    }

    [Theory]
    [MemberData(nameof(AllRequests))]
    public async Task Handle_ACallerWhoIsNotAtTheTable_IsRefused_AndNothingIsReadOrStored(string request)
    {
        var act = () => Send(request, _session.Id, caller: Guid.NewGuid());

        await act.Should().ThrowAsync<ForbiddenException>();
        NothingWasReadOrStored();
    }

    [Theory]
    [MemberData(nameof(AllRequestsForOwnerAndMember))]
    public async Task Handle_TheOwnerOrARegisteredParticipant_GetsThrough(string request, string who)
    {
        var caller = who == "owner" ? _ownerId : _memberId;

        var act = () => Send(request, _session.Id, caller);

        await act.Should().NotThrowAsync();
    }

    [Theory]
    [MemberData(nameof(AllRequests))]
    public async Task Handle_ASessionThatDoesNotExist_IsNotFound_BeforeAnythingIsRead(string request)
    {
        // Mano e scarti ricevono il mazzo vero: se il gestore lo cercasse prima della guardia, risponderebbe
        // «il mazzo non è di questa sessione» (403) invece di 404.
        var act = () => Send(request, Guid.NewGuid(), _memberId);

        await act.Should().ThrowAsync<NotFoundException>();
        NothingWasReadOrStored();
    }

    [Fact]
    public void Constructors_WithoutAGuard_Throw()
    {
        var logger = new Mock<ILogger<CreateVisionSnapshotCommandHandler>>().Object;

        FluentActions.Invoking(() => new CreateVisionSnapshotCommandHandler(null!, _snapshots.Object, _preprocessor.Object, _blobs.Object, logger))
            .Should().Throw<ArgumentNullException>().WithParameterName("accessGuard");
        FluentActions.Invoking(() => new GetVisionSnapshotsQueryHandler(null!, _snapshots.Object, _blobs.Object))
            .Should().Throw<ArgumentNullException>().WithParameterName("accessGuard");
        FluentActions.Invoking(() => new GetLatestGameStateQueryHandler(null!, _snapshots.Object))
            .Should().Throw<ArgumentNullException>().WithParameterName("accessGuard");
        FluentActions.Invoking(() => new GetSessionDecksQueryHandler(null!, _decks.Object))
            .Should().Throw<ArgumentNullException>().WithParameterName("accessGuard");
        FluentActions.Invoking(() => new GetPlayerHandQueryHandler(null!, _decks.Object))
            .Should().Throw<ArgumentNullException>().WithParameterName("accessGuard");
        FluentActions.Invoking(() => new GetDiscardPileQueryHandler(null!, _decks.Object))
            .Should().Throw<ArgumentNullException>().WithParameterName("accessGuard");
    }
}
