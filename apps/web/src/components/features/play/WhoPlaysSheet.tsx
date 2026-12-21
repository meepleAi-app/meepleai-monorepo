'use client';

/**
 * #5315 (tappa 2 di #5297): il foglio «Chi gioca?», l'unico modo di avviare una partita fuori dalle serate (che
 * avviano ancora le loro, tappa 5). Mockup approvato:
 * `admin-mockups/design_files/page-game-and-who-plays.html`, stati state-05-sheet, state-06-sheet-scoring-open,
 * state-07-sheet-quota-error.
 *
 * L'utente è già al tavolo come host, fisso. Un tocco su un compagno recente lo fa sedere (con il suo account, se ne ha
 * uno), un secondo lo toglie; un ospite senza account si aggiunge per nome. L'ordine dell'elenco è l'ordine di turno. Il
 * punteggio è una voce chiusa con il default del toolkit del gioco, o «Punti». «Inizia la partita» crea, fa sedere e
 * avvia in una richiesta sola (`startImmediately`): o la partita c'è, avviata, o non resta niente.
 *
 * Un solo montaggio per ogni viewport: lo stesso DOM è un foglio dal basso su telefono e una finestra centrata da `lg`,
 * cambiano solo le classi. Radix Dialog tiene il focus dentro, chiude con Esc e lo riporta a chi l'ha aperto; se il
 * foglio è aperto all'arrivo sulla pagina (`?play=1`) nessuno l'ha aperto, e il fuoco torna a `returnFocusRef`.
 *
 * Lo stato del tavolo vive nel corpo del foglio, che si monta all'apertura: riaperto, il foglio riparte dall'host. La
 * richiesta di avvio in volo no: vive nel foglio, che resta montato con la pagina, così un foglio chiuso e riaperto non
 * ne manda una seconda. Finché è in volo il foglio non si chiude e il tavolo non cambia: è il tavolo che si sta creando.
 */

import {
  useEffect,
  useId,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type FormEvent,
  type JSX,
  type RefObject,
} from 'react';

import * as Dialog from '@radix-ui/react-dialog';
import { useQueryClient } from '@tanstack/react-query';
import Link from 'next/link';
import { useRouter } from 'next/navigation';

import { SafeImg } from '@/components/ui/data-display/safe-img';
import { GameTintScope } from '@/components/ui/game-tint';
import { Button } from '@/components/ui/primitives/button';
import { sessionsKeys } from '@/hooks/queries/useActiveSessions';
import { useGameToolkitScoring } from '@/hooks/queries/useGameToolkitScoring';
import { invalidateLiveSessionDependents } from '@/hooks/queries/useInProgressLiveSession';
import { recentCompanionsKeys, useRecentCompanions } from '@/hooks/queries/useRecentCompanions';
import { useSelfPlayer } from '@/hooks/useSelfPlayer';
import { trackSessionCreated } from '@/lib/analytics/flywheel-events';
import { api } from '@/lib/api';
import type { RecentCompanionDto } from '@/lib/api/schemas/live-sessions.schemas';
import type { SessionQuotaResponse } from '@/lib/api/schemas/session-quota.schemas';
import type { GameTint } from '@/lib/games/game-tint';
import { cn } from '@/lib/utils';

import {
  CLOSE_ONE_TO_START_ANOTHER,
  DEFAULT_SCORING,
  MAX_PLAYERS,
  addGuest,
  buildCreateSessionRequest,
  checkScoring,
  companionKey,
  distinctLabels,
  hostSeat,
  isPlayerGoneError,
  isSessionQuotaError,
  labelText,
  removeSeat,
  scoringFromToolkits,
  toggleCompanion,
  type ScoringDimension,
  type SeatError,
  type SeatResult,
  type SeatedPlayer,
  type WhoPlaysGameRef,
} from './who-plays';
import { WhoPlaysScoring } from './WhoPlaysScoring';

/** `title` è il titolo già risolto dalla pagina che apre il foglio, lo stesso della fascia. */
export interface WhoPlaysGame extends WhoPlaysGameRef {
  /** La tinta del gioco: il pulsante «Inizia la partita» e l'accento del foglio. Assente: la tinta della casa. */
  readonly tint?: GameTint | null;
  /** La copertina dal nostro storage, per la miniatura in alto; assente: un segnaposto. */
  readonly coverUrl?: string | null;
}

export interface WhoPlaysSheetProps {
  readonly open: boolean;
  readonly onOpenChange: (open: boolean) => void;
  readonly game: WhoPlaysGame;
  /**
   * Dove torna il fuoco quando il foglio si chiude, al posto dell'elemento che aveva il fuoco all'apertura. Serve al
   * foglio aperto all'arrivo sulla pagina: allora quell'elemento è il `body`, e chi usa la tastiera ripartirebbe
   * dall'inizio della pagina.
   */
  readonly returnFocusRef?: RefObject<HTMLElement | null>;
}

const SEAT_ERROR_TEXT: Record<SeatError, string> = {
  empty: "Scrivi il nome dell'ospite.",
  'too-long': 'Il nome può avere al massimo 50 caratteri.',
  duplicate: "C'è già un giocatore con questo nome.",
  // The table shows the host as «Tu»: «già un giocatore con questo nome» would point at someone the user cannot see.
  'host-name': "È il nome con cui siedi tu: aggiungi un'iniziale per distinguerlo.",
  full: `Al tavolo ci stanno al massimo ${MAX_PLAYERS} giocatori.`,
};

const GENERIC_START_ERROR = 'Non è stato possibile iniziare la partita. Riprova.';

/** The server refused a seat whose account was deleted: retrying as is would fail again. */
const PLAYER_GONE_START_ERROR =
  'Uno dei giocatori non ha più un account: toglilo dal tavolo e riprova.';

type StartError =
  | { readonly kind: 'quota'; readonly quota: SessionQuotaResponse | null }
  | { readonly kind: 'player-gone' }
  | { readonly kind: 'generic' };

/** The request that starts the game, at most one at a time: `begin` is false while one is out. */
interface StartGuard {
  readonly begin: () => boolean;
  readonly end: () => void;
}

export function WhoPlaysSheet({
  open,
  onOpenChange,
  game,
  returnFocusRef,
}: WhoPlaysSheetProps): JSX.Element {
  // Read only while the sheet is open: the game page mounts it closed.
  const companions = useRecentCompanions(open);
  const toolkits = useGameToolkitScoring(game, open);
  const contentRef = useRef<HTMLDivElement>(null);

  // Here and not in the body, which Radix unmounts on close: a reopened sheet must not send a second request.
  // The ref is the guard (two taps in the same tick both reach an enabled button), the state what is rendered.
  const [isStarting, setIsStarting] = useState(false);
  const startingRef = useRef(false);
  const mountedRef = useRef(true);
  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);
  const startGuard = useMemo<StartGuard>(
    () => ({
      begin: () => {
        if (startingRef.current) return false;
        startingRef.current = true;
        setIsStarting(true);
        return true;
      },
      end: () => {
        startingRef.current = false;
        if (mountedRef.current) setIsStarting(false);
      },
    }),
    []
  );

  // While the request is out the sheet stays open (Esc, the scrim, the ✕): it shows the game being created.
  const handleOpenChange = (next: boolean): void => {
    if (!next && startingRef.current) return;
    onOpenChange(next);
  };

  return (
    <Dialog.Root open={open} onOpenChange={handleOpenChange}>
      <Dialog.Portal>
        {/* The canonical scrim (Gap #38): dark in both themes, where `foreground` would turn light in the dark one. */}
        <Dialog.Overlay className="fixed inset-0 z-50 bg-[hsl(var(--c-overlay-scrim))]" />
        <Dialog.Content
          ref={contentRef}
          data-testid="who-plays-sheet"
          aria-describedby={undefined}
          // The sheet itself, not its first control: on a phone a focused field opens the keyboard over the table,
          // and Enter on a focused «Inizia la partita» would start a game.
          onOpenAutoFocus={event => {
            event.preventDefault();
            contentRef.current?.focus();
          }}
          onCloseAutoFocus={event => {
            const target = returnFocusRef?.current;
            if (!target) return;
            event.preventDefault();
            target.focus();
          }}
          className={cn(
            'fixed z-50 flex flex-col bg-card text-foreground shadow-lg outline-none',
            // Telefono: dal basso, a tutta larghezza.
            'inset-x-0 bottom-0 max-h-[92dvh] rounded-t-[22px]',
            // Da lg: una finestra centrata, lo stesso contenuto.
            'lg:inset-x-auto lg:bottom-auto lg:left-1/2 lg:top-16 lg:max-h-[calc(100dvh-8rem)] lg:w-[520px] lg:-translate-x-1/2 lg:rounded-3xl'
          )}
        >
          <WhoPlaysBody
            game={game}
            companions={companions.data}
            toolkitScoring={toolkits.data ? scoringFromToolkits(game.kind, toolkits.data) : null}
            // The toolkit is read again at every opening: until that read is in, the template read before may be the
            // one about to be replaced, and the game does not start with it.
            scoringLoading={toolkits.isPending || toolkits.isFetching}
            isStarting={isStarting}
            startGuard={startGuard}
          />
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

interface WhoPlaysBodyProps {
  readonly game: WhoPlaysGame;
  readonly companions: readonly RecentCompanionDto[] | undefined;
  readonly toolkitScoring: readonly ScoringDimension[] | null;
  readonly scoringLoading: boolean;
  readonly isStarting: boolean;
  readonly startGuard: StartGuard;
}

function WhoPlaysBody({
  game,
  companions,
  toolkitScoring,
  scoringLoading,
  isStarting,
  startGuard,
}: WhoPlaysBodyProps): JSX.Element {
  const router = useRouter();
  const queryClient = useQueryClient();
  const self = useSelfPlayer();
  // Already resolved by the page that opens the sheet (the band shows the same one).
  const { title } = game;
  const tableLabelId = useId();
  const companionsLabelId = useId();
  const seatErrorId = useId();
  const tableRef = useRef<HTMLOListElement>(null);
  const guestInputRef = useRef<HTMLInputElement>(null);

  // The host comes from the current user; the sheet holds only the others, so a late user still sits first.
  const [others, setOthers] = useState<readonly SeatedPlayer[]>([]);
  const seats = useMemo(() => (self ? [hostSeat(self), ...others] : null), [self, others]);
  const [guestName, setGuestName] = useState('');
  const [seatError, setSeatError] = useState<SeatError | null>(null);

  const [editedScoring, setEditedScoring] = useState<ScoringDimension[] | null>(null);
  const [scoringOpen, setScoringOpen] = useState(false);
  const scoring = editedScoring ?? toolkitScoring ?? DEFAULT_SCORING;
  const scoringError = checkScoring(scoring);

  const [startError, setStartError] = useState<StartError | null>(null);
  const mountedRef = useRef(true);
  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  // Taking a player away removes their ✕, which held the focus: Radix would send it back to the top of the sheet.
  // The index, among the ✕ of the table, of the one to focus instead: the next player's, or the one before.
  const focusAfterRemoveRef = useRef<number | null>(null);
  useLayoutEffect(() => {
    const index = focusAfterRemoveRef.current;
    if (index === null) return;
    focusAfterRemoveRef.current = null;
    const removers =
      tableRef.current?.querySelectorAll<HTMLButtonElement>('button[data-remove-seat]') ?? [];
    (removers[Math.min(index, removers.length - 1)] ?? guestInputRef.current)?.focus();
  }, [others]);

  // The table being created does not change while the request is out.
  const locked = !seats || isStarting;

  const apply = (result: SeatResult): void => {
    setSeatError(result.error);
    if (!result.error) setOthers(result.players.filter(p => p.role !== 'host'));
  };

  const onAddGuest = (event: FormEvent<HTMLFormElement>): void => {
    event.preventDefault();
    if (!seats) return;
    const result = addGuest(seats, guestName);
    apply(result);
    if (!result.error) setGuestName('');
  };

  const onRemove = (key: string, seatIndex: number): void => {
    if (!seats) return;
    // The host, first, has no ✕: the player at `seatIndex` owns the ✕ at `seatIndex - 1`.
    focusAfterRemoveRef.current = seatIndex - 1;
    setOthers(removeSeat(seats, key).filter(p => p.role !== 'host'));
  };

  const canStart = !!seats && !isStarting && !scoringLoading && scoringError === null;

  const onStart = async (): Promise<void> => {
    if (!seats || !self || scoringError !== null || !startGuard.begin()) return;
    setStartError(null);
    let sessionId: string;
    try {
      sessionId = await api.liveSessions.createSession(
        buildCreateSessionRequest(game, seats, scoring)
      );
    } catch (error) {
      const playerGone = isPlayerGoneError(error);
      // The companions in the cache named an account deleted since: the list is read again.
      if (playerGone) void queryClient.invalidateQueries({ queryKey: recentCompanionsKeys.all });
      const next: StartError = isSessionQuotaError(error)
        ? { kind: 'quota', quota: await readQuota(self.userId) }
        : playerGone
          ? { kind: 'player-gone' }
          : { kind: 'generic' };
      startGuard.end();
      if (!mountedRef.current) return;
      setStartError(next);
      return;
    }
    // The game exists and has started. The active games (the dashboard and the play panel), the game in progress (the
    // bar on top of every page and the library home, #5464) and the companions (this sheet, opened again) are read
    // again, then the game opens. The guard stays up: nothing else is sent from here.
    void queryClient.invalidateQueries({ queryKey: sessionsKeys.active() });
    invalidateLiveSessionDependents(queryClient);
    void queryClient.invalidateQueries({ queryKey: recentCompanionsKeys.all });
    router.push(`/sessions/${sessionId}/live`);
    // Step 5 of the flywheel: the desktop wizard counted it, and this sheet replaces it. Outside the path that decides
    // the outcome: a tracker that fails must not turn a game that started into an error, and a second tap into a
    // second game.
    try {
      trackSessionCreated({ gameId: game.id, playerCount: seats.length });
    } catch {
      // Counting is not starting.
    }
  };

  const seatedKeys = new Set(seats?.map(p => p.key));
  // Two companions, or two seats, can have the same profile name: each then says the day of the last game together.
  // The host reads «Tu», and is no one's namesake.
  const companionLabels = companions ? distinctLabels(companions) : [];
  // The seat at `index` of the table is at `index - 1` of `others`: the host, first, is not among them.
  const otherLabels = distinctLabels(others);
  const seatDay = (index: number): string | null => otherLabels[index - 1]?.day ?? null;

  return (
    <GameTintScope tint={game.tint} className="flex min-h-0 flex-col">
      {/* On a phone the sheet reaches the bottom edge: the last control stays above the system gesture area. */}
      <div className="overflow-y-auto px-4 pb-[calc(1.25rem+env(safe-area-inset-bottom))] pt-2 lg:px-6 lg:pb-6 lg:pt-5">
        <div
          aria-hidden="true"
          className="mx-auto mb-3 h-[5px] w-[42px] rounded-full bg-border lg:hidden"
        />

        <div className="flex items-center gap-3">
          <MiniCover coverUrl={game.coverUrl} />
          <Dialog.Title className="min-w-0 flex-1 text-lg font-extrabold leading-tight">
            Chi gioca a {title}?
          </Dialog.Title>
          <Dialog.Close
            aria-label="Chiudi"
            disabled={isStarting}
            className="flex h-8 w-8 shrink-0 items-center justify-center rounded-full border border-border font-extrabold text-muted-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring disabled:opacity-40"
          >
            <span aria-hidden="true">✕</span>
          </Dialog.Close>
        </div>

        <SectionLabel id={tableLabelId}>Al tavolo · in ordine di turno</SectionLabel>
        <ol ref={tableRef} aria-labelledby={tableLabelId} className="flex flex-col gap-2">
          {seats ? (
            seats.map((player, index) => (
              <PlayerRow
                key={player.key}
                player={player}
                day={seatDay(index)}
                position={index + 1}
                disabled={isStarting}
                onRemove={() => onRemove(player.key, index)}
              />
            ))
          ) : (
            <PlayerRow player={null} day={null} position={1} disabled onRemove={() => undefined} />
          )}
        </ol>

        {companions && companions.length > 0 ? (
          <>
            <SectionLabel id={companionsLabelId}>Compagni recenti</SectionLabel>
            <div role="group" aria-labelledby={companionsLabelId} className="flex flex-wrap gap-2">
              {companions.map((companion, index) => {
                const key = companionKey(companion);
                const seated = seatedKeys.has(key);
                const label = companionLabels[index] ?? {
                  name: companion.displayName,
                  day: null,
                };
                return (
                  <button
                    key={key}
                    type="button"
                    aria-pressed={seated}
                    disabled={locked}
                    onClick={() => seats && apply(toggleCompanion(seats, companion))}
                    className={cn(
                      'inline-flex items-center gap-1.5 rounded-full border border-border-strong bg-background py-1.5 pl-1.5 pr-3 text-sm font-bold',
                      'focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring',
                      seated && 'border-tint shadow-[inset_0_0_0_1px_var(--tint-bg)]'
                    )}
                  >
                    <Initials name={companion.displayName} guest={!companion.userId} />
                    <span>
                      {label.name}
                      <DayOf day={label.day} />
                    </span>
                    {seated ? (
                      <span aria-hidden="true" className="font-extrabold">
                        ✓
                      </span>
                    ) : null}
                  </button>
                );
              })}
            </div>
          </>
        ) : null}

        <SectionLabel>Un ospite senza account</SectionLabel>
        <form onSubmit={onAddGuest} className="flex gap-2">
          <input
            ref={guestInputRef}
            type="text"
            aria-label="Nome dell'ospite"
            aria-describedby={seatErrorId}
            placeholder="Nome dell'ospite"
            value={guestName}
            disabled={locked}
            onChange={e => {
              setGuestName(e.target.value);
              setSeatError(null);
            }}
            className="h-10 min-w-0 flex-1 rounded-xl border border-input bg-background px-3 text-sm text-foreground placeholder:text-muted-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
          />
          <button
            type="submit"
            disabled={locked}
            className="rounded-full border border-border-strong bg-card px-3 text-xs font-extrabold text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring disabled:opacity-40"
          >
            Aggiungi
          </button>
        </form>
        {/* Sempre nel DOM, così un lettore di schermo annuncia il motivo quando compare. */}
        <p
          id={seatErrorId}
          aria-live="polite"
          className={cn('text-sm font-semibold text-destructive-text', seatError && 'mt-2')}
        >
          {seatError ? SEAT_ERROR_TEXT[seatError] : null}
        </p>

        <WhoPlaysScoring
          dimensions={scoring}
          onChange={setEditedScoring}
          open={scoringOpen}
          onOpenChange={setScoringOpen}
          fromToolkit={editedScoring === null && toolkitScoring !== null}
          loading={scoringLoading}
          disabled={isStarting}
          error={scoringLoading ? null : scoringError}
        />

        {startError ? <StartErrorAlert error={startError} /> : null}

        <Button
          variant="tint"
          size="xl"
          className="mt-3 w-full"
          disabled={!canStart}
          aria-busy={isStarting}
          onClick={() => void onStart()}
        >
          <span aria-hidden="true">▶</span> Inizia la partita
        </Button>

        {/* The night wizard offers the library's catalog games only: a private game could not be preselected. */}
        {game.kind === 'catalog' ? (
          <Link
            href={`/game-nights/new?gameId=${encodeURIComponent(game.id)}`}
            className="mt-3 block text-center text-sm font-extrabold text-muted-foreground hover:text-foreground"
          >
            <span aria-hidden="true">📅</span> Programma per un altro giorno
          </Link>
        ) : null}
      </div>
    </GameTintScope>
  );
}

/**
 * The quota of the plan, read again after the refusal: the counts of the message. `null` when it cannot be read or
 * says nothing useful (a 401 answers a placeholder with no sessions), and the message goes without numbers.
 */
async function readQuota(userId: string): Promise<SessionQuotaResponse | null> {
  try {
    const quota = await api.sessions.getQuota(userId);
    return !quota.isUnlimited && quota.currentSessions > 0 ? quota : null;
  } catch {
    return null;
  }
}

function StartErrorAlert({ error }: { readonly error: StartError }): JSX.Element {
  if (error.kind === 'generic' || error.kind === 'player-gone') {
    return (
      <div
        role="alert"
        className="mt-3 rounded-xl border border-destructive/40 bg-destructive/10 p-3 text-sm"
      >
        {error.kind === 'player-gone' ? PLAYER_GONE_START_ERROR : GENERIC_START_ERROR}
      </div>
    );
  }

  const { quota } = error;
  const title = !quota
    ? 'Hai raggiunto il limite di partite in corso'
    : quota.currentSessions === 1
      ? 'Hai già una partita in corso'
      : `Hai già ${quota.currentSessions} partite in corso`;
  const reason = !quota
    ? ''
    : quota.userTier === 'free'
      ? 'È il limite del piano gratuito. '
      : 'È il limite del tuo piano. ';

  return (
    <div
      role="alert"
      className="mt-3 flex gap-2 rounded-xl border border-[hsl(var(--c-warning)/0.5)] bg-[hsl(var(--c-warning)/0.12)] p-3 text-sm"
    >
      <span aria-hidden="true">⚠️</span>
      <span>
        <b className="block">{title}</b>
        {reason}
        {CLOSE_ONE_TO_START_ANOTHER}{' '}
        <Link
          href="/sessions"
          className="font-extrabold text-foreground underline-offset-2 hover:underline"
        >
          Le tue partite <span aria-hidden="true">›</span>
        </Link>
      </span>
    </div>
  );
}

function SectionLabel({
  id,
  children,
}: {
  readonly id?: string;
  readonly children: string;
}): JSX.Element {
  // A heading under the dialog's title (h2): the sections are reachable by heading navigation.
  return (
    <h3
      id={id}
      className="mb-2 mt-4 text-xs font-extrabold uppercase tracking-wide text-muted-foreground"
    >
      {children}
    </h3>
  );
}

/**
 * « · 10 dic»: the day that tells a person apart from a namesake, after the name; nothing for the others. The space
 * before the dot is a text node of its own, outside the span: a name computed from the content trims the text of each
 * element, and would read «Marco· 10 dic». In a flex row that space is not drawn, and the row's gap stands for it.
 * The day is never cut across lines: in a seat it is a flex item that does not shrink (the name is cut instead), and in
 * a chip it is inline text, where only `whitespace-nowrap` keeps «· 28 nov 2025» in one piece and the line breaks at
 * the space before it.
 */
function DayOf({ day }: { readonly day: string | null }): JSX.Element | null {
  if (!day) return null;
  return (
    <>
      {' '}
      <span className="shrink-0 whitespace-nowrap font-semibold text-muted-foreground">
        · {day}
      </span>
    </>
  );
}

function PlayerRow({
  player,
  day,
  position,
  disabled,
  onRemove,
}: {
  readonly player: SeatedPlayer | null;
  /** The day that tells the seat apart from another with the same name (`distinctLabels`); null for the others. */
  readonly day: string | null;
  readonly position: number;
  readonly disabled: boolean;
  readonly onRemove: () => void;
}): JSX.Element {
  // The host is «Tu» also before the user arrives: it is the current user by definition.
  const isHost = !player || player.role === 'host';
  const name = isHost ? 'Tu' : player.displayName;
  // Two seats with the same name have two different ✕: «Togli Marco · 10 dic dal tavolo».
  const label = isHost ? 'Tu' : labelText({ name, day });
  return (
    <li className="flex items-center gap-2 rounded-xl border border-border bg-background p-2 text-sm">
      {/* text-foreground: muted-foreground on bg-muted was 4.43:1 in the dark theme, under AA, until #5396
          (5.01:1 now). */}
      <span
        aria-hidden="true"
        className="flex h-[22px] w-[22px] items-center justify-center rounded-full bg-muted text-xs font-extrabold text-foreground"
      >
        {position}
      </span>
      {isHost ? (
        <span
          aria-hidden="true"
          className="flex h-7 w-7 items-center justify-center rounded-full bg-tint text-xs font-extrabold text-tint-fg"
        >
          TU
        </span>
      ) : (
        <Initials name={player.displayName} guest={player.role === 'guest'} size="md" />
      )}
      {/* A long name is cut, its day is not: it is what tells two seats with the same name apart. */}
      <span
        data-testid="who-plays-player-name"
        className="flex min-w-0 flex-1 gap-[0.3em] font-bold"
      >
        <span className="truncate">{name}</span>
        <DayOf day={day} />
      </span>
      {isHost ? <span className="text-xs font-bold text-muted-foreground">host</span> : null}
      {player?.role === 'guest' ? (
        <span className="text-xs font-bold text-muted-foreground">ospite</span>
      ) : null}
      {/* #5368: an account is asked, not seated. Until it accepts the seat is a guest with this name. */}
      {player?.role === 'companion' && player.userId ? (
        <span
          data-testid="who-plays-awaiting-confirmation"
          className="text-xs font-bold text-muted-foreground"
        >
          in attesa di conferma
        </span>
      ) : null}
      {!isHost ? (
        <button
          type="button"
          data-remove-seat=""
          aria-label={`Togli ${label} dal tavolo`}
          disabled={disabled}
          onClick={onRemove}
          className="flex h-7 w-7 items-center justify-center rounded-full border border-border font-extrabold text-muted-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring disabled:opacity-40"
        >
          <span aria-hidden="true">✕</span>
        </button>
      ) : null}
    </li>
  );
}

function Initials({
  name,
  guest,
  size = 'sm',
}: {
  readonly name: string;
  readonly guest: boolean;
  readonly size?: 'sm' | 'md';
}): JSX.Element {
  const initials = name.trim().slice(0, 2).toLocaleUpperCase('it');
  return (
    <span
      aria-hidden="true"
      className={cn(
        'flex shrink-0 items-center justify-center rounded-full font-extrabold',
        size === 'sm' ? 'h-6 w-6 text-[11px]' : 'h-7 w-7 text-xs',
        // The dark theme lightens the player's colour: white on it is 3.22:1, the dark background 5.42.
        guest ? 'bg-muted text-foreground' : 'bg-entity-player text-white dark:text-background'
      )}
    >
      {initials}
    </span>
  );
}

function MiniCover({ coverUrl }: { readonly coverUrl: string | null | undefined }): JSX.Element {
  const placeholder = (
    <span
      aria-hidden="true"
      className="flex h-full w-full items-center justify-center bg-tint text-base"
    >
      🎲
    </span>
  );
  return (
    <span className="h-10 w-10 shrink-0 overflow-hidden rounded-lg border-2 border-tint">
      {coverUrl ? (
        <SafeImg
          src={coverUrl}
          alt=""
          className="h-full w-full object-cover"
          fallback={placeholder}
        />
      ) : (
        placeholder
      )}
    </span>
  );
}
