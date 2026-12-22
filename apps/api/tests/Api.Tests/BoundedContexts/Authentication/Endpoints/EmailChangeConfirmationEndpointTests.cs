using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Api.BoundedContexts.Authentication.Domain.Entities;
using Api.BoundedContexts.Authentication.Domain.Events;
using Api.BoundedContexts.Authentication.Domain.Repositories;
using Api.BoundedContexts.Authentication.Domain.ValueObjects;
using Api.BoundedContexts.Authentication.Infrastructure.Repositories;
using Api.Infrastructure;
using Api.Infrastructure.DomainEventLog;
using Api.Infrastructure.Entities;
using Api.Infrastructure.Entities.DomainEventOutbox;
using Api.Services;
using Api.Services.Email;
using Api.Tests.Constants;
using Api.Tests.Infrastructure;
using Api.Tests.TestHelpers;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Api.Tests.BoundedContexts.Authentication.Endpoints;

/// <summary>A mail the host handed to its transport: who to, the subject, the body.</summary>
public sealed record RecordedMail(string To, string Subject, string HtmlBody);

/// <summary>Where a request of the race test stops, after reading the change request and before writing it.</summary>
public enum EmailChangeRacePoint
{
    /// <summary>The confirmation, once it has read the request by its token.</summary>
    ConfirmAfterLookup,

    /// <summary>The cancellation, once it has read the requests still waiting.</summary>
    CancelAfterOpenLookup,
}

/// <summary>
/// Un cancello per il test della concorrenza (#5449): ferma UNA richiesta dell'utente armato nel punto scelto, finché
/// il test non la lascia andare. Fuori dal test armato non ferma niente.
/// </summary>
public sealed class EmailChangeRace
{
    private readonly ConcurrentDictionary<Guid, Hold> _armed = new();

    public Hold Arm(Guid userId, EmailChangeRacePoint point)
    {
        var hold = new Hold(point);
        _armed[userId] = hold;
        return hold;
    }

    public void Disarm(Guid userId) => _armed.TryRemove(userId, out _);

    internal async Task PassAsync(Guid userId, EmailChangeRacePoint point)
    {
        if (!_armed.TryGetValue(userId, out var hold) || hold.Point != point || !hold.TryTake())
            return;

        hold.Reached.TrySetResult();
        // Mai un'attesa senza fine: se il test si rompe prima di lasciarla andare, la richiesta riparte da sola.
        await hold.Release.Task.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
    }

    public sealed class Hold(EmailChangeRacePoint point)
    {
        private int _taken;

        public EmailChangeRacePoint Point { get; } = point;

        /// <summary>Completed when the stopped request is at the gate.</summary>
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completed by the test to let it go on.</summary>
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal bool TryTake() => Interlocked.Exchange(ref _taken, 1) == 0;
    }
}

/// <summary>
/// La fixture di <see cref="EmailChangeConfirmationEndpointTests"/>: host per classe, database per test. Il
/// trasporto delle email (<see cref="IEmailSender"/>) è un doppio che le annota, quindi le email sono quelle che
/// <see cref="EmailService"/> compone davvero; il limite di richieste è un doppio che conta; il repository delle
/// richieste è quello vero, dietro il cancello di <see cref="EmailChangeRace"/>.
/// </summary>
public sealed class EmailChangeHostFixture(SharedTestcontainersFixture shared)
    : SharedHostPerTestDatabaseFixture(shared, "email_change")
{
    /// <summary>
    /// Le email partite. Vive quanto la classe, non quanto il test (#4050): ogni test filtra per gli indirizzi dei
    /// propri utenti, che sono nuovi a ogni test.
    /// </summary>
    public ConcurrentQueue<RecordedMail> Mails { get; } = new();

    /// <summary>Il cancello del test della concorrenza; disarmato, il repository è quello vero e basta.</summary>
    public EmailChangeRace Race { get; } = new();

    protected override WebApplicationFactory<Program> ConfigureHost(WebApplicationFactory<Program> factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(new RecordingSender(Mails));

            // L'host di prova ha un Redis finto, e il servizio vero lascia passare tutto quando Redis non risponde:
            // senza questo doppio il limite non si vedrebbe mai.
            services.RemoveAll<IRateLimitService>();
            services.AddSingleton<IRateLimitService>(new CountingRateLimit());

            services.RemoveAll<IEmailChangeRequestRepository>();
            services.AddScoped<EmailChangeRequestRepository>();
            services.AddScoped<IEmailChangeRequestRepository>(sp =>
                new RaceGatedRequests(sp.GetRequiredService<EmailChangeRequestRepository>(), Race));
        }));

    /// <summary>The real repository; it stops at the gate only where the race test needs it.</summary>
    private sealed class RaceGatedRequests(EmailChangeRequestRepository inner, EmailChangeRace race)
        : IEmailChangeRequestRepository
    {
        public Task AddAsync(EmailChangeRequest request, CancellationToken cancellationToken = default) =>
            inner.AddAsync(request, cancellationToken);

        public Task UpdateAsync(EmailChangeRequest request, CancellationToken cancellationToken = default) =>
            inner.UpdateAsync(request, cancellationToken);

        public async Task<EmailChangeRequest?> GetByConfirmTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default)
        {
            var request = await inner.GetByConfirmTokenHashAsync(tokenHash, cancellationToken);
            if (request is not null)
                await race.PassAsync(request.UserId, EmailChangeRacePoint.ConfirmAfterLookup);
            return request;
        }

        public Task<EmailChangeRequest?> GetByCancelTokenHashAsync(string tokenHash, CancellationToken cancellationToken = default) =>
            inner.GetByCancelTokenHashAsync(tokenHash, cancellationToken);

        public async Task<IReadOnlyList<EmailChangeRequest>> GetOpenByUserIdAsync(Guid userId, CancellationToken cancellationToken = default)
        {
            var open = await inner.GetOpenByUserIdAsync(userId, cancellationToken);
            await race.PassAsync(userId, EmailChangeRacePoint.CancelAfterOpenLookup);
            return open;
        }

        public Task<EmailChangeRequest?> GetLatestConfirmedByUserIdAsync(Guid userId, CancellationToken cancellationToken = default) =>
            inner.GetLatestConfirmedByUserIdAsync(userId, cancellationToken);

        public Task<string?> GetPendingNewEmailAsync(Guid userId, DateTime now, CancellationToken cancellationToken = default) =>
            inner.GetPendingNewEmailAsync(userId, now, cancellationToken);
    }

    private sealed class RecordingSender(ConcurrentQueue<RecordedMail> mails) : IEmailSender
    {
        public string ProviderName => "recording-5449";

        public Task SendAsync(EmailRequest request, CancellationToken cancellationToken = default)
        {
            mails.Enqueue(new RecordedMail(request.ToEmail, request.Subject, request.HtmlBody));
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Conta solo le richieste di cambio email, e ne ammette quante il chiamante dice (<c>maxTokens</c>) senza
    /// ricarica: in un test la finestra non scade. Ogni altro secchio passa, come fa il servizio vero con Redis giù,
    /// così il login e il reset della password di questi test non consumano nulla.
    /// </summary>
    private sealed class CountingRateLimit : IRateLimitService
    {
        private readonly ConcurrentDictionary<string, int> _counts = new(StringComparer.Ordinal);

        public Task<RateLimitResult> CheckRateLimitAsync(
            string key, int maxTokens, double refillRate, CancellationToken cancellationToken = default)
        {
            if (!key.StartsWith("email_change:", StringComparison.Ordinal))
                return Task.FromResult(new RateLimitResult(true, maxTokens, 0));

            var used = _counts.AddOrUpdate(key, 1, (_, n) => n + 1);
            return Task.FromResult(used <= maxTokens
                ? new RateLimitResult(true, maxTokens - used, 0)
                : new RateLimitResult(false, 0, 60));
        }

        public Task<RateLimitConfig> GetConfigForRoleAsync(string? role, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RateLimitConfig(100, 1));
    }
}

/// <summary>
/// #5449 — il cambio email dal profilo chiede la password attuale e la conferma dal nuovo indirizzo.
/// </summary>
/// <remarks>
/// Prima, <c>PUT /users/profile</c> con un'email diversa la cambiava subito: niente password, niente conferma, e un
/// indirizzo già usato rispondeva «Email is already in use», cioè diceva a chiunque avesse una sessione quali
/// indirizzi hanno un account. Ogni caso qui passa dall'HTTP e rilegge la riga dal database; le email si leggono sul
/// trasporto finto, così il link che si segue è quello che l'utente riceverebbe.
/// </remarks>
[Collection("Integration-GroupB")]
[Trait("Category", TestCategories.Integration)]
[Trait("Dependency", "PostgreSQL")]
[Trait("BoundedContext", "Authentication")]
[Trait("Issue", "5449")]
public sealed partial class EmailChangeConfirmationEndpointTests
    : IClassFixture<EmailChangeHostFixture>, IAsyncLifetime
{
    private const string ProfileUrl = "/api/v1/users/profile";
    private const string ConfirmUrl = "/api/v1/auth/email/change/confirm";
    private const string CancelUrl = "/api/v1/auth/email/change/cancel";
    private const string VerifyUrl = "/api/v1/auth/email/verify";
    private const string LoginUrl = "/api/v1/auth/login";
    private const string ResetRequestUrl = "/api/v1/auth/password-reset/request";
    private const string ResetVerifyUrl = "/api/v1/auth/password-reset/verify";

    private readonly EmailChangeHostFixture _hostFixture;
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;

    public EmailChangeConfirmationEndpointTests(EmailChangeHostFixture hostFixture)
    {
        _hostFixture = hostFixture;
    }

    public async ValueTask InitializeAsync()
    {
        // 🔴 BeginTestAsync DEVE precedere l'uso di _factory (#4050).
        await _hostFixture.BeginTestAsync();
        _factory = _hostFixture.Factory;
        _client = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        return ValueTask.CompletedTask;
    }

    // Generato a ogni esecuzione: GitGuardian segnala qualunque letterale assegnato a un membro che si chiama come
    // una password (vedi LoginLockoutPersistEndpointTests).
    private static string FreshSecret() => $"x{Guid.NewGuid():N}!A1";

    private static string FreshAddress(string label) => $"{label}-{Guid.NewGuid():N}@test.local";

    // ── La password ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ANewAddressWithoutThePassword_IsRefused_AndNothingIsSent()
    {
        var account = await SeedAccountAsync();
        var newAddress = FreshAddress("new");

        var response = await ChangeEmailAsync(account, newAddress, currentPassword: null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await ErrorCodeOfAsync(response)).Should().Be("current_password_required");
        (await ReadUserAsync(account.Id)).Email.Should().Be(account.Email);
        MailsTo(newAddress).Should().BeEmpty();
        MailsTo(account.Email).Should().BeEmpty();
    }

    [Fact]
    public async Task ANewAddressWithAWrongPassword_IsRefused_AndNothingIsSent()
    {
        var account = await SeedAccountAsync();
        var newAddress = FreshAddress("new");

        var response = await ChangeEmailAsync(account, newAddress, FreshSecret());

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await ErrorCodeOfAsync(response)).Should().Be("current_password_incorrect");
        (await ReadUserAsync(account.Id)).Email.Should().Be(account.Email);
        MailsTo(newAddress).Should().BeEmpty();
        MailsTo(account.Email).Should().BeEmpty();
    }

    [Fact]
    public async Task TheSameAddressAgain_NeedsNoPassword_AndChangesNothing()
    {
        // ProfileSection rimanda l'email a ogni salvataggio del nome: quella attuale, scritta in un altro modo, non è
        // un cambio e non deve chiedere la password.
        var account = await SeedAccountAsync();

        var response = await ChangeEmailAsync(account, account.Email.ToUpperInvariant(), currentPassword: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await ReadBodyAsync(response)).GetProperty("emailChangePending").GetBoolean().Should().BeFalse();
        MailsTo(account.Email).Should().BeEmpty();
    }

    // ── L'attesa ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task WithThePassword_TheAccountStaysOnTheOldAddress_UntilTheLinkIsFollowed()
    {
        var account = await SeedAccountAsync();
        var newAddress = FreshAddress("new");

        var response = await ChangeEmailAsync(account, newAddress, account.Secret);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await ReadBodyAsync(response)).GetProperty("emailChangePending").GetBoolean().Should().BeTrue();

        var saved = await ReadUserAsync(account.Id);
        saved.Email.Should().Be(account.Email, "the address changes only when the new one confirms");
        saved.EmailVerified.Should().BeTrue("the old address keeps its verification while the new one waits");

        // Il login e il reset della password usano il vecchio indirizzo.
        (await LoginAsync(newAddress, account.Secret)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await LoginAsync(account.Email, account.Secret)).StatusCode.Should().Be(HttpStatusCode.OK);

        await RequestPasswordResetAsync(newAddress);
        await RequestPasswordResetAsync(account.Email);
        MailsTo(newAddress).Should().ContainSingle("only the confirmation goes to the waiting address, no reset")
            .Which.HtmlBody.Should().Contain("/confirm-email-change?token=");
        MailsTo(account.Email).Should().Contain(m => m.HtmlBody.Contains("/reset-password?token="),
            "the reset goes to the address the account is on");

        // Il profilo dice che c'è un cambio in attesa.
        var profile = await GetProfileAsync(account);
        profile.GetProperty("email").GetString().Should().Be(account.Email);
        profile.GetProperty("pendingEmail").GetString().Should().Be(newAddress);
        profile.GetProperty("hasPassword").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task AWaitingAddress_OccupiesNothing_AndTheFirstToConfirmTakesIt()
    {
        var first = await SeedAccountAsync();
        var second = await SeedAccountAsync();
        var contested = FreshAddress("contested");

        (await ChangeEmailAsync(first, contested, first.Secret)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ChangeEmailAsync(second, contested, second.Secret)).StatusCode.Should().Be(HttpStatusCode.OK);

        var links = MailsTo(contested).Select(m => ConfirmTokenOf(m)).ToList();
        links.Should().HaveCount(2, "the address is free for both until one of them confirms");

        (await PostTokenAsync(ConfirmUrl, links[0])).StatusCode.Should().Be(HttpStatusCode.OK);
        var late = await PostTokenAsync(ConfirmUrl, links[1]);

        late.StatusCode.Should().Be(HttpStatusCode.Conflict, await late.Content.ReadAsStringAsync());
        (await ErrorCodeOfAsync(late)).Should().Be("email_taken");
        new[] { (await ReadUserAsync(first.Id)).Email, (await ReadUserAsync(second.Id)).Email }
            .Count(e => e == contested).Should().Be(1, "one account, one address");
    }

    // ── La conferma ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheConfirmationLink_MovesTheAccount_AndVerifiesTheNewAddress()
    {
        // Un account non ancora verificato, nel periodo di grazia: dopo la conferma è verificato.
        var account = await SeedAccountAsync(verified: false);
        var newAddress = FreshAddress("new");
        await ChangeEmailAsync(account, newAddress, account.Secret);

        var before = DateTime.UtcNow;
        var confirmed = await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(newAddress).Single()));

        confirmed.StatusCode.Should().Be(HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());
        var saved = await ReadUserAsync(account.Id);
        saved.Email.Should().Be(newAddress);
        saved.EmailVerified.Should().BeTrue();
        saved.EmailVerifiedAt.Should().NotBeNull().And.BeOnOrAfter(before.AddSeconds(-1));
        saved.VerificationGracePeriodEndsAt.Should().BeNull();

        (await LoginAsync(newAddress, account.Secret)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await LoginAsync(account.Email, account.Secret)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await GetProfileAsync(account)).GetProperty("pendingEmail").ValueKind.Should().Be(JsonValueKind.Null);

        // Il link si può seguire due volte (un'anteprima del client di posta, un doppio clic).
        (await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(newAddress).Single())))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TheChangeLink_IsNotARegistrationVerification()
    {
        // Il token del cambio non vive nella tabella della verifica della registrazione: seguito su /auth/email/verify
        // non verifica il vecchio indirizzo.
        var account = await SeedAccountAsync(verified: false);
        var newAddress = FreshAddress("new");
        await ChangeEmailAsync(account, newAddress, account.Secret);
        var changeToken = ConfirmTokenOf(MailsTo(newAddress).Single());

        var asVerification = await PostTokenAsync(VerifyUrl, changeToken);

        asVerification.StatusCode.Should().Be(HttpStatusCode.BadRequest, await asVerification.Content.ReadAsStringAsync());
        var saved = await ReadUserAsync(account.Id);
        saved.EmailVerified.Should().BeFalse("a change link must not verify the address the account is still on");
        saved.Email.Should().Be(account.Email);
    }

    [Fact]
    public async Task ASecondChange_VoidsTheLinkOfTheFirst()
    {
        var account = await SeedAccountAsync();
        var firstAddress = FreshAddress("first");
        var secondAddress = FreshAddress("second");
        await ChangeEmailAsync(account, firstAddress, account.Secret);
        await ChangeEmailAsync(account, secondAddress, account.Secret);

        var stale = await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(firstAddress).Single()));

        stale.StatusCode.Should().Be(HttpStatusCode.BadRequest, await stale.Content.ReadAsStringAsync());
        (await ErrorCodeOfAsync(stale)).Should().Be("email_change_link_invalid");
        (await ReadUserAsync(account.Id)).Email.Should().Be(account.Email);

        (await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(secondAddress).Single())))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadUserAsync(account.Id)).Email.Should().Be(secondAddress);
    }

    // ── L'indirizzo già usato ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnAddressOfAnotherAccount_GetsTheSameAnswer_AndNoConfirmationMail()
    {
        var requester = await SeedAccountAsync();
        var owner = await SeedAccountAsync();
        var control = await SeedAccountAsync();

        var taken = await ChangeEmailAsync(requester, owner.Email, requester.Secret);
        var free = await ChangeEmailAsync(control, FreshAddress("free"), control.Secret);

        taken.StatusCode.Should().Be(free.StatusCode).And.Be(HttpStatusCode.OK);
        (await taken.Content.ReadAsStringAsync()).Should().Be(await free.Content.ReadAsStringAsync(),
            "the answer must not tell a taken address from a free one");

        MailsTo(owner.Email).Should().BeEmpty("no confirmation goes to an address that already has an account");
        // Controllo positivo: la richiesta è arrivata fino alle email, ed è partito l'avviso al vecchio indirizzo.
        MailsTo(requester.Email).Should().ContainSingle().Which.HtmlBody.Should().Contain("/cancel-email-change?token=");
        (await ReadUserAsync(requester.Id)).Email.Should().Be(requester.Email);
        (await ReadUserAsync(owner.Id)).Email.Should().Be(owner.Email);
    }

    // ── L'avviso e l'annullamento ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheOldAddressIsWarned_AndItsLinkCancelsTheChange()
    {
        var account = await SeedAccountAsync();
        var newAddress = FreshAddress("new");
        await ChangeEmailAsync(account, newAddress, account.Secret);

        var notice = MailsTo(account.Email).Should().ContainSingle().Subject;
        var cancelled = await PostTokenAsync(CancelUrl, CancelTokenOf(notice));

        cancelled.StatusCode.Should().Be(HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        var afterCancel = await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(newAddress).Single()));
        afterCancel.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCodeOfAsync(afterCancel)).Should().Be("email_change_link_invalid");
        (await ReadUserAsync(account.Id)).Email.Should().Be(account.Email);
        (await GetProfileAsync(account)).GetProperty("pendingEmail").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task TheCancelLink_DoesNotConfirm()
    {
        var account = await SeedAccountAsync();
        var newAddress = FreshAddress("new");
        await ChangeEmailAsync(account, newAddress, account.Secret);

        var response = await PostTokenAsync(ConfirmUrl, CancelTokenOf(MailsTo(account.Email).Single()));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await ReadUserAsync(account.Id)).Email.Should().Be(account.Email);
    }

    [Fact]
    public async Task TheCancelLinkOfAnEarlierRequest_StopsTheOneStillWaiting()
    {
        // Chi ha una sessione rubata può chiedere un cambio dopo l'altro: il titolare annulla da qualunque avviso.
        var account = await SeedAccountAsync();
        var firstAddress = FreshAddress("first");
        var secondAddress = FreshAddress("second");
        await ChangeEmailAsync(account, firstAddress, account.Secret);
        var firstNotice = MailsTo(account.Email).Single();
        await ChangeEmailAsync(account, secondAddress, account.Secret);

        (await PostTokenAsync(CancelUrl, CancelTokenOf(firstNotice))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(secondAddress).Single())))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadUserAsync(account.Id)).Email.Should().Be(account.Email);
    }

    // ── Il ripristino dopo la conferma (decisione dell'utente, 2026-12-21) ─────────────────────────────────────

    [Fact]
    public async Task AfterTheConfirmation_TheCancelLinkBringsTheAccountBack_WithinSevenDays()
    {
        // Il caso per cui esiste: chi ha una sessione rubata conferma subito da un indirizzo suo, e chiede un reset
        // della password a quell'indirizzo. Il titolare segue il link dell'avviso: l'account torna com'era, con la
        // verifica che aveva (qui: non verificato, nel periodo di grazia), e l'intruso resta fuori.
        var account = await SeedAccountAsync(verified: false);
        var before = await ReadUserAsync(account.Id);
        var secondSession = await OpenAnotherSessionAsync(account);
        var newAddress = FreshAddress("taken-over");
        await ChangeEmailAsync(account, newAddress, account.Secret);
        (await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(newAddress).Single())))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        await RequestPasswordResetAsync(newAddress);
        var resetToken = ResetTokenOf(MailsTo(newAddress).Single(m => m.HtmlBody.Contains("/reset-password?token=")));
        (await VerifyResetTokenAsync(resetToken)).Should().Be(HttpStatusCode.OK, "the reset link works before the revert");

        var reverted = await PostTokenAsync(CancelUrl, CancelTokenOf(MailsTo(account.Email).Single()));

        reverted.StatusCode.Should().Be(HttpStatusCode.OK, await reverted.Content.ReadAsStringAsync());
        (await ReadBodyAsync(reverted)).GetProperty("reverted").GetBoolean().Should().BeTrue();

        var saved = await ReadUserAsync(account.Id);
        saved.Email.Should().Be(account.Email);
        saved.EmailVerified.Should().BeFalse("the account had not verified the old address, and gets back what it had");
        saved.EmailVerifiedAt.Should().BeNull();
        saved.VerificationGracePeriodEndsAt.Should().Be(before.VerificationGracePeriodEndsAt);

        // Ogni sessione è chiusa, quella da cui è partito il cambio e l'altra.
        (await ProfileStatusAsync(account.SessionToken)).Should().Be(HttpStatusCode.Unauthorized);
        (await ProfileStatusAsync(secondSession)).Should().Be(HttpStatusCode.Unauthorized);

        // Il link di reset chiesto al nuovo indirizzo non vale più.
        (await VerifyResetTokenAsync(resetToken)).Should().Be(HttpStatusCode.BadRequest);

        // Il titolare rientra dal suo indirizzo; il nuovo non porta più a niente.
        (await LoginAsync(account.Email, account.Secret)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await LoginAsync(newAddress, account.Secret)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Seguito di nuovo, il link della conferma non riporta l'account sul nuovo indirizzo.
        var confirmAgain = await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(newAddress).Single(m => m.HtmlBody.Contains("/confirm-email-change?token="))));
        confirmAgain.StatusCode.Should().Be(HttpStatusCode.BadRequest, await confirmAgain.Content.ReadAsStringAsync());
        (await ReadUserAsync(account.Id)).Email.Should().Be(account.Email);
    }

    [Fact]
    public async Task TheOwnerStillSignedIn_BringsTheAccountBack_FromTheSameBrowser()
    {
        // Il caso più probabile: il titolare segue il link da un browser dove ha ancora una sessione dello stesso
        // account. La richiesta porta una delle sessioni che il ripristino revoca, e il ripristino deve riuscire lo stesso.
        var account = await SeedAccountAsync();
        var newAddress = FreshAddress("new");
        await ChangeEmailAsync(account, newAddress, account.Secret);
        await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(newAddress).Single()));

        using var request = TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Post, CancelUrl, account.SessionToken, new { token = CancelTokenOf(MailsTo(account.Email).Single()) });
        using var reverted = await _client.SendAsync(request);

        reverted.StatusCode.Should().Be(HttpStatusCode.OK, await reverted.Content.ReadAsStringAsync());
        (await ReadBodyAsync(reverted)).GetProperty("reverted").GetBoolean().Should().BeTrue();
        (await ReadUserAsync(account.Id)).Email.Should().Be(account.Email);
        (await ProfileStatusAsync(account.SessionToken)).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AVerifiedAccount_ComesBackVerified_AsItWas()
    {
        var account = await SeedAccountAsync(verified: true);
        var before = await ReadUserAsync(account.Id);
        var newAddress = FreshAddress("new");
        await ChangeEmailAsync(account, newAddress, account.Secret);
        await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(newAddress).Single()));

        var reverted = await PostTokenAsync(CancelUrl, CancelTokenOf(MailsTo(account.Email).Single()));

        reverted.StatusCode.Should().Be(HttpStatusCode.OK, await reverted.Content.ReadAsStringAsync());
        var saved = await ReadUserAsync(account.Id);
        saved.Email.Should().Be(account.Email);
        saved.EmailVerified.Should().BeTrue();
        saved.EmailVerifiedAt.Should().Be(before.EmailVerifiedAt, "the old verification, not the one of the new address");
        saved.VerificationGracePeriodEndsAt.Should().BeNull();
    }

    [Fact]
    public async Task MoreThanSevenDaysAfterTheConfirmation_TheCancelLinkSaysItIsTooLate()
    {
        var account = await SeedAccountAsync();
        var newAddress = FreshAddress("new");
        await ChangeEmailAsync(account, newAddress, account.Secret);
        await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(newAddress).Single()));
        await MoveConfirmationBackAsync(account.Id, TimeSpan.FromDays(7).Add(TimeSpan.FromMinutes(1)));

        var late = await PostTokenAsync(CancelUrl, CancelTokenOf(MailsTo(account.Email).Single()));

        late.StatusCode.Should().Be(HttpStatusCode.Conflict, await late.Content.ReadAsStringAsync());
        (await ErrorCodeOfAsync(late)).Should().Be("email_change_revert_expired");
        (await ReadUserAsync(account.Id)).Email.Should().Be(newAddress);
        (await ProfileStatusAsync(account.SessionToken)).Should().Be(HttpStatusCode.OK, "nothing was revoked");
    }

    [Fact]
    public async Task AfterALaterChange_TheOldCancelLinkCannotBringTheAccountBack()
    {
        var account = await SeedAccountAsync();
        var firstAddress = FreshAddress("first");
        var secondAddress = FreshAddress("second");
        await ChangeEmailAsync(account, firstAddress, account.Secret);
        await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(firstAddress).Single()));
        (await ChangeEmailAsync(account, secondAddress, account.Secret)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(secondAddress).Single())))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var stale = await PostTokenAsync(CancelUrl, CancelTokenOf(MailsTo(account.Email).Single()));

        stale.StatusCode.Should().Be(HttpStatusCode.Conflict, await stale.Content.ReadAsStringAsync());
        (await ErrorCodeOfAsync(stale)).Should().Be("email_change_account_moved");
        (await ReadUserAsync(account.Id)).Email.Should().Be(secondAddress);
        (await ProfileStatusAsync(account.SessionToken)).Should().Be(HttpStatusCode.OK, "nothing was revoked");
    }

    [Fact]
    public async Task WhenTheOldAddressWasTakenMeanwhile_TheAccountStaysWhereItIs()
    {
        var account = await SeedAccountAsync();
        var newAddress = FreshAddress("new");
        await ChangeEmailAsync(account, newAddress, account.Secret);
        await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(newAddress).Single()));
        var other = await SeedAccountAsync(email: account.Email);

        var refused = await PostTokenAsync(CancelUrl, CancelTokenOf(MailsTo(account.Email).Single()));

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, await refused.Content.ReadAsStringAsync());
        (await ErrorCodeOfAsync(refused)).Should().Be("email_change_old_address_taken");
        (await ReadUserAsync(account.Id)).Email.Should().Be(newAddress);
        (await ReadUserAsync(other.Id)).Email.Should().Be(account.Email);
        (await ProfileStatusAsync(account.SessionToken)).Should().Be(HttpStatusCode.OK, "nothing was revoked");
    }

    // ── Il registro di sicurezza ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheRequest_TheCancellationAndTheRevert_GoToTheSecurityLog()
    {
        // Come la conferma (EmailChangedEvent), via outbox degli eventi di dominio e DomainEventAuditHandler.
        var account = await SeedAccountAsync();
        var stopped = FreshAddress("stopped");
        var confirmed = FreshAddress("confirmed");

        await ChangeEmailAsync(account, stopped, account.Secret);
        await PostTokenAsync(CancelUrl, CancelTokenOf(MailsTo(account.Email).Single()));
        await ChangeEmailAsync(account, confirmed, account.Secret);
        await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(confirmed).Single()));
        var lastNotice = MailsTo(account.Email).Last();
        (await PostTokenAsync(CancelUrl, CancelTokenOf(lastNotice))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await OutboxPayloadsAsync<EmailChangeRequestedEvent>(account.Id)).Should().HaveCount(2)
            .And.Contain(p => p.Contains(stopped, StringComparison.OrdinalIgnoreCase))
            .And.Contain(p => p.Contains(confirmed, StringComparison.OrdinalIgnoreCase));
        (await OutboxPayloadsAsync<EmailChangeCancelledEvent>(account.Id)).Should().ContainSingle()
            .Which.Should().Contain(stopped);
        (await OutboxPayloadsAsync<EmailChangeRevertedEvent>(account.Id)).Should().ContainSingle()
            .Which.Should().Contain(confirmed);
        (await OutboxPayloadsAsync<EmailChangedEvent>(account.Id)).Should().HaveCount(2, "the move and the move back");
    }

    [Fact]
    public async Task ARequestToATakenAddress_GoesToTheSecurityLogToo()
    {
        // La risposta all'utente è la stessa di un indirizzo libero; il registro deve vedere il tentativo.
        var requester = await SeedAccountAsync();
        var owner = await SeedAccountAsync();

        await ChangeEmailAsync(requester, owner.Email, requester.Secret);

        (await OutboxPayloadsAsync<EmailChangeRequestedEvent>(requester.Id)).Should().ContainSingle()
            .Which.Should().Contain(owner.Email);
    }

    // ── La concorrenza ──────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(EmailChangeRacePoint.ConfirmAfterLookup)]
    [InlineData(EmailChangeRacePoint.CancelAfterOpenLookup)]
    public async Task AConfirmationAndACancellationAtTheSameInstant_OneWins_TheOtherGetsAConflict(EmailChangeRacePoint stopped)
    {
        // La richiesta fermata ha già letto la riga; l'altra scrive per intero; poi la prima riparte e scrive su una
        // riga che non è più quella letta. Senza xmin vincerebbero entrambe: l'account si sposterebbe con il cambio
        // annullato, o il cambio confermato risulterebbe anche annullato.
        var account = await SeedAccountAsync();
        var newAddress = FreshAddress("new");
        await ChangeEmailAsync(account, newAddress, account.Secret);
        var confirmToken = ConfirmTokenOf(MailsTo(newAddress).Single());
        var cancelToken = CancelTokenOf(MailsTo(account.Email).Single());
        var confirmWaits = stopped == EmailChangeRacePoint.ConfirmAfterLookup;

        var hold = _hostFixture.Race.Arm(account.Id, stopped);
        Task<HttpResponseMessage>? loserCall = null;
        try
        {
            loserCall = Task.Run(() => PostTokenAsync(confirmWaits ? ConfirmUrl : CancelUrl, confirmWaits ? confirmToken : cancelToken));
            await hold.Reached.Task.WaitAsync(TimeSpan.FromSeconds(30));

            var winner = await PostTokenAsync(confirmWaits ? CancelUrl : ConfirmUrl, confirmWaits ? cancelToken : confirmToken);
            winner.StatusCode.Should().Be(HttpStatusCode.OK, await winner.Content.ReadAsStringAsync());

            hold.Release.TrySetResult();
            var loser = await loserCall;

            loser.StatusCode.Should().Be(HttpStatusCode.Conflict, await loser.Content.ReadAsStringAsync());
            (await ErrorCodeOfAsync(loser)).Should().Be("concurrent_edit");
        }
        finally
        {
            hold.Release.TrySetResult();
            // Non lasciarla in volo: WhenAny aspetta senza rilanciare, l'esito l'ha già letto il corpo del test.
            if (loserCall is not null)
                await Task.WhenAny(loserCall);

            _hostFixture.Race.Disarm(account.Id);
        }

        var request = await ReadRequestsAsync(account.Id);
        var saved = await ReadUserAsync(account.Id);
        if (confirmWaits)
        {
            // Ha vinto l'annullamento: l'account resta dov'era, e la richiesta è annullata, non confermata.
            saved.Email.Should().Be(account.Email);
            request.Should().ContainSingle().Which.Should().Match<EmailChangeRequestEntity>(r => r.CancelledAt != null && r.ConfirmedAt == null);
        }
        else
        {
            // Ha vinto la conferma: l'account è sul nuovo indirizzo, e la richiesta è confermata, non annullata.
            saved.Email.Should().Be(newAddress);
            request.Should().ContainSingle().Which.Should().Match<EmailChangeRequestEntity>(r => r.ConfirmedAt != null && r.CancelledAt == null);
        }
    }

    // ── L'account senza password ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnAccountWithoutAPassword_ChangesByTheConfirmationAlone()
    {
        var account = await SeedAccountAsync(withPassword: false);
        var newAddress = FreshAddress("new");

        var response = await ChangeEmailAsync(account, newAddress, currentPassword: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await ReadUserAsync(account.Id)).Email.Should().Be(account.Email, "the confirmation is still needed");
        (await GetProfileAsync(account)).GetProperty("hasPassword").GetBoolean().Should().BeFalse();

        (await PostTokenAsync(ConfirmUrl, ConfirmTokenOf(MailsTo(newAddress).Single())))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await ReadUserAsync(account.Id)).Email.Should().Be(newAddress);
    }

    // ── Il limite ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TooManyChanges_AreRefused_BeforeThePasswordIsChecked()
    {
        // Il limite viene prima della password, quindi limita anche chi prova password a caso con una sessione rubata.
        var account = await SeedAccountAsync();

        var codes = new List<string?>();
        for (var i = 0; i < 6; i++)
        {
            var response = await ChangeEmailAsync(account, FreshAddress("burst"), FreshSecret());
            codes.Add(await ErrorCodeOfAsync(response));
            if (i == 5)
                response.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        }

        codes.Take(5).Should().AllBe("current_password_incorrect");
        codes[5].Should().Be("email_change_rate_limited");

        var correct = await ChangeEmailAsync(account, FreshAddress("burst"), account.Secret);
        correct.StatusCode.Should().Be(HttpStatusCode.TooManyRequests, "the right password does not refill the bucket");
    }

    // ── Aiuti ───────────────────────────────────────────────────────────────────────────────────────────────────

    private sealed record Account(Guid Id, string Email, string Secret, string SessionToken);

    private async Task<Account> SeedAccountAsync(bool withPassword = true, bool verified = true, string? email = null)
    {
        var userId = Guid.NewGuid();
        email ??= FreshAddress("old");
        var secret = FreshSecret();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        db.Set<UserEntity>().Add(new UserEntity
        {
            Id = userId,
            Email = email,
            DisplayName = "Utente della prova",
            Role = "user",
            PasswordHash = withPassword ? PasswordHash.Create(secret).Value : null,
            Tier = "free",
            EmailVerified = verified,
            EmailVerifiedAt = verified ? DateTime.UtcNow.AddDays(-30) : null,
            // Non verificato ma nel periodo di grazia, altrimenti EmailVerificationMiddleware ferma la richiesta.
            VerificationGracePeriodEndsAt = verified ? null : DateTime.UtcNow.AddDays(7),
            CreatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();

        var (_, token) = await TestSessionHelper.CreateUserSessionAsync(db, userId);
        return new Account(userId, email, secret, token);
    }

    private Task<HttpResponseMessage> ChangeEmailAsync(Account account, string email, string? currentPassword) =>
        _client.SendAsync(TestSessionHelper.CreateAuthenticatedRequest(
            HttpMethod.Put, ProfileUrl, account.SessionToken, new { email, currentPassword }));

    private async Task<JsonElement> GetProfileAsync(Account account)
    {
        var response = await _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, ProfileUrl, account.SessionToken));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await ReadBodyAsync(response);
    }

    /// <summary>Un'altra sessione dello stesso utente, come un secondo dispositivo.</summary>
    private async Task<string> OpenAnotherSessionAsync(Account account)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var (_, token) = await TestSessionHelper.CreateUserSessionAsync(db, account.Id);
        return token;
    }

    private async Task<HttpStatusCode> ProfileStatusAsync(string sessionToken)
    {
        using var response = await _client.SendAsync(
            TestSessionHelper.CreateAuthenticatedRequest(HttpMethod.Get, ProfileUrl, sessionToken));
        return response.StatusCode;
    }

    private async Task<HttpStatusCode> VerifyResetTokenAsync(string token)
    {
        using var response = await _client.GetAsync($"{ResetVerifyUrl}?token={Uri.EscapeDataString(token)}");
        return response.StatusCode;
    }

    /// <summary>Sposta indietro la conferma delle richieste dell'utente: il tempo che passa, senza aspettarlo.</summary>
    private async Task MoveConfirmationBackAsync(Guid userId, TimeSpan by)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var moved = await db.EmailChangeRequests
            .Where(r => r.UserId == userId && r.ConfirmedAt != null)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.ConfirmedAt, r => r.ConfirmedAt - by));
        moved.Should().Be(1);
    }

    private async Task<List<EmailChangeRequestEntity>> ReadRequestsAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.EmailChangeRequests.AsNoTracking().Where(r => r.UserId == userId).ToListAsync();
    }

    /// <summary>
    /// I corpi delle righe di outbox di <typeparamref name="TEvent"/> per l'utente (vedi
    /// LoginLockoutPersistEndpointTests): il filtro sul corpo si fa in memoria, perché PayloadJson è jsonb.
    /// </summary>
    private async Task<List<string>> OutboxPayloadsAsync<TEvent>(Guid userId)
    {
        var eventType = EventTypeRegistry.AliasByType.TryGetValue(typeof(TEvent), out var alias)
            ? alias
            : typeof(TEvent).FullName!;

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        var payloads = await db.Set<DomainEventOutboxEntity>().AsNoTracking()
            .Where(r => r.EventType == eventType)
            .Select(r => r.PayloadJson)
            .ToListAsync();
        return payloads.Where(p => p.Contains(userId.ToString(), StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private Task<HttpResponseMessage> PostTokenAsync(string url, string token) =>
        _client.PostAsJsonAsync(url, new { token });

    private Task<HttpResponseMessage> LoginAsync(string email, string secret) =>
        _client.PostAsJsonAsync(LoginUrl, new { Email = email, Password = secret });

    private async Task RequestPasswordResetAsync(string email)
    {
        var response = await _client.PostAsJsonAsync(ResetRequestUrl, new { email });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private List<RecordedMail> MailsTo(string address) =>
        _hostFixture.Mails.Where(m => string.Equals(m.To, address, StringComparison.OrdinalIgnoreCase)).ToList();

    private static string ConfirmTokenOf(RecordedMail mail) => TokenOf(mail, ConfirmLink());

    private static string CancelTokenOf(RecordedMail mail) => TokenOf(mail, CancelLink());

    private static string ResetTokenOf(RecordedMail mail) => TokenOf(mail, ResetLink());

    private static string TokenOf(RecordedMail mail, Regex link)
    {
        var match = link.Match(mail.HtmlBody);
        match.Success.Should().BeTrue($"the mail to {mail.To} ({mail.Subject}) must carry the link");
        return Uri.UnescapeDataString(match.Groups["token"].Value);
    }

    [GeneratedRegex(@"/confirm-email-change\?token=(?<token>[A-Za-z0-9_\-%]+)", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ConfirmLink();

    [GeneratedRegex(@"/cancel-email-change\?token=(?<token>[A-Za-z0-9_\-%]+)", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex CancelLink();

    [GeneratedRegex(@"/reset-password\?token=(?<token>[A-Za-z0-9_\-%]+)", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ResetLink();

    private async Task<UserEntity> ReadUserAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MeepleAiDbContext>();
        return await db.Set<UserEntity>().AsNoTracking().SingleAsync(u => u.Id == userId);
    }

    private static async Task<JsonElement> ReadBodyAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    private static async Task<string?> ErrorCodeOfAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(text))
            return null;

        using var json = JsonDocument.Parse(text);
        return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("error", out var error)
            ? error.GetString()
            : null;
    }
}
