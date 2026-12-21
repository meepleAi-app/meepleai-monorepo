'use client';

/**
 * #5367 (tappa 3 di #5297, compito C14): la pagina del manuale aperta da un riferimento della chat. Mockup approvato:
 * `admin-mockups/design_files/page-game-chat.html`, state-05-manual-page.
 *
 * Il visore è la pagina resa dal PDF, così com'è, con una barra in fondo: «‹ 14 / 20 ›», «−» e «+». Il PDF si scarica
 * intero (`usePdfDocument`), quindi prima si mostra la forma della pagina («Apro la pagina…»), e un riferimento salvato
 * che non si apre più (PDF tolto, o non più leggibile da chi guarda) lo dice con un avviso e il solo «Chiudi».
 *
 * Copyright: nessuno strato di testo, e nessun testo del manuale fuori dalla pagina resa. Il PDF lo scarica già chi
 * riceve la risposta (decisione dell'utente); qui si guarda, non si copia.
 *
 * Il visore sta dentro un contenitore che sceglie chi lo ospita (`ManualPagePanel`): riquadro accanto alla risposta o
 * finestra a tutto schermo. Qui c'è solo ciò che è uguale in entrambi; la testata cambia da sé fra telefono e desktop
 * con le classi (`lg:`, la stessa soglia del pannello).
 *
 * Un PDF diverso è un altro visore: chi lo ospita lo monta con `key={pdfId}`. Un'altra pagina dello stesso PDF no, e
 * non riscarica niente: il visore segue la pagina del riferimento, e la scelta fatta con ‹ e › vale finché il
 * riferimento è quello e non lo si tocca di nuovo: se cambia, o chi ospita il visore dà un tocco nuovo (`tap`), la
 * scelta si dimentica.
 */

import { useCallback, useEffect, useState, type JSX } from 'react';

import { PdfPageCanvas, usePdfDocument } from '@/components/pdf/PdfInlineViewer';
import { Button } from '@/components/ui/primitives/button';
import { cn } from '@/lib/utils';

/** Il riferimento da aprire: il PDF, la pagina (`null`: la prima) e il nome da mostrare. */
export interface ManualPageTarget {
  readonly pdfId: string;
  readonly page: number | null;
  readonly name: string;
  /**
   * Il tocco che l'ha aperto. Chi ospita il visore ne dà uno nuovo a ogni tocco: così lo stesso riferimento, toccato
   * di nuovo a pagina aperta, riporta alla sua pagina anche dopo ‹ e ›.
   */
  readonly tap?: number;
}

/** I passi dell'ingrandimento, come multipli della scala che fa entrare la pagina intera. */
export const MANUAL_ZOOM_STEPS: readonly number[] = [1, 1.5, 2, 3];

interface Size {
  readonly width: number;
  readonly height: number;
}

/**
 * La scala che fa entrare la pagina intera nel riquadro: quella del lato che finisce prima. Una misura nulla (un
 * riquadro non ancora disegnato) non dà una scala che spegne la pagina: vale 1.
 */
export function fitPageScale(container: Size, page: Size): number {
  if (page.width <= 0 || page.height <= 0) return 1;
  const scale = Math.min(container.width / page.width, container.height / page.height);
  return Number.isFinite(scale) && scale > 0 ? scale : 1;
}

export interface ManualPageViewerProps {
  readonly target: ManualPageTarget;
  /** Su telefono la testata dice di quale gioco è il manuale; accanto alla risposta no (`null`). */
  readonly gameTitle: string | null;
  /** L'id del titolo, che chi ospita il visore usa come nome del contenitore. */
  readonly headingId: string;
  readonly onClose: () => void;
}

const GLYPH_BUTTON =
  'inline-flex h-11 w-11 shrink-0 items-center justify-center rounded-md border border-border-strong bg-background p-0 text-lg font-extrabold text-foreground focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2 disabled:cursor-not-allowed disabled:opacity-40';

const UNAVAILABLE = {
  icon: '📄',
  title: 'Questa pagina non si può aprire',
  message:
    'Il documento è stato tolto, o non è più disponibile per te. La risposta resta nella conversazione.',
} as const;

const NETWORK = {
  icon: '📡',
  title: 'Non riesco a scaricare la pagina',
  message: 'La connessione si è interrotta. Riprova, o chiudi e torna alla risposta.',
} as const;

/** La pagina scelta con ‹ e ›, e il riferimento per cui è stata scelta. */
interface PageChoice {
  readonly key: string;
  readonly page: number;
}

export function ManualPageViewer({
  target,
  gameTitle,
  headingId,
  onClose,
}: ManualPageViewerProps): JSX.Element {
  const { load, retry } = usePdfDocument(target.pdfId);
  const [numPages, setNumPages] = useState<number | null>(null);
  const [pageSize, setPageSize] = useState<Size | null>(null);
  const [areaEl, setAreaEl] = useState<HTMLDivElement | null>(null);
  const [area, setArea] = useState<Size | null>(null);
  const [zoomIndex, setZoomIndex] = useState(0);
  // pdfjs rifiuta il file scaricato: per chi guarda è un PDF che non si apre, come uno tolto.
  const [unreadable, setUnreadable] = useState(false);
  const [choice, setChoice] = useState<PageChoice | null>(null);

  const targetKey = `${target.pdfId}#${target.page ?? ''}#${target.tap ?? ''}`;
  // La scelta fatta con ‹ e › vale per il riferimento, e il tocco, con cui è stata fatta. Cambiato il riferimento si
  // dimentica: se più tardi torna uguale a prima (p. 14, p. 9, di nuovo p. 14) chi lo tocca vuole la pagina del
  // riferimento, non quella a cui era arrivato girando. Lo stesso vale per lo stesso riferimento toccato di nuovo.
  // Stato derivato in render (react.dev, «Adjusting state when a prop changes»): questo render si scarta e riparte
  // subito, senza un frame con la pagina sbagliata.
  if (choice !== null && choice.key !== targetKey) setChoice(null);
  const requestedPage = Math.max(1, target.page ?? 1);
  const wantedPage = choice !== null ? choice.page : requestedPage;

  const downloaded = load.status === 'ready' && !unreadable;
  // «Oltre la fine apre l'ultima»: il numero di pagine si sa solo a documento letto.
  const total = downloaded ? numPages : null;
  const page = total === null ? wantedPage : Math.min(Math.max(1, wantedPage), total);
  // La pagina si mostra quando si sa quanto è grande: prima, col canvas già montato ma nascosto, si vedrebbe la
  // pagina a scala 1 saltare alla scala che la fa entrare nel riquadro.
  const opened = total !== null && pageSize !== null;

  const unavailable = unreadable || (load.status === 'error' && load.reason === 'unavailable');
  const offline = load.status === 'error' && load.reason === 'network';

  // Il riquadro libero si misura, e la pagina intera ci entra. Si misura il contenitore e non l'area che scorre: lo
  // scorrimento di una pagina ingrandita porta una barra, che restringerebbe l'area e, con lei, la scala.
  useEffect(() => {
    if (areaEl === null) return;
    const observer = new ResizeObserver(entries => {
      const entry = entries[entries.length - 1];
      if (!entry) return;
      const { width, height } = entry.contentRect;
      setArea(previous =>
        previous !== null && previous.width === width && previous.height === height
          ? previous
          : { width, height }
      );
    });
    observer.observe(areaEl);
    return () => observer.disconnect();
  }, [areaEl]);

  const onPageSize = useCallback((size: Size): void => {
    // react-pdf lo dà a ogni cambio di scala, con gli stessi valori: se non cambia niente, niente render.
    setPageSize(previous =>
      previous !== null && previous.width === size.width && previous.height === size.height
        ? previous
        : { width: size.width, height: size.height }
    );
  }, []);
  const onDocumentError = useCallback((): void => setUnreadable(true), []);

  const fitScale = area !== null && pageSize !== null ? fitPageScale(area, pageSize) : 1;
  const scale = fitScale * (MANUAL_ZOOM_STEPS[zoomIndex] ?? 1);

  const goTo = (next: number): void => setChoice({ key: targetKey, page: next });

  const where = total === null ? `pagina ${wantedPage}` : `pagina ${page} di ${total}`;
  const subtitle = gameTitle === null ? where : `${gameTitle} · ${where}`;

  return (
    <div className="flex min-h-0 flex-1 flex-col bg-muted text-foreground">
      <div className="flex min-h-14 shrink-0 items-center gap-1 border-b border-border bg-card p-1.5">
        <div className="min-w-0 flex-1 px-3">
          <h2 id={headingId} className="truncate text-base font-extrabold leading-tight">
            {target.name}
          </h2>
          <p className="text-sm font-bold text-muted-foreground">{subtitle}</p>
        </div>
        {/* A sinistra su telefono, a destra su desktop. Nel DOM viene dopo il titolo, come su desktop. */}
        <button
          type="button"
          aria-label="Chiudi la pagina"
          onClick={onClose}
          className={cn(
            GLYPH_BUTTON,
            'order-first border-transparent bg-transparent lg:order-none'
          )}
        >
          <span aria-hidden="true">✕</span>
        </button>
      </div>

      {unavailable || offline ? (
        <Gate
          {...(unavailable ? UNAVAILABLE : NETWORK)}
          onRetry={offline ? retry : undefined}
          onClose={onClose}
        />
      ) : (
        <>
          <div ref={setAreaEl} className="relative min-h-0 flex-1 p-3">
            {/* L'area che scorre è raggiungibile col fuoco: una pagina ingrandita dentro un contenitore che scorre, ma
                senza niente di focalizzabile, da tastiera non si può spostare (WCAG 2.1.1). */}
            <div
              role="region"
              aria-label="Pagina del manuale"
              tabIndex={0}
              className="absolute inset-3 flex overflow-auto focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
            >
              {opened ? null : <OpeningPage />}
              {load.status === 'ready' ? (
                <div
                  hidden={!opened}
                  role="img"
                  aria-label={`Pagina ${page} di «${target.name}», resa dal PDF`}
                  className="m-auto"
                >
                  <PdfPageCanvas
                    file={load.blob}
                    pageNumber={page}
                    scale={scale}
                    onDocumentLoad={setNumPages}
                    onDocumentError={onDocumentError}
                    onPageSize={onPageSize}
                  />
                </div>
              ) : null}
            </div>
          </div>

          <div className="flex shrink-0 items-center justify-between gap-1 border-t border-border bg-card px-2 py-1.5 pb-[calc(0.375rem+env(safe-area-inset-bottom))]">
            <button
              type="button"
              aria-label="Pagina precedente"
              disabled={!opened || page <= 1}
              onClick={() => goTo(page - 1)}
              className={GLYPH_BUTTON}
            >
              <span aria-hidden="true">‹</span>
            </button>
            <span className="min-w-14 text-center text-sm font-extrabold">
              {page} / {total ?? '…'}
            </span>
            <button
              type="button"
              aria-label="Pagina successiva"
              disabled={!opened || page >= (total ?? 0)}
              onClick={() => goTo(page + 1)}
              className={GLYPH_BUTTON}
            >
              <span aria-hidden="true">›</span>
            </button>
            <span aria-hidden="true" className="mx-1 my-1.5 w-px self-stretch bg-border" />
            <button
              type="button"
              aria-label="Riduci"
              disabled={!opened || zoomIndex <= 0}
              onClick={() => setZoomIndex(index => Math.max(0, index - 1))}
              className={GLYPH_BUTTON}
            >
              <span aria-hidden="true">−</span>
            </button>
            <button
              type="button"
              aria-label="Ingrandisci"
              disabled={!opened || zoomIndex >= MANUAL_ZOOM_STEPS.length - 1}
              onClick={() =>
                setZoomIndex(index => Math.min(MANUAL_ZOOM_STEPS.length - 1, index + 1))
              }
              className={GLYPH_BUTTON}
            >
              <span aria-hidden="true">+</span>
            </button>
          </div>
        </>
      )}
    </div>
  );
}

/** La forma della pagina, in attesa che arrivi: il PDF si scarica intero, e ci vuole un momento. */
function OpeningPage(): JSX.Element {
  return (
    <div
      aria-busy="true"
      className="m-auto flex aspect-[1/1.414] w-full max-w-[284px] flex-col items-center justify-center gap-2 rounded-sm border border-border bg-card lg:max-w-[350px]"
    >
      <div
        role="status"
        className="flex flex-col items-center gap-2 text-sm font-bold text-muted-foreground"
      >
        <span aria-hidden="true" className="inline-flex gap-[3px]">
          <i className="block size-1.5 rounded-full bg-muted-foreground motion-safe:animate-pulse" />
          <i className="block size-1.5 rounded-full bg-muted-foreground motion-safe:animate-pulse [animation-delay:150ms]" />
          <i className="block size-1.5 rounded-full bg-muted-foreground motion-safe:animate-pulse [animation-delay:300ms]" />
        </span>
        Apro la pagina…
      </div>
    </div>
  );
}

interface GateProps {
  readonly icon: string;
  readonly title: string;
  readonly message: string;
  /** Solo se riprovare può servire: la rete. Un documento tolto resta tolto. */
  readonly onRetry: (() => void) | undefined;
  readonly onClose: () => void;
}

/** La pagina non c'è: lo dice, e dà la sola uscita che serve. */
function Gate({ icon, title, message, onRetry, onClose }: GateProps): JSX.Element {
  return (
    <div
      role="alert"
      className="flex flex-1 flex-col items-center justify-center gap-2 px-5 py-6 text-center"
    >
      <div
        aria-hidden="true"
        className="mb-2 flex size-16 items-center justify-center rounded-full border border-border bg-card text-3xl"
      >
        {icon}
      </div>
      <p className="text-lg font-extrabold">{title}</p>
      <p className="mb-3 max-w-[280px] text-base text-muted-foreground">{message}</p>
      <div className="flex w-full max-w-[260px] flex-col gap-2">
        {onRetry ? (
          <Button type="button" onClick={onRetry}>
            <span aria-hidden="true">↻</span> Riprova
          </Button>
        ) : null}
        <Button type="button" variant={onRetry ? 'outline' : 'default'} onClick={onClose}>
          Chiudi
        </Button>
      </div>
    </div>
  );
}
