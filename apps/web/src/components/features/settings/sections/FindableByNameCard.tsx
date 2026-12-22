'use client';

import { useId, useState } from 'react';

import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { AlertCircle, Loader2 } from 'lucide-react';

import { Switch } from '@/components/ui/forms/switch';
import { api } from '@/lib/api';

/**
 * #5447: «they can find me by name», off by default.
 *
 * The player search (night wizard, «Aggiungi giocatore» of a live game) finds only who already played with the person
 * searching — a night where both are seated, a live game both agreed to — and the accounts that turned this on. It is
 * read and written with the other preferences (`GET`/`PUT /users/preferences`); the switch saves at once, and goes back
 * to what the server holds when the save fails.
 */
export function FindableByNameCard(): React.JSX.Element {
  const switchId = useId();
  const descriptionId = `${switchId}-description`;
  const queryClient = useQueryClient();
  const [failed, setFailed] = useState(false);

  const prefsQuery = useQuery({
    queryKey: ['preferences'],
    queryFn: () => api.auth.getPreferences(),
  });

  const update = useMutation({
    mutationFn: (findableByName: boolean) => api.auth.updatePreferences({ findableByName }),
    onMutate: () => setFailed(false),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['preferences'] });
      void queryClient.invalidateQueries({ queryKey: ['profile'] });
    },
    onError: () => setFailed(true),
  });

  const saved = prefsQuery.data?.findableByName ?? false;
  // While the save is in flight the switch shows the value asked for; after a failure, the saved one again.
  const checked = update.isPending && update.variables !== undefined ? update.variables : saved;

  return (
    <section
      className="bg-card border border-border rounded-lg p-5 space-y-3"
      data-testid="findable-by-name-card"
    >
      <h3 className="font-bold text-foreground">Chi può trovarti</h3>

      <div className="flex items-start justify-between gap-4">
        <div className="space-y-1">
          <label htmlFor={switchId} className="text-sm font-medium text-foreground">
            Possono trovarmi per nome
          </label>
          <p id={descriptionId} className="text-xs text-muted-foreground">
            Spento, ti trova cercando il tuo nome solo chi ha già giocato con te: in una serata in
            cui eravate entrambi seduti, o in una partita in cui hai accettato il posto. Acceso, ti
            trova chiunque abbia un account. Gli altri possono sempre invitarti per email.
          </p>
        </div>

        {prefsQuery.isLoading ? (
          <Loader2 className="h-5 w-5 animate-spin text-muted-foreground" aria-label="Loading" />
        ) : (
          <Switch
            id={switchId}
            aria-describedby={descriptionId}
            checked={checked}
            disabled={prefsQuery.isError || update.isPending}
            onCheckedChange={value => update.mutate(value)}
            data-testid="findable-by-name-switch"
          />
        )}
      </div>

      {(failed || prefsQuery.isError) && (
        <div
          role="alert"
          className="flex items-center gap-2 p-2 rounded-md bg-destructive/10 text-destructive-text text-sm"
        >
          <AlertCircle className="h-4 w-4 shrink-0" aria-hidden />
          <span>
            {prefsQuery.isError
              ? 'Errore caricamento preferenze.'
              : 'Non è stato possibile salvare. Riprova.'}
          </span>
        </div>
      )}
    </section>
  );
}
