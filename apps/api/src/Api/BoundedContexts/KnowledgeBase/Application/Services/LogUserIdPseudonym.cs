using System.Security.Cryptography;
using System.Text;

namespace Api.BoundedContexts.KnowledgeBase.Application.Services;

/// <summary>
/// #5476 D5: the pseudonym of a user id in the LLM logs. HMAC-SHA256 keyed by the secret
/// <c>Gdpr:LogPseudonymization:Salt</c>, over the id in its <c>D</c> form; key and input are UTF-8.
/// </summary>
/// <remarks>
/// Without the key the pseudonym cannot be recomputed from the users table. The two functions before it could: the
/// JSONL file wrote the SHA-256 of the bare id, and the database the SHA-256 of the id followed by a salt that sat in
/// the source. Both forms come from the same HMAC, so an analyst can follow a user across the two logs, not find out
/// who it is. The match is on bytes, not on text: the file carries the first eight bytes in order, while the database
/// Guid prints its first three groups in reversed byte order (the layout of <c>new Guid(ReadOnlySpan&lt;byte&gt;)</c>).
/// A new key changes every pseudonym written after it; the ones already written stay as they are.
/// </remarks>
internal static class LogUserIdPseudonym
{
    /// <summary>The pseudonym that replaces <c>llm_request_logs.user_id</c>: the first sixteen bytes of the HMAC.</summary>
    public static Guid ForDatabase(string key, Guid userId) => new(Hmac(key, userId).AsSpan(0, 16));

    /// <summary>The <c>user_id</c> of the OpenRouter JSONL file: the first eight bytes of the HMAC, in lowercase hex.</summary>
    public static string ForLogFile(string key, Guid userId) =>
        Convert.ToHexString(Hmac(key, userId).AsSpan(0, 8)).ToLowerInvariant();

    private static byte[] Hmac(string key, Guid userId)
    {
        // An HMAC with no key is an unkeyed hash under another name.
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(userId.ToString("D")));
    }
}
