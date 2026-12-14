using System.Net;
using System.Text.Json;
using Api.BoundedContexts.UserLibrary.Domain.Enums;
using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.UserLibrary;
using Api.Services;
using Api.Services.LlmClients;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Api.Tests.Integration.KnowledgeBase;

/// <summary>
/// Il seed e la lettura del filo di <c>POST /api/v1/agents/qa/stream</c>, comuni ai test che lo attraversano
/// (#5367): la caratterizzazione del contratto SSE (#4168) e le risposte che il server salva nel thread. Lo stesso
/// manuale e lo stesso asker, così un test sul salvataggio parte dalle stesse premesse di quello sul contratto.
/// </summary>
/// <remarks>
/// Gli aiutanti non tengono stato: ricevono ciò che serve e restituiscono ciò che hanno creato. Lo stato per test
/// (il database, i doppi con stato dell'host) resta alla fixture di chi li chiama.
/// </remarks>
internal static class QaStreamTestKit
{
    internal const string Question = "How many cards does each player draw at setup?";

    // Il chunk che la domanda deve trovare per primo: allineato al vettore della domanda e con le
    // parole della domanda, quindi in testa a entrambi i bracci.
    internal const string SetupChunkText =
        "At setup each player draws five cards and keeps them hidden from the other players.";
    internal const int SetupChunkPage = 3;
    internal const string ScoringChunkText =
        "The longest road card is worth two victory points at the end of the game.";
    internal const int ScoringChunkPage = 7;

    // ─── Seed ───────────────────────────────────────────────────────────────────

    /// <summary>
    /// Un utente con sessione, un gioco del catalogo e il possesso dichiarato (il cancello RAG, #4155, lascia
    /// passare), più la chiave che accende lo streaming.
    /// </summary>
    internal static async Task<(Guid UserId, string Token, Guid GameId)> SeedAskerWithOwnedGameAsync(
        IServiceProvider services, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (userId, token) = await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: ct);
        var gameId = await TestSessionHelper.SeedSharedGameAsync(db, "Coloni di prova");

        // Possesso dichiarato: il cancello RAG (#4155) lascia passare.
        db.UserLibraryEntries.Add(new UserLibraryEntryEntity
        {
            UserId = userId,
            SharedGameId = gameId,
            AddedAt = DateTime.UtcNow,
            OwnershipDeclaredAt = DateTime.UtcNow,
        });
        await EnableStreamingAsync(db, userId, ct);
        await db.SaveChangesAsync(ct);

        return (userId, token, gameId);
    }

    /// <summary>
    /// Un utente con sessione e un gioco PRIVATO suo, col manuale indicizzato (<see cref="PrivateGameKbSeed.IndexPdfAsync"/>:
    /// PDF pronto del chiamante, un passaggio con testo e vettore di <see cref="SetupChunkText"/>), più la chiave che
    /// accende lo streaming. Un gioco privato non ha il possesso da dichiarare: il cancello RAG guarda il proprietario.
    /// </summary>
    internal static async Task<(Guid UserId, string Token, Guid PrivateGameId)> SeedAskerWithPrivateGameAsync(
        IServiceProvider services, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (userId, token) = await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: ct);

        var privateGameId = Guid.NewGuid();
        db.PrivateGames.Add(new PrivateGameEntity
        {
            Id = privateGameId,
            OwnerId = userId,
            Title = "Draghi di casa",
            MinPlayers = 1,
            MaxPlayers = 4,
            Source = PrivateGameSource.Manual,
        });
        await EnableStreamingAsync(db, userId, ct);
        await db.SaveChangesAsync(ct);

        await PrivateGameKbSeed.IndexPdfAsync(
            db, userId, privateGameId, "Ready", ct, (SetupChunkText, QueryVectorEmbeddings.Axis(1f, 0f)));

        return (userId, token, privateGameId);
    }

    /// <summary>
    /// La chiave che accende lo streaming (CONFIG-05). Si scrive una volta per database: una seconda scrittura rompe
    /// l'indice unico su chiave e ambiente, e un test che semina due asker non deve saperlo.
    /// </summary>
    private static async Task EnableStreamingAsync(MeepleAiDbContext db, Guid userId, CancellationToken ct)
    {
        if (await db.SystemConfigurations.AnyAsync(c => c.Key == "Features.StreamingResponses", ct))
        {
            return;
        }

        db.SystemConfigurations.Add(new SystemConfigurationEntity
        {
            Id = Guid.NewGuid(),
            Key = "Features.StreamingResponses",
            Value = "true",
            ValueType = "bool",
            Description = "Integration test seed (#4168)",
            Category = "Features",
            IsActive = true,
            RequiresRestart = false,
            Environment = "All",
            Version = 1,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            CreatedByUserId = userId,
        });
    }

    /// <summary>
    /// Un manuale indicizzato del gioco: PDF pronto, documento vettoriale, due chunk testuali (il
    /// braccio full-text) e i loro embedding (il braccio vettoriale), collegati da
    /// <c>source_chunk_id</c> come li scrive la pipeline. Il manuale resta nella categoria di default
    /// (regolamento, protetto): diventa Full solo se chi chiede l'ha caricato e possiede il gioco.
    /// </summary>
    /// <returns>L'id del PDF.</returns>
    internal static async Task<Guid> SeedRulebookAsync(
        IServiceProvider services, Guid gameId, Guid askerId, bool uploadedByAsker, CancellationToken ct)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();

        var uploaderId = askerId;
        if (!uploadedByAsker)
        {
            (uploaderId, _) = await TestSessionHelper.CreateUserSessionAsync(db, cancellationToken: ct);
        }

        var pdfId = Guid.NewGuid();
        db.PdfDocuments.Add(new PdfDocumentEntity
        {
            Id = pdfId,
            // #5281: catalog content, public — retrieval reads the public PDFs and the viewer's own.
            IsPublic = true,
            FileName = "rulebook.pdf",
            FilePath = "/tmp/rulebook.pdf",
            FileSizeBytes = 1024,
            UploadedByUserId = uploaderId,
            ProcessingState = "Ready",
            ProcessedAt = DateTime.UtcNow,
            SharedGameId = gameId,
        });

        var vectorDocumentId = Guid.NewGuid();
        db.VectorDocuments.Add(new VectorDocumentEntity
        {
            Id = vectorDocumentId,
            GameId = gameId,
            PdfDocumentId = pdfId,
            ChunkCount = 2,
            TotalCharacters = SetupChunkText.Length + ScoringChunkText.Length,
            IndexingStatus = "completed",
            IndexedAt = DateTime.UtcNow,
            EmbeddingModel = "test-model",
            EmbeddingDimensions = QueryVectorEmbeddings.Dimensions,
        });

        var setupChunk = Chunk(gameId, pdfId, 0, SetupChunkPage, SetupChunkText, charStart: 100,
            boundingBoxesJson: $$"""[{"page":{{SetupChunkPage}},"x":0.1,"y":0.2,"width":0.5,"height":0.05}]""");
        var scoringChunk = Chunk(gameId, pdfId, 1, ScoringChunkPage, ScoringChunkText, charStart: 900,
            boundingBoxesJson: null);
        db.TextChunks.AddRange(setupChunk, scoringChunk);
        await db.SaveChangesAsync(ct);

        // Il chunk del setup coincide con la domanda (coseno 1); quello del punteggio le resta sopra
        // la soglia (coseno 0,8) ma dietro.
        await InsertEmbeddingAsync(db, vectorDocumentId, gameId, setupChunk, QueryVectorEmbeddings.Axis(1f, 0f), ct);
        await InsertEmbeddingAsync(db, vectorDocumentId, gameId, scoringChunk, QueryVectorEmbeddings.Axis(0.8f, 0.6f), ct);

        return pdfId;
    }

    private static TextChunkEntity Chunk(
        Guid gameId, Guid pdfId, int index, int page, string text, int charStart, string? boundingBoxesJson) => new()
    {
        Id = Guid.NewGuid(),
        GameId = gameId,
        PdfDocumentId = pdfId,
        Content = text,
        ChunkIndex = index,
        PageNumber = page,
        CharacterCount = text.Length,
        CharStart = charStart,
        CharEnd = charStart + text.Length,
        BoundingBoxesJson = boundingBoxesJson,
    };

    private static async Task InsertEmbeddingAsync(
        MeepleAiDbContext db, Guid vectorDocumentId, Guid gameId, TextChunkEntity chunk, float[] vector,
        CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync(ct);

        await using var command = (NpgsqlCommand)connection.CreateCommand();
        command.CommandText = """
            INSERT INTO pgvector_embeddings
                (id, vector_document_id, game_id, text_content, vector, model,
                 chunk_index, page_number, created_at, lang, source_chunk_id, is_translation, role_tags)
            VALUES
                (@id, @vdId, @gameId, @text, @vec, 'test-model',
                 @chunkIndex, @pageNumber, NOW(), 'en', @sourceChunkId, false, 0)
            """;
        command.Parameters.AddWithValue("@id", Guid.NewGuid());
        command.Parameters.AddWithValue("@vdId", vectorDocumentId);
        command.Parameters.AddWithValue("@gameId", gameId);
        command.Parameters.AddWithValue("@text", chunk.Content);
        command.Parameters.AddWithValue("@vec", new Pgvector.Vector(vector));
        command.Parameters.AddWithValue("@chunkIndex", chunk.ChunkIndex);
        command.Parameters.AddWithValue("@pageNumber", chunk.PageNumber!.Value);
        command.Parameters.AddWithValue("@sourceChunkId", chunk.Id);
        await command.ExecuteNonQueryAsync(ct);
    }

    // ─── Richiesta e lettura del filo ───────────────────────────────────────────

    /// <summary>
    /// Manda <paramref name="body"/> a <c>POST /api/v1/agents/qa/stream</c> e legge gli eventi SSE. Con
    /// <paramref name="followUps"/> a false la richiesta chiede di non generare le domande di follow-up, che sono
    /// una seconda chiamata al modello e un evento in più in coda.
    /// </summary>
    internal static async Task<List<JsonElement>> StreamQaAsync(
        HttpClient client, string token, object body, bool followUps, CancellationToken ct)
    {
        var flag = followUps ? "true" : "false";
        var response = await client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(
                HttpMethod.Post, $"/api/v1/agents/qa/stream?generateFollowUps={flag}", token, body),
            ct);

        var text = await response.Content.ReadAsStringAsync(ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        response.Content.Headers.ContentType?.MediaType.Should().Be("text/event-stream");

        var events = new List<JsonElement>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("data:", StringComparison.Ordinal)) continue;
            using var doc = JsonDocument.Parse(trimmed["data:".Length..].Trim());
            events.Add(doc.RootElement.Clone());
        }

        return events;
    }

    internal static List<StreamChunk> Answer(params string[] tokens) => AnswerEndingWith("stop", tokens);

    internal static List<StreamChunk> AnswerEndingWith(string finishReason, params string[] tokens)
    {
        var chunks = tokens.Select(t => new StreamChunk(t)).ToList();
        chunks.Add(new StreamChunk(
            null,
            Usage: new LlmUsage(120, tokens.Length, 120 + tokens.Length),
            Cost: new LlmCost { InputCost = 0m, OutputCost = 0m, ModelId = "test-model", Provider = "Test" },
            IsFinal: true,
            FinishReason: finishReason));
        return chunks;
    }

    internal static int TypeOf(JsonElement evt) => evt.GetProperty("type").GetInt32();

    internal static List<int> TypesOf(IEnumerable<JsonElement> events) => events.Select(TypeOf).ToList();

    internal static List<string> KeysOf(JsonElement element) =>
        element.EnumerateObject().Select(p => p.Name).ToList();
}
