/**
 * @vitest-environment jsdom
 *
 * ConversationsPage — «Le tue conversazioni» (#5367, tappa 3 di #5297, compito D3, D9). Mockup approvato:
 * admin-mockups/design_files/page-game-chat.html, state-10-conversations e state-11-conversations-empty.
 *
 * L'elenco viene dai thread veri (`GET /api/v1/chat-threads/conversations`), dal più recente, raggruppato in Oggi,
 * Ultimi 7 giorni e Prima. Ogni riga è una `MeepleCard` `chat` `list` che riapre la conversazione nella chat del suo
 * gioco; il menu della riga rinomina e cancella con le finestre di C2. Qui non si inizia una conversazione: si inizia
 * dal gioco.
 *
 * «Ora» è il 14 dicembre 2026 alle 15:00 nel fuso di chi esegue (`vi.setSystemTime`, solo `Date`), e gli istanti si
 * costruiscono con l'ora locale: i gruppi e le date sono gli stessi in ogni fuso. Il `QueryClient` è quello dell'app.
 */

import type { ReactElement } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { ConversationRenameDialogProps } from '@/components/features/conversations/ConversationRenameDialog';
import type {
  ConversationList,
  ConversationSummary,
} from '@/lib/api/schemas/chat-conversations.schemas';
import { makeQueryClient } from '@/lib/queryClient';

import { ConversationsPage } from '../ConversationsPage';

const getMyConversations = vi.hoisted(() => vi.fn());
const updateThreadTitle = vi.hoisted(() => vi.fn());
const deleteThread = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({
  api: { chat: { getMyConversations, updateThreadTitle, deleteThread } },
}));

const router = vi.hoisted(() => ({
  back: vi.fn(),
  push: vi.fn(),
  replace: vi.fn(),
  prefetch: vi.fn(),
}));
vi.mock('next/navigation', () => ({ useRouter: () => router }));

// La finestra vera, di cui si annotano le proprietà: «firstQuestion com'è, anche null» non si vede dall'interfaccia.
const renameDialogProps = vi.hoisted(() => [] as ConversationRenameDialogProps[]);
vi.mock('../ConversationRenameDialog', async importOriginal => {
  const actual = await importOriginal<typeof import('../ConversationRenameDialog')>();
  const { createElement } = await import('react');
  return {
    ...actual,
    ConversationRenameDialog: (props: ConversationRenameDialogProps) => {
      renameDialogProps.push(props);
      return createElement(actual.ConversationRenameDialog, props);
    },
  };
});

const NOW = new Date(2026, 11, 14, 15, 0);

/** L'istante come lo scrive il server: ISO, in UTC, da un'ora locale. */
function at(year: number, month: number, day: number, hour = 12, minute = 0): string {
  return new Date(year, month, day, hour, minute).toISOString();
}

const PORTO = {
  kind: 'catalog',
  id: 'g1',
  title: 'Porto Ventoso',
  tint: 'Petrolio',
  coverUrl: 'https://cdn.example.com/porto.webp',
} as const;

const LAVANDA = {
  kind: 'catalog',
  id: 'g2',
  title: 'Campi di Lavanda',
  tint: 'Viola',
  coverUrl: 'https://cdn.example.com/lavanda.webp',
} as const;

const DRAGHI = {
  kind: 'private',
  id: 'p1',
  title: 'Draghi di Cartone',
  tint: 'Terracotta',
  coverUrl: '',
} as const;

const FORESTA = {
  kind: 'catalog',
  id: 'g3',
  title: 'Foresta Antica',
  tint: null,
  coverUrl: null,
} as const;

function conversation(
  id: string,
  title: string | null,
  firstQuestion: string | null,
  lastMessageAt: string,
  game: ConversationSummary['game']
): ConversationSummary {
  return { id, title, firstQuestion, lastMessageAt, game };
}

const FARO = conversation(
  'c1',
  'Il faro e la stiva',
  'Quante carte si pescano?',
  at(2026, 11, 14, 14, 20),
  PORTO
);
const LAVANDA_SECCA = conversation(
  'c2',
  null,
  'Quando si raccoglie la lavanda secca?',
  at(2026, 11, 14, 10, 5),
  LAVANDA
);
const DRAGO = conversation(
  'c3',
  null,
  'Il drago rosso può volare due volte nello stesso turno?',
  at(2026, 11, 13, 21, 0),
  DRAGHI
);
const PARTITA = conversation('c4', 'Partita a due', null, at(2026, 11, 10, 18, 30), PORTO);
const ANIMALI = conversation(
  'c5',
  null,
  'Gli animali notturni contano a fine partita?',
  at(2026, 10, 28),
  FORESTA
);

/** Le conversazioni sul server: le scritture le cambiano, e l'elenco riletto lo dice. */
let server: ConversationSummary[] = [];
let totalCount: number | null = null;

function listOf(items: ConversationSummary[]): ConversationList {
  return { items, totalCount: totalCount ?? items.length, page: 1, pageSize: 50 };
}

/**
 * I default dell'app, col nuovo tentativo di una lettura fallita subito invece che dopo un secondo: l'attesa vera
 * sarebbe un margine che la suite, crescendo, consuma (#3601).
 */
function retryOnTheSpot(): QueryClient {
  const queryClient = makeQueryClient();
  const defaults = queryClient.getDefaultOptions();
  queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retryDelay: 0 } });
  return queryClient;
}

function renderPage(queryClient: QueryClient = makeQueryClient()): {
  user: ReturnType<typeof userEvent.setup>;
} {
  const ui: ReactElement = (
    <QueryClientProvider client={queryClient}>
      <ConversationsPage />
    </QueryClientProvider>
  );
  render(ui);
  return { user: userEvent.setup() };
}

const heading = () => screen.getByRole('heading', { level: 1, name: 'Le tue conversazioni' });
const group = (label: string) => screen.getByRole('region', { name: label });
const rowLink = (title: string) =>
  screen.getByRole('heading', { level: 3, name: title }).closest('a') as HTMLAnchorElement;
const rowMenu = (title: string) => screen.getByRole('button', { name: `Menu di «${title}»` });

async function chooseInRowMenu(
  user: ReturnType<typeof userEvent.setup>,
  title: string,
  item: string
): Promise<void> {
  await user.click(rowMenu(title));
  const menu = await screen.findByRole('menu');
  await user.click(within(menu).getByRole('menuitem', { name: item }));
}

async function opened(): Promise<void> {
  await screen.findByRole('heading', { level: 3, name: 'Il faro e la stiva' });
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  vi.clearAllMocks();
  renameDialogProps.length = 0;
  server = [FARO, LAVANDA_SECCA, DRAGO, PARTITA, ANIMALI];
  totalCount = null;
  getMyConversations.mockImplementation(async () => listOf([...server]));
  updateThreadTitle.mockImplementation(async (threadId: string, title: string) => {
    server = server.map(item => (item.id === threadId ? { ...item, title } : item));
    return {
      id: threadId,
      gameId: 'g1',
      title,
      createdAt: at(2026, 11, 1),
      lastMessageAt: at(2026, 11, 14),
      messageCount: 2,
      messages: [],
    };
  });
  deleteThread.mockImplementation(async (threadId: string) => {
    server = server.filter(item => item.id !== threadId);
  });
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

describe('ConversationsPage', () => {
  it('titolo «Le tue conversazioni» e «Le domande sulle regole, gioco per gioco.»', async () => {
    renderPage();
    await opened();

    expect(heading()).toBeInTheDocument();
    expect(screen.getByText('Le domande sulle regole, gioco per gioco.')).toBeInTheDocument();
    // Una conversazione si inizia dal gioco: qui non c'è «Nuova conversazione».
    expect(screen.queryByText(/Nuova conversazione/)).not.toBeInTheDocument();
  });

  it('righe MeepleCard chat list nei gruppi; titolo, «<gioco> · <quando>», link a gameChatHref(game,{thread:id})', async () => {
    renderPage();
    await opened();

    expect(
      screen.getAllByRole('heading', { level: 2 }).map(element => element.textContent)
    ).toEqual(['Oggi', 'Ultimi 7 giorni', 'Prima']);

    const rows = (label: string) =>
      within(group(label))
        .getAllByRole('link')
        .map(link => [
          within(link).getByRole('heading', { level: 3 }).textContent,
          link.getAttribute('href'),
        ]);
    expect(rows('Oggi')).toEqual([
      ['Il faro e la stiva', '/library/g1/agent?thread=c1'],
      // Senza titolo, la prima domanda (conversationTitle di C2).
      ['Quando si raccoglie la lavanda secca?', '/library/g2/agent?thread=c2'],
    ]);
    expect(rows('Ultimi 7 giorni')).toEqual([
      [
        'Il drago rosso può volare due volte nello stesso turno?',
        '/library/private/p1/agent?thread=c3',
      ],
      ['Partita a due', '/library/g1/agent?thread=c4'],
    ]);
    expect(rows('Prima')).toEqual([
      ['Gli animali notturni contano a fine partita?', '/library/g3/agent?thread=c5'],
    ]);

    const faro = rowLink('Il faro e la stiva');
    expect(faro).toHaveAttribute('data-entity', 'chat');
    expect(faro).toHaveTextContent('Porto Ventoso · 14:20');
    expect(rowLink('Quando si raccoglie la lavanda secca?')).toHaveTextContent(
      'Campi di Lavanda · 10:05'
    );
    expect(rowLink('Il drago rosso può volare due volte nello stesso turno?')).toHaveTextContent(
      'Draghi di Cartone · ieri'
    );
    expect(rowLink('Partita a due')).toHaveTextContent('Porto Ventoso · giovedì');
    expect(rowLink('Gli animali notturni contano a fine partita?')).toHaveTextContent(
      'Foresta Antica · 28 nov'
    );
    // La copertina passa da SafeImg, dentro la riga. È decorativa (#5410): `alt=""`, quindi niente ruolo img.
    expect(faro.querySelector('img')).toHaveAttribute('src', 'https://cdn.example.com/porto.webp');
    expect(faro.querySelector('img')).toHaveAttribute('alt', '');
    expect(getMyConversations).toHaveBeenCalledTimes(1);
  });

  it('«Rinomina» di una riga senza prima domanda apre la finestra con firstQuestion null', async () => {
    const { user } = renderPage();
    await opened();

    await chooseInRowMenu(user, 'Partita a due', 'Rinomina');

    const dialog = await screen.findByRole('dialog', { name: 'Rinomina la conversazione' });
    expect(within(dialog).getByRole('textbox', { name: 'Titolo della conversazione' })).toHaveValue(
      'Partita a due'
    );
    expect(renameDialogProps.at(-1)).toMatchObject({
      open: true,
      threadId: 'c4',
      currentTitle: 'Partita a due',
      firstQuestion: null,
      tint: 'Petrolio',
    });
  });

  it('rinominata, la riga dice il titolo nuovo', async () => {
    const { user } = renderPage();
    await opened();

    await chooseInRowMenu(user, 'Il faro e la stiva', 'Rinomina');
    const dialog = await screen.findByRole('dialog', { name: 'Rinomina la conversazione' });
    const field = within(dialog).getByRole('textbox', { name: 'Titolo della conversazione' });
    await user.clear(field);
    await user.type(field, 'La stiva');
    await user.click(within(dialog).getByRole('button', { name: 'Salva' }));

    expect(await screen.findByRole('heading', { level: 3, name: 'La stiva' })).toBeInTheDocument();
    expect(updateThreadTitle).toHaveBeenCalledWith('c1', 'La stiva');
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });

  it('riga di un gioco privato: link alla rotta privata; senza copertina 🎲', async () => {
    renderPage();
    await opened();

    const drago = rowLink('Il drago rosso può volare due volte nello stesso turno?');
    expect(drago).toHaveAttribute('href', '/library/private/p1/agent?thread=c3');
    // Una copertina vuota vale assente. Si cerca il tag, non il ruolo: una copertina decorativa non ha ruolo img
    // (#5410), e `queryByRole('img')` passerebbe anche con la copertina.
    expect(drago.querySelector('img')).toBeNull();
    expect(within(drago).getByText('🎲')).toBeInTheDocument();

    const animali = rowLink('Gli animali notturni contano a fine partita?');
    expect(animali.querySelector('img')).toBeNull();
    expect(within(animali).getByText('🎲')).toBeInTheDocument();
  });

  it('menu della riga «Menu di «<titolo>»» con «Rinomina» e «Cancella»; «Cancella» apre la conferma di C2', async () => {
    const { user } = renderPage();
    await opened();

    // Il menu sta fuori dal link della riga: niente controlli annidati.
    expect(rowLink('Il faro e la stiva').contains(rowMenu('Il faro e la stiva'))).toBe(false);
    await user.click(rowMenu('Il faro e la stiva'));
    const menu = await screen.findByRole('menu');
    const items = within(menu).getAllByRole('menuitem');
    expect(items).toHaveLength(2);
    expect(items[0]).toHaveAccessibleName('Rinomina');
    expect(items[1]).toHaveAccessibleName('Cancella');
    await user.click(within(menu).getByRole('menuitem', { name: 'Cancella' }));

    const dialog = await screen.findByRole('dialog', { name: 'Cancellare «Il faro e la stiva»?' });
    expect(dialog).toHaveAccessibleDescription(
      'La conversazione su Porto Ventoso sparisce, con tutte le risposte. Non si può annullare.'
    );
    await user.click(within(dialog).getByRole('button', { name: 'Cancella' }));

    expect(deleteThread).toHaveBeenCalledWith('c1');
    await waitFor(() =>
      expect(
        screen.queryByRole('heading', { level: 3, name: 'Il faro e la stiva' })
      ).not.toBeInTheDocument()
    );
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(getMyConversations).toHaveBeenCalledTimes(2);
  });

  it('chiusa una finestra, il fuoco torna al menu della riga; cancellata la riga, al titolo della pagina', async () => {
    const { user } = renderPage();
    await opened();
    const menuButton = rowMenu('Partita a due');

    await chooseInRowMenu(user, 'Partita a due', 'Rinomina');
    const rename = await screen.findByRole('dialog', { name: 'Rinomina la conversazione' });
    await user.click(within(rename).getByRole('button', { name: 'Annulla' }));
    await waitFor(() => expect(menuButton).toHaveFocus());

    await chooseInRowMenu(user, 'Partita a due', 'Cancella');
    const keep = await screen.findByRole('dialog', { name: 'Cancellare «Partita a due»?' });
    await user.click(within(keep).getByRole('button', { name: 'Annulla' }));
    await waitFor(() => expect(menuButton).toHaveFocus());

    // La riga cancellata se ne va col suo menu: il fuoco va al titolo della pagina, non si perde.
    await chooseInRowMenu(user, 'Partita a due', 'Cancella');
    const remove = await screen.findByRole('dialog', { name: 'Cancellare «Partita a due»?' });
    await user.click(within(remove).getByRole('button', { name: 'Cancella' }));
    await waitFor(() => expect(menuButton).not.toBeInTheDocument());
    expect(heading()).toHaveFocus();
  });

  it('vuota: «Nessuna conversazione, per ora», «Apri un gioco della tua libreria e tocca «Chiedi alle regole»: le domande che fai finiscono qui.», «Vai alla libreria» → /library', async () => {
    server = [];
    renderPage();

    expect(await screen.findByText('Nessuna conversazione, per ora')).toBeInTheDocument();
    expect(
      screen.getByText(
        'Apri un gioco della tua libreria e tocca «Chiedi alle regole»: le domande che fai finiscono qui.'
      )
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Vai alla libreria' })).toHaveAttribute(
      'href',
      '/library'
    );
    expect(heading()).toBeInTheDocument();
    expect(screen.queryByRole('region')).not.toBeInTheDocument();
  });

  it('caricamento: righe scheletro con aria-busy; errore: «Non è stato possibile leggere le tue conversazioni.» e «Riprova»', async () => {
    let fail = true;
    let answer: (list: ConversationList) => void = () => undefined;
    getMyConversations.mockImplementation(() =>
      fail
        ? Promise.reject(new Error('HTTP 500'))
        : new Promise<ConversationList>(resolve => {
            answer = resolve;
          })
    );
    const { user } = renderPage(retryOnTheSpot());

    const loading = screen.getByRole('list', { busy: true });
    expect(within(loading).getAllByRole('listitem').length).toBeGreaterThan(0);
    expect(screen.queryByRole('link')).not.toBeInTheDocument();

    // Il guasto si ritenta una volta, poi la pagina lo dice.
    expect(
      await screen.findByText(
        'Non è stato possibile leggere le tue conversazioni.',
        {},
        { timeout: 3000 }
      )
    ).toBeInTheDocument();
    expect(screen.queryByRole('list', { busy: true })).not.toBeInTheDocument();

    fail = false;
    await user.click(screen.getByRole('button', { name: 'Riprova' }));
    expect(await screen.findByRole('list', { busy: true })).toBeInTheDocument();
    answer(listOf([FARO]));

    await opened();
    expect(
      screen.queryByText('Non è stato possibile leggere le tue conversazioni.')
    ).not.toBeInTheDocument();
  });

  // La chat non elenca le conversazioni: quelle di un gioco le mostra «Le tue domande» della pagina del gioco.
  it('totalCount oltre le righe: «Qui ci sono le più recenti: le altre restano in «Le tue domande» di ciascun gioco.»', async () => {
    const note =
      'Qui ci sono le più recenti: le altre restano in «Le tue domande» di ciascun gioco.';
    totalCount = 120;
    const first = render(
      <QueryClientProvider client={makeQueryClient()}>
        <ConversationsPage />
      </QueryClientProvider>
    );
    expect(await screen.findByText(note)).toBeInTheDocument();
    first.unmount();

    totalCount = null;
    renderPage();
    await opened();
    expect(screen.queryByText(note)).not.toBeInTheDocument();
  });

  it('«Indietro» solo sotto lg: router.back() se c’è storia, altrimenti /library', async () => {
    const historyLength = vi.spyOn(History.prototype, 'length', 'get').mockReturnValue(1);
    const { user } = renderPage();
    await opened();

    const back = screen.getByRole('button', { name: 'Indietro' });
    expect(back.closest('.lg\\:hidden')).not.toBeNull();

    await user.click(back);
    expect(router.push).toHaveBeenCalledWith('/library');
    expect(router.back).not.toHaveBeenCalled();

    historyLength.mockReturnValue(3);
    await user.click(back);
    expect(router.back).toHaveBeenCalledTimes(1);
    expect(router.push).toHaveBeenCalledTimes(1);
  });
});
