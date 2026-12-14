using Api.BoundedContexts.Administration.Application.Commands;
using Api.BoundedContexts.KnowledgeBase.Application.Services.Answering;
using Api.BoundedContexts.KnowledgeBase.Domain.Entities;
using Api.BoundedContexts.KnowledgeBase.Domain.Repositories;
using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;
using Api.BoundedContexts.KnowledgeBase.Infrastructure.Persistence;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Observability;
using Api.SharedKernel.Infrastructure.Persistence;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using FluentAssertions;
using FluentAssertions.Execution;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Api.Tests.Integration.KnowledgeBase;

/// <summary>
/// #5367 (A-8, D6): il registro della chat salva in fondo allo stream, e dopo di lui la stessa richiesta salva ancora:
/// l'endpoint scrive la riga di <c>ai_request_logs</c> con <see cref="LogAiRequestCommand"/>, anche dopo un «Ferma»
/// (<c>Cancelled</c>, con <see cref="CancellationToken.None"/>). Un salvataggio del registro fallito o annullato non deve
/// lasciare a quel salvataggio niente da scrivere: né il thread, né gli eventi dei messaggi.
/// </summary>
/// <remarks>
/// <para>
/// Prima della correzione il registro salvava sul contesto della richiesta. <c>ChatThreadRepository.UpdateAsync</c>
/// porta il thread in <c>Modified</c>, e un salvataggio che lancia lo lascia lì; il raccoglitore degli eventi si svuota
/// solo dopo un salvataggio riuscito. Così il log della richiesta riscriveva lo scambio (una risposta fermata finiva
/// salvata), oppure falliva sullo stesso guasto e la sua riga si perdeva nel catch del gestore.
/// </para>
/// <para>
/// Postgres vero, il repository e l'unità di lavoro veri, il gestore vero del log: il guasto si mette con un
/// interceptor sul salvataggio che porta un thread modificato. Il log si manda nello scope del registro, come fa
/// l'endpoint con lo scope della richiesta.
/// </para>
/// </remarks>
[Collection("Integration-GroupA")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "KnowledgeBase")]
[Trait("Issue", "5367")]
public sealed class ChatAnswerRecorderFailedSaveIntegrationTests : IAsyncLifetime
{
    private const string Question = "Quante carte si pescano a inizio turno?";
    private const string Answer = "Se ne pescano due, poi si scarta.";

    private readonly SharedTestcontainersFixture _fixture;
    private readonly ThreadSaveFault _fault = new();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _gameId = Guid.NewGuid();
    private readonly Guid _threadId = Guid.NewGuid();
    private string _databaseName = string.Empty;
    private ServiceProvider? _provider;
    private int _outboxRowsBefore;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ServiceProvider Provider => _provider ?? throw new InvalidOperationException("InitializeAsync has not run");

    public ChatAnswerRecorderFailedSaveIntegrationTests(SharedTestcontainersFixture fixture) => _fixture = fixture;

    public async ValueTask InitializeAsync()
    {
        _databaseName = $"test_chatrecorder_{Guid.NewGuid():N}";
        var connectionString = await _fixture.CreateIsolatedDatabaseAsync(_databaseName);

        var services = IntegrationServiceCollectionBuilder.CreateBase(connectionString);
        services.ConfigureDbContext<MeepleAiDbContext>(options => options.AddInterceptors(_fault));
        services.AddScoped<IChatThreadRepository, ChatThreadRepository>();
        services.AddScoped<IChatAnswerRecorder, ChatAnswerRecorder>();
        // LogAiRequestCommandHandler, che scrive la riga del log della richiesta.
        services.AddMetrics();
        services.AddSingleton<QualityMetrics>();
        _provider = services.BuildServiceProvider();

        await using var scope = Provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        await db.Database.MigrateAsync(Ct);

        db.Users.Add(new UserEntity
        {
            Id = _userId,
            Email = "chat-recorder@meepleai.dev",
            DisplayName = "Chat recorder",
            Role = "User",
            Tier = "Free",
            CreatedAt = DateTime.UtcNow,
        });
        db.SharedGames.Add(new SharedGameEntity
        {
            Id = _gameId,
            Title = "The game",
            YearPublished = 2026,
            MinPlayers = 2,
            MaxPlayers = 4,
            PlayingTimeMinutes = 60,
            CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(Ct);

        var threads = scope.ServiceProvider.GetRequiredService<IChatThreadRepository>();
        await threads.AddAsync(new ChatThread(_threadId, _userId, _gameId), Ct);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(Ct);

        _outboxRowsBefore = await db.DomainEventOutbox.CountAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_provider is not null) await _provider.DisposeAsync();
        if (!string.IsNullOrEmpty(_databaseName))
        {
            try { await _fixture.DropIsolatedDatabaseAsync(_databaseName); }
            catch { /* ignore cleanup errors */ }
        }
    }

    /// <summary>
    /// Un guasto passeggero del salvataggio: il registro dà null, e il log che la richiesta scrive dopo non porta con sé
    /// lo scambio. Prima lo scriveva, con i suoi eventi, a Complete già uscito senza l'id del messaggio.
    /// </summary>
    [Fact]
    public async Task AFailedSave_LeavesTheRequestLogNothingElseToWrite()
    {
        _fault.OnNextThreadSave = _ => throw new DbUpdateException("a transient fault injected by the test");

        await using var request = Provider.CreateAsyncScope();
        var result = await request.ServiceProvider.GetRequiredService<IChatAnswerRecorder>()
            .RecordAnswerAsync(AnswerToRecord(), Ct);
        await LogTheRequestAsync(request, "Success");

        var (stored, outboxRows, logged) = (await StoredThreadAsync(), await OutboxRowsAsync(), await LoggedStatusesAsync());
        using (new AssertionScope())
        {
            _fault.Tripped.Should().BeTrue("the save of the thread must have been refused");
            result.Should().BeNull();
            stored.Should().NotBeNull();
            stored?.Messages.Should().BeEmpty("a refused save of the recorder must not be written by the next save of the request");
            outboxRows.Should().Be(_outboxRowsBefore, "the events of an exchange that was not saved must not go out");
            logged.Should().Equal("Success");
        }
    }

    /// <summary>
    /// Il thread cancellato fra la rilettura e il salvataggio: l'aggiornamento non trova la riga. Prima il log della
    /// richiesta rimandava lo stesso aggiornamento, falliva di nuovo, e la sua riga si perdeva nel catch del gestore.
    /// </summary>
    [Fact]
    public async Task AThreadDeletedBeforeTheSave_DoesNotCostTheRequestItsLog()
    {
        _fault.OnNextThreadSave = async _ =>
        {
            await using var elsewhere = Provider.CreateAsyncScope();
            await elsewhere.ServiceProvider.GetRequiredService<MeepleAiDbContext>().ChatThreads
                .Where(t => t.Id == _threadId)
                .ExecuteDeleteAsync(CancellationToken.None);
        };

        await using var request = Provider.CreateAsyncScope();
        var result = await request.ServiceProvider.GetRequiredService<IChatAnswerRecorder>()
            .RecordAnswerAsync(AnswerToRecord(), Ct);
        await LogTheRequestAsync(request, "Success");

        var (stored, outboxRows, logged) = (await StoredThreadAsync(), await OutboxRowsAsync(), await LoggedStatusesAsync());
        using (new AssertionScope())
        {
            _fault.Tripped.Should().BeTrue("the thread must have been deleted before the save");
            result.Should().BeNull();
            stored.Should().BeNull("a thread deleted during the stream is not created again");
            outboxRows.Should().Be(_outboxRowsBefore, "the events of an exchange that was not saved must not go out");
            logged.Should().Equal(new[] { "Success" }, "the log of the request must not be lost");
        }
    }

    /// <summary>
    /// «Ferma» mentre il salvataggio è in volo: l'annullamento risale. Prima la riga <c>Cancelled</c> del log, scritta
    /// con <see cref="CancellationToken.None"/> nello stesso contesto, salvava anche lo scambio: la risposta fermata
    /// finiva nel thread, contro D6.
    /// </summary>
    [Fact]
    public async Task AStopDuringTheSave_SavesNeitherTheQuestionNorTheAnswer()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _fault.OnNextThreadSave = _ =>
        {
            stop.Cancel();
            stop.Token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };

        await using var request = Provider.CreateAsyncScope();
        var act = () => request.ServiceProvider.GetRequiredService<IChatAnswerRecorder>()
            .RecordAnswerAsync(AnswerToRecord(), stop.Token);
        await act.Should().ThrowAsync<OperationCanceledException>();
        await LogTheRequestAsync(request, "Cancelled");

        var (stored, outboxRows, logged) = (await StoredThreadAsync(), await OutboxRowsAsync(), await LoggedStatusesAsync());
        using (new AssertionScope())
        {
            _fault.Tripped.Should().BeTrue("the stop must have come during the save of the thread");
            stored.Should().NotBeNull();
            stored?.Messages.Should().BeEmpty("a stopped answer is not saved, not even by the Cancelled row of the request log");
            outboxRows.Should().Be(_outboxRowsBefore, "the events of an exchange that was not saved must not go out");
            logged.Should().Equal("Cancelled");
        }
    }

    /// <summary>
    /// Il controllo: un salvataggio riuscito scrive lo scambio, con i suoi due eventi, prima che il registro restituisca
    /// l'id; il log della richiesta scrive solo la sua riga.
    /// </summary>
    [Fact]
    public async Task ASavedAnswer_IsInTheThread_WithItsEvents_BeforeTheRecorderReturns()
    {
        await using var request = Provider.CreateAsyncScope();
        var result = await request.ServiceProvider.GetRequiredService<IChatAnswerRecorder>()
            .RecordAnswerAsync(AnswerToRecord(), Ct);

        result.Should().NotBeNull();
        var stored = await StoredThreadAsync();
        stored.Should().NotBeNull();
        stored!.Messages.Select(m => m.Content).Should().Equal(Question, Answer);
        result!.AnswerMessageId.Should().Be(stored.Messages[1].Id);
        (await OutboxRowsAsync()).Should().Be(_outboxRowsBefore + 2, "one MessageAddedEvent for the question, one for the answer");

        await LogTheRequestAsync(request, "Success");

        (await StoredThreadAsync())!.Messages.Should().HaveCount(2);
        (await OutboxRowsAsync()).Should().Be(_outboxRowsBefore + 2);
        (await LoggedStatusesAsync()).Should().Equal("Success");
    }

    private ChatAnswerToRecord AnswerToRecord() =>
        new(_threadId, _userId, _gameId, Question, DateTime.UtcNow.AddSeconds(-9), Answer, DateTime.UtcNow,
            [new AnswerReference(Guid.NewGuid(), 3)], ProfileVersionId: null, Language: "it");

    /// <summary>
    /// Il salvataggio che la richiesta fa dopo il registro, come <c>AiEndpoints.LogQaRequestAsync</c>: il comando
    /// passa dal mediator dello stesso scope, con <see cref="CancellationToken.None"/>.
    /// </summary>
    private async Task LogTheRequestAsync(AsyncServiceScope request, string status) =>
        await request.ServiceProvider.GetRequiredService<IMediator>().Send(
            new LogAiRequestCommand(
                UserId: _userId.ToString(),
                GameId: _gameId.ToString(),
                Endpoint: "qa-stream",
                Query: Question,
                ResponseSnippet: Answer,
                LatencyMs: 9,
                Status: status),
            CancellationToken.None);

    private async Task<ChatThread?> StoredThreadAsync()
    {
        await using var scope = Provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IChatThreadRepository>().GetByIdAsync(_threadId, Ct);
    }

    private async Task<int> OutboxRowsAsync()
    {
        await using var scope = Provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>().DomainEventOutbox.CountAsync(Ct);
    }

    private async Task<List<string>> LoggedStatusesAsync()
    {
        await using var scope = Provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>().AiRequestLogs
            .Where(l => l.UserId == _userId)
            .Select(l => l.Status)
            .ToListAsync(Ct);
    }

    /// <summary>
    /// Esegue <see cref="OnNextThreadSave"/> sul primo salvataggio, dopo che è stata impostata, che porta un thread
    /// modificato; poi si disarma. Il seed e il log della richiesta, da soli, non la fanno scattare.
    /// </summary>
    private sealed class ThreadSaveFault : SaveChangesInterceptor
    {
        public Func<CancellationToken, Task>? OnNextThreadSave { get; set; }

        public bool Tripped { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var onSave = OnNextThreadSave;
            if (onSave is not null
                && eventData.Context!.ChangeTracker.Entries<ChatThreadEntity>().Any(e => e.State == EntityState.Modified))
            {
                OnNextThreadSave = null;
                Tripped = true;
                await onSave(cancellationToken).ConfigureAwait(false);
            }

            return result;
        }
    }
}
