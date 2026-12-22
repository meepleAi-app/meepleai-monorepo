using Api.BoundedContexts.KnowledgeBase.Domain.ValueObjects;

namespace Api.BoundedContexts.KnowledgeBase.Domain.Services;

/// <summary>
/// Detects and redacts PII. The gateway applies it only to the text bound for OpenRouter
/// (<c>HybridLlmService.RedactsFor</c>); DeepSeek is decided in #5466.
/// Issue #5510 (an earlier numbering of the issues): GDPR compliance — PII detection and stripping before OpenRouter
/// calls.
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
