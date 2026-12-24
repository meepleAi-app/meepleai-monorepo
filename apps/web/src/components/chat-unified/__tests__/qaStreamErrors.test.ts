/**
 * #4388 — il rifiuto 429 delle rotte di risposta.
 *
 * Il backend limita a due le risposte aperte per utente: la terza domanda riceve 429 prima che il
 * gateway sia chiamato. Le viste devono dirlo in italiano e non ritentare (un nuovo tentativo
 * arriverebbe mentre le altre due sono ancora in corso), non mostrare «HTTP 429» né il guasto
 * generico.
 */

import { describe, expect, it } from 'vitest';

import {
  ACCESS_CHANGED_CODES,
  CONTINUATION_INVALID,
  NO_RESULTS,
  NO_RESULTS_HINT,
  QA_GENERIC_FAILURE_MESSAGE,
  QA_TOO_MANY_REQUESTS_MESSAGE,
  QaTooManyRequestsError,
  isAccessChangedCode,
  isQaRequestCancelled,
  noResultsLead,
  qaRequestFailureMessage,
  qaStreamErrorMessage,
  qaStreamKnownErrorMessage,
  throwIfQaTooManyRequests,
} from '../qaStreamErrors';

describe('QA_TOO_MANY_REQUESTS_MESSAGE', () => {
  it('says to wait for an answer in progress, in Italian', () => {
    expect(QA_TOO_MANY_REQUESTS_MESSAGE).toBe(
      'Hai già due risposte in corso. Aspetta che una finisca, poi riprova.'
    );
  });
});

describe('throwIfQaTooManyRequests', () => {
  it('throws the error that carries the message, for a 429', () => {
    expect(() => throwIfQaTooManyRequests({ status: 429 })).toThrow(QaTooManyRequestsError);
    expect(() => throwIfQaTooManyRequests({ status: 429 })).toThrow(QA_TOO_MANY_REQUESTS_MESSAGE);
  });

  it.each([200, 401, 403, 404, 500, 503])(
    'lets a %i through to the caller own handling',
    status => {
      expect(() => throwIfQaTooManyRequests({ status })).not.toThrow();
    }
  );
});

describe('qaRequestFailureMessage', () => {
  it('gives the message of the 429 when that is what failed', () => {
    expect(qaRequestFailureMessage(new QaTooManyRequestsError(), 'Errore generico')).toBe(
      QA_TOO_MANY_REQUESTS_MESSAGE
    );
  });

  it.each([
    ['another error', new Error('QA stream failed: HTTP 500')],
    ['a network failure', new TypeError('Failed to fetch')],
    ['something that is not an error', 'boom'],
    ['nothing', undefined],
  ])('gives the fallback for %s', (_label, failure) => {
    expect(qaRequestFailureMessage(failure, 'Errore generico')).toBe('Errore generico');
  });
});

describe('qaStreamKnownErrorMessage (#4332)', () => {
  it('gives the Italian sentence of a code we know', () => {
    expect(qaStreamKnownErrorMessage('AI_PROVIDER_UNAVAILABLE')).toBe(
      'Il servizio AI è temporaneamente non disponibile. Riprova tra qualche minuto.'
    );
  });

  // Il catch-all degli endpoint di risposta manda `An error occurred: {ex.Message}` con questo codice:
  // il testo è il messaggio di un'eccezione interna, non una frase per l'utente.
  it.each(['INTERNAL_ERROR', 'SOMETHING_NEW', '', undefined])(
    'gives nothing for %s, instead of falling back on the backend text',
    code => {
      expect(qaStreamKnownErrorMessage(code)).toBeUndefined();
    }
  );

  it('does not mistake an inherited object key for a code', () => {
    expect(qaStreamKnownErrorMessage('constructor')).toBeUndefined();
    expect(qaStreamKnownErrorMessage('toString')).toBeUndefined();
  });

  it('leaves qaStreamErrorMessage as it was: backend text for an unknown code', () => {
    expect(qaStreamErrorMessage('INTERNAL_ERROR', 'An error occurred: boom')).toBe(
      'An error occurred: boom'
    );
    expect(qaStreamErrorMessage('INTERNAL_ERROR')).toBe('Errore nella risposta AI');
  });
});

// #5470: l'override d'emergenza force-ollama-only rifiuta le chiamate a un modello esterno con questo codice.
// Il testo del backend è inglese e nomina il provider: l'utente riceve una frase sua.
describe('AI_LOCAL_ONLY (#5470)', () => {
  const sentence =
    'Il servizio AI funziona in modalità ridotta e non può rispondere a questa richiesta. Riprova più tardi.';

  it('gives an Italian sentence instead of the text of the backend', () => {
    expect(qaStreamKnownErrorMessage('AI_LOCAL_ONLY')).toBe(sentence);
    expect(
      qaStreamErrorMessage(
        'AI_LOCAL_ONLY',
        'The emergency override force-ollama-only is active: model deepseek-flash is served by DeepSeek, which is not local.'
      )
    ).toBe(sentence);
  });
});

describe('CONTINUATION_INVALID (#4389)', () => {
  // Il backend rifiuta così un gettone falso, scaduto, già usato o di un altro utente, senza
  // chiamare il modello: quella risposta non si può più continuare, la si può solo richiedere.
  it('says in Italian that the answer cannot be continued and the question must be asked again', () => {
    expect(
      qaStreamErrorMessage(
        'CONTINUATION_INVALID',
        'This answer can no longer be continued. Please ask the question again.'
      )
    ).toBe(
      'Questa risposta non si può più continuare. Fai di nuovo la domanda per avere la risposta completa.'
    );
    // Le viste confrontano il codice con la costante: deve essere quello che il backend manda.
    expect(CONTINUATION_INVALID).toBe('CONTINUATION_INVALID');
  });
});

describe('isQaRequestCancelled (#4389)', () => {
  it('is a cancellation once the signal of the request was aborted, whatever was thrown', () => {
    const controller = new AbortController();
    controller.abort();

    expect(isQaRequestCancelled(new Error('QA stream failed: HTTP 500'), controller.signal)).toBe(
      true
    );
  });

  it('is a cancellation for the AbortError that fetch throws', () => {
    const error = new DOMException('The operation was aborted.', 'AbortError');

    expect(isQaRequestCancelled(error, new AbortController().signal)).toBe(true);
  });

  it.each([
    ['the 429', new QaTooManyRequestsError()],
    ['another error', new Error('QA stream failed: HTTP 500')],
    ['a network failure', new TypeError('Failed to fetch')],
    ['something that is not an error', 'boom'],
    ['nothing', undefined],
  ])('is not a cancellation for %s on a live signal', (_label, failure) => {
    expect(isQaRequestCancelled(failure, new AbortController().signal)).toBe(false);
  });
});

// #5367 (D15): i rifiuti che il backend manda con un codice, resi con le frasi del mockup della chat del
// gioco. Un rifiuto non è un guasto: dice cosa fare, e non mostra mai il testo inglese del server.
describe('le frasi dei rifiuti della chat (#5367)', () => {
  const CODICI_DEI_RIFIUTI: ReadonlyArray<readonly [string, string]> = [
    [
      'NO_RESULTS',
      "Non l'ho trovato nel manuale. Prova con altre parole, o con il nome che usa il gioco.",
    ],
    ['INVALID_QUERY', 'Scrivi una domanda di almeno tre caratteri.'],
    [
      'DOCUMENT_PROCESSING',
      'Le regole sono in preparazione: quando sono pronte potrai fare domande.',
    ],
    [
      'DOCUMENTS_FAILED',
      'Il PDF delle regole non è stato letto: caricalo di nuovo per fare domande.',
    ],
    [
      'RAG_OWNERSHIP_REQUIRED',
      'Le regole sono di chi ha il gioco: dichiara di possederlo per fare domande.',
    ],
  ];

  it.each(CODICI_DEI_RIFIUTI)('%s ha la sua frase', (code, phrase) => {
    expect(qaStreamKnownErrorMessage(code)).toBe(phrase);
  });

  it.each(CODICI_DEI_RIFIUTI)(
    '%s: la vista mostra la frase, non il testo inglese del backend',
    code => {
      expect(qaStreamErrorMessage(code, 'English backend message')).toBe(
        qaStreamKnownErrorMessage(code)
      );
    }
  );

  it('INTERNAL_ERROR non ha una frase: la chat usa quella generica', () => {
    expect(qaStreamKnownErrorMessage('INTERNAL_ERROR')).toBeUndefined();
    expect(QA_GENERIC_FAILURE_MESSAGE).toBe('Non sono riuscito a rispondere. Riprova tra poco.');
  });

  it('NO_RESULTS col nome del gioco: la prima frase, poi il suggerimento', () => {
    expect(NO_RESULTS).toBe('NO_RESULTS');
    expect(NO_RESULTS_HINT).toBe('Prova con altre parole, o con il nome che usa il gioco.');
    expect(noResultsLead('Porto Ventoso')).toBe("Non l'ho trovato nel manuale di Porto Ventoso.");
    // La KB globale non ha un gioco: legge la frase senza titolo, composta con lo stesso suggerimento.
    expect(qaStreamKnownErrorMessage('NO_RESULTS')).toBe(
      `Non l'ho trovato nel manuale. ${NO_RESULTS_HINT}`
    );
  });

  it('i codici che cambiano l’accesso (possesso e documenti), e i rifiuti per altro motivo no', () => {
    expect([...ACCESS_CHANGED_CODES].sort()).toEqual([
      'DOCUMENTS_FAILED',
      'DOCUMENT_PROCESSING',
      'RAG_OWNERSHIP_REQUIRED',
    ]);
    expect(isAccessChangedCode('DOCUMENT_PROCESSING')).toBe(true);
    expect(isAccessChangedCode('DOCUMENTS_FAILED')).toBe(true);
    expect(isAccessChangedCode('RAG_OWNERSHIP_REQUIRED')).toBe(true);
    expect(isAccessChangedCode('NO_RESULTS')).toBe(false);
    expect(isAccessChangedCode('INVALID_QUERY')).toBe(false);
    expect(isAccessChangedCode('INTERNAL_ERROR')).toBe(false);
    expect(isAccessChangedCode(null)).toBe(false);
    expect(isAccessChangedCode(undefined)).toBe(false);
    expect(isAccessChangedCode('')).toBe(false);
  });
});
