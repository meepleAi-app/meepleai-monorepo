/**
 * InlineErrorBanner — una lettura non riuscita, detta dove sarebbe stato il contenuto, con «↻ Riprova» (#5367).
 *
 * Lo stesso riquadro per la conversazione che non si carica nella chat del gioco, per «Le tue conversazioni» che non si
 * leggono e per una conversazione che `/chat/[threadId]` non riesce ad aprire: un disegno solo, che non diverge. La
 * frase è un avviso (`role="alert"`), il ⚠️ è decorativo, e «Riprova» rilegge.
 */

import type { JSX } from 'react';

import { Button } from '@/components/ui/primitives/button';
import { cn } from '@/lib/utils';

export interface InlineErrorBannerProps {
  /** Cosa non è riuscito, in una frase. */
  readonly message: string;
  readonly onRetry: () => void;
  /** Il posto del riquadro nella pagina (margini), che decide chi lo monta. */
  readonly className?: string;
}

export function InlineErrorBanner({
  message,
  onRetry,
  className,
}: InlineErrorBannerProps): JSX.Element {
  return (
    <div
      className={cn(
        'flex items-start gap-2 rounded-lg border border-border-strong bg-muted p-3 text-base text-foreground',
        className
      )}
    >
      <span aria-hidden="true">⚠️</span>
      <div className="min-w-0">
        <p role="alert">{message}</p>
        <Button
          type="button"
          variant="outline"
          className="mt-2 border-border-strong font-extrabold"
          onClick={onRetry}
        >
          <span aria-hidden="true">↻</span> Riprova
        </Button>
      </div>
    </div>
  );
}
