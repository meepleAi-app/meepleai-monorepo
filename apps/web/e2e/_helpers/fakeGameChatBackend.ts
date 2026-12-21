/**
 * Il finto backend della chat del gioco (#5367, tappa 3 di #5297, compito D15). Lo usano il percorso sul telefono
 * (`flows/library-to-rules-question.spec.ts`) e la chat di `journeys/pre-game.spec.ts`.
 *
 * Tiene in memoria l'utente, due giochi nella sua libreria (uno del catalogo, Porto Ventoso, e uno privato, La tana dei
 * draghi: quello di cui parla il test è `privateGame`, e l'altro c'è perché la home, «I miei giochi», ne abbia due),
 * il manuale del gioco e le sue conversazioni. Risponde a ogni richiesta a `/api/v1/`, qualunque sia l'host, e le
 * registra col loro corpo (`requests`). Una richiesta che nessuna rotta serve riceve 404, così nessuna arriva a
 * un'API vera, e resta da parte: `assertEveryRequestServed` la fa fallire, dallo smontaggio del fixture dello spec.
 *
 * La partita in corso (#5464): il finto ne tiene al più una, del gioco del test, e la barra «Partita in corso» la legge da
 * `GET /live-sessions/in-progress` (204 senza). `startGame()` la avvia e `endGame()` la chiude; con la partita avviata il
 * finto serve anche la pagina live che «Riprendi» apre (`/sessions/{id}/live`).
 *
 * Come il server (D1, D2, D5):
 * - il primo invio crea il thread (`POST /chat-threads`), e lo stream gli chiede con quel `chatId`;
 * - lo stream salva domanda e risposta, coi riferimenti, prima del Complete, e il Complete porta `answerMessageId` e
 *   `references`; la chat rilegge il thread a stream chiuso, e trova lo scambio salvato;
 * - le citazioni dello stream dicono dove, mai il testo del manuale;
 * - uno stream che rifiuta (quota, NO_RESULTS, interruzione, «Continua» rifiutato) non salva niente.
 *
 * Gli scenari dello stream (`stream`):
 * - `answer` (il default): ogni domanda ha la sua risposta, salvata con un riferimento, e due domande di seguito;
 * - `quota`: ogni domanda si ferma sulla quota (`TIER_LIMIT_EXCEEDED`), che riparte a `quotaResetsAt`;
 * - `no-results`: la prima domanda non trova niente nel manuale (`NO_RESULTS`); le altre hanno la risposta;
 * - `interrupted`: la prima risposta si interrompe dopo due token (`AI_STREAM_INTERRUPTED`); le altre arrivano intere;
 * - `continuation-invalid`: la prima risposta è salvata tagliata, col gettone di «Continua»
 *   (`CONTINUATION_AVAILABLE`); «Continua» è rifiutato (`CONTINUATION_INVALID`).
 *
 * Le trappole di uno spec con un finto backend (#5000, `flows/library-to-live-game.spec.ts`):
 * - le rotte non guardano l'host: i client dei librigame chiedono a `http://localhost:8080`, che su una macchina di
 *   sviluppo è l'API vera di Docker;
 * - le rotte sono del contesto (`context.route`): valgono anche per le pagine aperte dopo, e una `page.route` dello spec
 *   passa prima di loro;
 * - il service worker della PWA scavalca le rotte: chi usa il finto blocca il service worker
 *   (`test.use({ serviceWorkers: 'block' })`), e `assertEveryRequestServed` fallisce se ne trova uno attivo;
 * - gli id sono UUID v4 validi (`…-4111-8111-…`): Zod scarta gli altri in silenzio;
 * - il cookie di sessione vale solo con `PLAYWRIGHT_AUTH_BYPASS=true`, che il `webServer` di `playwright.config.ts`
 *   imposta; un `next dev` avviato a mano lo vuole esplicito.
 */

import { expect, type Page, type Route, type TestInfo } from '@playwright/test';

import { seedAuthSession } from './seedAuthSession';
import { seedCookieConsent } from './seedCookieConsent';

export interface RecordedRequest {
  readonly method: string;
  readonly path: string;
  readonly body: unknown;
}

export type FakeStreamScenario =
  'answer' | 'quota' | 'no-results' | 'interrupted' | 'continuation-invalid';

export interface FakeGameChatOptions {
  /** Le regole del gioco: pronte (il default), in preparazione, o da caricare (nessun PDF). */
  readonly rules?: 'ready' | 'processing' | 'missing';
  /** Il gioco è privato dell'utente, non del catalogo. */
  readonly privateGame?: boolean;
  /** Come risponde lo stream (vedi sopra); il default è `answer`. */
  readonly stream?: FakeStreamScenario;
  /** `forbidden`: il download del manuale (`GET /pdfs/{id}/download`) risponde 403. */
  readonly manualPage?: 'ok' | 'forbidden';
  /**
   * #5406, #5464: una partita di questo gioco già avviata (`GET /live-sessions/in-progress` risponde 200), che monta la
   * barra della partita in corso sotto le barre in alto: `paused`, in pausa dal 19 dicembre; `playing`, in corso da 45
   * minuti (come `startGame()`). La barra non c'è sulla pagina del gioco della partita, ma c'è sulla chat
   * (`/library/{id}/agent`). Il default è `none`, 204.
   */
  readonly currentSession?: 'none' | 'paused' | 'playing';
  /** #5406: `false` mostra il banner della verifica dell'email sopra la pagina. Il default è `true`. */
  readonly emailVerified?: boolean;
}

const USER_ID = 'd15a0000-0000-4111-8111-000000000001';
const LIBRARY_ENTRY_ID = 'd15a0000-0000-4111-8111-000000000002';

/** L'id della partita che il finto tiene (#5464): quello di `/sessions/{id}/live`, e che «Riprendi» apre. */
export const FAKE_LIVE_SESSION_ID = 'd15a0000-0000-4111-8111-0000000000f1';

/** Il gioco del catalogo, nella libreria dell'utente, col suo regolamento. La risposta rimanda a p. 2. */
export const FAKE_CATALOG_GAME = {
  id: 'd15a0000-0000-4111-8111-000000000010',
  title: 'Porto Ventoso',
  rulebook: { id: 'd15a0000-0000-4111-8111-000000000011', fileName: 'Regolamento (IT)', page: 2 },
} as const;

/** Il gioco privato dell'utente, col PDF che ha caricato. Il suo indice non sa le pagine: la risposta non ne dice. */
export const FAKE_PRIVATE_GAME = {
  id: 'd15a0000-0000-4111-8111-000000000020',
  title: 'La tana dei draghi',
  rulebook: {
    id: 'd15a0000-0000-4111-8111-000000000021',
    fileName: 'regole-draghi.pdf',
    page: null,
  },
} as const;

/** La risposta del finto, un token alla volta. */
export const FAKE_ANSWER_TOKENS = [
  'Ogni giocatore pesca due carte, ',
  'poi ne gioca una scoperta ',
  'e passa la mano a sinistra.',
] as const;

export const FAKE_ANSWER = FAKE_ANSWER_TOKENS.join('');

/** La risposta tagliata: quella interrotta, e quella salvata col gettone di «Continua». */
export const FAKE_CUT_ANSWER = FAKE_ANSWER_TOKENS.slice(0, 2).join('');

/** Le domande che seguono ogni risposta (evento FollowUp). */
export const FAKE_FOLLOW_UPS = [
  'Quante carte si pescano al primo turno?',
  'Cosa succede se il mazzo finisce?',
] as const;

/** Quante pagine ha il manuale che il finto scarica. */
const MANUAL_PAGE_COUNT = 3;

/** L'id del thread che il finto crea per `index`-esimo (da 0), a ogni `POST /chat-threads`. */
export function fakeThreadId(index: number): string {
  return `d15a0000-0000-4111-8111-1${String(index + 1).padStart(11, '0')}`;
}

/** L'id del messaggio che il finto salva per `index`-esimo (da 0), domande e risposte insieme. */
function fakeMessageId(index: number): string {
  return `d15a0000-0000-4111-8111-2${String(index + 1).padStart(11, '0')}`;
}

/**
 * Il gettone di «Continua» che lo scenario `continuation-invalid` dà con la prima risposta. Lo spec asserisce che la
 * chat rimanda proprio questo, non un gettone qualunque.
 */
export const CONTINUATION_TOKEN = 'd15-continuation-token';

/** Quiete così lunga: la pagina ha smesso di chiedere (`networkidle` di Playwright aspetta 500 ms). */
const QUIET_MS = 1_000;
const SETTLE_MAX_MS = 15_000;

/** `QA_EVENT_TYPES` di `chatClient.ts`: lo `StreamingEventType` del server. */
const EVENT = {
  STATE_UPDATE: 0,
  CITATIONS: 1,
  COMPLETE: 4,
  ERROR: 5,
  TOKEN: 7,
  FOLLOW_UP: 8,
  INLINE_CITATION: 28,
  CONTINUATION_AVAILABLE: 29,
} as const;

interface FakeMessage {
  readonly id: string;
  readonly role: 'user' | 'assistant';
  readonly content: string;
  readonly timestamp: string;
  readonly references?: ReadonlyArray<{ readonly pdfId: string; readonly page: number | null }>;
}

interface FakeThread {
  readonly id: string;
  readonly createdAt: string;
  agentType: string;
  readonly messages: FakeMessage[];
}

interface QaStreamBody {
  readonly gameId?: string;
  readonly query?: string;
  readonly chatId?: string;
  readonly continuationToken?: string;
}

/** La partita in corso del finto (#5464): una sola, del gioco del test. */
interface FakeLiveSession {
  readonly status: 'InProgress' | 'Paused';
  readonly startedAt: string;
  readonly pausedAt: string | null;
}

/** I giocatori seduti alla partita del finto: la barra dice «3 giocatori». */
const LIVE_PLAYER_NAMES = ['Giulia', 'Marco', 'Luca'] as const;

/** Una risposta del finto. */
interface Reply {
  /** Non si risponde: la richiesta resta aperta, come lo stream della partita. */
  readonly hold?: true;
  readonly status: number;
  /** Il corpo in JSON; senza, `body`. */
  readonly json?: unknown;
  readonly body?: string | Buffer;
  readonly contentType?: string;
}

const json = (status: number, payload: unknown): Reply => ({ status, json: payload });
const NOT_FOUND: Reply = json(404, { error: 'not found' });
const NO_CONTENT: Reply = { status: 204 };
/** Lo stream della partita: nessun evento, e resta aperto (vedi `FakeGameChatBackend.live`). */
const HELD_OPEN: Reply = { hold: true, status: 200 };

export class FakeGameChatBackend {
  private readonly recorded: RecordedRequest[] = [];
  private readonly unserved: string[] = [];
  private readonly threads: FakeThread[] = [];
  private messageCount = 0;
  /** Quante domande ha ricevuto lo stream: gli scenari che rifiutano toccano solo la prima. */
  private questionCount = 0;
  private lastRequestAt = Date.now();

  private readonly rules: NonNullable<FakeGameChatOptions['rules']>;
  private readonly privateGame: boolean;
  private readonly stream: FakeStreamScenario;
  private readonly manualPage: NonNullable<FakeGameChatOptions['manualPage']>;
  private readonly emailVerified: boolean;
  /** La partita in corso (#5464): `null` finché nessuna è avviata, e dopo `endGame()`. */
  private session: FakeLiveSession | null;

  /** Quando riparte la quota dello scenario `quota`: fra due ore, al minuto. */
  readonly quotaResetsAt: Date;

  constructor(
    private readonly page: Page,
    options: FakeGameChatOptions = {}
  ) {
    this.rules = options.rules ?? 'ready';
    this.privateGame = options.privateGame ?? false;
    this.stream = options.stream ?? 'answer';
    this.manualPage = options.manualPage ?? 'ok';
    this.emailVerified = options.emailVerified ?? true;
    this.session = startedSession(options.currentSession ?? 'none');
    const inTwoHours = Date.now() + 2 * 60 * 60 * 1000;
    this.quotaResetsAt = new Date(inTwoHours - (inTwoHours % 60_000));
  }

  /** Il gioco del finto, del catalogo o privato. */
  private get game(): typeof FAKE_CATALOG_GAME | typeof FAKE_PRIVATE_GAME {
    return this.privateGame ? FAKE_PRIVATE_GAME : FAKE_CATALOG_GAME;
  }

  async install(): Promise<void> {
    // Il banner dei cookie copre il fondo della pagina, dove sta il campo della domanda.
    await seedCookieConsent(this.page);
    await seedAuthSession(this.page);
    // La pagina live della partita apre il suo hub SignalR sull'host dell'API (`getHubBase()`, un indirizzo assoluto, non
    // sotto /api/v1): rifiutato qui, così il browser non arriva mai a un'API vera, e la pagina va avanti senza.
    await this.page.context().route('**/hubs/**', route => route.abort('failed'));
    await this.page.context().route('**/api/v1/**', route => this.handle(route));
  }

  /**
   * #5464: avvia la partita del gioco del test, in corso da 45 minuti, con tre giocatori. Da qui `GET
   * /live-sessions/in-progress` la dà (la barra «Partita in corso»), e il finto serve la pagina live che «Riprendi» apre.
   * Va prima che la pagina chieda: una pagina già aperta se ne accorge alla prossima lettura.
   */
  startGame(): void {
    this.session = startedSession('playing');
  }

  /** #5464: chiude la partita. `GET /live-sessions/in-progress` risponde 204, e la pagina live non c'è più. */
  endGame(): void {
    this.session = null;
  }

  /** Le richieste arrivate con quel metodo e un percorso (senza la query) che `path` riconosce, in ordine. */
  requests(method: string, path: RegExp): RecordedRequest[] {
    return this.recorded.filter(r => r.method === method && path.test(r.path));
  }

  /**
   * Aspetta che nessuna richiesta arrivi al finto per `QUIET_MS`, al più `SETTLE_MAX_MS`. `false` se la pagina non ha
   * mai smesso di chiedere. Va prima di `assertEveryRequestServed`: la pagina continua a chiedere dopo l'ultima
   * asserzione del test (le liste si rileggono dopo una risposta), e una lettura troppo presto mancherebbe una
   * richiesta che arriva dopo, solo in qualche esecuzione.
   */
  async settled(): Promise<boolean> {
    const start = Date.now();
    while (Date.now() - start < SETTLE_MAX_MS) {
      if (Date.now() - this.lastRequestAt >= QUIET_MS) return true;
      await new Promise(resolve => setTimeout(resolve, 100));
    }
    return false;
  }

  /**
   * Ogni richiesta a `/api/v1/` ha avuto una rotta del finto. Prima, che nessun service worker sia attivo: le richieste
   * di un service worker non passano dalle rotte del contesto, quindi con uno attivo la lista vuota non proverebbe niente.
   * Lo spec lo blocca con `test.use({ serviceWorkers: 'block' })`, e senza quella riga fallisce qui.
   */
  assertEveryRequestServed(): void {
    expect(
      this.page.context().serviceWorkers(),
      "no service worker dodges the fake backend: the spec sets serviceWorkers: 'block'"
    ).toEqual([]);
    expect(this.unserved, 'every request to /api/v1/ has a route in the fake backend').toEqual([]);
  }

  private async handle(route: Route): Promise<void> {
    const request = route.request();
    const url = new URL(request.url());
    const method = request.method();
    let body: unknown = null;
    try {
      body = request.postDataJSON();
    } catch {
      body = request.postData();
    }
    this.recorded.push({ method, path: url.pathname, body });
    this.lastRequestAt = Date.now();

    const reply =
      this.shell(method, url) ??
      this.gameRoutes(method, url) ??
      this.live(method, url) ??
      this.chat(method, url, body);
    if (reply === undefined) {
      this.unserved.push(`${method} ${url.pathname}${url.search}`);
      return route.fulfill({ status: 404, contentType: 'application/json', body: '{}' });
    }
    // Non si risponde: la richiesta resta aperta, e finisce con la pagina.
    if (reply.hold) return;
    if (reply.json !== undefined) {
      return route.fulfill({
        status: reply.status,
        contentType: 'application/json',
        body: JSON.stringify(reply.json),
      });
    }
    return route.fulfill({
      status: reply.status,
      contentType: reply.contentType,
      body: reply.body,
    });
  }

  /**
   * L'utente e il guscio dell'app intorno alle pagine: non sotto prova, risposti vuoti e validi per il loro schema.
   * Nominati uno per uno, così una richiesta che nessuno aspettava fa ancora fallire il test.
   */
  private shell(method: string, url: URL): Reply | undefined {
    const at = (m: string, path: string) => method === m && url.pathname === path;

    if (at('GET', '/api/v1/auth/me')) {
      return json(200, {
        user: {
          id: USER_ID,
          email: 'giulia@meepleai.dev',
          displayName: 'Giulia',
          role: 'User',
          onboardingCompleted: true,
          onboardingSkipped: false,
          emailVerified: this.emailVerified,
        },
        expiresAt: '2099-01-01T00:00:00Z',
      });
    }
    if (at('GET', '/api/v1/auth/session/status')) {
      return json(200, {
        expiresAt: '2099-01-01T00:00:00Z',
        lastSeenAt: null,
        remainingMinutes: 60,
      });
    }
    // #5464: la barra della partita in corso, in cima a ogni pagina della shell. La partita del finto, avviata e non
    // chiusa, o nessuna (204). `InProgressLiveSessionDto`: il gioco è quello del test, con la sua tinta.
    if (at('GET', '/api/v1/live-sessions/in-progress')) {
      if (this.session === null) return NO_CONTENT;
      return json(200, {
        id: FAKE_LIVE_SESSION_ID,
        status: this.session.status,
        startedAt: this.session.startedAt,
        pausedAt: this.session.pausedAt,
        playerCount: LIVE_PLAYER_NAMES.length,
        game: {
          id: this.game.id,
          isPrivate: this.privateGame,
          title: this.game.title,
          tint: this.tintOf(this.game.id),
          coverUrl: null,
        },
      });
    }
    if (at('GET', '/api/v1/status-banner') || at('GET', '/api/v1/sessions/current')) {
      return NO_CONTENT;
    }
    if (at('GET', '/api/v1/sessions/active')) {
      return json(200, {
        sessions: [],
        total: 0,
        page: 1,
        pageSize: Number(url.searchParams.get('limit') ?? 1),
      });
    }
    // Nessun librogame: le rotte rispondono [] a chi non ne ha. Le chiedono i client dei librigame, a
    // `http://localhost:8080`.
    if (at('GET', '/api/v1/gamebooks') || at('GET', '/api/v1/gamebook/books')) {
      return json(200, []);
    }
    // #5464: la home, «I miei giochi»: la sola richiesta che `/library` fa. Un elemento per gioco dell'utente.
    if (at('GET', '/api/v1/library/home')) {
      return json(200, { games: this.homeGames() });
    }
    return undefined;
  }

  /** La pagina del gioco e ciò che la chat ne legge: il dettaglio, le regole, i PDF, il riepilogo delle partite. */
  private gameRoutes(method: string, url: URL): Reply | undefined {
    if (method !== 'GET') return undefined;
    const { id } = this.game;
    const path = url.pathname;

    if (this.privateGame) {
      if (path === `/api/v1/private-games/${id}`) return json(200, privateGame());
      // `/library/[id]` chiede l'id alle tre fonti: né la libreria né il catalogo conoscono un gioco privato.
      if (path === `/api/v1/library/games/${id}` || path === `/api/v1/shared-games/${id}`) {
        return NOT_FOUND;
      }
    } else {
      if (path === `/api/v1/library/games/${id}`) return json(200, libraryGameDetail());
      if (path === `/api/v1/shared-games/${id}`) return json(200, sharedGame());
      // Un gioco del catalogo, non privato: la pagina li chiede entrambi.
      if (path === `/api/v1/private-games/${id}`) return NOT_FOUND;
      // Nessuna regola della casa: il server risponde 404 (`HandleGetGameMemory`).
      if (path === `/api/v1/agent-memory/games/${id}/memory`) return NOT_FOUND;
    }

    if (path === `/api/v1/knowledge-base/${id}/status`) return json(200, this.rulesStatus());
    if (path === `/api/v1/games/${id}/pdfs`) {
      // `{ pdfs }`, come lo legge `documentsClient.getDocumentsByGame`.
      return json(200, { pdfs: this.rules === 'missing' ? [] : [this.rulebook()] });
    }
    if (path === '/api/v1/live-sessions/game-summary' && this.isSummaryOfThisGame(url)) {
      return json(200, { active: null, lastCompleted: null });
    }
    return undefined;
  }

  /**
   * La pagina live della partita avviata (`/sessions/{id}/live`), che «Riprendi» apre: la partita, il diario, l'assistente
   * e lo stream degli eventi. Senza partita (mai avviata, o chiusa) nessuna di queste rotte c'è, come sul server.
   */
  private live(method: string, url: URL): Reply | undefined {
    if (method !== 'GET' || this.session === null) return undefined;
    const base = `/api/v1/live-sessions/${FAKE_LIVE_SESSION_ID}`;
    switch (url.pathname) {
      case base:
        return json(200, this.liveSessionDto(this.session));
      case `${base}/diary`:
        return json(200, []);
      case `${base}/assistant`:
        // `SessionAssistantPanelDto` di una partita appena avviata: ancora niente di detto. `rulesLoaded` è null per un
        // gioco privato.
        return json(200, {
          availability: { enabled: true, code: null },
          messages: [],
          proposals: [],
          rulesLoaded: this.privateGame ? null : true,
        });
      case `${base}/stream`:
        // Nessun evento, e lo stream resta aperto: un corpo risposto lo chiude, e `useSessionStream` lo riapre un secondo
        // dopo, qualunque sia `retry:`, finché la pagina vive.
        return HELD_OPEN;
      default:
        return undefined;
    }
  }

  /** Le conversazioni, lo stream e la pagina del manuale. */
  private chat(method: string, url: URL, body: unknown): Reply | undefined {
    const at = (m: string, path: string) => method === m && url.pathname === path;
    const threadPath = /^\/api\/v1\/chat-threads\/([0-9a-f-]{36})(\/agent)?$/.exec(url.pathname);

    if (at('GET', '/api/v1/chat-threads/conversations')) {
      // `ConversationList`, come lo legge `useMyConversations`: i thread con messaggi, dal più recente.
      const items = this.threads
        .filter(thread => thread.messages.length > 0)
        .sort((a, b) => lastActivity(b).localeCompare(lastActivity(a)))
        .map(thread => this.conversation(thread));
      return json(200, { items, totalCount: items.length, page: 1, pageSize: 50 });
    }
    if (at('GET', '/api/v1/chat-threads') && url.searchParams.get('gameId') === this.game.id) {
      // `{ threads, count }`, come lo legge `chatClient.getThreadsByGame`: tutti, anche i vuoti, dal più recente.
      const threads = [...this.threads]
        .sort((a, b) => lastActivity(b).localeCompare(lastActivity(a)))
        .map(thread => this.threadDto(thread));
      return json(200, { threads, count: threads.length });
    }
    if (at('POST', '/api/v1/chat-threads')) {
      const { agentType } = (body ?? {}) as { agentType?: string | null };
      const thread: FakeThread = {
        id: fakeThreadId(this.threads.length),
        createdAt: new Date().toISOString(),
        agentType: agentType ?? 'auto',
        messages: [],
      };
      this.threads.push(thread);
      return json(201, this.threadDto(thread));
    }
    if (threadPath) {
      const thread = this.threads.find(candidate => candidate.id === threadPath[1]);
      if (!threadPath[2] && method === 'GET') {
        return thread ? json(200, this.threadDto(thread)) : NOT_FOUND;
      }
      if (threadPath[2] && method === 'PATCH') {
        if (!thread) return NOT_FOUND;
        thread.agentType = (body as { agentType: string }).agentType;
        return json(200, this.threadDto(thread));
      }
      return undefined;
    }
    if (at('POST', '/api/v1/agents/qa/stream')) {
      return this.answer((body ?? {}) as QaStreamBody);
    }
    if (at('GET', `/api/v1/pdfs/${this.game.rulebook.id}/download`)) {
      return this.manualPage === 'forbidden'
        ? json(403, { error: 'forbidden' })
        : { status: 200, contentType: 'application/pdf', body: minimalPdf(MANUAL_PAGE_COUNT) };
    }
    return undefined;
  }

  /** Lo stream della risposta, secondo lo scenario: tutto in un corpo, che chiudendosi chiude lo stream. */
  private answer(request: QaStreamBody): Reply {
    const thread = this.threads.find(candidate => candidate.id === request.chatId) ?? null;
    if (request.continuationToken) {
      // Solo lo scenario `continuation-invalid` dà un gettone, e il server lo rifiuta senza chiamare il modello.
      return sse([error('CONTINUATION_INVALID', 'The continuation token is not valid.')]);
    }

    const first = this.questionCount === 0;
    this.questionCount += 1;
    const scenario = this.stream === 'quota' || first ? this.stream : 'answer';
    const { rulebook } = this.game;
    const searching = {
      type: EVENT.STATE_UPDATE,
      data: { message: 'Cerco nel manuale', chatThreadId: thread?.id ?? null },
    };
    // Dove, mai il testo del manuale (D5).
    const citations = {
      type: EVENT.CITATIONS,
      data: { citations: [{ source: rulebook.id, page: rulebook.page, line: 12, score: 0.91 }] },
    };

    switch (scenario) {
      case 'quota':
        return sse([
          {
            type: EVENT.ERROR,
            data: {
              errorMessage: 'Daily limit reached for AgentQuery.',
              errorCode: 'TIER_LIMIT_EXCEEDED',
              limitType: 'AgentQuery',
              current: 20,
              max: 20,
              upgradeUrl: '/pricing',
              resetsAt: this.quotaResetsAt.toISOString(),
            },
          },
        ]);
      case 'no-results':
        return sse([searching, error('NO_RESULTS', 'No relevant passage was found.')]);
      case 'interrupted':
        return sse([
          searching,
          citations,
          ...tokens(FAKE_ANSWER_TOKENS.slice(0, 2)),
          error('AI_STREAM_INTERRUPTED', 'The answer stream was interrupted.'),
        ]);
      case 'continuation-invalid':
      case 'answer': {
        const cut = scenario === 'continuation-invalid';
        const text = cut ? FAKE_CUT_ANSWER : FAKE_ANSWER;
        const references = [{ pdfId: rulebook.id, page: rulebook.page }];
        // Il server salva domanda e risposta prima del Complete (D1), nel thread della richiesta.
        const answerMessageId = thread
          ? this.record(thread, request.query ?? '', text, references)
          : null;
        return sse([
          searching,
          citations,
          ...tokens(cut ? FAKE_ANSWER_TOKENS.slice(0, 2) : FAKE_ANSWER_TOKENS),
          {
            type: EVENT.COMPLETE,
            data: {
              estimatedReadingTimeMinutes: 1,
              promptTokens: 812,
              completionTokens: 24,
              totalTokens: 836,
              confidence: 0.91,
              chatThreadId: thread?.id ?? null,
              groundingStatus: 'Grounded',
              ...(answerMessageId ? { answerMessageId } : {}),
              references,
            },
          },
          {
            type: EVENT.INLINE_CITATION,
            data: {
              citations: [
                {
                  startOffset: 0,
                  endOffset: text.length,
                  snippetIndex: 0,
                  pageNumber: rulebook.page,
                  pdfDocumentId: rulebook.id,
                  confidence: 0.88,
                },
              ],
            },
          },
          ...(cut
            ? [
                {
                  type: EVENT.CONTINUATION_AVAILABLE,
                  data: { continuationToken: CONTINUATION_TOKEN, reason: 'length' },
                },
              ]
            : []),
          { type: EVENT.FOLLOW_UP, data: { questions: [...FAKE_FOLLOW_UPS] } },
        ]);
      }
    }
  }

  /** Salva domanda e risposta nel thread, come il registro del server; l'id della risposta. */
  private record(
    thread: FakeThread,
    question: string,
    answer: string,
    references: FakeMessage['references']
  ): string {
    const askedAt = new Date().toISOString();
    const questionId = fakeMessageId(this.messageCount++);
    const answerId = fakeMessageId(this.messageCount++);
    thread.messages.push(
      { id: questionId, role: 'user', content: question, timestamp: askedAt },
      {
        id: answerId,
        role: 'assistant',
        content: answer,
        timestamp: new Date().toISOString(),
        references,
      }
    );
    return answerId;
  }

  /**
   * `ChatThreadDto` (`ChatThreadDto.cs`): per un gioco privato `gameId` e `privateGameId` coincidono. Come il server,
   * `lastMessageAt` non è mai null (per un thread vuoto è la creazione), `status` è `ThreadStatus.Value` (`active`), e
   * una domanda ha `references` vuoto.
   */
  private threadDto(thread: FakeThread) {
    return {
      id: thread.id,
      userId: USER_ID,
      gameId: this.game.id,
      privateGameId: this.privateGame ? this.game.id : null,
      agentId: null,
      title: null,
      status: 'active',
      createdAt: thread.createdAt,
      lastMessageAt: lastActivity(thread),
      messageCount: thread.messages.length,
      messages: thread.messages.map(message => ({
        id: message.id,
        role: message.role,
        content: message.content,
        timestamp: message.timestamp,
        isDeleted: false,
        references: message.references ?? [],
      })),
      agentType: thread.agentType,
    };
  }

  /** Una riga di «Le tue conversazioni» (`ConversationSummary`, A9). */
  private conversation(thread: FakeThread) {
    return {
      id: thread.id,
      title: null,
      firstQuestion: thread.messages.find(message => message.role === 'user')?.content ?? null,
      lastMessageAt: lastActivity(thread),
      game: {
        id: this.game.id,
        isPrivate: this.privateGame,
        title: this.game.title,
        tint: this.privateGame ? 'Terracotta' : 'Bosco',
        coverUrl: null,
      },
    };
  }

  /** Il riepilogo chiesto per questo gioco, col parametro del suo tipo (`liveSessionsClient.getGamePlaySummary`). */
  private isSummaryOfThisGame(url: URL): boolean {
    const param = this.privateGame ? 'privateGameId' : 'gameId';
    return url.searchParams.get(param) === this.game.id && url.searchParams.size === 1;
  }

  /** La tinta di un gioco del finto: quella che il server manda con la copertina, e senza copertina la sua tinta. */
  private tintOf(gameId: string): 'Bosco' | 'Terracotta' {
    return gameId === FAKE_PRIVATE_GAME.id ? 'Terracotta' : 'Bosco';
  }

  /**
   * `LibraryHomeGame` dei due giochi del finto (`GET /library/home`), quello del test per primo. Solo il gioco del test ha le
   * regole come dice `rules`: l'altro non le ha pronte, così «Regole pronte» ha qualcosa da lasciare fuori. La partita
   * avviata, se c'è, è del gioco del test.
   */
  private homeGames() {
    const other = this.privateGame ? FAKE_CATALOG_GAME : FAKE_PRIVATE_GAME;
    return [this.game, other].map(game => {
      const underTest = game.id === this.game.id;
      return {
        gameId: game.id,
        isPrivate: game.id === FAKE_PRIVATE_GAME.id,
        title: game.title,
        tint: this.tintOf(game.id),
        coverUrl: null,
        minPlayers: 2,
        maxPlayers: game.id === FAKE_PRIVATE_GAME.id ? 5 : 4,
        rulesReady: underTest && this.rules === 'ready',
        lastCompletedAt: null,
        inProgress: underTest && this.session !== null,
      };
    });
  }

  /** `LiveSessionDto` (`GET /live-sessions/{id}`) della partita del finto, con i suoi tre giocatori. */
  private liveSessionDto(session: FakeLiveSession) {
    const players = LIVE_PLAYER_NAMES.map((displayName, index) => ({
      id: `d15a0000-0000-4111-8111-3${String(index + 1).padStart(11, '0')}`,
      userId: index === 0 ? USER_ID : null,
      displayName,
      avatarUrl: null,
      color: ['Red', 'Blue', 'Green'][index],
      role: index === 0 ? 'Host' : 'Player',
      teamId: null,
      totalScore: 0,
      currentRank: index + 1,
      joinedAt: session.startedAt,
      isActive: true,
    }));
    return {
      id: FAKE_LIVE_SESSION_ID,
      sessionCode: 'ABC123',
      // Un gioco privato non è mai `gameId`, la colonna dei giochi del catalogo.
      gameId: this.privateGame ? null : this.game.id,
      gameName: this.game.title,
      gameSlug: 'gioco',
      createdByUserId: USER_ID,
      status: session.status,
      visibility: 'Private',
      groupId: null,
      createdAt: session.startedAt,
      startedAt: session.startedAt,
      pausedAt: session.pausedAt,
      completedAt: null,
      updatedAt: session.startedAt,
      lastSavedAt: null,
      currentTurnIndex: 0,
      currentTurnPlayerId: players[0].id,
      agentMode: 'None',
      notes: null,
      players,
      teams: [],
      roundScores: [],
      scoringConfig: { enabledDimensions: ['Punti'], dimensionUnits: { Punti: 'pts' } },
    };
  }

  /** `GET /knowledge-base/{id}/status`, letto come lo legge `kbReadiness` (#5280). */
  private rulesStatus() {
    switch (this.rules) {
      case 'ready':
        return {
          status: 'Completed',
          progress: 100,
          totalChunks: 12,
          processedChunks: 12,
          indexedDocumentCount: 1,
          readinessErrorCode: null,
        };
      case 'processing':
        return {
          status: 'Embedding',
          progress: 60,
          totalChunks: 12,
          processedChunks: 7,
          indexedDocumentCount: 0,
          readinessErrorCode: 'DOCUMENT_PROCESSING',
        };
      case 'missing':
        return {
          status: 'Pending',
          progress: 0,
          totalChunks: 0,
          processedChunks: 0,
          indexedDocumentCount: 0,
          readinessErrorCode: null,
        };
    }
  }

  /** `PdfDocumentDto` del manuale, nella forma che manda il server (`documentsClient.test.ts`, #4356). */
  private rulebook() {
    const { id, rulebook } = this.game;
    const ready = this.rules === 'ready';
    const now = new Date().toISOString();
    return {
      id: rulebook.id,
      gameId: id,
      fileName: rulebook.fileName,
      filePath: `pdfs/${id}/${rulebook.id}.pdf`,
      fileSizeBytes: 28963,
      uploadedAt: now,
      processedAt: ready ? now : null,
      pageCount: MANUAL_PAGE_COUNT,
      documentType: 'base',
      isPublic: false,
      processingState: ready ? 'Ready' : 'Embedding',
      progressPercentage: ready ? 100 : 60,
      retryCount: 0,
      maxRetries: 3,
      canRetry: false,
      errorCategory: null,
      processingError: null,
      documentCategory: 'Rulebook',
      baseDocumentId: null,
      isActiveForRag: true,
      hasAcceptedDisclaimer: true,
      versionLabel: null,
      viewerAnswers: ready ? 'Read' : 'NotYet',
    };
  }
}

/**
 * La partita del finto: `none` nessuna; `playing` in corso da 45 minuti; `paused` in pausa, avviata il 19 dicembre e
 * ferma da mezz'ora dopo (una data fissa: la barra dice «In pausa da…»).
 */
function startedSession(
  kind: NonNullable<FakeGameChatOptions['currentSession']>
): FakeLiveSession | null {
  switch (kind) {
    case 'none':
      return null;
    case 'paused':
      return {
        status: 'Paused',
        startedAt: '2026-12-19T20:00:00Z',
        pausedAt: '2026-12-19T20:30:00Z',
      };
    case 'playing':
      return {
        status: 'InProgress',
        startedAt: new Date(Date.now() - 45 * 60_000).toISOString(),
        pausedAt: null,
      };
  }
}

/** Da quando il thread è fermo: l'ultimo messaggio, o la creazione. */
function lastActivity(thread: FakeThread): string {
  return thread.messages.at(-1)?.timestamp ?? thread.createdAt;
}

function tokens(pieces: readonly string[]) {
  return pieces.map(token => ({ type: EVENT.TOKEN, data: { token } }));
}

/** L'evento Error del server (`StreamingError`): la chat ne legge il codice, mai il messaggio. */
function error(errorCode: string, errorMessage: string) {
  return { type: EVENT.ERROR, data: { errorMessage, errorCode } };
}

/** Gli eventi come li scrive l'endpoint: `data: {type, data, timestamp}`, in camelCase. Niente `[DONE]`. */
function sse(events: ReadonlyArray<{ readonly type: number; readonly data: unknown }>): Reply {
  const timestamp = new Date().toISOString();
  return {
    status: 200,
    contentType: 'text/event-stream',
    body: events.map(event => `data: ${JSON.stringify({ ...event, timestamp })}\n\n`).join(''),
  };
}

/** `GameDetailDto` (`GET /library/games/{id}`): Porto Ventoso è nella libreria, con l'accesso alle regole. */
function libraryGameDetail() {
  return {
    id: LIBRARY_ENTRY_ID,
    userId: USER_ID,
    gameId: FAKE_CATALOG_GAME.id,
    gameTitle: FAKE_CATALOG_GAME.title,
    gamePublisher: 'Edizioni del Faro',
    gameYearPublished: 2024,
    gameDescription: null,
    // Nessuna copertina: le immagini di BGG non arrivano mai al browser (#2123).
    gameIconUrl: null,
    gameImageUrl: null,
    minPlayers: 2,
    maxPlayers: 4,
    playTimeMinutes: 45,
    complexityRating: null,
    averageRating: null,
    addedAt: '2026-12-01T18:00:00Z',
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
}

function sharedGame() {
  return {
    id: FAKE_CATALOG_GAME.id,
    bggId: null,
    title: FAKE_CATALOG_GAME.title,
    yearPublished: 2024,
    description: '',
    minPlayers: 2,
    maxPlayers: 4,
    playingTimeMinutes: 45,
    minAge: 10,
    complexityRating: null,
    averageRating: null,
    rules: null,
    status: 'Published',
    createdBy: USER_ID,
    modifiedBy: null,
    createdAt: '2026-11-01T10:00:00Z',
    modifiedAt: null,
    faqs: [],
    erratas: [],
    designers: [],
    publishers: [],
    categories: [],
    mechanics: [],
    tint: 'Bosco',
  };
}

/** `PrivateGameDto`: aggiunto a mano, senza copertina, quindi nella tinta della casa. */
function privateGame() {
  return {
    id: FAKE_PRIVATE_GAME.id,
    ownerId: USER_ID,
    source: 'Manual',
    bggId: null,
    title: FAKE_PRIVATE_GAME.title,
    minPlayers: 2,
    maxPlayers: 5,
    yearPublished: null,
    description: null,
    playingTimeMinutes: 60,
    minAge: null,
    complexityRating: null,
    imageUrl: null,
    thumbnailUrl: null,
    createdAt: '2026-11-20T18:00:00Z',
    updatedAt: null,
    bggSyncedAt: null,
    canProposeToCatalog: false,
    tint: 'Terracotta',
    agentDefinitionId: null,
  };
}

/**
 * Un PDF valido di `pageCount` pagine, ognuna con un riquadro e tante barre quante il suo numero, così le pagine si
 * distinguono a schermo. Nessun font: pdf.js lo disegna senza scaricare niente. Gli spec non hanno PDF in `e2e/`
 * (D-15): lo scrive questa funzione, con la tabella degli offset esatta.
 */
export function minimalPdf(pageCount: number): Buffer {
  const objects: string[] = [];
  const pageRefs: string[] = [];
  objects.push('<< /Type /Catalog /Pages 2 0 R >>');
  objects.push(''); // L'albero delle pagine: si scrive quando le pagine hanno il loro numero.
  for (let index = 1; index <= pageCount; index += 1) {
    const pageNumber = objects.length + 1;
    const bars = Array.from(
      { length: index },
      (_, bar) => `0.35 g ${60 + bar * 28} 470 18 60 re f`
    ).join('\n');
    const content = `q 0.92 g 30 30 360 535 re f 0.6 G 2 w 30 30 360 535 re S ${bars} Q`;
    objects.push(
      `<< /Type /Page /Parent 2 0 R /MediaBox [0 0 420 595] /Resources << >> /Contents ${pageNumber + 1} 0 R >>`
    );
    objects.push(`<< /Length ${content.length} >>\nstream\n${content}\nendstream`);
    pageRefs.push(`${pageNumber} 0 R`);
  }
  objects[1] = `<< /Type /Pages /Kids [${pageRefs.join(' ')}] /Count ${pageCount} >>`;

  let pdf = '%PDF-1.4\n';
  const offsets: number[] = [];
  objects.forEach((object, index) => {
    offsets.push(pdf.length);
    pdf += `${index + 1} 0 obj\n${object}\nendobj\n`;
  });
  const xrefAt = pdf.length;
  pdf += `xref\n0 ${objects.length + 1}\n0000000000 65535 f \n`;
  pdf += offsets.map(offset => `${String(offset).padStart(10, '0')} 00000 n \n`).join('');
  pdf += `trailer\n<< /Size ${objects.length + 1} /Root 1 0 R >>\nstartxref\n${xrefAt}\n%%EOF\n`;
  return Buffer.from(pdf, 'latin1');
}

/** Le due misure delle schermate della PR (D-16): il telefono e il desktop. */
const SCREEN_SIZES = [
  { width: 390, height: 844 },
  { width: 1280, height: 860 },
] as const;

const THEMES = ['light', 'dark'] as const;

type Theme = (typeof THEMES)[number];

/**
 * Il tema senza ricaricare la pagina: lo stato della chat (un rifiuto, una risposta interrotta) vive nella pagina, e
 * una ricarica lo perderebbe. next-themes ascolta l'evento `storage` della sua chiave, `theme`, come quando il tema
 * cambia in un'altra scheda; prima, la chiave si scrive davvero (D-14). Poi si aspetta `data-theme` sulla radice.
 */
async function showTheme(page: Page, theme: Theme): Promise<void> {
  await page.evaluate(next => {
    window.localStorage.setItem('theme', next);
    window.dispatchEvent(new StorageEvent('storage', { key: 'theme', newValue: next }));
  }, theme);
  await expect(page.locator('html')).toHaveAttribute('data-theme', theme);
}

/**
 * Aspetta che la pagina abbia finito di cambiare dopo un cambio di misura: due frame (le media query rispondono e
 * React disegna ciò che cambiano, come la pagina del manuale che passa da finestra a riquadro), poi nessun elemento
 * occupato (`aria-busy`), come la pagina del manuale che si riapre.
 */
async function settleScreen(page: Page): Promise<void> {
  await page.evaluate(
    () =>
      new Promise<void>(resolve =>
        requestAnimationFrame(() => requestAnimationFrame(() => resolve()))
      )
  );
  await expect(page.locator('[aria-busy="true"]')).toHaveCount(0);
}

/**
 * L'indicatore di `next dev` non è della pagina. Con il service worker bloccato segna sempre un problema: la
 * registrazione della PWA fallisce e lo scrive con `console.error`.
 */
const HIDE_DEV_INDICATOR = 'nextjs-portal { display: none !important; }';

/**
 * Sotto `next dev` l'indicatore (`<nextjs-portal>`) sta in basso a sinistra, sopra la scheda «Giochi» della barra in basso,
 * e intercetta i tocchi: Playwright aspetta che sia libera, e non lo diventa. Sotto `next start` (CI) non c'è. Lo spec che
 * tocca la barra in basso lo nasconde in ogni pagina che apre.
 */
export async function hideNextDevIndicator(page: Page): Promise<void> {
  await page.addInitScript(css => {
    document.addEventListener('DOMContentLoaded', () => {
      const style = document.createElement('style');
      style.textContent = css;
      document.head.append(style);
    });
  }, HIDE_DEV_INDICATOR);
}

/**
 * Le schermate di ciò che la pagina mostra ora, per la PR (D-16): a 390×844 e a 1280×860, in chiaro e in scuro,
 * allegate al test (`testInfo.attach`); niente si scrive nel repository. Alla fine la pagina torna alla misura e al
 * tema di prima.
 */
export async function captureScreens(page: Page, testInfo: TestInfo, name: string): Promise<void> {
  const viewport = page.viewportSize();
  const before = await page.evaluate(() => document.documentElement.dataset.theme);
  for (const size of SCREEN_SIZES) {
    await page.setViewportSize(size);
    await settleScreen(page);
    for (const theme of THEMES) {
      await showTheme(page, theme);
      const body = await page.screenshot({
        animations: 'disabled',
        scale: 'css',
        style: HIDE_DEV_INDICATOR,
      });
      await testInfo.attach(`${name}-${size.width}x${size.height}-${theme}`, {
        body,
        contentType: 'image/png',
      });
    }
  }
  if (viewport) {
    await page.setViewportSize(viewport);
    await settleScreen(page);
  }
  await showTheme(page, before === 'dark' ? 'dark' : 'light');
}
