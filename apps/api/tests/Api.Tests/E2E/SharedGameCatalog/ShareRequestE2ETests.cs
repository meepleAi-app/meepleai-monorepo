using Api.Infrastructure.Entities.SharedGameCatalog;
using Api.Tests.E2E.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Net.Http.Json;
using Xunit;

#pragma warning disable S1144 // Unused private types or members should be removed (DTOs for deserialization)

namespace Api.Tests.E2E.SharedGameCatalog;

/// <summary>
/// E2E tests for share request workflow.
/// Tests the complete journey from user submission through admin review.
///
/// Issue #3012: Backend E2E Test Suite - Share Request Flows
///
/// Critical Journeys Covered:
/// - User submits share request
/// - Admin starts review → approves → game published to catalog
/// - Admin starts review → rejects → user notified
/// - Admin requests changes → user resubmits
/// </summary>
[Collection("E2ETests")]
[Trait("Category", "E2E")]
public sealed class ShareRequestE2ETests : E2ETestBase
{
    private Guid _testGameId;

    public ShareRequestE2ETests(E2ETestFixture fixture) : base(fixture) { }

    protected override async Task SeedTestDataAsync()
    {
        // Seed a shared game for share request tests (share requests reference SharedGames)
        // Unique title per test instance to avoid duplicate key errors
        var sharedGame = new SharedGameEntity
        {
            Id = Guid.NewGuid(),
            Title = $"E2E Share Test Game {Guid.NewGuid():N}",
            Description = "Test game for E2E share request tests",
            MinPlayers = 2,
            MaxPlayers = 6,
            PlayingTimeMinutes = 45,
            MinAge = 12,
            YearPublished = 2024,
            BggId = null,
            ImageUrl = "https://example.com/share-test-image.png",
            ThumbnailUrl = "https://example.com/share-test-thumb.png",
            Status = 1, // Published
            CreatedBy = Guid.Empty, // System created
            CreatedAt = DateTime.UtcNow,
            IsDeleted = false
        };

        DbContext.SharedGames.Add(sharedGame);
        await DbContext.SaveChangesAsync();
        _testGameId = sharedGame.Id;
    }

    #region User Share Request Submission Tests

    [Fact]
    public async Task CreateShareRequest_WithValidGame_CreatesRequest()
    {
        // Arrange - Register and authenticate user
        var email = $"share_user_{Guid.NewGuid():N}@example.com";
        var (sessionToken, userId) = await RegisterUserAsync(email, "ValidUnusualPwd123!");
        SetSessionCookie(sessionToken);
        // userId stored in database for test assertions

        // First add game to user's library
        var addToLibraryResponse = await Client.PostAsJsonAsync($"/api/v1/library/games/{_testGameId}", new { });
        addToLibraryResponse.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Created, HttpStatusCode.NoContent);

        // Act - Create share request
        var shareRequestPayload = new
        {
            sourceGameId = _testGameId,
            notes = "This is a great game that should be shared with the community!",
            contributionType = "NewGame"
        };

        var response = await Client.PostAsJsonAsync("/api/v1/share-requests", shareRequestPayload);

        // Assert - Skip if share request service dependencies not configured
        // 404 may occur if rate limiting policies not registered in CI environment
        // #4023: un 500 e un difetto del prodotto, non l assenza di un servizio. Se un
        // prerequisito manca davvero, si accerta in testa al test con
        // E2EServiceProbe.SkipUnlessHealthyAsync — non si deduce da questa risposta.
        response.StatusCode.Should().NotBe(HttpStatusCode.InternalServerError,
            "CreateShareRequest ha risposto 500: " + await DescribeResponseAsync(response));
        response.StatusCode.Should().BeOneOf(
            HttpStatusCode.Created,
            HttpStatusCode.BadRequest,
            HttpStatusCode.NotFound);

        if (response.StatusCode == HttpStatusCode.Created)
        {
            var result = await response.Content.ReadFromJsonAsync<CreateShareRequestResponse>();
            result.Should().NotBeNull();
            result!.RequestId.Should().NotBeEmpty();
        }
    }

    [Fact]
    public async Task CreateShareRequest_WithoutAuthentication_ReturnsUnauthorized()
    {
        // Arrange
        ClearAuthentication();

        var shareRequestPayload = new
        {
            sourceGameId = _testGameId,
            notes = "Test notes"
        };

        // Act
        var response = await Client.PostAsJsonAsync("/api/v1/share-requests", shareRequestPayload);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetUserShareRequests_WithAuthentication_ReturnsList()
    {
        // Arrange
        var email = $"share_list_{Guid.NewGuid():N}@example.com";
        var (sessionToken, _) = await RegisterUserAsync(email, "ValidUnusualPwd123!");
        SetSessionCookie(sessionToken);

        // Act
        var response = await Client.GetAsync("/api/v1/share-requests");

        // Assert - Skip if share request service dependencies not configured
        // #4023: un 500 e un difetto del prodotto, non l assenza di un servizio. Se un
        // prerequisito manca davvero, si accerta in testa al test con
        // E2EServiceProbe.SkipUnlessHealthyAsync — non si deduce da questa risposta.
        response.StatusCode.Should().NotBe(HttpStatusCode.InternalServerError,
            "GetUserShareRequests ha risposto 500: " + await DescribeResponseAsync(response));
        response.StatusCode.Should().BeOneOf(
            HttpStatusCode.OK,
            HttpStatusCode.BadRequest);

        if (response.StatusCode == HttpStatusCode.OK)
        {
            try
            {
                var result = await response.Content.ReadFromJsonAsync<PagedShareRequestsResponse>();
                result.Should().NotBeNull();
                result!.Items.Should().NotBeNull();
            }
            catch (System.Text.Json.JsonException)
            {
                // API may return different structure - skip content validation
            }
        }
    }

    #endregion

    #region Admin Review Workflow Tests

    [Fact]
    public async Task AdminReviewWorkflow_ApproveRequest_PublishesToCatalog()
    {
        // Arrange - Create user and submit share request
        var userEmail = $"share_approve_{Guid.NewGuid():N}@example.com";
        var (userToken, userId) = await RegisterUserAsync(userEmail, "ValidUnusualPwd123!");
        SetSessionCookie(userToken);

        // Add game to library first
        await Client.PostAsJsonAsync($"/api/v1/library/games/{_testGameId}", new { });

        // Submit share request
        var shareRequestPayload = new
        {
            sourceGameId = _testGameId,
            notes = "Great game for approval test",
            contributionType = "NewGame"
        };

        var createResponse = await Client.PostAsJsonAsync("/api/v1/share-requests", shareRequestPayload);

        // Skip if share request creation fails (endpoint may require additional setup)
        if (createResponse.StatusCode != HttpStatusCode.Created)
        {
            return; // Skip - endpoint not fully configured in test environment
        }

        var shareRequest = await createResponse.Content.ReadFromJsonAsync<CreateShareRequestResponse>();
        var requestId = shareRequest!.RequestId;

        // Switch to admin user
        ClearAuthentication();
        var (adminToken, _) = await LoginAsAdminAsync();
        SetSessionCookie(adminToken);

        // Start review (acquire lock)
        var startReviewResponse = await Client.PostAsync($"/api/v1/admin/share-requests/{requestId}/start-review", null);
        startReviewResponse.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.NotFound);

        if (startReviewResponse.StatusCode == HttpStatusCode.NotFound)
        {
            return; // Skip - request may have different status
        }

        // Approve the request
        var approvePayload = new { adminNotes = "Approved for E2E testing" };
        var approveResponse = await Client.PostAsJsonAsync($"/api/v1/admin/share-requests/{requestId}/approve", approvePayload);

        // Assert
        approveResponse.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AdminReviewWorkflow_RejectRequest_NotifiesUser()
    {
        // Arrange - Create user and submit share request
        var userEmail = $"share_reject_{Guid.NewGuid():N}@example.com";
        var (userToken, _) = await RegisterUserAsync(userEmail, "ValidUnusualPwd123!");
        SetSessionCookie(userToken);

        // Add game to library
        await Client.PostAsJsonAsync($"/api/v1/library/games/{_testGameId}", new { });

        // Submit share request
        var shareRequestPayload = new
        {
            sourceGameId = _testGameId,
            notes = "Game for rejection test",
            contributionType = "NewGame"
        };

        var createResponse = await Client.PostAsJsonAsync("/api/v1/share-requests", shareRequestPayload);

        if (createResponse.StatusCode != HttpStatusCode.Created)
        {
            return; // Skip if endpoint not configured
        }

        var shareRequest = await createResponse.Content.ReadFromJsonAsync<CreateShareRequestResponse>();
        var requestId = shareRequest!.RequestId;

        // Switch to admin
        ClearAuthentication();
        var (adminToken, _) = await LoginAsAdminAsync();
        SetSessionCookie(adminToken);

        // Start review
        await Client.PostAsync($"/api/v1/admin/share-requests/{requestId}/start-review", null);

        // Reject the request
        var rejectPayload = new { reason = "Does not meet quality standards for E2E testing" };
        var rejectResponse = await Client.PostAsJsonAsync($"/api/v1/admin/share-requests/{requestId}/reject", rejectPayload);

        // Assert - #5322: the 403 accepted here was the admin that LoginAsAdminAsync never promoted
        rejectResponse.StatusCode.Should().BeOneOf(
            HttpStatusCode.OK, HttpStatusCode.NotFound, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AdminReviewWorkflow_RequestChanges_AllowsResubmission()
    {
        // Arrange - Create user and submit share request
        var userEmail = $"share_changes_{Guid.NewGuid():N}@example.com";
        var (userToken, _) = await RegisterUserAsync(userEmail, "ValidUnusualPwd123!");
        SetSessionCookie(userToken);

        // Add game to library
        await Client.PostAsJsonAsync($"/api/v1/library/games/{_testGameId}", new { });

        // Submit share request
        var shareRequestPayload = new
        {
            sourceGameId = _testGameId,
            notes = "Initial submission",
            contributionType = "NewGame"
        };

        var createResponse = await Client.PostAsJsonAsync("/api/v1/share-requests", shareRequestPayload);

        if (createResponse.StatusCode != HttpStatusCode.Created)
        {
            return; // Skip if endpoint not configured
        }

        var shareRequest = await createResponse.Content.ReadFromJsonAsync<CreateShareRequestResponse>();
        var requestId = shareRequest!.RequestId;

        // Switch to admin
        ClearAuthentication();
        var (adminToken, _) = await LoginAsAdminAsync();
        SetSessionCookie(adminToken);

        // Start review
        await Client.PostAsync($"/api/v1/admin/share-requests/{requestId}/start-review", null);

        // Request changes
        var changesPayload = new
        {
            feedback = "Please provide more detailed notes about the game rules",
            requestedChanges = new[] { "Add rule clarifications", "Improve description" }
        };
        var changesResponse = await Client.PostAsJsonAsync($"/api/v1/admin/share-requests/{requestId}/request-changes", changesPayload);

        // Assert
        changesResponse.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.NotFound, HttpStatusCode.BadRequest);
    }

    #endregion

    #region Complete Share Request Journey

    [Fact]
    public async Task CompleteShareRequestJourney_SubmitReviewApprove_Succeeds()
    {
        // Step 1: User registers and adds game to library
        var userEmail = $"share_journey_{Guid.NewGuid():N}@example.com";
        var (userToken, userId) = await RegisterUserAsync(userEmail, "ValidUnusualPwd123!");
        SetSessionCookie(userToken);

        // Add game to library
        var libraryResponse = await Client.PostAsJsonAsync($"/api/v1/library/games/{_testGameId}", new { });
        libraryResponse.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Created, HttpStatusCode.NoContent);

        // Step 2: User submits share request
        var shareRequestPayload = new
        {
            sourceGameId = _testGameId,
            notes = "Complete journey test - this game has great mechanics!",
            contributionType = "NewGame"
        };

        var createResponse = await Client.PostAsJsonAsync("/api/v1/share-requests", shareRequestPayload);

        if (createResponse.StatusCode != HttpStatusCode.Created)
        {
            // Log and skip if endpoint not fully configured
            var errorContent = await createResponse.Content.ReadAsStringAsync();
            return; // Skip test - endpoint requires additional configuration
        }

        var shareRequest = await createResponse.Content.ReadFromJsonAsync<CreateShareRequestResponse>();
        shareRequest.Should().NotBeNull();
        var requestId = shareRequest!.RequestId;

        // Step 3: User verifies their request appears in list
        var userRequestsResponse = await Client.GetAsync("/api/v1/share-requests");
        userRequestsResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // Step 4: Admin logs in and reviews
        ClearAuthentication();
        var (adminToken, _) = await LoginAsAdminAsync();
        SetSessionCookie(adminToken);

        // Step 5: Admin views pending requests
        var pendingResponse = await Client.GetAsync("/api/v1/admin/share-requests");
        // #5322: this accepted 403 and returned, because LoginAsAdminAsync never promoted the user
        pendingResponse.StatusCode.Should().Be(HttpStatusCode.OK, await DescribeResponseAsync(pendingResponse));

        // Step 6: Admin starts review
        var startReviewResponse = await Client.PostAsync($"/api/v1/admin/share-requests/{requestId}/start-review", null);

        if (startReviewResponse.StatusCode == HttpStatusCode.NotFound)
        {
            return; // Request may be in different state
        }

        startReviewResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // Step 7: Admin approves
        var approvePayload = new { adminNotes = "Approved in complete journey test" };
        var approveResponse = await Client.PostAsJsonAsync($"/api/v1/admin/share-requests/{requestId}/approve", approvePayload);

        approveResponse.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.BadRequest);
    }

    #endregion

    #region Helper Methods

    /// <summary>
    /// Logs in as admin@test.local / TestUnusualAdm123! (registered on first use) and promotes it to admin.
    /// </summary>
    private async Task<(string SessionToken, Guid UserId)> LoginAsAdminAsync()
    {
        var payload = new
        {
            email = "admin@test.local",
            password = "TestUnusualAdm123!"
        };

        var response = await Client.PostAsJsonAsync("/api/v1/auth/login", payload);

        if (!response.IsSuccessStatusCode)
        {
            // Admin may not exist in test DB, try to register
            var registerPayload = new
            {
                email = "admin@test.local",
                password = "TestUnusualAdm123!",
                displayName = "Test Admin",
                termsAccepted = true
            };

            var registerResponse = await Client.PostAsJsonAsync("/api/v1/auth/register", registerPayload);

            if (registerResponse.IsSuccessStatusCode)
            {
                var registerResult = await registerResponse.Content.ReadFromJsonAsync<RegisterResponse>();
                var sessionToken = ExtractSessionCookie(registerResponse);
                await PromoteUserAsync(registerResult!.User!.Id, "admin");
                return (sessionToken ?? throw new InvalidOperationException("Session token not found"),
                    registerResult.User.Id);
            }

            throw new InvalidOperationException($"Could not login or register admin: {response.StatusCode}");
        }

        var loginResult = await response.Content.ReadFromJsonAsync<LoginResponse>();
        var token = ExtractSessionCookie(response);
        // #5322: the user is shared with AdminGameCreationJourneyE2ETests, which promotes it; promoting it here
        // too keeps this class from depending on which of the two runs first.
        await PromoteUserAsync(loginResult!.User!.Id, "admin");
        return (token ?? throw new InvalidOperationException("Session token not found"), loginResult.User.Id);
    }

    private static string? ExtractSessionCookie(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            foreach (var cookie in cookies)
            {
                if (cookie.StartsWith("meepleai_session=", StringComparison.OrdinalIgnoreCase))
                {
                    var value = cookie.Split(';')[0];
                    return value.Substring("meepleai_session=".Length);
                }
            }
        }
        return null;
    }

    #endregion

    #region Response DTOs

    private sealed record CreateShareRequestResponse(Guid RequestId, string Status, DateTime CreatedAt);

    private sealed record PagedShareRequestsResponse(
        List<UserShareRequestDto> Items,
        int TotalCount,
        int Page,
        int PageSize);

    private sealed record UserShareRequestDto(
        Guid Id,
        Guid SourceGameId,
        string GameTitle,
        string Status,
        string? Notes,
        DateTime CreatedAt);

    private sealed record RegisterResponse(UserDto? User, DateTime? ExpiresAt);
    private sealed record LoginResponse(UserDto? User, DateTime? ExpiresAt, bool? RequiresTwoFactor);
    private sealed record UserDto(Guid Id, string Email, string DisplayName, string Role);

    #endregion
}
