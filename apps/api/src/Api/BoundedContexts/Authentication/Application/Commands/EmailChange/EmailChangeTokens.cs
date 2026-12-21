using System.Buffers.Text;
using System.Security.Cryptography;
using Api.Helpers;

namespace Api.BoundedContexts.Authentication.Application.Commands.EmailChange;

/// <summary>
/// #5449: the two tokens of an email change. 32 random bytes in base64url go in the link; only their SHA-256 is
/// stored, as for the registration verification and the password reset.
/// </summary>
internal static class EmailChangeTokens
{
    private const int TokenSize = 32;

    public static string NewToken() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(TokenSize));

    public static string Hash(string token) => CryptographyHelper.ComputeSha256HashBase64(token);
}
