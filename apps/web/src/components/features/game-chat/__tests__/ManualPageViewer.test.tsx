/**
 * @vitest-environment jsdom
 *
 * ManualPageViewer — la pagina del manuale aperta da un riferimento (#5367, tappa 3 di #5297, compito C14). Mockup
 * approvato: admin-mockups/design_files/page-game-chat.html (state-05-manual-page: la pagina, il caricamento, la
 * pagina che non si apre, la rete che non risponde).
 *
 * Il visore vero sopra un PDF finto: `usePdfDocument` dà lo stato della lettura che ogni test decide, e `PdfPageCanvas`
 * è un segnaposto che dice «il documento ha 20 pagine, la pagina è 595×842» e registra le proprietà che riceve. Così
 * si prova ciò che è del visore (pagina, barra, scala, stati), non react-pdf.
 */

import type { ReactElement } from 'react';

import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import {
  fitPageScale,
  MANUAL_ZOOM_STEPS,
  ManualPageViewer,
  type ManualPageTarget,
} from '../ManualPageViewer';

const fake = vi.hoisted(() => ({
  usePdfDocument: vi.fn(),
  /** Le proprietà con cui il canvas è stato reso, una voce per render. */
  renders: [] as Array<Record<string, unknown>>,
  /** Quante volte il canvas è stato montato (un rimontaggio riparte da capo). */
  mounts: 0,
  numPages: 20,
  /** La pagina a scala 1; `null`: pdfjs non ha ancora letto la pagina. */
  pageSize: { width: 595, height: 842 } as { width: number; height: number } | null,
  /** Se c'è, pdfjs rifiuta il documento invece di leggerlo. */
  documentError: null as Error | null,
}));

vi.mock('@/components/pdf/PdfInlineViewer', async () => {
  const React = await import('react');
  return {
    usePdfDocument: (id: string) => fake.usePdfDocument(id),
    PdfPageCanvas: (props: {
      onDocumentLoad: (numPages: number) => void;
      onDocumentError: (error: Error) => void;
      onPageSize?: (size: { width: number; height: number }) => void;
    }) => {
      fake.renders.push(props as unknown as Record<string, unknown>);
      React.useEffect(() => {
        fake.mounts += 1;
        if (fake.documentError) {
          props.onDocumentError(fake.documentError);
          return;
        }
        props.onDocumentLoad(fake.numPages);
        if (fake.pageSize) props.onPageSize?.(fake.pageSize);
        // eslint-disable-next-line react-hooks/exhaustive-deps -- si legge una volta, come fa pdfjs a documento aperto
      }, []);
      return <div data-testid="fake-canvas" />;
    },
  };
});

const TARGET: ManualPageTarget = { pdfId: 'pdf-1', page: 14, name: 'Regolamento (IT)' };
const BLOB = new Blob(['%PDF'], { type: 'application/pdf' });
const NAMES = {
  prev: 'Pagina precedente',
  next: 'Pagina successiva',
  out: 'Riduci',
  in: 'Ingrandisci',
} as const;

function lastProps(): Record<string, unknown> {
  const last = fake.renders[fake.renders.length - 1];
  if (!last) throw new Error('il canvas non è stato reso');
  return last;
}

function viewer(
  options: {
    target?: ManualPageTarget;
    gameTitle?: string | null;
    onClose?: () => void;
  } = {}
): ReactElement {
  return (
    <ManualPageViewer
      target={options.target ?? TARGET}
      gameTitle={options.gameTitle ?? null}
      headingId="manual-heading"
      onClose={options.onClose ?? vi.fn()}
    />
  );
}

function pdfIs(load: unknown, retry = vi.fn()): ReturnType<typeof vi.fn> {
  fake.usePdfDocument.mockReturnValue({ load, retry });
  return retry;
}

const ready = { status: 'ready', blob: BLOB };
const button = (name: string) => screen.getByRole('button', { name });

// Il ResizeObserver dei test non misura niente: questo sì, e lo si fa parlare a comando.
const observers = new Set<(entries: ResizeObserverEntry[]) => void>();

class FakeResizeObserver {
  private readonly callback: (entries: ResizeObserverEntry[]) => void;
  constructor(callback: (entries: ResizeObserverEntry[]) => void) {
    this.callback = callback;
  }
  observe(): void {
    observers.add(this.callback);
  }
  unobserve(): void {}
  disconnect(): void {
    observers.delete(this.callback);
  }
}

function measureTheCanvas(width: number, height: number): void {
  act(() => {
    for (const callback of observers) {
      callback([{ contentRect: { width, height } } as ResizeObserverEntry]);
    }
  });
}

describe('ManualPageViewer', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    fake.renders.length = 0;
    fake.mounts = 0;
    fake.numPages = 20;
    fake.pageSize = { width: 595, height: 842 };
    fake.documentError = null;
    observers.clear();
    vi.stubGlobal('ResizeObserver', FakeResizeObserver);
    pdfIs(ready);
  });

  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('mentre scarica: «Apro la pagina…», la barra «14 / …», i comandi spenti', () => {
    pdfIs({ status: 'loading' });

    render(viewer());

    expect(screen.getByRole('status')).toHaveTextContent('Apro la pagina…');
    expect(screen.getByText('pagina 14')).toBeInTheDocument();
    expect(screen.getByText('14 / …')).toBeInTheDocument();
    for (const name of Object.values(NAMES)) expect(button(name)).toBeDisabled();
    // «Chiudi la pagina» non si spegne mai: da una pagina che non arriva si deve poter uscire.
    expect(button('Chiudi la pagina')).toBeEnabled();
    expect(screen.queryByTestId('fake-canvas')).not.toBeInTheDocument();
  });

  it('a documento pronto: «pagina 14 di 20» e la barra «14 / 20»', () => {
    render(viewer());

    expect(screen.getByText('pagina 14 di 20')).toBeInTheDocument();
    expect(screen.getByText('14 / 20')).toBeInTheDocument();
    expect(screen.queryByText('Apro la pagina…')).not.toBeInTheDocument();
    expect(button(NAMES.prev)).toBeEnabled();
    expect(button(NAMES.next)).toBeEnabled();
    expect(lastProps()).toMatchObject({ file: BLOB, pageNumber: 14 });
  });

  it('il documento è letto ma la pagina non c’è ancora: resta «Apro la pagina…», e il canvas, già montato, non si vede', () => {
    fake.pageSize = null;
    render(viewer());

    expect(screen.getByRole('status')).toHaveTextContent('Apro la pagina…');
    expect(screen.queryByRole('img')).not.toBeInTheDocument();
    // Il canvas c'è (è lui che dà la misura della pagina), e i comandi aspettano che la pagina si veda.
    expect(fake.mounts).toBe(1);
    for (const name of Object.values(NAMES)) expect(button(name)).toBeDisabled();
  });

  it('‹ e › cambiano pagina entro i limiti', async () => {
    const user = userEvent.setup();
    render(viewer({ target: { ...TARGET, page: 19 } }));

    await user.click(button(NAMES.next));
    expect(screen.getByText('20 / 20')).toBeInTheDocument();
    expect(lastProps()).toMatchObject({ pageNumber: 20 });
    // All'ultima pagina «Pagina successiva» si spegne.
    expect(button(NAMES.next)).toBeDisabled();
    expect(button(NAMES.prev)).toBeEnabled();

    await user.click(button(NAMES.prev));
    await user.click(button(NAMES.prev));
    expect(screen.getByText('18 / 20')).toBeInTheDocument();
    expect(lastProps()).toMatchObject({ pageNumber: 18 });
  });

  it('alla prima pagina «Pagina precedente» è spento', async () => {
    const user = userEvent.setup();
    render(viewer({ target: { ...TARGET, page: 2 } }));

    await user.click(button(NAMES.prev));

    expect(screen.getByText('1 / 20')).toBeInTheDocument();
    expect(button(NAMES.prev)).toBeDisabled();
    expect(button(NAMES.next)).toBeEnabled();
  });

  it('senza pagina apre la prima; oltre la fine apre l’ultima', () => {
    const first = render(viewer({ target: { ...TARGET, page: null } }));
    expect(screen.getByText('1 / 20')).toBeInTheDocument();
    expect(lastProps()).toMatchObject({ pageNumber: 1 });
    first.unmount();

    render(viewer({ target: { ...TARGET, page: 99 } }));
    expect(screen.getByText('20 / 20')).toBeInTheDocument();
    expect(screen.getByText('pagina 20 di 20')).toBeInTheDocument();
    expect(lastProps()).toMatchObject({ pageNumber: 20 });
  });

  it('un altro riferimento dello stesso PDF porta a quella pagina, senza rimontare il documento', async () => {
    const user = userEvent.setup();
    const { rerender } = render(viewer());
    await user.click(button(NAMES.next));
    expect(screen.getByText('15 / 20')).toBeInTheDocument();

    rerender(viewer({ target: { ...TARGET, page: 9 } }));

    expect(screen.getByText('9 / 20')).toBeInTheDocument();
    expect(lastProps()).toMatchObject({ pageNumber: 9 });
    expect(fake.mounts).toBe(1);
    expect(fake.usePdfDocument).toHaveBeenLastCalledWith('pdf-1');
  });

  it('tornare a un riferimento già aperto prima porta alla sua pagina, non a quella scelta con › allora', async () => {
    const user = userEvent.setup();
    const { rerender } = render(viewer());
    await user.click(button(NAMES.next));
    expect(screen.getByText('15 / 20')).toBeInTheDocument();

    rerender(viewer({ target: { ...TARGET, page: 9 } }));
    expect(screen.getByText('9 / 20')).toBeInTheDocument();

    // Il visore ha visto cambiare il riferimento: la scelta fatta sul primo non vale più, nemmeno se torna uguale.
    rerender(viewer());

    expect(screen.getByText('14 / 20')).toBeInTheDocument();
    expect(lastProps()).toMatchObject({ pageNumber: 14 });
    expect(fake.mounts).toBe(1);
  });

  it('403/404: «Questa pagina non si può aprire», solo «Chiudi»', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    pdfIs({ status: 'error', reason: 'unavailable', message: 'HTTP 404: Not Found' });

    render(viewer({ onClose }));

    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent('Questa pagina non si può aprire');
    expect(alert).toHaveTextContent(
      'Il documento è stato tolto, o non è più disponibile per te. La risposta resta nella conversazione.'
    );
    // Riprovare non cambierebbe niente: l'unico pulsante è «Chiudi».
    expect(within(alert).getAllByRole('button')).toHaveLength(1);
    expect(screen.queryByRole('button', { name: /Riprova/ })).not.toBeInTheDocument();
    // La barra non c'è: non c'è una pagina da girare.
    expect(screen.queryByRole('button', { name: NAMES.next })).not.toBeInTheDocument();
    expect(screen.getByText('pagina 14')).toBeInTheDocument();

    await user.click(within(alert).getByRole('button', { name: 'Chiudi' }));
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('la rete: «Non riesco a scaricare la pagina», «Riprova» rilegge', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    const retry = pdfIs({ status: 'error', reason: 'network', message: 'Failed to fetch' });

    render(viewer({ onClose }));

    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent('Non riesco a scaricare la pagina');
    expect(alert).toHaveTextContent(
      'La connessione si è interrotta. Riprova, o chiudi e torna alla risposta.'
    );

    await user.click(within(alert).getByRole('button', { name: 'Riprova' }));
    expect(retry).toHaveBeenCalledTimes(1);
    expect(onClose).not.toHaveBeenCalled();

    await user.click(within(alert).getByRole('button', { name: 'Chiudi' }));
    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('un PDF che pdfjs non legge si dice come uno che non si apre, senza «Riprova»', () => {
    fake.documentError = new Error('Invalid PDF structure');

    render(viewer());

    const alert = screen.getByRole('alert');
    expect(alert).toHaveTextContent('Questa pagina non si può aprire');
    expect(within(alert).getAllByRole('button')).toHaveLength(1);
    expect(screen.queryByTestId('fake-canvas')).not.toBeInTheDocument();
  });

  it('«Ingrandisci» passa al canvas 1,5 volte la scala iniziale; «Riduci» è spento alla scala iniziale', async () => {
    const user = userEvent.setup();
    render(viewer());
    measureTheCanvas(400, 600);
    const initial = lastProps().scale as number;
    // La pagina intera nel riquadro: è la scala di partenza, non 1.
    expect(initial).toBeCloseTo(0.672, 3);
    expect(button(NAMES.out)).toBeDisabled();

    await user.click(button(NAMES.in));

    expect((lastProps().scale as number) / initial).toBeCloseTo(1.5, 5);
    expect(button(NAMES.out)).toBeEnabled();

    await user.click(button(NAMES.out));
    expect(lastProps().scale as number).toBeCloseTo(initial, 5);
    expect(button(NAMES.out)).toBeDisabled();
  });

  it('i passi dell’ingrandimento sono 1, 1,5, 2, 3, e all’ultimo «Ingrandisci» è spento', async () => {
    const user = userEvent.setup();
    render(viewer());
    measureTheCanvas(400, 600);
    const initial = lastProps().scale as number;

    expect(MANUAL_ZOOM_STEPS).toEqual([1, 1.5, 2, 3]);
    for (const step of MANUAL_ZOOM_STEPS.slice(1)) {
      await user.click(button(NAMES.in));
      expect((lastProps().scale as number) / initial).toBeCloseTo(step, 5);
    }
    expect(button(NAMES.in)).toBeDisabled();
  });

  it('prima di essere misurato il riquadro, la scala è 1', () => {
    render(viewer());

    expect(lastProps().scale).toBe(1);
  });

  it('la pagina resa si chiama «Pagina 14 di «Regolamento (IT)», resa dal PDF»', () => {
    render(viewer());

    const page = screen.getByRole('img', { name: 'Pagina 14 di «Regolamento (IT)», resa dal PDF' });
    expect(within(page).getByTestId('fake-canvas')).toBeInTheDocument();
  });

  it('la pagina ingrandita si sposta da tastiera: l’area che scorre è una regione col fuoco e un nome', async () => {
    const user = userEvent.setup();
    render(viewer());

    const region = screen.getByRole('region', { name: 'Pagina del manuale' });
    expect(region).toHaveAttribute('tabindex', '0');
    // Il nome e il fuoco stanno sull'elemento che scorre davvero, quello che contiene la pagina.
    expect(within(region).getByRole('img')).toBeInTheDocument();
    expect(region).toHaveClass('overflow-auto');

    // Dopo «Chiudi la pagina» il fuoco arriva all'area che scorre: da lì le frecce scorrono la pagina.
    await user.tab();
    expect(button('Chiudi la pagina')).toHaveFocus();
    await user.tab();
    expect(region).toHaveFocus();
  });

  it('il nome della pagina segue la pagina che si sta guardando', async () => {
    const user = userEvent.setup();
    render(viewer());

    await user.click(button(NAMES.next));

    expect(
      screen.getByRole('img', { name: 'Pagina 15 di «Regolamento (IT)», resa dal PDF' })
    ).toBeInTheDocument();
  });

  it('la pagina non ha uno strato di testo', () => {
    render(viewer());

    expect(lastProps().renderTextLayer).toBeFalsy();
    expect(lastProps().customTextRenderer).toBeUndefined();
  });

  it('il nome del PDF è il titolo della finestra, con l’id che gli dà chi lo ospita', () => {
    render(viewer());

    const heading = screen.getByRole('heading', { name: 'Regolamento (IT)' });
    expect(heading).toHaveAttribute('id', 'manual-heading');
  });

  it('su telefono il sottotitolo nomina il gioco', () => {
    render(viewer({ gameTitle: 'Porto Ventoso' }));

    expect(screen.getByText('Porto Ventoso · pagina 14 di 20')).toBeInTheDocument();
  });

  it('su telefono, mentre scarica, il sottotitolo nomina il gioco e la pagina chiesta', () => {
    pdfIs({ status: 'loading' });

    render(viewer({ gameTitle: 'Porto Ventoso', target: { ...TARGET, page: 18 } }));

    expect(screen.getByText('Porto Ventoso · pagina 18')).toBeInTheDocument();
  });

  it('«Chiudi la pagina» chiude', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    render(viewer({ onClose }));

    await user.click(button('Chiudi la pagina'));

    expect(onClose).toHaveBeenCalledTimes(1);
  });

  describe('fitPageScale', () => {
    it('fa entrare la pagina intera', () => {
      expect(fitPageScale({ width: 400, height: 600 }, { width: 595, height: 842 })).toBeCloseTo(
        0.672,
        3
      );
    });

    it('lo limita il lato che finisce prima: larghezza o altezza', () => {
      // Pagina alta in un riquadro largo: conta l'altezza.
      expect(fitPageScale({ width: 1000, height: 400 }, { width: 500, height: 800 })).toBe(0.5);
      // Pagina larga in un riquadro stretto: conta la larghezza.
      expect(fitPageScale({ width: 250, height: 1000 }, { width: 500, height: 800 })).toBe(0.5);
    });

    it('un riquadro senza misura (a zero) non dà una scala che spegne la pagina', () => {
      expect(fitPageScale({ width: 0, height: 0 }, { width: 595, height: 842 })).toBe(1);
      expect(fitPageScale({ width: 400, height: 600 }, { width: 0, height: 0 })).toBe(1);
    });
  });
});
