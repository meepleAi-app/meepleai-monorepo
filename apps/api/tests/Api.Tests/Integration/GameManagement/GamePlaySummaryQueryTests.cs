using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Api.BoundedContexts.GameManagement.Application.Queries.LiveSessions;
using Api.BoundedContexts.GameManagement.Domain.Enums;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.GameManagement;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.GameManagement;

/// <summary>
/// La fixture di <see cref="GamePlaySummaryQueryTests"/>: host e database per classe. Ogni test semina il proprio
/// chiamante, i propri giochi e le proprie partite, con id nuovi: il riepilogo è per utente e per gioco, quindi le
/// righe degli altri test non lo toccano.
/// </summary>
public sealed class GamePlaySummaryHostFixture(SharedTestcontainersFixture shared)
    : IntegrationHostFixture(shared, "game_play_summary");

/// <summary>
/// #5315 — <c>GET /api/v1/live-sessions/game-summary</c>: la partita in corso e l'ultima completata di un gioco
/// (catalogo o privato) per la pagina del gioco, lette dalle partite live create dall'utente (decisione del
/// 2026-12-13): i posti li scrive chi crea la partita, quindi la partita di un altro non diventa il «Riprendi» né
/// l'«Ultima partita» dell'utente, anche se ci siede col suo account. Un giocatore con account porta il nome del suo
/// profilo, non l'etichetta del posto.
/// </summary>
/// <remarks>
/// Integrazione e non unit: la query è una proiezione EF su Postgres (il nome di un account viene da un join su
/// <c>users</c>, l'ordine di posto da <c>turn_order_json</c>), e il provider in memoria non la esercita. Le
/// partite si seminano come righe, con date e stati esatti: passare dai comandi farebbe girare i gestori del
/// completamento e non darebbe date controllabili.
/// </remarks>
[Collection("Integration-GroupC")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "GameManagement")]
[Trait("Issue", "5315")]
public sealed class GamePlaySummaryQueryTests : IClassFixture<GamePlaySummaryHostFixture>
{
    private const string SummaryRoute = "/api/v1/live-sessions/game-summary";

    private readonly WebApplicationFactory<Program> _factory;

    public GamePlaySummaryQueryTests(GamePlaySummaryHostFixture host)
    {
        _factory = host.Factory;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact(DisplayName = "Ultima partita: la più recente creata dal chiamante, coi nomi dei profili (#5315)")]
    public async Task Summary_LastCompleted_IsTheLatestGameTheCallerCreated_WithProfileNames()
    {
        var (callerId, token) = await CreateCallerAsync();
        var friendId = await SeedUserAsync("Giulia Bianchi");
        var strangerId = await SeedUserAsync();
        var gameId = await SeedSharedGameAsync();
        var otherGameId = await SeedSharedGameAsync();

        // Creata dal chiamante, tre giorni fa.
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, DaysAgo(3))
        {
            GameId = gameId,
            StartedAt = DaysAgo(3),
            CompletedAt = DaysAgo(3).AddHours(1),
            Seats = [new Seat(callerId, "Aaron"), new Seat(null, "Marta")],
        });

        // Creata dal chiamante, ieri: è la sua ultima. L'amica siede col suo account sotto un'etichetta che non è il
        // nome del suo profilo, e così il chiamante.
        var started = DaysAgo(1);
        var expectedId = await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, started)
        {
            GameId = gameId,
            StartedAt = started,
            CompletedAt = started.AddMinutes(75),
            Seats =
            [
                new Seat(friendId, "Giuly", Rank: 2),
                new Seat(callerId, "Io", Rank: 1, Role: PlayerRole.Host),
                // Tolto dalla partita col primo posto che aveva: non gioca più, e la vittoria resta ad Aaron.
                new Seat(null, "Tolto", Rank: 1, IsActive: false),
                new Seat(null, "Luca", Rank: 3),
                new Seat(null, "Spettatore", Role: PlayerRole.Spectator),
            ],
        });

        // Più recenti, ma non create dal chiamante: una senza di lui, una in cui sedeva col suo account, una da cui
        // era stato tolto.
        await SeedLiveSessionAsync(new LiveSeed(strangerId, LiveSessionStatus.Completed, HoursAgo(4))
        {
            GameId = gameId,
            StartedAt = HoursAgo(4),
            CompletedAt = HoursAgo(3),
            Seats = [new Seat(strangerId, "Sara")],
        });
        await SeedLiveSessionAsync(new LiveSeed(friendId, LiveSessionStatus.Completed, HoursAgo(3))
        {
            GameId = gameId,
            StartedAt = HoursAgo(3),
            CompletedAt = HoursAgo(2),
            Seats = [new Seat(friendId, "Giulia", Role: PlayerRole.Host), new Seat(callerId, "Aaron")],
        });
        await SeedLiveSessionAsync(new LiveSeed(strangerId, LiveSessionStatus.Completed, HoursAgo(2))
        {
            GameId = gameId,
            StartedAt = HoursAgo(2),
            CompletedAt = HoursAgo(1),
            Seats = [new Seat(strangerId, "Sara"), new Seat(callerId, "Aaron", IsActive: false)],
        });

        // Più recente ancora, del chiamante, ma su un altro gioco.
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, HoursAgo(1))
        {
            GameId = otherGameId,
            StartedAt = HoursAgo(1),
            CompletedAt = HoursAgo(0),
            Seats = [new Seat(callerId, "Aaron")],
        });

        var summary = await GetSummaryOkAsync(token, $"gameId={gameId}");

        summary.Active.Should().BeNull("nessuna partita di questo gioco è in corso");
        summary.LastCompleted.Should().NotBeNull();
        summary.LastCompleted!.Id.Should().Be(expectedId);
        summary.LastCompleted.CompletedAt.Should().BeCloseTo(started.AddMinutes(75), TimeSpan.FromSeconds(1));
        summary.LastCompleted.DurationMinutes.Should().Be(75);
        summary.LastCompleted.Players.Should().Equal(
            [
                new PlayerBody(friendId, "Giulia Bianchi", IsWinner: false),
                new PlayerBody(callerId, "Aaron", IsWinner: true),
                new PlayerBody(null, "Luca", IsWinner: false),
            ],
            "i giocatori vengono in ordine di posto, con l'account se ce l'hanno (la pagina dice «Tu» per id, non per"
            + " nome) e col nome del profilo, non l'etichetta del posto; un ospite col suo nome; chi guardava non"
            + " giocava e chi è stato tolto non c'è più; ha vinto il solo giocatore al primo posto fra quelli rimasti");
    }

    [Theory(DisplayName = "Ultima partita: un account senza nome nel profilo ha l'etichetta del posto (#5315)")]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Summary_LastCompleted_AccountWithABlankProfileName_HasTheSeatLabel(string profileName)
    {
        var (callerId, token) = await CreateCallerAsync();
        var friendId = await SeedUserAsync(profileName);
        var gameId = await SeedSharedGameAsync();
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, DaysAgo(1))
        {
            GameId = gameId,
            StartedAt = DaysAgo(1),
            CompletedAt = DaysAgo(1).AddMinutes(30),
            Seats = [new Seat(callerId, "Aaron"), new Seat(friendId, "Giulia")],
        });

        var summary = await GetSummaryOkAsync(token, $"gameId={gameId}");

        summary.LastCompleted.Should().NotBeNull();
        summary.LastCompleted!.Players.Should().Equal(
            [new PlayerBody(callerId, "Aaron", IsWinner: false), new PlayerBody(friendId, "Giulia", IsWinner: false)],
            "un profilo senza nome non dice chi è: resta l'etichetta, che in una partita del chiamante ha scritto lui");
    }

    [Fact(DisplayName = "Ultima partita: un nome del profilo oltre i 50 caratteri è accorciato al limite di un posto (#5315)")]
    public async Task Summary_LastCompleted_ProfileNameLongerThanASeat_IsCutToTheSeatLimit()
    {
        var (callerId, token) = await CreateCallerAsync();
        // 60 caratteri: il profilo ne accetta 100 (la colonna 128), un posto 50 (PlayerNameLimit, #5150).
        var profileName = "Giulia Bianchi " + new string('x', 45);
        var friendId = await SeedUserAsync(profileName);
        var gameId = await SeedSharedGameAsync();
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, DaysAgo(1))
        {
            GameId = gameId,
            StartedAt = DaysAgo(1),
            CompletedAt = DaysAgo(1).AddMinutes(30),
            Seats = [new Seat(callerId, "Aaron"), new Seat(friendId, "Giulia")],
        });

        var summary = await GetSummaryOkAsync(token, $"gameId={gameId}");

        summary.LastCompleted.Should().NotBeNull();
        summary.LastCompleted!.Players.Should().Equal(
            [
                new PlayerBody(callerId, "Aaron", IsWinner: false),
                new PlayerBody(friendId, profileName[..50], IsWinner: false),
            ],
            "il nome di un giocatore al tavolo ha al più 50 caratteri, come il posto che occupa");
    }

    [Theory(DisplayName = "Ultima partita: un nome del profilo che mostra un indirizzo email lascia l'etichetta (#5315)")]
    [InlineData("Marta ({email})")]
    [InlineData("{email}")]
    [InlineData("dj@home.tv")]
    public async Task Summary_LastCompleted_ProfileNameThatShowsAnAddress_HasTheSeatLabel(string profileTemplate)
    {
        var (callerId, token) = await CreateCallerAsync();
        // Il profilo rifiuta una «@» nel nome, OAuth e un admin no (PlayerDisplayNames, #4780).
        var email = $"marta-{Guid.NewGuid():N}@test.local";
        var friendId = await SeedUserAsync(profileTemplate.Replace("{email}", email, StringComparison.Ordinal), email);
        var gameId = await SeedSharedGameAsync();
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, DaysAgo(1))
        {
            GameId = gameId,
            StartedAt = DaysAgo(1),
            CompletedAt = DaysAgo(1).AddMinutes(30),
            Seats = [new Seat(callerId, "Aaron"), new Seat(friendId, "Marta")],
        });

        var summary = await GetSummaryOkAsync(token, $"gameId={gameId}");

        summary.LastCompleted.Should().NotBeNull();
        summary.LastCompleted!.Players.Should().Equal(
            [new PlayerBody(callerId, "Aaron", IsWinner: false), new PlayerBody(friendId, "Marta", IsWinner: false)],
            "il nome che gli altri giocatori vedono non è mai l'indirizzo di un account, né qualcosa con la sua forma");
    }

    [Fact(DisplayName = "Ultima partita: un nome del profilo uguale alla parte dell'indirizzo prima della «@» lascia l'etichetta (#5338)")]
    [Trait("Issue", "5338")]
    public async Task Summary_LastCompleted_ProfileNameThatIsThePartBeforeTheAt_HasTheSeatLabel()
    {
        // #5338: i posti li scrive chi crea la partita, collegando qualunque account: il nome del profilo non deve
        // dirgli la parte dell'indirizzo prima della «@».
        var (callerId, token) = await CreateCallerAsync();
        var local = $"marta.rossi.{Guid.NewGuid():N}"[..30];
        var friendId = await SeedUserAsync(local, $"{local}@test.local");
        var gameId = await SeedSharedGameAsync();
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, DaysAgo(1))
        {
            GameId = gameId,
            StartedAt = DaysAgo(1),
            CompletedAt = DaysAgo(1).AddMinutes(30),
            Seats = [new Seat(callerId, "Aaron"), new Seat(friendId, "Marta")],
        });

        var summary = await GetSummaryOkAsync(token, $"gameId={gameId}");

        summary.LastCompleted.Should().NotBeNull();
        summary.LastCompleted!.Players.Should().Equal(
            [new PlayerBody(callerId, "Aaron", IsWinner: false), new PlayerBody(friendId, "Marta", IsWinner: false)],
            "la parte dell'indirizzo prima della «@» non arriva a chi ha collegato l'account");
    }

    [Fact(DisplayName = "Partita in corso: la più recente creata dal chiamante, non quelle in cui siede (#5315)")]
    public async Task Summary_Active_IsTheMostRecentUnfinishedGameTheCallerCreated()
    {
        var (callerId, token) = await CreateCallerAsync();
        var friendId = await SeedUserAsync();
        var strangerId = await SeedUserAsync();
        var gameId = await SeedSharedGameAsync();

        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Paused, DaysAgo(2))
        {
            GameId = gameId,
            StartedAt = DaysAgo(2),
            UpdatedAt = DaysAgo(2).AddHours(1),
            Seats = [new Seat(callerId, "Aaron")],
        });
        var startedAt = HoursAgo(1);
        var expectedId = await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.InProgress, startedAt)
        {
            GameId = gameId,
            StartedAt = startedAt,
            UpdatedAt = startedAt.AddMinutes(20),
            Seats =
            [
                new Seat(callerId, "Aaron", Role: PlayerRole.Host),
                new Seat(friendId, "Giulia"),
                new Seat(null, "Spettatore", Role: PlayerRole.Spectator),
                new Seat(null, "Tolto", IsActive: false),
            ],
        });
        // Più recenti, ma non create dal chiamante: una in cui l'amica lo fa sedere col suo account, una senza di lui.
        await SeedLiveSessionAsync(new LiveSeed(friendId, LiveSessionStatus.InProgress, HoursAgo(0))
        {
            GameId = gameId,
            StartedAt = HoursAgo(0),
            Seats = [new Seat(friendId, "Giulia", Role: PlayerRole.Host), new Seat(callerId, "Aaron")],
        });
        await SeedLiveSessionAsync(new LiveSeed(strangerId, LiveSessionStatus.InProgress, HoursAgo(0))
        {
            GameId = gameId,
            StartedAt = HoursAgo(0),
            Seats = [new Seat(strangerId, "Sara")],
        });

        var summary = await GetSummaryOkAsync(token, $"gameId={gameId}");

        summary.Active.Should().NotBeNull();
        summary.Active!.Id.Should().Be(expectedId, "«Riprendi» porta alla partita del chiamante toccata per ultima");
        summary.Active.Status.Should().Be("InProgress");
        summary.Active.StartedAt.Should().NotBeNull();
        summary.Active.StartedAt!.Value.Should().BeCloseTo(startedAt, TimeSpan.FromSeconds(1));
        summary.Active.PlayerCount.Should().Be(2, "i giocatori seduti: non chi guarda, non chi è stato tolto");
        summary.LastCompleted.Should().BeNull("nessuna partita di questo gioco è completata");
    }

    [Fact(DisplayName = "Le partite create da un altro col chiamante seduto: né «Riprendi» né «Ultima partita» (#5315)")]
    public async Task Summary_GamesCreatedByOthers_WithTheCallerSeated_AreNotTheCallers()
    {
        var (callerId, token) = await CreateCallerAsync();
        var otherId = await SeedUserAsync("Sara");
        var gameId = await SeedSharedGameAsync();

        // Un'altra persona fa sedere il chiamante col suo account: una partita creata e mai avviata (non costa quota)
        // e una completata. Le etichette le sceglie lei.
        await SeedLiveSessionAsync(new LiveSeed(otherId, LiveSessionStatus.Created, HoursAgo(1))
        {
            GameId = gameId,
            Seats =
            [
                new Seat(otherId, "Sara", Role: PlayerRole.Host), new Seat(callerId, "Aaron"), new Seat(null, "Marco"),
            ],
        });
        await SeedLiveSessionAsync(new LiveSeed(otherId, LiveSessionStatus.Completed, DaysAgo(1))
        {
            GameId = gameId,
            StartedAt = DaysAgo(1),
            CompletedAt = DaysAgo(1).AddHours(1),
            Seats =
            [
                new Seat(otherId, "Sara", Role: PlayerRole.Host), new Seat(callerId, "Aaron"), new Seat(null, "Marco"),
            ],
        });

        var summary = await GetSummaryOkAsync(token, $"gameId={gameId}");

        summary.Active.Should().BeNull("una partita creata da un altro non è da riprendere per chi ci siede");
        summary.LastCompleted.Should().BeNull("né è la sua ultima partita: i posti li ha scritti chi l'ha creata");
    }

    [Theory(DisplayName = "Partita in corso: ogni stato non completato conta (#5315)")]
    [InlineData(LiveSessionStatus.Created)]
    [InlineData(LiveSessionStatus.Setup)]
    [InlineData(LiveSessionStatus.InProgress)]
    [InlineData(LiveSessionStatus.Paused)]
    public async Task Summary_Active_CoversEveryUnfinishedStatus(LiveSessionStatus status)
    {
        var (callerId, token) = await CreateCallerAsync();
        var gameId = await SeedSharedGameAsync();
        var liveId = await SeedLiveSessionAsync(new LiveSeed(callerId, status, HoursAgo(1))
        {
            GameId = gameId,
            Seats = [new Seat(callerId, "Aaron")],
        });

        var summary = await GetSummaryOkAsync(token, $"gameId={gameId}");

        summary.Active.Should().NotBeNull();
        summary.Active!.Id.Should().Be(liveId);
        summary.Active.Status.Should().Be(status.ToString());
        summary.Active.PlayerCount.Should().Be(1);
    }

    [Fact(DisplayName = "Gioco privato del chiamante: le sue partite, e un pari merito non ha vincitore (#5315)")]
    public async Task Summary_PrivateGameOfTheCaller_ReadsItsGames()
    {
        var (callerId, token) = await CreateCallerAsync();
        var privateGameId = await SeedPrivateGameAsync(callerId);
        var catalogGameId = await SeedSharedGameAsync();

        var started = DaysAgo(1);
        var expectedId = await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, started)
        {
            PrivateGameId = privateGameId,
            StartedAt = started,
            CompletedAt = started.AddMinutes(40),
            Seats = [new Seat(callerId, "Aaron", Rank: 1), new Seat(null, "Marta", Rank: 1)],
        });
        // Più recente, ma su un gioco del catalogo.
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, HoursAgo(2))
        {
            GameId = catalogGameId,
            StartedAt = HoursAgo(2),
            CompletedAt = HoursAgo(1),
            Seats = [new Seat(callerId, "Aaron")],
        });

        var summary = await GetSummaryOkAsync(token, $"privateGameId={privateGameId}");

        summary.Active.Should().BeNull();
        summary.LastCompleted.Should().NotBeNull();
        summary.LastCompleted!.Id.Should().Be(expectedId);
        summary.LastCompleted.DurationMinutes.Should().Be(40);
        summary.LastCompleted.Players.Should().Equal(
            [new PlayerBody(callerId, "Aaron", IsWinner: false), new PlayerBody(null, "Marta", IsWinner: false)],
            "due giocatori al primo posto: nessun vincitore solo");
    }

    [Fact(DisplayName = "Partita senza punti: nessun vincitore (#5315)")]
    public async Task Summary_LastCompleted_WithoutPoints_HasNoWinner()
    {
        var (callerId, token) = await CreateCallerAsync();
        var gameId = await SeedSharedGameAsync();
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, DaysAgo(1))
        {
            GameId = gameId,
            StartedAt = DaysAgo(1),
            CompletedAt = DaysAgo(1).AddMinutes(30),
            Seats = [new Seat(callerId, "Aaron"), new Seat(null, "Marta")],
        });

        var summary = await GetSummaryOkAsync(token, $"gameId={gameId}");

        summary.LastCompleted.Should().NotBeNull();
        summary.LastCompleted!.Players.Should().Equal(
            [new PlayerBody(callerId, "Aaron", IsWinner: false), new PlayerBody(null, "Marta", IsWinner: false)],
            "senza punti nessuno ha un posto");
    }

    [Fact(DisplayName = "Gioco privato di un altro utente: 404, anche se il chiamante ci ha giocato (#5315)")]
    public async Task Summary_PrivateGameOfAnotherUser_Returns404()
    {
        var (callerId, token) = await CreateCallerAsync();
        var ownerId = await SeedUserAsync();
        var someoneElsesGameId = await SeedPrivateGameAsync(ownerId);
        await SeedLiveSessionAsync(new LiveSeed(ownerId, LiveSessionStatus.Completed, DaysAgo(1))
        {
            PrivateGameId = someoneElsesGameId,
            StartedAt = DaysAgo(1),
            CompletedAt = DaysAgo(1).AddHours(1),
            Seats = [new Seat(ownerId, "Giulia", Role: PlayerRole.Host), new Seat(callerId, "Aaron")],
        });

        var response = await GetAsync(token, $"privateGameId={someoneElsesGameId}");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound,
            "il gioco privato altrui risponde come uno che non esiste: la pagina del gioco privato è del suo padrone");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        body.GetProperty("error").GetString().Should().Be("not_found");
    }

    [Theory(DisplayName = "Senza gioco, o con un gioco del catalogo e uno privato insieme: richiesta rifiutata (#5315)")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Summary_WithoutAGame_OrWithBoth_IsRefused(bool both)
    {
        var (callerId, token) = await CreateCallerAsync();
        var queryString = both
            ? $"gameId={await SeedSharedGameAsync()}&privateGameId={await SeedPrivateGameAsync(callerId)}"
            : string.Empty;

        var response = await GetAsync(token, queryString);

        // 422, non 400: in questo codice un rifiuto del validatore (FluentValidation) risponde 422
        // (ApiExceptionHandlerMiddleware, #1449), come per POST /live-sessions (A2).
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact(DisplayName = "Gioco mai giocato: nessuna partita in corso e nessuna ultima partita (#5315)")]
    public async Task Summary_GameNeverPlayed_IsEmpty()
    {
        var (_, token) = await CreateCallerAsync();
        var gameId = await SeedSharedGameAsync();

        var summary = await GetSummaryOkAsync(token, $"gameId={gameId}");

        summary.Active.Should().BeNull();
        summary.LastCompleted.Should().BeNull();
    }

    [Fact(DisplayName = "Attività di gioco: per ogni gioco dice quel che dice il riepilogo del gioco (#5464)")]
    [Trait("Issue", "5464")]
    public async Task PlayActivity_AgreesWithTheGameSummary_ForEveryGameTheCallerCreated()
    {
        var (callerId, _) = await CreateCallerAsync();
        var otherId = await SeedUserAsync("Sara");
        var gameA = await SeedSharedGameAsync();
        var gameB = await SeedSharedGameAsync();
        var gameD = await SeedSharedGameAsync();
        var gameE = await SeedSharedGameAsync();
        var privateGameC = await SeedPrivateGameAsync(callerId);

        // A: due completate, a t1 e a t2 > t1, create in ordine inverso a quello di completamento.
        var t1 = DaysAgo(5).AddHours(1);
        var t2 = DaysAgo(2).AddHours(1);
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, DaysAgo(2))
        {
            GameId = gameA,
            StartedAt = DaysAgo(2),
            CompletedAt = t2,
            Seats = [new Seat(callerId, "Aaron")],
        });
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, DaysAgo(5))
        {
            GameId = gameA,
            StartedAt = DaysAgo(5),
            CompletedAt = t1,
            Seats = [new Seat(callerId, "Aaron")],
        });
        // B: una in pausa.
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Paused, HoursAgo(6))
        {
            GameId = gameB,
            StartedAt = HoursAgo(6),
            Seats = [new Seat(callerId, "Aaron")],
        });
        // C: un gioco privato, una completata.
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, DaysAgo(3))
        {
            PrivateGameId = privateGameC,
            StartedAt = DaysAgo(3),
            CompletedAt = DaysAgo(3).AddHours(1),
            Seats = [new Seat(callerId, "Aaron")],
        });
        // E: una ancora in Setup, non finita anche lei.
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Setup, HoursAgo(2))
        {
            GameId = gameE,
            Seats = [new Seat(callerId, "Aaron")],
        });
        // Una partita a nome libero: senza gioco, non è di nessuna riga.
        await SeedLiveSessionAsync(new LiveSeed(callerId, LiveSessionStatus.Completed, DaysAgo(1))
        {
            StartedAt = DaysAgo(1),
            CompletedAt = DaysAgo(1).AddHours(1),
            Seats = [new Seat(callerId, "Aaron")],
        });
        // D: la partita l'ha creata un altro, e il chiamante ci siede col suo account.
        await SeedLiveSessionAsync(new LiveSeed(otherId, LiveSessionStatus.Completed, DaysAgo(1))
        {
            GameId = gameD,
            StartedAt = DaysAgo(1),
            CompletedAt = DaysAgo(1).AddHours(1),
            Seats = [new Seat(otherId, "Sara", Role: PlayerRole.Host), new Seat(callerId, "Aaron")],
        });

        using var scope = _factory.Services.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var rows = await mediator.Send(new GetMyPlayActivityByGameQuery(callerId), Ct);

        rows.Should().NotContain(row => row.GameId == null && row.PrivateGameId == null,
            "le partite a nome libero non hanno un gioco: nessuna riga");
        rows.Should().OnlyContain(row => (row.GameId == null) != (row.PrivateGameId == null),
            "esattamente uno fra il gioco del catalogo e il gioco privato");
        rows.Should().NotContain(row => row.GameId == gameD,
            "D l'ha creata un altro: il chiamante ci siede, ma non è sua");
        rows.Should().HaveCount(4, "A, B, C ed E: una riga per gioco");

        foreach (var (gameId, privateGameId) in new (Guid?, Guid?)[]
                 { (gameA, null), (gameB, null), (null, privateGameC), (gameE, null) })
        {
            var row = rows.Single(r => r.GameId == gameId && r.PrivateGameId == privateGameId);
            var summary = await mediator.Send(new GetGamePlaySummaryQuery(callerId, gameId, privateGameId), Ct);

            Assert.Equal(summary.LastCompleted?.CompletedAt, row.LastCompletedAt);
            Assert.Equal(summary.Active is not null, row.HasUnfinished);
        }

        rows.Single(r => r.GameId == gameA).LastCompletedAt.Should().Be(t2,
            "«Giocati di recente» ordina per l'ultima partita completata, non per la prima");
        rows.Single(r => r.GameId == gameA).HasUnfinished.Should().BeFalse();
        rows.Single(r => r.GameId == gameB).HasUnfinished.Should().BeTrue("una partita in pausa non è finita");
        rows.Single(r => r.GameId == gameE).HasUnfinished.Should().BeTrue("Setup sta prima di InProgress: non è finita");
    }

    // ── Contratto HTTP (letto come lo leggerà il frontend) ─────────────────────────

    private sealed record SummaryBody(ActiveBody? Active, CompletedBody? LastCompleted);

    private sealed record ActiveBody(Guid Id, string Status, DateTime? StartedAt, int PlayerCount);

    private sealed record CompletedBody(Guid Id, DateTime CompletedAt, int? DurationMinutes, List<PlayerBody> Players);

    private sealed record PlayerBody(Guid? UserId, string DisplayName, bool IsWinner);

    // ── Semina ────────────────────────────────────────────────────────────────

    private sealed record Seat(
        Guid? UserId, string Name, int Rank = 0, bool IsActive = true, PlayerRole Role = PlayerRole.Player);

    private sealed record LiveSeed(Guid CreatedBy, LiveSessionStatus Status, DateTime CreatedAt)
    {
        public Guid? GameId { get; init; }
        public Guid? PrivateGameId { get; init; }
        public DateTime? StartedAt { get; init; }
        public DateTime? CompletedAt { get; init; }
        public DateTime? UpdatedAt { get; init; }
        public IReadOnlyList<Seat> Seats { get; init; } = [];
    }

    /// <summary>
    /// Una partita come riga, con i giocatori. L'ordine di posto è <c>turn_order_json</c> (l'ordine dei posti
    /// passati); i giocatori si inseriscono al contrario e con lo stesso <c>joined_at</c>, come nell'avvio atomico
    /// in cui siedono tutti nello stesso istante: né l'ordine fisico delle righe né l'ora d'ingresso danno quello
    /// giusto.
    /// </summary>
    private async Task<Guid> SeedLiveSessionAsync(LiveSeed seed)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var liveId = Guid.NewGuid();
        var players = seed.Seats.Select((seat, index) => new SessionPlayerEntity
        {
            Id = Guid.NewGuid(),
            LiveGameSessionId = liveId,
            UserId = seat.UserId,
            DisplayName = seat.Name,
            Color = ((PlayerColor)index).ToString(),
            Role = seat.Role.ToString(),
            CurrentRank = seat.Rank,
            JoinedAt = seed.CreatedAt,
            IsActive = seat.IsActive,
        }).ToList();

        var live = new LiveGameSessionEntity
        {
            Id = liveId,
            SessionCode = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(),
            GameId = seed.GameId,
            PrivateGameId = seed.PrivateGameId,
            GameName = "Partita di prova",
            CreatedByUserId = seed.CreatedBy,
            Status = (int)seed.Status,
            CreatedAt = seed.CreatedAt,
            StartedAt = seed.StartedAt,
            CompletedAt = seed.CompletedAt,
            UpdatedAt = seed.UpdatedAt ?? seed.CompletedAt ?? seed.StartedAt ?? seed.CreatedAt,
            ScoringConfigJson = """{"enabledDimensions":["points"],"dimensionUnits":{"points":"pts"}}""",
            TurnOrderJson = JsonSerializer.Serialize(players.Select(p => p.Id)),
        };
        foreach (var player in Enumerable.Reverse(players))
            live.Players.Add(player);

        db.LiveGameSessions.Add(live);
        await db.SaveChangesAsync(Ct);
        return liveId;
    }

    private static DateTime DaysAgo(int days) => Now().AddDays(-days);

    private static DateTime HoursAgo(int hours) => Now().AddHours(-hours);

    /// <summary>Al secondo: Postgres tiene i microsecondi, e le date seminate si confrontano con quelle lette.</summary>
    private static DateTime Now()
    {
        var now = DateTime.UtcNow;
        return new DateTime(now.Ticks - (now.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);
    }

    // ── Helper ───────────────────────────────────────────────────────────────

    private async Task<SummaryBody> GetSummaryOkAsync(string token, string queryString)
    {
        var response = await GetAsync(token, queryString);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var summary = await response.Content.ReadFromJsonAsync<SummaryBody>(Ct);
        summary.Should().NotBeNull();
        return summary!;
    }

    private async Task<HttpResponseMessage> GetAsync(string token, string queryString)
    {
        var client = _factory.CreateClient();
        var uri = string.IsNullOrEmpty(queryString) ? SummaryRoute : $"{SummaryRoute}?{queryString}";
        var request = TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, uri, token);
        return await client.SendAsync(request, Ct);
    }

    /// <summary>Il chiamante, col nome «Aaron» nel profilo.</summary>
    private async Task<(Guid UserId, string Token)> CreateCallerAsync()
    {
        var callerId = await SeedUserAsync("Aaron");
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await TestSessionHelper.CreateUserSessionAsync(db, callerId, Ct);
    }

    /// <summary>Un utente col nome <paramref name="displayName"/> nel profilo, e l'indirizzo <paramref name="email"/>.</summary>
    private async Task<Guid> SeedUserAsync(string displayName = "Game Play Summary Test User", string? email = null)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var userId = Guid.NewGuid();
        db.Users.Add(new UserEntity
        {
            Id = userId,
            Email = email ?? $"game-play-summary-{userId:N}@test.local",
            DisplayName = displayName,
            PasswordHash = "not-a-real-hash",
            Role = "user",
            Tier = "free",
            Status = "Active",
            EmailVerified = true,
            CreatedAt = DateTime.UtcNow,
        });

        await db.SaveChangesAsync(Ct);
        return userId;
    }

    private async Task<Guid> SeedPrivateGameAsync(Guid ownerId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var privateGameId = Guid.NewGuid();
        db.PrivateGames.Add(new PrivateGameEntity
        {
            Id = privateGameId,
            OwnerId = ownerId,
            Title = "Il gioco di casa",
            MinPlayers = 1,
            MaxPlayers = 6,
            Source = PrivateGameSource.Manual,
        });

        await db.SaveChangesAsync(Ct);
        return privateGameId;
    }

    private async Task<Guid> SeedSharedGameAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await TestSessionHelper.SeedSharedGameAsync(db, $"Game Play Summary {Guid.NewGuid():N}");
    }
}
