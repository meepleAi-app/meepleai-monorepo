using System.Text.Encodings.Web;
using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace Api.Tests.TestHelpers;

/// <summary>
/// #5333: the names an account can carry that a reader other than its owner must not see.
/// </summary>
/// <remarks>
/// A name that is the account's address comes from OAuth or an admin; one that is the part before the «@» from an
/// accepted invitation, which saved it as the name. A reader who should not get the address gets neither, and a
/// name chosen by the user stays.
/// </remarks>
internal static class AnotherUsersName
{
    public const string Email = "marta.rossi@vecchio.it";
    public const string LocalPart = "marta.rossi";
    public const string ChosenName = "Marta la Rossa";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The name the account carries, and whether a reader may see it.</summary>
    public static TheoryData<string, bool> Names => new()
    {
        { Email, false },
        { LocalPart, false },
        { ChosenName, true },
    };

    /// <summary>The body of <paramref name="response"/> as a client gets it.</summary>
    public static string BodyOf(object? response) => JsonSerializer.Serialize(response, Json);

    /// <summary>
    /// Neither the address nor the part before the «@» is anywhere in the body; the chosen name is there when
    /// <paramref name="shown"/>.
    /// </summary>
    public static void ShouldShowOnlyAChosenName(object? response, string name, bool shown)
    {
        var body = BodyOf(response);

        body.Should().NotContainEquivalentOf(Email).And.NotContainEquivalentOf(LocalPart);
        if (shown)
        {
            body.Should().Contain(name);
        }
    }
}
