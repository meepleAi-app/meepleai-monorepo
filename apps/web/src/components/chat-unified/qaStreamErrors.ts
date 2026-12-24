/**
 * qaStreamErrors — #4168.
 *
 * I codici con cui il backend chiude una risposta senza darla (gateway LLM e pipeline di risposta,
 * ADR-095), resi in italiano. Prima la chat mostrava il messaggio grezzo del backend, in inglese:
 * la traduzione dei codici del tetto di spesa stava solo in `useAgentChatStream`, che questa chat
 * non usa.
 */

/** #5367: il codice con cui il backend dice che nessun passo del manuale risponde alla domanda. */
export const NO_RESULTS = 'NO_RESULTS';

/**
 * Il suggerimento che segue la frase di NO_RESULTS. Sta solo qui: la chat del gioco lo rende dopo
 * `noResultsLead` (la prima frase col titolo), la KB globale lo legge composto in `MESSAGES`.
 */
export const NO_RESULTS_HINT = 'Prova con altre parole, o con il nome che usa il gioco.';

/**
 * #5367: il codice di una domanda che il backend rifiuta così com'è (`QueryValidator.MinQueryLength`): rifarla uguale
 * non serve, quindi la chat del gioco la rimette nel campo invece di offrire «Riprova».
 */
export const INVALID_QUERY = 'INVALID_QUERY';

/** #5367: la prima frase di NO_RESULTS nella chat di un gioco, che ne dice il titolo. */
export function noResultsLead(gameTitle: string): string {
  return `Non l'ho trovato nel manuale di ${gameTitle}.`;
}

/**
 * #5367: la frase di un rifiuto senza una frase propria (`INTERNAL_ERROR` e ogni codice nuovo). La chat
 * non mostra il testo del backend: può contenere il messaggio di un'eccezione interna (#4332).
 */
export const QA_GENERIC_FAILURE_MESSAGE = 'Non sono riuscito a rispondere. Riprova tra poco.';

/**
 * #5367: i rifiuti che dicono che l'accesso alle regole del gioco non è quello che la chat credeva: il
 * possesso non dichiarato, i PDF ancora in lettura o non letti. Chi riceve uno di questi codici rilegge
 * lo stato delle regole, invece di trattarlo come un guasto della risposta.
 */
export const ACCESS_CHANGED_CODES: readonly string[] = [
  'RAG_OWNERSHIP_REQUIRED',
  'DOCUMENT_PROCESSING',
  'DOCUMENTS_FAILED',
];

export function isAccessChangedCode(code: string | null | undefined): boolean {
  return typeof code === 'string' && ACCESS_CHANGED_CODES.includes(code);
}

const MESSAGES: Readonly<Record<string, string>> = {
  AI_BUDGET_DAILY_EXHAUSTED:
    'Il servizio AI è in pausa fino a domani: è stato raggiunto il budget di spesa del giorno.',
  AI_BUDGET_MONTHLY_EXHAUSTED:
    'Il servizio AI è in pausa fino al mese prossimo: è stato raggiunto il budget di spesa del mese.',
  AI_BUDGET_UNAVAILABLE: 'Il servizio AI non è disponibile al momento. Riprova più tardi.',
  AI_MODEL_NOT_IN_CATALOG: 'Il servizio AI non è disponibile al momento. Riprova più tardi.',
  AI_PROVIDER_UNAVAILABLE:
    'Il servizio AI è temporaneamente non disponibile. Riprova tra qualche minuto.',
  // #5470: l'override d'emergenza force-ollama-only rifiuta un modello che solo un provider esterno serve.
  AI_LOCAL_ONLY:
    'Il servizio AI funziona in modalità ridotta e non può rispondere a questa richiesta. Riprova più tardi.',
  AI_STREAM_INTERRUPTED:
    'La risposta si è interrotta prima della fine, quindi non è completa. Riprova a chiedere.',
  AGENT_PROFILE_NOT_PUBLISHED: "L'assistente AI non è ancora configurato. Riprova più tardi.",
  CONTINUATION_INVALID:
    'Questa risposta non si può più continuare. Fai di nuovo la domanda per avere la risposta completa.',
  // #5367: i rifiuti della pipeline di risposta, con le frasi del mockup della chat del gioco.
  [NO_RESULTS]: `Non l'ho trovato nel manuale. ${NO_RESULTS_HINT}`,
  // `QueryValidator.MinQueryLength` del backend.
  [INVALID_QUERY]: 'Scrivi una domanda di almeno tre caratteri.',
  DOCUMENT_PROCESSING: 'Le regole sono in preparazione: quando sono pronte potrai fare domande.',
  DOCUMENTS_FAILED: 'Il PDF delle regole non è stato letto: caricalo di nuovo per fare domande.',
  RAG_OWNERSHIP_REQUIRED:
    'Le regole sono di chi ha il gioco: dichiara di possederlo per fare domande.',
};

/**
 * #4389: il codice con cui il backend rifiuta un «Continua» il cui gettone non vale (falso, scaduto,
 * già usato, di un altro utente), senza chiamare il modello. Quel gettone non tornerà valido: le
 * viste tolgono «Continua» dal messaggio.
 */
export const CONTINUATION_INVALID = 'CONTINUATION_INVALID';

/** #4389: la frase per un «Continua» la cui richiesta non è nemmeno partita, per un motivo che non sia il 429. */
export const QA_CONTINUATION_FAILED_MESSAGE =
  'Non è stato possibile continuare la risposta. Riprova.';

/**
 * La frase italiana di un codice che conosciamo, o `undefined` per ogni altro. A differenza di
 * `qaStreamErrorMessage` non ripiega sul testo del backend: il catch-all degli endpoint di risposta
 * manda `An error occurred: {ex.Message}` con codice `INTERNAL_ERROR`, e quel testo può contenere
 * il messaggio di un'eccezione interna (#4332).
 */
export function qaStreamKnownErrorMessage(errorCode?: string): string | undefined {
  return errorCode && Object.prototype.hasOwnProperty.call(MESSAGES, errorCode)
    ? MESSAGES[errorCode]
    : undefined;
}

/** Il messaggio per l'utente: quello del codice se lo conosciamo, altrimenti quello del backend. */
export function qaStreamErrorMessage(errorCode?: string, backendMessage?: string): string {
  return qaStreamKnownErrorMessage(errorCode) ?? backendMessage ?? 'Errore nella risposta AI';
}

/**
 * #4388: le rotte di risposta (`/agents/qa/stream`, `/agents/qa`, `/knowledge-base/ask`,
 * `/knowledge-base/ask/global`) tengono aperte al massimo due risposte per utente. La terza domanda
 * riceve 429 prima che il gateway sia chiamato: non è un guasto, e un nuovo tentativo immediato
 * arriverebbe mentre le altre due sono ancora in corso. La frase dice di aspettare.
 */
export const QA_TOO_MANY_REQUESTS_MESSAGE =
  'Hai già due risposte in corso. Aspetta che una finisca, poi riprova.';

/** Il 429 delle rotte di risposta, come errore che i trasporti lanciano e le viste riconoscono. */
export class QaTooManyRequestsError extends Error {
  constructor() {
    super(QA_TOO_MANY_REQUESTS_MESSAGE);
    this.name = 'QaTooManyRequestsError';
  }
}

/** Chiamata dai trasporti subito dopo la fetch: per un 429 lancia, per ogni altro stato non fa nulla. */
export function throwIfQaTooManyRequests(response: { readonly status: number }): void {
  if (response.status === 429) {
    throw new QaTooManyRequestsError();
  }
}

/**
 * La frase per una domanda che non è nemmeno partita: quella del 429 se è lui, altrimenti
 * `fallback` (il guasto generico che la vista mostrava già).
 */
export function qaRequestFailureMessage(error: unknown, fallback: string): string {
  return error instanceof QaTooManyRequestsError ? error.message : fallback;
}

/**
 * #4389: una richiesta annullata (cambio di thread, smontaggio, un nuovo invio) non è un errore da
 * mostrare. Lo è se il suo segnale è stato annullato, qualunque cosa sia stata lanciata, o se fetch
 * ha lanciato il suo `AbortError`.
 */
export function isQaRequestCancelled(error: unknown, signal: AbortSignal): boolean {
  if (signal.aborted) return true;
  return (
    typeof error === 'object' &&
    error !== null &&
    (error as { name?: unknown }).name === 'AbortError'
  );
}
