/**
 * @vitest-environment jsdom
 *
 * ManualPagePanel — dove si apre la pagina del manuale (#5367, tappa 3 di #5297, compito C14). Mockup approvato:
 * admin-mockups/design_files/page-game-chat.html (state-05-manual-page: a tutto schermo su telefono, in un riquadro
 * accanto alla risposta su desktop).
 *
 * Un solo contenitore per larghezza: da 1024 px un `<aside>` non modale, sotto una finestra a tutto schermo. Il visore
 * dentro è quello vero, sopra un PDF finto (vedi ManualPageViewer.test.tsx).
 */

import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';

import {
  MANUAL_PANEL_DESKTOP_QUERY,
  ManualPagePanel,
  type ManualPagePanelProps,
} from '../ManualPagePanel';
import type { ManualPageTarget } from '../ManualPageViewer';

const fake = vi.hoisted(() => ({
  usePdfDocument: vi.fn(),
  useMediaQuery: vi.fn(),
  /** Quante volte il canvas è stato montato (un rimontaggio riparte da capo). */
  mounts: 0,
}));

vi.mock('@/hooks/useMediaQuery', () => ({
  useMediaQuery: (query: string) => fake.useMediaQuery(query),
}));

vi.mock('@/components/pdf/PdfInlineViewer', async () => {
  const React = await import('react');
  return {
    usePdfDocument: (id: string) => fake.usePdfDocument(id),
    PdfPageCanvas: (props: {
      onDocumentLoad: (numPages: number) => void;
      onPageSize?: (size: { width: number; height: number }) => void;
    }) => {
      React.useEffect(() => {
        fake.mounts += 1;
        props.onDocumentLoad(20);
        props.onPageSize?.({ width: 595, height: 842 });
        // eslint-disable-next-line react-hooks/exhaustive-deps -- si legge una volta, come fa pdfjs a documento aperto
      }, []);
      return <div data-testid="fake-canvas" />;
    },
  };
});

const TARGET: ManualPageTarget = { pdfId: 'pdf-1', page: 14, name: 'Regolamento (IT)' };

function panel(overrides: Partial<ManualPagePanelProps> = {}) {
  return (
    <ManualPagePanel target={TARGET} gameTitle="Porto Ventoso" onClose={vi.fn()} {...overrides} />
  );
}

/** `true`: da 1024 px (desktop); `false`: sotto (telefono). */
function viewportIs(desktop: boolean): void {
  fake.useMediaQuery.mockImplementation((query: string) =>
    query === MANUAL_PANEL_DESKTOP_QUERY ? desktop : false
  );
}

describe('ManualPagePanel', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    fake.mounts = 0;
    fake.usePdfDocument.mockReturnValue({
      load: { status: 'ready', blob: new Blob(['%PDF']) },
      retry: vi.fn(),
    });
    viewportIs(true);
  });

  it('la soglia è 1024 px', () => {
    expect(MANUAL_PANEL_DESKTOP_QUERY).toBe('(min-width: 1024px)');
  });

  it('da 1024 px è un riquadro accanto alla risposta, non modale', () => {
    render(panel());

    const aside = screen.getByRole('complementary', { name: 'Regolamento (IT)' });
    expect(aside).toHaveTextContent('pagina 14 di 20');
    // Accanto alla risposta, il gioco si legge già dalla testata della pagina: il sottotitolo non lo ripete.
    expect(aside).not.toHaveTextContent('Porto Ventoso');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(fake.useMediaQuery).toHaveBeenCalledWith(MANUAL_PANEL_DESKTOP_QUERY);
  });

  it('il riquadro non toglie il resto della pagina alla tastiera e al lettore di schermo', () => {
    render(
      <>
        <button type="button">Invia la domanda</button>
        {panel()}
      </>
    );

    // Non modale: la risposta resta raggiungibile mentre la pagina è aperta.
    expect(screen.getByRole('button', { name: 'Invia la domanda' })).toBeInTheDocument();
  });

  it('«Chiudi la pagina» chiude il riquadro', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    render(panel({ onClose }));

    await user.click(screen.getByRole('button', { name: 'Chiudi la pagina' }));

    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('Esc chiude il riquadro', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    render(panel({ onClose }));

    await user.keyboard('{Escape}');

    expect(onClose).toHaveBeenCalledTimes(1);
  });

  it('un Esc che un altro livello ha già preso (un menu aperto) non chiude anche il riquadro', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    render(panel({ onClose }));
    // Come fa un menu di Radix: prende l'Esc in cattura e lo segna come gestito.
    const takeIt = (event: KeyboardEvent): void => event.preventDefault();
    document.addEventListener('keydown', takeIt, { capture: true });

    await user.keyboard('{Escape}');
    document.removeEventListener('keydown', takeIt, { capture: true });

    expect(onClose).not.toHaveBeenCalled();
  });

  it('un altro tasto non chiude il riquadro', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    render(panel({ onClose }));

    await user.keyboard('a{Enter}');

    expect(onClose).not.toHaveBeenCalled();
  });

  it('chiuso il riquadro, Esc non risponde più', async () => {
    const user = userEvent.setup();
    const onClose = vi.fn();
    const { rerender } = render(panel({ onClose }));
    rerender(panel({ onClose, target: null }));

    await user.keyboard('{Escape}');

    expect(onClose).not.toHaveBeenCalled();
  });

  it('sotto 1024 px è una finestra a tutto schermo', () => {
    viewportIs(false);

    render(panel());

    const dialog = screen.getByRole('dialog', { name: 'Regolamento (IT)' });
    // Su telefono la testata dice anche di quale gioco è il manuale.
    expect(dialog).toHaveTextContent('Porto Ventoso · pagina 14 di 20');
    expect(screen.queryByRole('complementary')).not.toBeInTheDocument();
  });

  it('sotto 1024 px «Chiudi la pagina» e Esc chiudono la finestra', async () => {
    viewportIs(false);
    const user = userEvent.setup();
    const onClose = vi.fn();
    render(panel({ onClose }));

    await user.click(screen.getByRole('button', { name: 'Chiudi la pagina' }));
    expect(onClose).toHaveBeenCalledTimes(1);

    await user.keyboard('{Escape}');
    expect(onClose).toHaveBeenCalledTimes(2);
  });

  it.each([true, false])('senza un riferimento non rende niente (desktop: %s)', desktop => {
    viewportIs(desktop);

    const { container } = render(panel({ target: null }));

    expect(container).toBeEmptyDOMElement();
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.queryByRole('complementary')).not.toBeInTheDocument();
  });

  it('un altro PDF riparte da capo; un’altra pagina dello stesso no', () => {
    const { rerender } = render(panel());
    expect(fake.mounts).toBe(1);

    rerender(panel({ target: { ...TARGET, page: 9 } }));
    expect(fake.mounts).toBe(1);
    expect(screen.getByText('pagina 9 di 20')).toBeInTheDocument();

    rerender(panel({ target: { pdfId: 'pdf-2', page: 3, name: 'Appendice carte' } }));
    expect(fake.mounts).toBe(2);
    expect(fake.usePdfDocument).toHaveBeenLastCalledWith('pdf-2');
    expect(screen.getByRole('complementary', { name: 'Appendice carte' })).toBeInTheDocument();
  });
});
