/**
 * @vitest-environment jsdom
 *
 * RulesDocumentsSection — «Regole e documenti» della pagina del gioco (#5315): i PDF del gioco che l'utente può vedere,
 * con il loro stato. Per un gioco del catalogo «Gestisci ›» e il caricamento stanno su `/library/[id]/kb`; per un gioco
 * privato il caricamento è qui, come nella pagina del gioco privato di oggi (dichiarazione sul copyright, poi il file).
 * Mockup: page-game-and-who-plays.html, state-01-default e state-04-private.
 */

import { createRef } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi, type Mock } from 'vitest';

import { documentsByGameKeys } from '@/hooks/queries/useDocumentsByGame';
import { gameRulesStatusKeys } from '@/hooks/queries/useGameRulesStatus';
import { PdfDocumentDtoSchema, type PdfDocumentDto } from '@/lib/api/schemas/pdf.schemas';
import { makeQueryClient } from '@/lib/queryClient';
import { EnglishIntl } from '@/test-utils/intl-wrapper';

import { RulesDocumentsSection, type RulesDocumentsSectionProps } from '../RulesDocumentsSection';

vi.mock('@/lib/api', () => ({
  api: { pdf: { uploadPdf: vi.fn() } },
}));

const GAME_ID = '22222222-2222-4222-8222-222222222222';
const PRIVATE_ID = '33333333-3333-4333-8333-333333333333';

const CATALOG: RulesDocumentsSectionProps['game'] = {
  kind: 'catalog',
  id: GAME_ID,
  links: { documents: `/library/${GAME_ID}/kb`, upload: `/library/${GAME_ID}/kb` },
};
const PRIVATE: RulesDocumentsSectionProps['game'] = {
  kind: 'private',
  id: PRIVATE_ID,
  links: { documents: null, upload: null },
};

function pdf(overrides: Partial<PdfDocumentDto> = {}): PdfDocumentDto {
  return PdfDocumentDtoSchema.parse({
    id: '66666666-6666-4666-8666-666666666666',
    gameId: GAME_ID,
    fileName: 'Regolamento (IT).pdf',
    filePath: 'pdfs/regolamento.pdf',
    fileSizeBytes: 1024,
    uploadedAt: '2026-12-01T10:00:00Z',
    processedAt: '2026-12-01T10:05:00Z',
    pageCount: 24,
    processingState: 'Ready',
    ...overrides,
  });
}

async function uploadPdf(): Promise<Mock> {
  const { api } = await import('@/lib/api');
  return api.pdf.uploadPdf as Mock;
}

function renderSection(
  props: Partial<RulesDocumentsSectionProps> = {},
  queryClient: QueryClient = makeQueryClient()
) {
  render(
    <QueryClientProvider client={queryClient}>
      <RulesDocumentsSection
        game={CATALOG}
        documents={{ status: 'ready', data: [pdf()] }}
        {...props}
      />
    </QueryClientProvider>
  );
  return { queryClient };
}

function section(): HTMLElement {
  return screen.getByRole('region', { name: 'Regole e documenti' });
}

/** Il pulsante, la dichiarazione sul copyright, poi il file scelto. */
async function chooseFile(file: File): Promise<void> {
  fireEvent.click(within(section()).getByRole('button', { name: 'Carica PDF' }));
  fireEvent.click(await screen.findByRole('button', { name: 'Confermo e carico' }));
  fireEvent.change(screen.getByLabelText('PDF del regolamento'), { target: { files: [file] } });
}

function deferred<T>() {
  let resolve!: (value: T) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<T>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

beforeEach(() => {
  vi.clearAllMocks();
});

describe('RulesDocumentsSection — gioco del catalogo', () => {
  it('con il browser in inglese la scheda resta in italiano: «1 pagina · pronto» (#5407)', () => {
    // La pagina del gioco è scritta in italiano nel codice: una parola che seguisse la lingua del browser darebbe
    // «1 page · pronto».
    render(
      <QueryClientProvider client={makeQueryClient()}>
        <RulesDocumentsSection
          game={CATALOG}
          documents={{ status: 'ready', data: [pdf({ pageCount: 1 })] }}
        />
      </QueryClientProvider>,
      { wrapper: EnglishIntl }
    );

    expect(screen.getByText(/1 pagina · pronto/)).toBeInTheDocument();
  });

  it('una pagina sola è «1 pagina», non «1 pagine» (#5407)', () => {
    renderSection({ documents: { status: 'ready', data: [pdf({ pageCount: 1 })] } });

    expect(screen.getByText(/1 pagina · pronto/)).toBeInTheDocument();
    expect(screen.queryByText(/1 pagine/)).toBeNull();
  });

  it('elenca i PDF con pagine e stato', () => {
    renderSection({
      documents: {
        status: 'ready',
        data: [
          pdf(),
          pdf({
            id: '77777777-7777-4777-8777-777777777777',
            fileName: 'Espansione.pdf',
            pageCount: null,
            processingState: 'Embedding',
          }),
          pdf({
            id: '88888888-8888-4888-8888-888888888888',
            fileName: 'Errata.pdf',
            pageCount: 2,
            processingState: 'Failed',
          }),
        ],
      },
    });
    const items = within(section()).getAllByRole('listitem');
    expect(items.map(item => item.textContent)).toEqual([
      'Regolamento (IT).pdf24 pagine · pronto',
      'Espansione.pdfin lavorazione',
      'Errata.pdf2 pagine · non riuscito',
    ]);
    // With PDFs the upload is «Gestisci ›», on the documents page: no second way there.
    expect(within(section()).queryByRole('link', { name: 'Carica PDF' })).not.toBeInTheDocument();
  });

  // #5315, decisioni del 2026-12-13: l'etichetta segue le risposte di chi guarda, come la fascia, coi valori di
  // `viewerAnswers` (il quarto, `NoText`, è di #5363). Chi ha dichiarato il possesso vede anche il PDF privato di un altro (lo può scaricare), che le sue
  // risposte non leggeranno mai.
  const EVERY_STATE = ['Ready', 'Pending', 'Extracting', 'Embedding', 'Failed'] as const;

  function labelsOf(viewerAnswers: PdfDocumentDto['viewerAnswers']): string[] {
    renderSection({
      documents: {
        status: 'ready',
        data: EVERY_STATE.map((processingState, index) =>
          pdf({
            id: `6666666${index}-6666-4666-8666-666666666666`,
            fileName: `${processingState}.pdf`,
            pageCount: null,
            processingState,
            viewerAnswers,
          })
        ),
      },
    });
    return within(section())
      .getAllByRole('listitem')
      .map(item => item.textContent ?? '');
  }

  // Una rielaborazione in coda rimette il PDF in `Pending`, una fallita lo lascia `Failed`, e intanto il suo indice di
  // prima resta cercabile: le risposte lo leggono, la fascia dice «Regole pronte», e l'elenco non dice altro.
  it('un PDF che le tue risposte leggono è «pronto» in ogni stato di elaborazione', () => {
    expect(labelsOf('Read')).toEqual([
      'Ready.pdfpronto',
      'Pending.pdfpronto',
      'Extracting.pdfpronto',
      'Embedding.pdfpronto',
      'Failed.pdfpronto',
    ]);
  });

  // Le risposte lo leggeranno quando avrà un indice cercabile: l'etichetta è quella dello stato, e mai «pronto». Un PDF
  // `Ready` che è `NotYet` ha l'indice in scrittura (#5363): è «in attesa».
  it('un PDF che le tue risposte leggeranno dice lo stato di elaborazione, e mai «pronto»', () => {
    expect(labelsOf('NotYet')).toEqual([
      'Ready.pdfin attesa',
      'Pending.pdfin lavorazione',
      'Extracting.pdfin lavorazione',
      'Embedding.pdfin lavorazione',
      'Failed.pdfnon riuscito',
    ]);
  });

  // #5363 (mockup page-game-chat.html, state-12): un PDF pronto il cui indice è vuoto, o non è mai stato costruito, non
  // dice più «in attesa», che promette un'attesa che non finisce da sola. L'etichetta descrive senza dare ordini, e la
  // riga sotto dice perché le risposte non lo leggono.
  const NO_TEXT_EXPLANATION =
    "Il PDF c'è, ma non ne abbiamo ricavato testo: le risposte non lo leggono.";

  it('un PDF da cui non si è ricavato testo dice «nessun testo letto», e che le risposte non lo leggono', () => {
    expect(labelsOf('NoText')).toEqual(
      EVERY_STATE.map(state => `${state}.pdfnessun testo letto${NO_TEXT_EXPLANATION}`)
    );
  });

  // Il `.flag` del mockup (page-game-chat.html, state-12): «nessun testo letto» non ha il peso di uno stato fra gli altri,
  // ma quello del testo, in grassetto. Le pagine, accanto, restano dette piano.
  it('«nessun testo letto» è in grassetto e nel colore del testo; gli altri stati no', () => {
    renderSection({
      documents: {
        status: 'ready',
        data: [
          pdf({ viewerAnswers: 'NoText' }),
          pdf({
            id: '77777777-7777-4777-8777-777777777777',
            fileName: 'Espansione.pdf',
            viewerAnswers: 'NotYet',
          }),
        ],
      },
    });
    const flag = within(section()).getByText('nessun testo letto');
    expect(flag.tagName).toBe('SPAN');
    expect(flag).toHaveClass('font-extrabold', 'text-foreground');
    expect(flag.parentElement).toHaveTextContent('24 pagine · nessun testo letto');
    expect(flag.parentElement).toHaveClass('text-muted-foreground');
    expect(within(section()).getByText('24 pagine · in attesa')).not.toHaveClass('font-extrabold');
  });

  it('la spiegazione c’è solo per il PDF senza testo', () => {
    renderSection({
      documents: {
        status: 'ready',
        data: [
          pdf({ viewerAnswers: 'NoText' }),
          pdf({
            id: '77777777-7777-4777-8777-777777777777',
            fileName: 'Espansione.pdf',
            viewerAnswers: 'NotYet',
          }),
        ],
      },
    });
    expect(within(section()).getAllByText(NO_TEXT_EXPLANATION)).toHaveLength(1);
  });

  // Nessuna elaborazione lo farà leggere: il PDF privato di un altro, uno tolto dalle risposte, un gioco su cui non puoi
  // fare domande senza dichiarare il possesso. Lo stato di elaborazione non cambia niente, e l'etichetta non lo segue.
  it('un PDF che le tue risposte non leggeranno mai dice «non usato per le tue risposte» in ogni stato', () => {
    expect(labelsOf('Never')).toEqual(
      EVERY_STATE.map(state => `${state}.pdfnon usato per le tue risposte`)
    );
  });

  // Una risposta senza il dato (un'altra rotta, o il backend di prima): l'etichetta dello stato di elaborazione.
  it('senza il dato resta l’etichetta dello stato di elaborazione', () => {
    expect(labelsOf(undefined)).toEqual([
      'Ready.pdfpronto',
      'Pending.pdfin lavorazione',
      'Extracting.pdfin lavorazione',
      'Embedding.pdfin lavorazione',
      'Failed.pdfnon riuscito',
    ]);
  });

  it('con l’elenco pieno «Carica PDF» c’è quando la fascia dice «Regole da caricare»', () => {
    renderSection({
      documents: { status: 'ready', data: [pdf({ viewerAnswers: 'Never' })] },
      rulesStatus: 'missing',
    });
    expect(within(section()).getByRole('link', { name: 'Carica PDF' })).toHaveAttribute(
      'href',
      `/library/${GAME_ID}/kb`
    );
  });

  it.each(['ready', 'processing', 'locked', 'owners-only', undefined] as const)(
    'con l’elenco pieno e la fascia «%s» «Carica PDF» non c’è: il caricamento è «Gestisci ›»',
    rulesStatus => {
      renderSection({ documents: { status: 'ready', data: [pdf()] }, rulesStatus });
      expect(within(section()).queryByRole('link', { name: 'Carica PDF' })).not.toBeInTheDocument();
    }
  );

  it('«Gestisci ›» porta alla pagina dei documenti del gioco', () => {
    renderSection();
    expect(within(section()).getByRole('link', { name: 'Gestisci' })).toHaveAttribute(
      'href',
      `/library/${GAME_ID}/kb`
    );
  });

  it('senza PDF lo dice e porta al caricamento, senza caricare qui', () => {
    renderSection({ documents: { status: 'ready', data: [] } });
    expect(within(section()).getByText('Nessun regolamento')).toBeInTheDocument();
    expect(within(section()).getByRole('link', { name: 'Carica PDF' })).toHaveAttribute(
      'href',
      `/library/${GAME_ID}/kb`
    );
    expect(within(section()).queryByRole('button', { name: 'Carica PDF' })).not.toBeInTheDocument();
  });

  it('mentre legge non dice che non ci sono PDF', () => {
    renderSection({ documents: { status: 'loading' } });
    expect(section()).toHaveAttribute('aria-busy', 'true');
    expect(within(section()).queryByText('Nessun regolamento')).not.toBeInTheDocument();
  });

  it('se la lettura fallisce lo dice', () => {
    renderSection({ documents: { status: 'error' } });
    expect(
      within(section()).getByText('Non è stato possibile leggere i documenti.')
    ).toBeInTheDocument();
  });
});

describe('RulesDocumentsSection — gioco privato', () => {
  it('senza PDF: niente link ad altre pagine, il caricamento è qui', () => {
    renderSection({ game: PRIVATE, documents: { status: 'ready', data: [] } });
    expect(within(section()).getByText('Nessun regolamento')).toBeInTheDocument();
    expect(within(section()).queryByRole('link')).not.toBeInTheDocument();
    expect(within(section()).getByRole('button', { name: 'Carica PDF' })).toBeEnabled();
  });

  it('il pulsante di caricamento è raggiungibile da fuori (per «Chiedi alle regole»)', () => {
    const uploadButtonRef = createRef<HTMLButtonElement>();
    renderSection({ game: PRIVATE, documents: { status: 'ready', data: [] }, uploadButtonRef });
    expect(uploadButtonRef.current).toBe(
      within(section()).getByRole('button', { name: 'Carica PDF' })
    );
  });

  it('prima del file chiede la dichiarazione sul copyright, e annullata non carica niente', async () => {
    const upload = await uploadPdf();
    renderSection({ game: PRIVATE, documents: { status: 'ready', data: [] } });
    fireEvent.click(within(section()).getByRole('button', { name: 'Carica PDF' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Annulla' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(upload).not.toHaveBeenCalled();
  });

  it('carica il file come PDF del gioco privato, mostra l’avanzamento, poi rilegge documenti e stato delle regole', async () => {
    const upload = await uploadPdf();
    const pending = deferred<{ documentId: string; fileName: string }>();
    upload.mockImplementation((_id: string, _file: File, onProgress?: (p: number) => void) => {
      onProgress?.(40);
      return pending.promise;
    });
    const queryClient = makeQueryClient();
    const invalidate = vi.spyOn(queryClient, 'invalidateQueries');
    renderSection({ game: PRIVATE, documents: { status: 'ready', data: [] } }, queryClient);

    const file = new File(['%PDF-1.4'], 'regole.pdf', { type: 'application/pdf' });
    await chooseFile(file);

    expect(upload).toHaveBeenCalledWith(PRIVATE_ID, file, expect.any(Function), {
      isPrivateGame: true,
    });
    expect(await within(section()).findByRole('progressbar')).toHaveAttribute(
      'aria-valuenow',
      '40'
    );
    expect(within(section()).getByRole('button', { name: 'Carica PDF' })).toBeDisabled();

    pending.resolve({ documentId: 'doc-1', fileName: 'regole.pdf' });
    await waitFor(() =>
      expect(within(section()).queryByRole('progressbar')).not.toBeInTheDocument()
    );
    expect(invalidate).toHaveBeenCalledWith({
      queryKey: documentsByGameKeys.byGame(PRIVATE_ID),
    });
    expect(invalidate).toHaveBeenCalledWith({
      queryKey: gameRulesStatusKeys.byGame(PRIVATE_ID),
    });
    expect(within(section()).getByRole('button', { name: 'Carica PDF' })).toBeEnabled();
  });

  it('un caricamento fallito lo dice e si può riprovare', async () => {
    const upload = await uploadPdf();
    upload.mockRejectedValue(new Error('HTTP 500'));
    renderSection({ game: PRIVATE, documents: { status: 'ready', data: [] } });

    await chooseFile(new File(['%PDF-1.4'], 'regole.pdf', { type: 'application/pdf' }));

    expect(await within(section()).findByRole('alert')).toHaveTextContent(
      'Il caricamento non è riuscito. Riprova.'
    );
    expect(within(section()).getByRole('button', { name: 'Carica PDF' })).toBeEnabled();

    // Again, and this time it goes through: the failure is no longer said.
    upload.mockResolvedValueOnce({ documentId: 'doc-1', fileName: 'regole.pdf' });
    await chooseFile(new File(['%PDF-1.4'], 'regole.pdf', { type: 'application/pdf' }));
    await waitFor(() => expect(upload).toHaveBeenCalledTimes(2));
    await waitFor(() =>
      expect(within(section()).queryByRole('progressbar')).not.toBeInTheDocument()
    );
    expect(within(section()).queryByRole('alert')).not.toBeInTheDocument();
  });

  it('con dei PDF li elenca, e il caricamento resta', () => {
    renderSection({ game: PRIVATE, documents: { status: 'ready', data: [pdf()] } });
    expect(within(section()).getAllByRole('listitem')).toHaveLength(1);
    expect(within(section()).getByRole('button', { name: 'Carica PDF' })).toBeEnabled();
  });
});
