namespace Api.SharedKernel.Domain.Covers;

/// <summary>
/// #5305 (tappa 1 di #5297): la tinta di un gioco, presa da un elenco chiuso di otto. Il server la
/// sceglie dalla copertina salvata nel nostro storage; un admin la può cambiare. Il client riceve solo
/// il nome (serializzato come stringa) e non calcola niente.
/// </summary>
/// <remarks>
/// <para>
/// I valori dei colori stanno in un solo posto, il CSS del frontend
/// (<c>apps/web/src/styles/design-tokens-canonical.css</c>, blocchi <c>[data-tint="…"]</c>); un test
/// architetturale verifica che i fondi usati qui per scegliere la tinta coincidano.
/// </para>
/// <para>
/// <see cref="Terracotta"/> è la tinta della casa e vale 0: un valore assente o non letto ricade su di
/// lei, come vuole la spec per un gioco senza copertina. I valori numerici sono persistiti: non
/// rinumerare.
/// </para>
/// </remarks>
public enum GameTint
{
    Terracotta = 0,
    Bosco = 1,
    Notte = 2,
    Petrolio = 3,
    Bordeaux = 4,
    Viola = 5,
    Grafite = 6,
    Sabbia = 7,
}
