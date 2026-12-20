/**
 * @mockup admin-mockups/design_files/page-game-chat.html
 *
 * #5367 (tappa 3 di #5297): la chat del gioco, `/library/[gameId]/agent`, negli stati del mockup approvato. È la
 * pagina vera, con la rotta, il modello del gioco e la chat; i dati arrivano da MSW, e i nomi sono inventati.
 * Una storia per stato:
 * - `Default` — state-01-default: la conversazione riaperta, con i riferimenti «nome del PDF · p. N» sotto ogni
 *   risposta. Valutazione e follow-up non si salvano: riaprendo, i pollici ci sono e nessuno è premuto, e «Puoi anche
 *   chiedere» non c'è;
 * - `NewConversation` — state-02-new-conversation: nessuna conversazione, le cinque domande d'avvio;
 * - `RulesLoading` — lo stato delle regole in lettura: lo scheletro della pagina;
 * - `NoResults` — state-08-refusal, «non trovo la risposta»: nessun passo del manuale risponde. La frase è fissa,
 *   tratteggiata, e sotto c'è «Prova a chiedere»;
 * - `AnswerStreaming` — state-04-answer-streaming: la risposta scrive, lo stream resta aperto, i riferimenti
 *   arrivano a risposta finita.
 * Le ultime due non si vedono senza una domanda: la `play` la scrive e la invia. Quella domanda parte dal campo,
 * davvero, e lo stream la risponde col finto backend.
 *
 * Senza storia restano gli altri stati del mockup: la pagina del manuale (state-05), le regole non pronte (state-06),
 * la quota (state-07), il gioco privato (state-09) e l'elenco «Le tue conversazioni» (state-10, state-11).
 *
 * Telefono e desktop sono la stessa pagina: la differenza si vede cambiando la viewport. Un `QueryClient` per storia:
 * Storybook ne condivide uno fra tutte, con `staleTime` infinito, e la lista dei thread di una storia sarebbe quella
 * della storia prima.
 */

import { useState, type JSX, type ReactNode } from 'react';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { delay, http, HttpResponse } from 'msw';
import { expect, userEvent, waitFor, within } from 'storybook/test';

import { QA_EVENT_TYPES } from '@/lib/api/clients/chatClient';

import LibraryGameChatPage from './page';

import type { Meta, StoryObj } from '@storybook/react';

// ─── Fixture ─────────────────────────────────────────────────────────────────

// UUID veri: i client rifiutano ogni altro id prima di chiedere, e la chat dice «Gioco non trovato».
const GAME_ID = '5b2f7c1e-8d4a-4e6b-9f30-1a2b3c4d5e6f';
const USER_ID = '7d4b9e3a-0f6c-4a8d-9b52-3c4d5e6f7081';
const LIBRARY_ENTRY_ID = '8e5c0f4b-1a7d-4b9e-8c63-4d5e6f708192';
const THREAD_ID = '9f6d1a5c-2b8e-4c0f-9d74-5e6f708192a3';
const RULEBOOK_ID = 'e4bc6fa1-703d-415e-8cc9-a3b4c5d6e7f8';
const APPENDIX_ID = 'f5cd70b2-814e-426f-9dda-b4c5d6e7f809';

const GAME_TITLE = 'Porto Ventoso';
const THREAD_TITLE = 'Il faro e la stiva';
const THREAD_AT = '2026-12-14T18:00:00Z';

/** Un messaggio del thread, come lo manda il server (`ChatMessageDto`). */
function message(
  id: string,
  role: 'user' | 'assistant',
  content: string,
  references?: ReadonlyArray<{ pdfId: string; page: number }>
) {
  return { id, role, content, timestamp: THREAD_AT, ...(references ? { references } : {}) };
}

const FARO_QUESTION = message(
  'c29a4d8f-5e1b-4f3c-8aa7-8192a3b4c5d6',
  'user',
  'Il faro si attiva già nel turno in cui lo costruisco?'
);
const FARO_ANSWER = message(
  'd3ab5e90-6f2c-404d-9bb8-92a3b4c5d6e7',
  'assistant',
  'No. Il faro si attiva dal turno dopo, e poi una volta per round.',
  [{ pdfId: RULEBOOK_ID, page: 14 }]
);
/** La stessa risposta, più lunga: porta due riferimenti, di due PDF diversi. */
const FARO_ANSWER_WITH_APPENDIX = message(
  FARO_ANSWER.id,
  'assistant',
  "No. Il faro si attiva dal turno dopo, e poi una volta per round. Se due fari si attivano insieme, l'ordine lo decide il primo giocatore.",
  [
    { pdfId: RULEBOOK_ID, page: 14 },
    { pdfId: APPENDIX_ID, page: 3 },
  ]
);

const CARGO_QUESTION = message(
  'a07e2b6d-3c9f-4d1a-8e85-6f708192a3b4',
  'user',
  'Quante carte merce posso tenere a fine round?'
);
const CARGO_ANSWER = message(
  'b18f3c7e-4d0a-4e2b-9f96-708192a3b4c5',
  'assistant',
  'Al massimo cinque. A fine round scarti quelle in più e scegli tu quali tenere. Le merci già caricate nella stiva non contano: restano sulla nave.',
  [{ pdfId: RULEBOOK_ID, page: 9 }]
);

/**
 * `ChatThreadDto` della conversazione, con i messaggi che il server ha salvato. `lastMessageAt` c'è sempre, come nel DTO
 * del server: l'ultima attività, che per un thread senza messaggi è la creazione.
 */
function thread(messages: ReadonlyArray<ReturnType<typeof message>>) {
  return {
    id: THREAD_ID,
    gameId: GAME_ID,
    privateGameId: null,
    agentId: null,
    agentType: 'auto',
    title: THREAD_TITLE,
    createdAt: THREAD_AT,
    lastMessageAt: THREAD_AT,
    messageCount: messages.length,
    messages,
  };
}

/** La conversazione che si riapre: due scambi, la seconda risposta con due riferimenti. */
const TWO_EXCHANGES = thread([
  CARGO_QUESTION,
  CARGO_ANSWER,
  FARO_QUESTION,
  FARO_ANSWER_WITH_APPENDIX,
]);
/** Una conversazione con un solo scambio: la domanda che segue la fa la `play`. */
const ONE_EXCHANGE = thread([FARO_QUESTION, FARO_ANSWER]);

/** `GameDetailDto` (`GET /library/games/{id}`): il gioco è nella libreria, con l'accesso alle sue regole. */
const LIBRARY_GAME = {
  id: LIBRARY_ENTRY_ID,
  userId: USER_ID,
  gameId: GAME_ID,
  gameTitle: GAME_TITLE,
  gamePublisher: 'Casa Editrice Esempio',
  gameYearPublished: 2021,
  gameDescription: 'Un gioco di navi, merci e fari.',
  // Nessuna copertina: le immagini di BGG non arrivano mai nel browser (#2123).
  gameIconUrl: null,
  gameImageUrl: null,
  minPlayers: 2,
  maxPlayers: 4,
  playTimeMinutes: 60,
  complexityRating: null,
  averageRating: null,
  addedAt: THREAD_AT,
  notes: null,
  isFavorite: false,
  currentState: 'Owned',
  stateChangedAt: null,
  stateNotes: null,
  isAvailableForPlay: true,
  timesPlayed: 0,
  lastPlayed: null,
  winRate: null,
  avgDuration: null,
  hasRagAccess: true,
};

/** `SharedGameDto` (`GET /shared-games/{id}`): porta la tinta del gioco, che dà il colore alla testata. */
const SHARED_GAME = {
  id: GAME_ID,
  bggId: null,
  title: GAME_TITLE,
  yearPublished: 2021,
  description: LIBRARY_GAME.gameDescription,
  minPlayers: 2,
  maxPlayers: 4,
  playingTimeMinutes: 60,
  minAge: 10,
  complexityRating: null,
  averageRating: null,
  rules: null,
  status: 'Published',
  createdBy: USER_ID,
  modifiedBy: null,
  createdAt: THREAD_AT,
  modifiedAt: null,
  faqs: [],
  erratas: [],
  designers: [],
  publishers: [],
  categories: [],
  mechanics: [],
  tint: 'Petrolio',
};

/** `PdfDocumentDto` di un manuale, come lo manda `GET /games/{id}/pdfs`: i nomi che i riferimenti mostrano. */
function pdf(id: string, fileName: string, pageCount: number) {
  return {
    id,
    gameId: GAME_ID,
    fileName,
    filePath: `pdfs/${GAME_ID}/${fileName}.pdf`,
    fileSizeBytes: 2_048_000,
    uploadedAt: THREAD_AT,
    processedAt: THREAD_AT,
    pageCount,
    documentType: 'base',
    isPublic: false,
    processingState: 'Ready',
    progressPercentage: 100,
    documentCategory: 'Rulebook',
    isActiveForRag: true,
    viewerAnswers: 'Read',
  };
}

/** Le regole sono pronte: un indice cercabile, e nessun errore. */
const RULES_READY = {
  status: 'Completed',
  progress: 100,
  totalChunks: 12,
  processedChunks: 12,
  indexedDocumentCount: 2,
  readinessErrorCode: null,
};

// ─── Lo stream della risposta ────────────────────────────────────────────────

const encoder = new TextEncoder();

/** Un evento dello stream, come lo scrive il server: `data: {json}` e una riga vuota. */
function sseEvent(type: number, data: unknown): string {
  return `data: ${JSON.stringify({ type, data })}\n\n`;
}

const STREAM_HEADERS = { 'Content-Type': 'text/event-stream' };

/** NO_RESULTS: il server non chiama il modello e chiude lo stream con un errore. Nessun testo, nessun messaggio salvato. */
function noResultsStream(): Response {
  return new HttpResponse(
    sseEvent(QA_EVENT_TYPES.ERROR, {
      errorCode: 'NO_RESULTS',
      errorMessage: 'No relevant passage found.',
    }),
    { headers: STREAM_HEADERS }
  );
}

/** I token di una risposta che scrive: arrivati questi, lo stream resta aperto e la risposta non finisce. */
const STREAMED_TOKENS = [
  'Sì, ma solo nel tuo turno e una volta per round. ',
  'Dai alla banca due merci uguali e ne prendi una a scelta',
] as const;

/** Lo stream che scrive e non finisce: i token, poi niente (né Complete né chiusura), finché la pagina resta aperta. */
function streamingStream(): Response {
  const body = new ReadableStream<Uint8Array>({
    start(controller) {
      for (const token of STREAMED_TOKENS) {
        controller.enqueue(encoder.encode(sseEvent(QA_EVENT_TYPES.TOKEN, { token })));
      }
    },
  });
  return new HttpResponse(body, { headers: STREAM_HEADERS });
}

// ─── I gestori ───────────────────────────────────────────────────────────────

interface Scenario {
  /** I thread del gioco, dal più recente: la lista da cui la chat apre l'ultimo. */
  readonly threads: ReadonlyArray<ReturnType<typeof thread>>;
  /** Lo stato delle regole: una lettura che non finisce lascia lo scheletro. */
  readonly rules: 'ready' | 'reading';
  /** La risposta alla domanda che la `play` fa. */
  readonly answer?: () => Response;
}

/**
 * I gestori di una storia. L'array `msw.handlers` di una storia SOSTITUISCE quello globale di `.storybook/preview.tsx`
 * (Storybook unisce gli oggetti, non gli array): ogni richiesta della pagina ha qui il suo gestore, e quella che non ne
 * ha riceve 404, così nessuna arriva a un'API vera.
 */
function handlersFor({ threads, rules, answer }: Scenario) {
  return [
    // Il gioco, nella libreria: la rotta lo legge dalla libreria, dal catalogo e dai giochi privati, più i librogame.
    http.get(`*/api/v1/library/games/${GAME_ID}`, () => HttpResponse.json(LIBRARY_GAME)),
    http.get(`*/api/v1/shared-games/${GAME_ID}`, () => HttpResponse.json(SHARED_GAME)),
    http.get(`*/api/v1/private-games/${GAME_ID}`, () =>
      HttpResponse.json({ error: 'not a private game' }, { status: 404 })
    ),
    http.get('*/api/v1/gamebooks', () => HttpResponse.json([])),

    // Le regole: lo stato (una lettura che non finisce, o un indice pronto) e i PDF che i riferimenti nominano.
    http.get(`*/api/v1/knowledge-base/${GAME_ID}/status`, async () => {
      if (rules === 'reading') await delay('infinite');
      return HttpResponse.json(RULES_READY);
    }),
    http.get(`*/api/v1/games/${GAME_ID}/pdfs`, () =>
      HttpResponse.json({
        pdfs: [pdf(RULEBOOK_ID, 'Regolamento (IT)', 24), pdf(APPENDIX_ID, 'Appendice carte', 8)],
      })
    ),

    // Le conversazioni del gioco: la lista, e un thread per id.
    http.get('*/api/v1/chat-threads', ({ request }) =>
      new URL(request.url).searchParams.get('gameId') === GAME_ID
        ? HttpResponse.json({ threads, count: threads.length })
        : HttpResponse.json({ threads: [], count: 0 })
    ),
    http.get('*/api/v1/chat-threads/:threadId', ({ params }) => {
      const found = threads.find(candidate => candidate.id === params.threadId);
      return found
        ? HttpResponse.json(found)
        : HttpResponse.json({ error: 'not found' }, { status: 404 });
    }),

    // La risposta alla domanda della `play`; senza, una domanda non ha risposta.
    ...(answer ? [http.post('*/api/v1/agents/qa/stream', () => answer())] : []),

    http.all('*/api/v1/*', () => HttpResponse.json({}, { status: 404 })),
  ];
}

// ─── Meta ────────────────────────────────────────────────────────────────────

/** Un `QueryClient` per storia, e non quello condiviso di Storybook. */
function OwnQueryClient({ children }: { readonly children: ReactNode }): JSX.Element {
  const [client] = useState(
    () => new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } })
  );
  return <QueryClientProvider client={client}>{children}</QueryClientProvider>;
}

const meta = {
  title: 'Authenticated / page-game-chat',
  component: LibraryGameChatPage,
  decorators: [
    Story => (
      <OwnQueryClient>
        {/* #5406: la pagina riempie il posto che la shell le lascia (`fillsViewport`), e non si dà più un'altezza da
            sé. Qui la shell non c'è: questo contenitore ne fa le veci, alto quanto la finestra e a colonna flex, così la
            conversazione scorre dentro la chat come nell'app. */}
        <div className="flex h-dvh min-h-0 flex-col">
          <Story />
        </div>
      </OwnQueryClient>
    ),
  ],
  parameters: {
    layout: 'fullscreen',
    // L'euristica del gate non legge gli stati da gestori e `play`, quindi si dichiarano: default = Default,
    // empty = NewConversation, loading = RulesLoading, error = NoResults, sse = AnswerStreaming.
    canonicalStates: ['default', 'empty', 'loading', 'error', 'sse'],
    chromatic: { viewports: [390, 1280] },
    nextjs: {
      appDirectory: true,
      navigation: {
        pathname: `/library/${GAME_ID}/agent`,
        segments: [['gameId', GAME_ID]],
        query: {},
      },
    },
    msw: { handlers: handlersFor({ threads: [TWO_EXCHANGES], rules: 'ready' }) },
  },
} satisfies Meta<typeof LibraryGameChatPage>;

export default meta;
type Story = StoryObj<typeof meta>;

// ─── Le storie ───────────────────────────────────────────────────────────────

/** state-01-default: la conversazione riaperta, con i riferimenti sotto ogni risposta. */
export const Default: Story = {
  play: async ({ canvasElement }) => {
    const chat = within(canvasElement);
    await expect(await chat.findByText(CARGO_ANSWER.content)).toBeInTheDocument();
    // Ogni risposta dice dove guardare, col nome del PDF che il server ha detto.
    await expect(
      await chat.findByRole('button', { name: 'Regolamento (IT) · p. 9' })
    ).toBeInTheDocument();
    await expect(chat.getByRole('button', { name: 'Appendice carte · p. 3' })).toBeInTheDocument();
  },
};

/** state-02-new-conversation: nessuna conversazione, le domande d'avvio col nome del gioco. */
export const NewConversation: Story = {
  parameters: { msw: { handlers: handlersFor({ threads: [], rules: 'ready' }) } },
  play: async ({ canvasElement }) => {
    const chat = within(canvasElement);
    await expect(await chat.findByText(`Cosa vuoi sapere su ${GAME_TITLE}?`)).toBeInTheDocument();
    await expect(
      chat.getByRole('button', { name: new RegExp(`Come si vince a ${GAME_TITLE}\\?`) })
    ).toBeInTheDocument();
  },
};

/** Lo stato delle regole in lettura: finché non arriva, la pagina è lo scheletro. */
export const RulesLoading: Story = {
  parameters: { msw: { handlers: handlersFor({ threads: [TWO_EXCHANGES], rules: 'reading' }) } },
};

/**
 * Una domanda fatta, e il manuale non risponde: la frase fissa col nome del gioco, tratteggiata, senza messaggio
 * salvato né follow-up; «Prova a chiedere» propone due domande d'avvio.
 */
export const NoResults: Story = {
  parameters: {
    msw: {
      handlers: handlersFor({ threads: [ONE_EXCHANGE], rules: 'ready', answer: noResultsStream }),
    },
  },
  play: async ({ canvasElement }) => {
    const chat = within(canvasElement);
    await askTheChat(chat, 'Quanti punti vale il pappagallo?');
    await expect(
      await chat.findByText(`Non l'ho trovato nel manuale di ${GAME_TITLE}.`)
    ).toBeInTheDocument();
    await expect(chat.getByRole('group', { name: 'Prova a chiedere' })).toBeInTheDocument();
  },
};

/**
 * Una domanda fatta, e la risposta scrive: lo stream manda due pezzi e resta aperto. Il campo aspetta, l'invio è
 * «Ferma la risposta», e i riferimenti e la valutazione non ci sono ancora.
 */
export const AnswerStreaming: Story = {
  parameters: {
    msw: {
      handlers: handlersFor({ threads: [ONE_EXCHANGE], rules: 'ready', answer: streamingStream }),
    },
  },
  play: async ({ canvasElement }) => {
    const chat = within(canvasElement);
    await askTheChat(chat, 'Si possono scambiare merci con la banca?');
    await expect(
      await chat.findByText(STREAMED_TOKENS[0].trim(), { exact: false })
    ).toBeInTheDocument();
    await expect(chat.getByRole('button', { name: 'Ferma la risposta' })).toBeInTheDocument();
  },
};

/** Scrive `question` nel campo della chat e la invia, quando il campo si è abilitato. */
async function askTheChat(chat: ReturnType<typeof within>, question: string): Promise<void> {
  const field = await chat.findByRole('textbox', { name: 'La tua domanda' });
  await waitFor(() => expect(field).toBeEnabled());
  await userEvent.type(field, question);
  await userEvent.click(chat.getByRole('button', { name: 'Invia la domanda' }));
}
