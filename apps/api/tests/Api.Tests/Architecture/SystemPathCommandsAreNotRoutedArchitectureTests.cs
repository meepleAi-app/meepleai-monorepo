using System.Text.RegularExpressions;
using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Architecture;

/// <summary>
/// #5515: the commands that conclude, cancel and finalize a game night for the system, when its organizer deletes the
/// account. They do what the organizer's commands do without the organizer check: an endpoint that sent one would let any
/// authenticated user cancel or close a night that is not theirs. The decision of the user (issuecomment-8119632661):
/// «nessuna rotta HTTP deve guadagnare un modo di saltare il controllo».
/// <para>
/// So who builds each of them is a closed list, and none of the list is an endpoint. Adding a sender means editing this
/// test, which is where the question «does this caller decide for the system, and why?» gets asked.
/// </para>
/// </summary>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Architecture")]
[Trait("Issue", "5515")]
public sealed class SystemPathCommandsAreNotRoutedArchitectureTests
{
    /// <summary>Each system command, and the files (relative to <c>apps/api/src/Api/</c>) allowed to build one.</summary>
    public static TheoryData<string, string[]> Senders => new()
    {
        {
            "FinalizeSessionBySystemCommand",
            ["BoundedContexts/GameManagement/Application/Commands/GameNights/CompleteGameNightSessionCommandHandler.cs"]
        },
        {
            "CompleteGameNightSessionBySystemCommand",
            ["BoundedContexts/GameManagement/Application/Commands/GameNights/CompleteNightLinkForLiveSessionCommand.cs"]
        },
        {
            "CompleteGameNightBySystemCommand",
            ["BoundedContexts/GameManagement/Application/Commands/GameNights/CloseDepartingOrganizerGameNightsCommand.cs"]
        },
        {
            "CancelGameNightBySystemCommand",
            ["BoundedContexts/GameManagement/Application/Commands/GameNights/CloseDepartingOrganizerGameNightsCommand.cs"]
        },
        {
            "CloseDepartingOrganizerGameNightsCommand",
            [
                "BoundedContexts/Administration/Application/Commands/DeleteUserCommandHandler.cs",
                "BoundedContexts/Authentication/Application/Commands/DeleteOwnAccountCommandHandler.cs",
            ]
        },
    };

    [Theory]
    [MemberData(nameof(Senders))]
    public void TheCommand_IsBuiltOnlyByItsListedSenders(string command, string[] allowed)
    {
        var apiRoot = ApiSourceRoot();
        var construction = new Regex(@"\bnew\s+" + Regex.Escape(command) + @"\s*\(", RegexOptions.None, TimeSpan.FromSeconds(1));

        var building = Directory.EnumerateFiles(apiRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => construction.IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(apiRoot, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();

        building.Should().BeEquivalentTo(
            allowed,
            $"{command} skips the organizer check: only the listed files may build it (#5515). A target-typed "
            + "`new(...)` would escape this scan: build it by name");
    }

    [Theory]
    [MemberData(nameof(Senders))]
    public void TheCommand_IsNeverMentionedByAnEndpoint(string command, string[] allowed)
    {
        _ = allowed;
        var routing = Path.Combine(ApiSourceRoot(), "Routing");
        Directory.Exists(routing).Should().BeTrue("the endpoints live under Routing/");
        var word = new Regex(@"\b" + Regex.Escape(command) + @"\b", RegexOptions.None, TimeSpan.FromSeconds(1));

        var offenders = Directory.EnumerateFiles(routing, "*.cs", SearchOption.AllDirectories)
            .Where(f => word.IsMatch(File.ReadAllText(f)))
            .Select(f => Path.GetRelativePath(routing, f).Replace('\\', '/'))
            .ToList();

        offenders.Should().BeEmpty($"an endpoint that sends {command} lets its caller act on a night that is not theirs");
    }

    /// <summary>
    /// Internal, so a route in another assembly cannot reach it either, and the scan above is not the only guard. The
    /// type must exist: a renamed command would leave the scans checking a name nobody uses.
    /// </summary>
    [Theory]
    [MemberData(nameof(Senders))]
    public void TheCommand_IsAnInternalTypeOfTheApi(string command, string[] allowed)
    {
        _ = allowed;
        var type = typeof(Program).Assembly.GetTypes().SingleOrDefault(t => string.Equals(t.Name, command, StringComparison.Ordinal));

        type.Should().NotBeNull($"{command} is the name this test guards");
        type!.IsPublic.Should().BeFalse($"{command} skips the organizer check and must not be part of the public surface");
    }

    private static string ApiSourceRoot()
    {
        var root = SourceScanner.FindRepoRoot();
        root.Should().NotBeNull("the test binary must live inside the meepleai-monorepo repo");
        return Path.Combine(root!.FullName, "apps", "api", "src", "Api");
    }
}
