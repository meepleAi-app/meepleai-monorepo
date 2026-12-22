namespace Api.BoundedContexts.KnowledgeBase.Infrastructure.Services;

/// <summary>
/// Gli interruttori di <see cref="PiiDetector"/>: acceso o spento, e quali categorie cerca. Nascono con <c>bdf3a30f42</c> («#5510» in una numerazione
/// precedente delle issue).
/// <para>
/// #5471: la rimozione dei dati personali <b>non si configura</b>. Queste opzioni non sono legate a nessuna
/// sezione: in produzione valgono i valori qui sotto, tutti accesi. Restano come punto d'ingresso per i test del
/// detector. Legarle a una sezione, per esempio con <c>Bind</c>, renderebbe la tutela spegnibile da una variabile
/// d'ambiente: lo impediscono <c>HybridLlmServicePiiRedactionTests.TheGdprSection_DoesNotSwitchOffTheRedaction</c>
/// e <c>PiiDetectorOptionsAreNotConfigurableArchitectureTests</c>.
/// </para>
/// <para>
/// IBAN e partite IVA, riconosciuti da #5471, non hanno un interruttore: il detector li cerca sempre, quando è acceso.
/// </para>
/// </summary>
public sealed class PiiDetectorOptions
{
    /// <summary>
    /// Spegne il detector. Solo per i test: in produzione resta <c>true</c>, perché queste opzioni non si legano (#5471).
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
    /// Detect credit card numbers. Default: true. Da #5471 un numero conta solo se passa il controllo di Luhn e
    /// comincia con una cifra da 2 a 6.
    /// </summary>
    public bool DetectCreditCards { get; set; } = true;
}
