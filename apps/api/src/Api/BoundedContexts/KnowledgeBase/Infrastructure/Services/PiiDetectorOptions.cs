namespace Api.BoundedContexts.KnowledgeBase.Infrastructure.Services;

/// <summary>
/// Le categorie che <see cref="PiiDetector"/> cerca. Nascono con <c>bdf3a30f42</c> («#5510» in una numerazione
/// precedente delle issue).
/// <para>
/// #5471: la rimozione dei dati personali <b>non si configura</b>. Queste opzioni non sono legate a nessuna
/// sezione: in produzione valgono i valori qui sotto, tutti accesi. Restano come punto d'ingresso per i test del
/// detector. Legarle a una sezione, per esempio con <c>Bind</c>, renderebbe la tutela spegnibile da una variabile
/// d'ambiente: lo impedisce <c>HybridLlmServicePiiRedactionTests.TheGdprSection_DoesNotSwitchOffTheRedaction</c>.
/// </para>
/// </summary>
public sealed class PiiDetectorOptions
{
    /// <summary>
    /// Master toggle for PII detection. Default: true.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Detect email addresses. Default: true.
    /// </summary>
    public bool DetectEmails { get; set; } = true;

    /// <summary>
    /// Detect phone numbers (Italian and international). Default: true.
    /// </summary>
    public bool DetectPhones { get; set; } = true;

    /// <summary>
    /// Detect Italian fiscal codes (codice fiscale). Default: true.
    /// </summary>
    public bool DetectFiscalCodes { get; set; } = true;

    /// <summary>
    /// Detect credit card numbers. Default: true.
    /// </summary>
    public bool DetectCreditCards { get; set; } = true;
}
