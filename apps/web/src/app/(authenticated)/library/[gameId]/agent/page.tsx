/**
 * `/library/[gameId]/agent` — la chat del gioco a tutta pagina (#5315, decisione 10 del piano), fino alla chat per
 * gioco della tappa 3.
 *
 * Prima reindirizzava a `?tab=aiChat`, la scheda della chat della vecchia pagina a schede. Ora è quella chat
 * (`GameChatTab`, con l'id e il titolo del gioco, come gliela passava la scheda) a tutta pagina, con un titolo e il
 * ritorno alla pagina del gioco. Ci portano «Chiedi alle regole» della pagina del gioco, il vecchio `?tab=aiChat` delle
 * notifiche (la pagina del gioco lo manda qui) e i link che già puntavano qui: qui nessun link riporta a `?tab=aiChat`,
 * quindi nessun ciclo.
 *
 * La chat si apre quando lo stato delle regole lo permette (`useGameRulesStatus`, la lettura della pastiglia della
 * fascia, `askRulesAction`). Altrimenti la pagina dice perché, come «Chiedi alle regole»: le regole in preparazione, da
 * caricare (con il caricamento), da dichiarare (sulla pagina del gioco), o di chi ha il gioco (lista dei desideri). Un
 * guasto sullo stato apre la chat, che se non può rispondere lo dice.
 *
 * Dove porta un id che non è un gioco del catalogo nella libreria lo decide `libraryGameRoute`, come per la pagina del
 * gioco; il librogame torna alla sua vista, come quando questo indirizzo portava a `?tab=aiChat`.
 */

'use client';

import { useEffect, type JSX, type ReactNode } from 'react';

import Link from 'next/link';
import { useParams, useRouter } from 'next/navigation';

import { GameChatTab } from '@/components/features/game-chat';
import {
  askRulesAction,
  gamePageModelFromLibrary,
  pageRulesStatus,
} from '@/components/features/game-page/game-page-model';
import {
  LibraryGameError,
  LibraryGameNotFound,
} from '@/components/features/game-page/LibraryGameStates';
import { Skeleton } from '@/components/ui/feedback/skeleton';
import { useGameRulesStatus } from '@/hooks/queries/useGameRulesStatus';
import type { LibraryGameDetail } from '@/hooks/queries/useLibrary';

import { useLibraryGameRoute } from '../_lib/use-library-game-route';
import { CHAT_PAGE, ChatPageSkeleton } from './_components/ChatPageSkeleton';

const NOTICE_LINK =
  'mt-2 inline-flex rounded-sm font-extrabold text-foreground underline-offset-4 hover:underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring';

function Notice({
  title,
  children,
  action,
}: {
  readonly title: string;
  readonly children: string;
  readonly action?: ReactNode;
}): JSX.Element {
  return (
    <div className="m-4 rounded-lg border border-border-strong bg-card p-4 text-sm text-card-foreground">
      <p className="font-bold">{title}</p>
      <p className="text-muted-foreground">{children}</p>
      {action}
    </div>
  );
}

function RulesChat({ detail }: { readonly detail: LibraryGameDetail }): JSX.Element {
  const model = gamePageModelFromLibrary(detail);
  const rules = useGameRulesStatus(model.id);
  const gamePage = `/library/${model.id}`;

  let body: JSX.Element;
  if (rules.isLoading) {
    body = (
      <div aria-busy="true" className="flex flex-1 flex-col gap-3 p-4">
        <p role="status" className="sr-only">
          Controllo le regole del gioco…
        </p>
        <Skeleton className="h-12 w-2/3" />
        <Skeleton className="h-12 w-1/2 self-end" />
      </div>
    );
  } else {
    switch (askRulesAction(pageRulesStatus(rules.status, model.ownership))) {
      case 'chat':
        body = (
          <div className="min-h-0 flex-1">
            <GameChatTab gameId={model.id} gameTitle={model.title} />
          </div>
        );
        break;
      case 'wait':
        body = (
          <Notice title="Le regole sono in preparazione">
            Il PDF è arrivato e lo stiamo leggendo: quando è pronto potrai fare domande sulle
            regole.
          </Notice>
        );
        break;
      case 'upload':
        body = (
          <Notice
            title="Per fare domande servono le regole"
            action={
              <Link href={`/library/${model.id}/kb`} className={NOTICE_LINK}>
                Carica il PDF <span aria-hidden="true">›</span>
              </Link>
            }
          >
            Carica il PDF del regolamento: quando l&apos;abbiamo letto potrai fare domande.
          </Notice>
        );
        break;
      case 'declare':
        body = (
          <Notice
            title="Dichiara di avere il gioco"
            action={
              <Link href={gamePage} className={NOTICE_LINK}>
                Vai alla pagina del gioco <span aria-hidden="true">›</span>
              </Link>
            }
          >
            Le regole rispondono a chi ha il gioco: dichiaralo dalla sua pagina, con «Chiedi alle
            regole».
          </Notice>
        );
        break;
      case 'owners-only':
        body = (
          <Notice title="Le regole sono di chi ha il gioco">
            Questo gioco è nella tua lista dei desideri: quando sarà tuo, dichiara di possederlo per
            fare domande sulle regole.
          </Notice>
        );
        break;
    }
  }

  return (
    <div className={CHAT_PAGE}>
      <div className="border-b border-border px-4 py-3">
        <Link
          href={gamePage}
          className="inline-flex rounded-sm text-sm font-bold text-muted-foreground underline-offset-4 hover:underline focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
        >
          <span aria-hidden="true">‹&nbsp;</span>Torna a {model.title}
        </Link>
        <h1 className="text-xl font-extrabold leading-tight">
          Chiedi alle regole di {model.title}
        </h1>
      </div>
      {body}
    </div>
  );
}

export default function LibraryGameChatPage(): JSX.Element {
  const params = useParams<{ gameId: string }>();
  const gameId = params?.gameId ?? '';
  const router = useRouter();
  const { route, retry } = useLibraryGameRoute(gameId);

  // The libro game has its own view, which this address reached through `?tab=aiChat` before.
  const libro = route.kind === 'libro';
  useEffect(() => {
    if (libro) router.replace(`/library/${gameId}`);
  }, [libro, gameId, router]);

  switch (route.kind) {
    case 'loading':
    case 'verify':
    case 'redirect':
    case 'libro':
      return <ChatPageSkeleton />;
    case 'error':
      return <LibraryGameError onRetry={retry} />;
    case 'not-found':
      return <LibraryGameNotFound />;
    case 'owned':
      return <RulesChat detail={route.detail} />;
  }
}
