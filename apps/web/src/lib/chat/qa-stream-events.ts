/**
 * La decodifica dei dati degli eventi di `qaStream` (#5367, tappa 3 di #5297, compito C4).
 *
 * `qaStream` consegna `{ type, data: unknown }`: il filo non è tipato. Finora ogni vista leggeva `data` con un cast a
 * modo suo (`ChatThreadView`, `ChatMobile`), e la chat del gioco ne ha una sola, quindi la lettura sta qui, in un posto
 * solo. Sono funzioni pure: davanti a un dato di forma sbagliata danno il valore vuoto invece di lanciare, perché un
 * evento guasto non deve rompere una risposta già in corso.
 */

import { ManualReferenceSchema, type ManualReference } from '@/lib/api/schemas/chat.schemas';

/** `data` come oggetto, o `null` se è un valore di un'altra forma (una lista non è un evento). */
function recordOf(data: unknown): Readonly<Record<string, unknown>> | null {
  return typeof data === 'object' && data !== null && !Array.isArray(data)
    ? (data as Readonly<Record<string, unknown>>)
    : null;
}

/** Il primo valore che è una stringa non vuota, o `null`. */
function firstNonEmptyString(...candidates: readonly unknown[]): string | null {
  for (const candidate of candidates) {
    if (typeof candidate === 'string' && candidate.length > 0) return candidate;
  }
  return null;
}

/** Il token dell'evento Token: il server lo manda come `{ token }`, ma una stringa nuda vale lo stesso. */
export function qaTokenOf(data: unknown): string {
  if (typeof data === 'string') return data;
  const token = recordOf(data)?.token;
  return typeof token === 'string' ? token : '';
}

/** Codice e messaggio di un evento Error. */
export interface QaStreamError {
  readonly code: string | null;
  readonly message: string | null;
}

/**
 * Il codice e il messaggio di un evento Error. Il backend manda `{ errorMessage, errorCode }` (`StreamingError`);
 * `message` è il nome che i trasporti più vecchi davano al testo, e vale quando `errorMessage` manca o è vuoto.
 */
export function qaErrorOf(data: unknown): QaStreamError {
  const fields = recordOf(data);
  return {
    code: firstNonEmptyString(fields?.errorCode),
    message: firstNonEmptyString(fields?.errorMessage, fields?.message),
  };
}

/** Quante domande di approfondimento si mostrano al più dopo una risposta. */
export const FOLLOW_UPS_MAX = 3;

/**
 * Le domande dell'evento FollowUp (`{ questions }`): senza spazi ai bordi, senza vuoti e senza doppioni (le maiuscole
 * non contano; resta la prima scrittura), le prime {@link FOLLOW_UPS_MAX}. Il tetto vale dopo la pulizia.
 */
export function qaFollowUpsOf(data: unknown): string[] {
  const questions = recordOf(data)?.questions;
  if (!Array.isArray(questions)) return [];

  const seen = new Set<string>();
  const kept: string[] = [];
  for (const question of questions) {
    if (typeof question !== 'string') continue;
    const text = question.trim();
    const key = text.toLowerCase();
    if (text === '' || seen.has(key)) continue;
    seen.add(key);
    kept.push(text);
    if (kept.length === FOLLOW_UPS_MAX) break;
  }
  return kept;
}

/** Il gettone dell'evento ContinuationAvailable, o `null` se manca o è vuoto: senza, «Continua» non si offre. */
export function qaContinuationTokenOf(data: unknown): string | null {
  return firstNonEmptyString(recordOf(data)?.continuationToken);
}

/** Ciò che il Complete della chat del gioco dice dello scambio salvato. */
export interface QaComplete {
  /** L'id con cui il server ha salvato la risposta, che la valutazione nomina; `null` se non l'ha salvata. */
  readonly answerMessageId: string | null;
  /** Dove nel manuale: solo PDF e pagina. Esattamente l'insieme salvato col messaggio, vuoto per una rinuncia. */
  readonly references: readonly ManualReference[];
}

/**
 * `answerMessageId` e `references` dell'evento Complete. Un riferimento che non punta a un PDF (l'id di un documento
 * vettoriale, una pagina che non è un intero positivo) si scarta e gli altri restano, come fa la lettura del thread:
 * un riferimento rotto non deve togliere gli altri.
 */
export function qaCompleteOf(data: unknown): QaComplete {
  const fields = recordOf(data);
  const raw = fields?.references;
  const references = Array.isArray(raw)
    ? raw.flatMap((item: unknown) => {
        const reference = ManualReferenceSchema.safeParse(item);
        return reference.success ? [reference.data] : [];
      })
    : [];
  return { answerMessageId: firstNonEmptyString(fields?.answerMessageId), references };
}
