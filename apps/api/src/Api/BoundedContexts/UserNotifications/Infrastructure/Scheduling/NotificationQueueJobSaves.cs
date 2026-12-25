using Microsoft.EntityFrameworkCore;

namespace Api.BoundedContexts.UserNotifications.Infrastructure.Scheduling;

/// <summary>
/// #5515: il salvataggio dei job che svuotano <c>notification_queue_items</c> (email e Slack).
/// </summary>
/// <remarks>
/// <para>
/// I job salvano una consegna alla volta sullo stesso contesto. Un salvataggio fallito lasciava nel tracker le righe che
/// non era riuscito a scrivere, e il salvataggio della consegna seguente provava a riscriverle: un errore su una consegna
/// bloccava tutte quelle dopo, fino alla fine del giro. Il caso che lo rende normale è la chiave <c>CASCADE</c> di
/// <c>recipient_user_id</c>: se un account se ne va a metà giro, le sue consegne spariscono, e l'aggiornamento di una
/// di esse tocca zero righe (<see cref="DbUpdateConcurrencyException"/>).
/// </para>
/// <para>
/// Qui un salvataggio fallito svuota il tracker prima di rilanciare. Il contesto di un job vive quanto la sua esecuzione e
/// tiene solo le consegne del giro, che il repository riaggancia al prossimo aggiornamento: svuotarlo non perde nulla
/// che non fosse già perso.
/// </para>
/// </remarks>
internal static class NotificationQueueJobSaves
{
    public static async Task SaveOrForgetAsync(this DbContext db, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            db.ChangeTracker.Clear();
            throw;
        }
    }
}
