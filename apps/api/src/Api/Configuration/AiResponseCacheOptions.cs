namespace Api.Configuration;

/// <summary>
/// Whether <c>AiResponseCacheService</c> serves and stores AI answers (#5270).
/// </summary>
/// <remarks>
/// Off by default. Until #5270 the service never served an answer: its read stored a null that blocked
/// every later write. Turning it on starts sharing answers between users for a day, and the conditions
/// for that are listed in #5270 (invalidation when a PDF is indexed, a normalized game id in the key,
/// only complete non-empty answers, the readiness check before the read). When off, reads miss and
/// writes are dropped, so every caller behaves as it always has.
/// </remarks>
internal sealed class AiResponseCacheOptions
{
    public const string SectionName = "AiResponseCache";

    public bool Enabled { get; set; }
}
