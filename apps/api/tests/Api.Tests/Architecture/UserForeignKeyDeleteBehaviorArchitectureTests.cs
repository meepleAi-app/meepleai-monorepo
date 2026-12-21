using Api.Infrastructure;
using Api.Infrastructure.Entities;
using Api.SharedKernel.Application.Services;
using Api.Tests.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Moq;
using Xunit;

namespace Api.Tests.Architecture;

/// <summary>
/// #5369: nessuna chiave esterna ferma la cancellazione di un utente.
/// </summary>
/// <remarks>
/// <para>
/// Cancellare un account (<c>DELETE /users/me</c> o il pannello admin) cancella la riga di <c>users</c>. Una chiave esterna
/// verso <c>users</c> con <c>ON DELETE RESTRICT</c> o <c>NO ACTION</c> la ferma: la richiesta rispondeva 500 per ogni utente
/// che avesse giocato una partita, scritto un commento o lanciato un job del catalogo. Lo stesso vale per una tabella
/// che la cascata raggiunge: <c>users → private_games</c> è <c>CASCADE</c>, e una chiave <c>RESTRICT</c> verso
/// <c>private_games</c> ferma anche lei la cancellazione dell'utente.
/// </para>
/// <para>
/// Il test legge il modello EF, non lo snapshot delle migrazioni: è il modello a decidere lo schema, e una
/// configurazione nuova si vede qui prima che qualcuno generi la migrazione. Le uniche regole ammesse sono
/// <see cref="DeleteBehavior.Cascade"/> (il dato è dell'utente e se ne va con lui) e <see cref="DeleteBehavior.SetNull"/>
/// su una colonna che ammette <c>NULL</c> (il dato resta agli altri, senza autore). <see cref="DeleteBehavior.ClientSetNull"/>
/// e <see cref="DeleteBehavior.ClientCascade"/> sono <c>NO ACTION</c> nel database: fermano la cancellazione come
/// <c>RESTRICT</c>. Lo schema migrato lo prova d'integrazione
/// <c>AccountDeletionForeignKeysEndpointTests.TheMigratedSchema_HasNoForeignKeyThatStopsTheCascadeFromUsers</c>.
/// </para>
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5369")]
public sealed class UserForeignKeyDeleteBehaviorArchitectureTests
{
    /// <summary>
    /// Le chiavi esterne che possono fermare la cancellazione di un utente, ciascuna con la sua ragione. Vuoto: una voce
    /// nuova va motivata qui, riga per riga, e vuol dire che la cancellazione di quell'utente risponde 500.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> Exempt =
        new Dictionary<string, string>(StringComparer.Ordinal);

    [Fact]
    public void NoForeignKeyStopsTheDeletionOfAUser()
    {
        using var context = CreateModelOnlyContext();

        var blockers = UserDeletionBlockers.Find(context.GetService<IDesignTimeModel>().Model, typeof(UserEntity))
            .Where(b => !Exempt.ContainsKey(b.ConstraintName))
            .Select(b => b.Describe())
            .ToList();

        string.Join(Environment.NewLine, blockers).Should().BeEmpty(
            "every foreign key to users, and to every table the cascade from users reaches, must be CASCADE (the row is " +
            "the user's) or SET NULL on a nullable column (the row stays with the others, without an author); these stop " +
            "the account deletion");
    }

    [Fact]
    public void EveryExemptionNamesAForeignKeyThatStillStopsTheDeletion()
    {
        using var context = CreateModelOnlyContext();
        var blockers = UserDeletionBlockers.Find(context.GetService<IDesignTimeModel>().Model, typeof(UserEntity))
            .Select(b => b.ConstraintName)
            .ToHashSet(StringComparer.Ordinal);

        Exempt.Keys.Where(name => !blockers.Contains(name)).Should().BeEmpty(
            "an exemption for a foreign key that no longer stops the deletion only hides the next one with that name");
    }

    // ---- Il rilevatore, nei due versi, su un modello sintetico ----

    [Fact]
    public void TheDetector_ReportsARestrictForeignKeyToTheRoot()
    {
        var blockers = Detect(Scenario.DirectRestrict);

        blockers.Should().ContainSingle(b => b.DependentTable == "probe_notes" && b.Behavior == DeleteBehavior.Restrict);
    }

    [Fact]
    public void TheDetector_ReportsARestrictForeignKeyToATableTheCascadeReaches()
    {
        var blockers = Detect(Scenario.RestrictBehindACascade);

        blockers.Should().ContainSingle(b =>
            b.DependentTable == "probe_tags" && b.PrincipalTable == "probe_games" && b.Behavior == DeleteBehavior.Restrict);
    }

    [Fact]
    public void TheDetector_ReportsClientSideBehaviorsAndSetNullOnARequiredColumn()
    {
        Detect(Scenario.ClientSetNull).Should().ContainSingle(b => b.Behavior == DeleteBehavior.ClientSetNull);
        Detect(Scenario.ClientCascade).Should().ContainSingle(b => b.Behavior == DeleteBehavior.ClientCascade);
        Detect(Scenario.SetNullOnRequiredColumn).Should().ContainSingle(b => b.Behavior == DeleteBehavior.SetNull);
    }

    [Fact]
    public void TheDetector_AcceptsCascadeAndSetNullOnANullableColumn()
    {
        Detect(Scenario.CascadeAndSetNull).Should().BeEmpty();
    }

    [Fact]
    public void TheDetector_DoesNotFollowASetNull()
    {
        // Una riga che resta (SET NULL) non trascina le sue figlie: una RESTRICT verso di lei non ferma niente.
        Detect(Scenario.RestrictBehindASetNull).Should().BeEmpty();
    }

    private static IReadOnlyList<UserDeletionBlocker> Detect(Scenario scenario)
    {
        using var context = new ProbeContext(scenario);
        return UserDeletionBlockers.Find(context.GetService<IDesignTimeModel>().Model, typeof(ProbeUser));
    }

    private static MeepleAiDbContext CreateModelOnlyContext()
    {
        // Nessuna connessione viene aperta: costruire il modello non tocca il database. Npgsql, non InMemory: è il
        // provider dello schema vero, e le regole di cancellazione sono relazionali.
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseNpgsql(
                "Host=localhost;Database=model_only;Username=none;Password=none",
                o => o.UseVector()) // #3547: richiesto dal modello
            .Options;

        return new MeepleAiDbContext(options, Mock.Of<IMediator>(), Mock.Of<IDomainEventCollector>());
    }

    internal enum Scenario
    {
        DirectRestrict,
        RestrictBehindACascade,
        ClientSetNull,
        ClientCascade,
        SetNullOnRequiredColumn,
        CascadeAndSetNull,
        RestrictBehindASetNull,
    }

    internal sealed class ProbeUser
    {
        public Guid Id { get; set; }
    }

    internal sealed class ProbeGame
    {
        public Guid Id { get; set; }
        public Guid? OwnerId { get; set; }
    }

    internal sealed class ProbeNote
    {
        public Guid Id { get; set; }
        public Guid? AuthorId { get; set; }
        public Guid RequiredAuthorId { get; set; }
    }

    internal sealed class ProbeTag
    {
        public Guid Id { get; set; }
        public Guid GameId { get; set; }
    }

    /// <summary>Un modello per scenario: la chiave della cache dei modelli è il tipo più lo scenario.</summary>
    private sealed class ProbeContext(Scenario scenario) : DbContext
    {
        public Scenario Scenario { get; } = scenario;

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder
                .UseNpgsql("Host=localhost;Database=model_only;Username=none;Password=none")
                .ReplaceService<IModelCacheKeyFactory, ProbeModelCacheKeyFactory>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ProbeUser>().ToTable("probe_users");
            modelBuilder.Entity<ProbeGame>().ToTable("probe_games");
            modelBuilder.Entity<ProbeNote>().ToTable("probe_notes");
            modelBuilder.Entity<ProbeTag>().ToTable("probe_tags");

            switch (Scenario)
            {
                case Scenario.DirectRestrict:
                    Note(modelBuilder, n => n.AuthorId, DeleteBehavior.Restrict);
                    break;
                case Scenario.RestrictBehindACascade:
                    Game(modelBuilder, DeleteBehavior.Cascade);
                    Tag(modelBuilder, DeleteBehavior.Restrict);
                    break;
                case Scenario.ClientSetNull:
                    Note(modelBuilder, n => n.AuthorId, DeleteBehavior.ClientSetNull);
                    break;
                case Scenario.ClientCascade:
                    Note(modelBuilder, n => n.AuthorId, DeleteBehavior.ClientCascade);
                    break;
                case Scenario.SetNullOnRequiredColumn:
                    Note(modelBuilder, n => n.RequiredAuthorId, DeleteBehavior.SetNull, required: true);
                    break;
                case Scenario.CascadeAndSetNull:
                    Game(modelBuilder, DeleteBehavior.Cascade);
                    Tag(modelBuilder, DeleteBehavior.Cascade);
                    Note(modelBuilder, n => n.AuthorId, DeleteBehavior.SetNull);
                    break;
                case Scenario.RestrictBehindASetNull:
                    Game(modelBuilder, DeleteBehavior.SetNull);
                    Tag(modelBuilder, DeleteBehavior.Restrict);
                    break;
            }
        }

        private static void Note(
            ModelBuilder modelBuilder,
            System.Linq.Expressions.Expression<Func<ProbeNote, object?>> key,
            DeleteBehavior behavior,
            bool required = false) =>
            modelBuilder.Entity<ProbeNote>()
                .HasOne<ProbeUser>().WithMany().HasForeignKey(key).IsRequired(required).OnDelete(behavior);

        private static void Game(ModelBuilder modelBuilder, DeleteBehavior behavior) =>
            modelBuilder.Entity<ProbeGame>()
                .HasOne<ProbeUser>().WithMany().HasForeignKey(g => g.OwnerId).IsRequired(false).OnDelete(behavior);

        private static void Tag(ModelBuilder modelBuilder, DeleteBehavior behavior) =>
            modelBuilder.Entity<ProbeTag>()
                .HasOne<ProbeGame>().WithMany().HasForeignKey(t => t.GameId).OnDelete(behavior);
    }

    private sealed class ProbeModelCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) =>
            (context.GetType(), ((ProbeContext)context).Scenario, designTime);
    }
}

/// <summary>Una chiave esterna che ferma la cancellazione di una riga della radice.</summary>
internal sealed record UserDeletionBlocker(
    string ConstraintName,
    string DependentTable,
    string Columns,
    string PrincipalTable,
    DeleteBehavior Behavior,
    bool ColumnIsRequired)
{
    public string Describe() =>
        $"{ConstraintName}: {DependentTable}({Columns}) -> {PrincipalTable}, {Behavior}"
        + (Behavior == DeleteBehavior.SetNull && ColumnIsRequired ? " on a NOT NULL column" : string.Empty);
}

/// <summary>
/// Le chiavi esterne che fermano la cancellazione di una riga di <c>root</c>: quelle verso la radice, e quelle verso ogni
/// tabella che la cascata dalla radice raggiunge, con una regola diversa da <c>CASCADE</c> o da <c>SET NULL</c> su una
/// colonna che ammette <c>NULL</c>. La cascata si segue solo lungo le <c>CASCADE</c>: una riga che resta, scollegata, non
/// trascina niente.
/// </summary>
/// <remarks>
/// Va letto il modello di design (<c>IDesignTimeModel</c>), lo stesso da cui nascono le migrazioni: quello ottimizzato
/// per l'esecuzione non conserva quali tabelle ne sono escluse, e lancia a chiederlo.
/// </remarks>
internal static class UserDeletionBlockers
{
    public static IReadOnlyList<UserDeletionBlocker> Find(IModel model, Type root)
    {
        var rootType = model.FindEntityType(root)
            ?? throw new InvalidOperationException($"{root.Name} is not in the model");

        var reached = new HashSet<IEntityType>();
        var queue = new Queue<IEntityType>();
        Reach(rootType);

        var blockers = new List<UserDeletionBlocker>();
        while (queue.Count > 0)
        {
            var principal = queue.Dequeue();
            foreach (var fk in principal.GetDeclaredReferencingForeignKeys())
            {
                var dependent = fk.DeclaringEntityType;
                var dependentTable = dependent.GetTableName();
                var principalTable = fk.PrincipalEntityType.GetTableName();
                if (dependentTable is null || principalTable is null || dependent.IsTableExcludedFromMigrations())
                {
                    continue; // niente tabella, niente vincolo nel database
                }

                switch (fk.DeleteBehavior)
                {
                    case DeleteBehavior.Cascade:
                        Reach(dependent);
                        break;
                    case DeleteBehavior.SetNull when !fk.IsRequired:
                        break;
                    default:
                        blockers.Add(new UserDeletionBlocker(
                            fk.GetConstraintName() ?? "(unnamed)",
                            dependentTable,
                            string.Join(", ", fk.Properties.Select(p => p.GetColumnName())),
                            principalTable,
                            fk.DeleteBehavior,
                            fk.IsRequired));
                        break;
                }
            }
        }

        return blockers
            .OrderBy(b => b.DependentTable, StringComparer.Ordinal)
            .ThenBy(b => b.ConstraintName, StringComparer.Ordinal)
            .ToList();

        void Reach(IEntityType entityType)
        {
            // Una riga di un tipo derivato è una riga del tipo base: le chiavi verso la gerarchia intera contano.
            foreach (var type in entityType.GetDerivedTypesInclusive().Concat(entityType.GetAllBaseTypes()))
            {
                if (reached.Add(type))
                {
                    queue.Enqueue(type);
                }
            }
        }
    }
}
