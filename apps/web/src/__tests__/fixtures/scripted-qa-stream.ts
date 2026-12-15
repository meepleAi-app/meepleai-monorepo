/**
 * Un `qaStream` finto, pilotato dal test (#5367, tappa 3 di #5297, compito C12).
 *
 * Ogni chiamata apre uno stream che resta in attesa: il test gli consegna gli eventi uno alla volta (`push`), lo chiude
 * (`end`) o lo fa cadere (`fail`), sempre sull'ultima richiesta aperta. Così si vede ciò che la chat fa a metà di una
 * risposta, che uno script consegnato tutto in una volta non lascia vedere.
 *
 * Come il `qaStream` vero, uno stream il cui segnale viene annullato rifiuta con un `AbortError`: subito, se sta
 * aspettando il prossimo evento, o alla lettura successiva. `calls` registra ogni richiesta col suo segnale nel momento
 * della chiamata.
 *
 * `push`, `end` e `fail` restituiscono una promessa che si risolve dopo un macrotask, quando chi legge lo stream ha
 * già consumato ciò che gli è stato consegnato e ha finito il lavoro a promesse che ne segue (la rilettura del thread,
 * se è un doppio già risolto). Con React si aspettano dentro `act`: `await act(() => stream.push(evento))`.
 *
 * @example
 * const scripted = vi.hoisted(() => ({ stream: null as ScriptedQaStream | null }));
 * vi.mock('@/lib/api/clients/chatClient', async importOriginal => ({
 *   ...(await importOriginal<typeof import('@/lib/api/clients/chatClient')>()),
 *   qaStream: (request: QaStreamRequest, signal?: AbortSignal) => {
 *     if (!scripted.stream) throw new Error('scripted qaStream non preparato');
 *     return scripted.stream.qaStream(request, signal);
 *   },
 * }));
 * beforeEach(() => { scripted.stream = createScriptedQaStream(); });
 */

import type { QaStreamEvent, QaStreamRequest } from '@/lib/api/clients/chatClient';

/** Il `setTimeout` vero, preso prima che un test finga i timer: l'attesa di un macrotask non deve dipendere da loro. */
const realSetTimeout = globalThis.setTimeout;

/**
 * Aspetta un macrotask: intanto si esauriscono le promesse già avviate. Serve dopo un'azione che parte da sola
 * (un invio che prima crea il thread) e dopo ogni passo dello stream.
 */
export function settle(): Promise<void> {
  return new Promise(resolve => {
    realSetTimeout(resolve, 0);
  });
}

/** Una richiesta che il finto `qaStream` ha ricevuto. */
export interface ScriptedQaStreamCall {
  readonly request: QaStreamRequest;
  readonly signal: AbortSignal | undefined;
}

export interface ScriptedQaStream {
  /** Il sostituto di `qaStream`: ogni chiamata apre uno stream nuovo, che aspetta i passi del test. */
  readonly qaStream: (
    request: QaStreamRequest,
    signal?: AbortSignal
  ) => AsyncGenerator<QaStreamEvent>;
  /** Le richieste ricevute, nell'ordine. */
  readonly calls: readonly ScriptedQaStreamCall[];
  /** Consegna un evento all'ultima richiesta aperta. */
  push(event: QaStreamEvent): Promise<void>;
  /** Chiude normalmente l'ultima richiesta aperta, come `[DONE]`. */
  end(): Promise<void>;
  /** Fa cadere l'ultima richiesta aperta con `error`, come un guasto del trasporto. */
  fail(error: unknown): Promise<void>;
}

type Step =
  | { readonly kind: 'event'; readonly event: QaStreamEvent }
  | { readonly kind: 'end' }
  | { readonly kind: 'fail'; readonly error: unknown };

function abortError(): DOMException {
  return new DOMException('The operation was aborted.', 'AbortError');
}

/** I passi di una richiesta: quelli consegnati prima che lo stream li chieda aspettano in coda. */
class StepChannel {
  private readonly queued: Step[] = [];
  private waiting: ((step: Step) => void) | null = null;

  put(step: Step): void {
    if (this.waiting) this.waiting(step);
    else this.queued.push(step);
  }

  take(signal: AbortSignal | undefined): Promise<Step> {
    if (signal?.aborted) return Promise.reject(abortError());
    const next = this.queued.shift();
    if (next) return Promise.resolve(next);

    return new Promise<Step>((resolve, reject) => {
      const onAbort = (): void => {
        this.waiting = null;
        reject(abortError());
      };
      signal?.addEventListener('abort', onAbort, { once: true });
      this.waiting = step => {
        signal?.removeEventListener('abort', onAbort);
        this.waiting = null;
        resolve(step);
      };
    });
  }
}

async function* play(
  channel: StepChannel,
  signal: AbortSignal | undefined
): AsyncGenerator<QaStreamEvent> {
  while (true) {
    const step = await channel.take(signal);
    if (step.kind === 'end') return;
    if (step.kind === 'fail') throw step.error;
    yield step.event;
  }
}

export function createScriptedQaStream(): ScriptedQaStream {
  const calls: ScriptedQaStreamCall[] = [];
  const channels: StepChannel[] = [];

  function deliver(step: Step): Promise<void> {
    const channel = channels.at(-1);
    if (!channel)
      throw new Error('scripted qaStream: nessuna richiesta aperta a cui consegnare il passo');
    channel.put(step);
    return settle();
  }

  return {
    qaStream(request, signal) {
      const channel = new StepChannel();
      calls.push({ request, signal });
      channels.push(channel);
      return play(channel, signal);
    },
    calls,
    push: event => deliver({ kind: 'event', event }),
    end: () => deliver({ kind: 'end' }),
    fail: error => deliver({ kind: 'fail', error }),
  };
}
