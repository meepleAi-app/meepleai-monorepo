using Api.Tests.Constants;
using FluentAssertions;
using Xunit;

namespace Api.Tests.Architecture;

/// <summary>
/// #5384 — <c>WebPushClient</c> is built only in <c>PushNotificationService</c>, and only on the factory's named client
/// that carries the SSRF pin (<c>PushNotificationService.HttpClientName</c>). The push endpoint is stored per user, and
/// <c>new WebPushClient()</c> builds its own <see cref="HttpClient"/>: no pin, redirects followed. That is how a user
/// could make the server POST to an internal host, and <see cref="EgressHttpClientPinArchitectureTests"/> did not see
/// it, because it reads <c>AddHttpClient</c> registrations and a library's own client has none.
/// </summary>
/// <remarks>
/// The scan reads CODE (<see cref="SourceScanner"/>): it sees the type name in a declaration, an alias or a target-typed
/// <c>new()</c>, and not in a comment or a string. The construction in the allowed file is matched as written: another
/// overload (<c>HttpClientHandler</c>, which cannot carry the pin) or another client name turns it red.
/// </remarks>
[Trait("Category", TestCategories.Unit)]
[Trait("BoundedContext", "Architecture")]
[Trait("Issue", "5384")]
public sealed class WebPushClientOnlyOnThePinnedClientArchitectureTests
{
    private const string TheOneAllowedFile = "Services/PushNotificationService.cs";
    private const string TheConstruction = "new WebPushClient(httpClientFactory.CreateClient(HttpClientName))";

    [Fact]
    public void NoCodeOutsideThePushServiceNamesWebPushClient()
    {
        var src = LocateApiSrc();
        var offenders = new List<string>();
        foreach (var path in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories).Where(p => !IsBuildOutput(p)))
        {
            var relative = Path.GetRelativePath(src, path).Replace('\\', '/');
            if (string.Equals(relative, TheOneAllowedFile, StringComparison.Ordinal))
            {
                continue;
            }

            var text = File.ReadAllText(path);
            offenders.AddRange(FindTypeName(text).Select(offset => $"{relative}:{LineOf(text, offset)}"));
        }

        offenders.Should().BeEmpty(
            "send push through IPushNotificationService, whose WebPushClient runs on the pinned client. Found:\n"
            + string.Join('\n', offenders));
    }

    [Fact]
    public void TheGateReallyLooksAtTheApi()
    {
        var files = Directory.EnumerateFiles(LocateApiSrc(), "*.cs", SearchOption.AllDirectories)
            .Where(p => !IsBuildOutput(p))
            .ToList();

        files.Count.Should().BeGreaterThan(500, "the scan must cover the whole API, not an empty folder");
        files.Should().Contain(p => p.Replace('\\', '/').EndsWith(TheOneAllowedFile, StringComparison.Ordinal),
            "the one allowed file is among the scanned ones");
    }

    [Fact]
    public void ThePushServiceBuildsTheClientOnlyOnThePinnedNamedClient()
    {
        var text = File.ReadAllText(Path.Combine(LocateApiSrc(), "Services", "PushNotificationService.cs"));

        SourceScanner.FindCodeOccurrences(text, TheConstruction).Should().ContainSingle(
            "the WebPushClient must run on the factory's named client with the SSRF pin");
        SourceScanner.FindCodeOccurrences(text, "new WebPushClient(").Should().ContainSingle(
            "one construction, the one above");
        SourceScanner.FindCodeOccurrences(text, "= new()").Should().BeEmpty(
            "a target-typed new() on the WebPushClient field would build the unpinned client");
    }

    [Fact]
    public void TheScanSeesTheTypeInCodeAndOnlyThere()
    {
        FindTypeName("_client = new WebPushClient();").Should().ContainSingle();
        FindTypeName("private readonly WebPushClient _client = new();").Should().ContainSingle();
        FindTypeName("using Push = WebPush.WebPushClient;").Should().ContainSingle();
        FindTypeName("// built a WebPushClient by hand").Should().BeEmpty();
        FindTypeName("/// <see cref=\"WebPushClient\"/>").Should().BeEmpty();
        FindTypeName("var s = \"WebPushClient\";").Should().BeEmpty();

        // A longer identifier that contains the name is not the type: the registration of the pinned client.
        FindTypeName("AddWebPushClient(services);").Should().BeEmpty();
        FindTypeName("internal static void AddWebPushClientForTests()").Should().BeEmpty();
    }

    /// <summary>The type name in code, as a whole identifier: not inside a longer one.</summary>
    private static List<int> FindTypeName(string text) =>
        SourceScanner.FindCodeOccurrences(text, "WebPushClient")
            .Where(offset => !IsIdentifierChar(text, offset - 1) && !IsIdentifierChar(text, offset + "WebPushClient".Length))
            .ToList();

    private static bool IsIdentifierChar(string text, int index) =>
        index >= 0 && index < text.Length && (char.IsLetterOrDigit(text[index]) || text[index] == '_');

    private static bool IsBuildOutput(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    private static int LineOf(string text, int offset) => text.AsSpan(0, offset).Count('\n') + 1;

    private static string LocateApiSrc()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);

        // In a git worktree `.git` is a file, not a directory: accepting both stops the climb at the right root.
        while (dir is not null)
        {
            var git = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git))
            {
                break;
            }

            dir = dir.Parent;
        }

        dir.Should().NotBeNull("the tests run inside the repository");
        var src = Path.Combine(dir!.FullName, "apps", "api", "src", "Api");
        Directory.Exists(src).Should().BeTrue($"the API sources must be at {src}");
        return src;
    }
}
