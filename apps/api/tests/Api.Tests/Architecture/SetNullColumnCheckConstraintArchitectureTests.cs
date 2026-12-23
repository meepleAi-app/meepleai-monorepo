using System.Text.RegularExpressions;
using Api.Infrastructure;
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
/// #5515: nessun check constraint chiede <c>IS NOT NULL</c> su una colonna che una chiave <c>SET NULL</c> può svuotare.
/// </summary>
/// <remarks>
/// <para>
/// Una chiave <c>ON DELETE SET NULL</c> porta la colonna a <c>NULL</c> quando la riga a cui punta se ne va: con le chiavi
/// verso <c>users</c>, quando un utente cancella l'account. Se un check constraint della stessa tabella chiede che quella
/// colonna non sia <c>NULL</c> (per esempio «se la soppressione è applicata, c'è chi l'ha fatta»), la <c>UPDATE</c> della
/// chiave lo viola e Postgres rifiuta la cancellazione con 23514. Così si fermava la cancellazione dell'admin che aveva
/// soppresso un'analisi delle meccaniche, o ne aveva alzato il tetto di costo: le chiavi erano arrivate con #5515 1/3, e
/// i due vincoli c'erano da prima. Al primo giro il gate ha trovato anche <c>CK_UserLibraryEntry_GameSource</c> contro
/// la chiave <c>SET NULL</c> di <c>user_library_entries.private_game_id</c>: lì nessun <c>NULL</c> è ammissibile (la
/// voce vuole un gioco), e la chiave è diventata <c>CASCADE</c>.
/// </para>
/// <para>
/// Il rilevatore legge il testo SQL del vincolo: cerca la colonna seguita da <c>IS NOT NULL</c>. È volutamente prudente:
/// una forma che lo nomina senza poter essere violata dalla chiave va esentata qui, con la ragione. Il test legge il
/// modello di design, come <see cref="UserForeignKeyDeleteBehaviorArchitectureTests"/>.
/// </para>
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Architecture")]
[Trait("Issue", "5515")]
public sealed class SetNullColumnCheckConstraintArchitectureTests
{
    /// <summary>
    /// Vincolo e colonna (<c>"vincolo.colonna"</c>) ammessi, ciascuno con la sua ragione. Vuoto: una voce nuova va
    /// motivata qui, e dice perché la chiave non può violare il vincolo.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> Exempt =
        new Dictionary<string, string>(StringComparer.Ordinal);

    [Fact]
    public void NoCheckConstraintAsksForAColumnThatASetNullKeyEmpties()
    {
        using var context = CreateModelOnlyContext();

        var conflicts = SetNullCheckConflicts.Find(context.GetService<IDesignTimeModel>().Model)
            .Where(c => !Exempt.ContainsKey(c.Key))
            .Select(c => c.Describe())
            .ToList();

        string.Join(Environment.NewLine, conflicts).Should().BeEmpty(
            "a SET NULL key empties the column when the row it points to goes, and a check that asks for that column " +
            "refuses the UPDATE with 23514: the deletion of the principal stops. Let the check admit the NULL there " +
            "(the action stays applied, without its author), or make the key CASCADE");
    }

    [Fact]
    public void EveryExemptionNamesAConflictThatStillExists()
    {
        using var context = CreateModelOnlyContext();
        var conflicts = SetNullCheckConflicts.Find(context.GetService<IDesignTimeModel>().Model)
            .Select(c => c.Key)
            .ToHashSet(StringComparer.Ordinal);

        Exempt.Keys.Where(key => !conflicts.Contains(key)).Should().BeEmpty(
            "an exemption for a conflict that is gone only hides the next one with that name");
    }

    // ---- Il rilevatore, nei due versi, su un modello sintetico ----

    [Fact]
    public void TheDetector_ReportsACheckThatAsksForTheSetNullColumn()
    {
        Detect(Scenario.StrictCheckOnSetNull).Should().ContainSingle(c =>
            c.Table == "probe_notes" && c.Column == "author_id" && c.ConstraintName == "ck_probe_notes_done");
    }

    [Fact]
    public void TheDetector_ReportsAQuotedColumn()
    {
        Detect(Scenario.QuotedColumnOnSetNull).Should().ContainSingle(c => c.Column == "AuthorId");
    }

    [Fact]
    public void TheDetector_AcceptsTheRelaxedCheck()
    {
        // L'azione resta applicata senza autore: il vincolo chiede l'ora, non chi.
        Detect(Scenario.RelaxedCheckOnSetNull).Should().BeEmpty();
    }

    [Fact]
    public void TheDetector_AcceptsTheStrictCheckOnACascadeColumn()
    {
        // Con CASCADE la riga se ne va con la sua principale: nessuna UPDATE, nessuna violazione.
        Detect(Scenario.StrictCheckOnCascade).Should().BeEmpty();
    }

    [Fact]
    public void TheDetector_DoesNotTakeAColumnForAnotherThatEndsWithItsName()
    {
        // co_author_id IS NOT NULL non parla di author_id.
        Detect(Scenario.LongerColumnName).Should().BeEmpty();
    }

    private static IReadOnlyList<SetNullCheckConflict> Detect(Scenario scenario)
    {
        using var context = new ProbeContext(scenario);
        return SetNullCheckConflicts.Find(context.GetService<IDesignTimeModel>().Model);
    }

    private static MeepleAiDbContext CreateModelOnlyContext()
    {
        // Nessuna connessione viene aperta: costruire il modello non tocca il database.
        var options = new DbContextOptionsBuilder<MeepleAiDbContext>()
            .UseNpgsql(
                "Host=localhost;Database=model_only;Username=none;Password=none",
                o => o.UseVector()) // #3547: richiesto dal modello
            .Options;

        return new MeepleAiDbContext(options, Mock.Of<IMediator>(), Mock.Of<IDomainEventCollector>());
    }

    internal enum Scenario
    {
        StrictCheckOnSetNull,
        QuotedColumnOnSetNull,
        RelaxedCheckOnSetNull,
        StrictCheckOnCascade,
        LongerColumnName,
    }

    internal sealed class ProbeUser
    {
        public Guid Id { get; set; }
    }

    internal sealed class ProbeNote
    {
        public Guid Id { get; set; }
        public bool Done { get; set; }
        public DateTime? DoneAt { get; set; }
        public Guid? AuthorId { get; set; }
        public Guid? CoAuthorId { get; set; }
    }

    /// <summary>Un modello per scenario: la chiave della cache dei modelli è il tipo più lo scenario.</summary>
    private sealed class ProbeContext(Scenario scenario) : DbContext
    {
        private const string Strict =
            "(done = false AND done_at IS NULL AND author_id IS NULL) OR (done = true AND done_at IS NOT NULL AND author_id IS NOT NULL)";

        public Scenario Scenario { get; } = scenario;

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder
                .UseNpgsql("Host=localhost;Database=model_only;Username=none;Password=none")
                .ReplaceService<IModelCacheKeyFactory, ProbeModelCacheKeyFactory>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<ProbeUser>().ToTable("probe_users");
            var note = modelBuilder.Entity<ProbeNote>();
            note.Property(n => n.Done).HasColumnName("done");
            note.Property(n => n.DoneAt).HasColumnName("done_at");
            note.Property(n => n.CoAuthorId).HasColumnName("co_author_id");

            switch (Scenario)
            {
                case Scenario.StrictCheckOnSetNull:
                    Note(modelBuilder, "author_id", DeleteBehavior.SetNull, Strict);
                    break;
                case Scenario.QuotedColumnOnSetNull:
                    Note(modelBuilder, "AuthorId", DeleteBehavior.SetNull,
                        "(done = false AND \"AuthorId\" IS NULL) OR (done = true AND \"AuthorId\" IS NOT NULL)");
                    break;
                case Scenario.RelaxedCheckOnSetNull:
                    Note(modelBuilder, "author_id", DeleteBehavior.SetNull,
                        "(done = false AND done_at IS NULL AND author_id IS NULL) OR (done = true AND done_at IS NOT NULL)");
                    break;
                case Scenario.StrictCheckOnCascade:
                    Note(modelBuilder, "author_id", DeleteBehavior.Cascade, Strict);
                    break;
                case Scenario.LongerColumnName:
                    Note(modelBuilder, "author_id", DeleteBehavior.SetNull,
                        "(done = false) OR (done = true AND co_author_id IS NOT NULL)");
                    break;
            }
        }

        private static void Note(ModelBuilder modelBuilder, string authorColumn, DeleteBehavior behavior, string check)
        {
            var note = modelBuilder.Entity<ProbeNote>();
            note.ToTable("probe_notes", t => t.HasCheckConstraint("ck_probe_notes_done", check));
            note.Property(n => n.AuthorId).HasColumnName(authorColumn);
            note.HasOne<ProbeUser>().WithMany().HasForeignKey(n => n.AuthorId).IsRequired(false).OnDelete(behavior);
        }
    }

    private sealed class ProbeModelCacheKeyFactory : IModelCacheKeyFactory
    {
        public object Create(DbContext context, bool designTime) =>
            (context.GetType(), ((ProbeContext)context).Scenario, designTime);
    }
}

/// <summary>Un check constraint che chiede <c>IS NOT NULL</c> su una colonna che una chiave <c>SET NULL</c> svuota.</summary>
internal sealed record SetNullCheckConflict(
    string ConstraintName,
    string Table,
    string Column,
    string PrincipalTable)
{
    public string Key => $"{ConstraintName}.{Column}";

    public string Describe() =>
        $"{ConstraintName} on {Table} asks for {Column} IS NOT NULL, and the key to {PrincipalTable} is SET NULL";
}

/// <summary>
/// Le coppie (check constraint, colonna) in cui il vincolo chiede <c>colonna IS NOT NULL</c> e una chiave esterna
/// <c>ON DELETE SET NULL</c> della stessa tabella può portare quella colonna a <c>NULL</c>.
/// </summary>
internal static class SetNullCheckConflicts
{
    public static IReadOnlyList<SetNullCheckConflict> Find(IModel model)
    {
        var conflicts = new HashSet<SetNullCheckConflict>();
        foreach (var entityType in model.GetEntityTypes())
        {
            var table = entityType.GetTableName();
            if (table is null || entityType.IsTableExcludedFromMigrations())
            {
                continue; // niente tabella, niente vincolo nel database
            }

            var storeObject = StoreObjectIdentifier.Table(table, entityType.GetSchema());
            var checks = entityType.GetCheckConstraints().ToList();
            if (checks.Count == 0)
            {
                continue;
            }

            foreach (var fk in entityType.GetForeignKeys().Where(fk => fk.DeleteBehavior == DeleteBehavior.SetNull))
            {
                var principalTable = fk.PrincipalEntityType.GetTableName() ?? fk.PrincipalEntityType.Name;
                foreach (var column in fk.Properties.Select(p => p.GetColumnName(storeObject)).OfType<string>())
                {
                    var asksForIt = AsksForNotNull(column);
                    foreach (var check in checks.Where(c => asksForIt.IsMatch(c.Sql)))
                    {
                        conflicts.Add(new SetNullCheckConflict(
                            check.Name ?? check.ModelName, table, column, principalTable));
                    }
                }
            }
        }

        return conflicts
            .OrderBy(c => c.Table, StringComparer.Ordinal)
            .ThenBy(c => c.ConstraintName, StringComparer.Ordinal)
            .ThenBy(c => c.Column, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// La colonna, fra virgolette o no, seguita da <c>IS NOT NULL</c>; non preceduta da una lettera, una cifra, un
    /// trattino basso o un punto, così <c>co_author_id</c> non conta come <c>author_id</c>.
    /// </summary>
    private static Regex AsksForNotNull(string column) =>
        new(
            $@"(?<![\w.""])""?{Regex.Escape(column)}""?\s+IS\s+NOT\s+NULL",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));
}
