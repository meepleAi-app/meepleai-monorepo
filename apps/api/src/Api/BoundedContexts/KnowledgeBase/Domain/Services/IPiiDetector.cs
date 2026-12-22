using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;

namespace Api.BoundedContexts.KnowledgeBase.Domain.Services;

/// <summary>
/// Detects and redacts PII. The gateway applies it to the text bound for every client that is not local
/// (<c>ILlmClient.IsLocal</c>, read by <c>HybridLlmService.RedactsFor</c>): since #5466 that is OpenRouter and DeepSeek,
/// and only Ollama receives the text as written. The arguments of tool calls pass unchanged to every client (ADR-097).
/// Issue #5510 (an earlier numbering of the issues): GDPR compliance — PII detection and stripping, at first only before
/// OpenRouter calls.
/// </summary>
public interface IPiiDetector
{
    /// <summary>
    /// Scans text for PII matches.
    /// </summary>
    PiiScanResult Scan(string text);

    /// <summary>
    /// Redacts detected PII from text, replacing with typed placeholders.
    /// </summary>
    string Redact(string text, PiiScanResult result);

    /// <summary>
    /// Convenience method: scans and redacts in one call.
    /// </summary>
    string ScanAndRedact(string text);
}
