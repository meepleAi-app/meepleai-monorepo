/**
 * useGameChatStream — lo stream della chat del gioco (#5367, tappa 3 di #5297, compito C12).
 *
 * Il finto `qaStream` (`scripted-qa-stream`) consegna gli eventi uno alla volta, così si vede la chat a metà di una
 * risposta. Il genitore finto adotta il thread creato e quello riletto, come farà la chat composta: `thread` cambia
 * come cambierebbe lì.
 */

import { act, renderHook } from '@testing-library/react';
import { useState } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import {
  createScriptedQaStream,
  settle,
  type ScriptedQaStream,
} from '@/__tests__/fixtures/scripted-qa-stream';
import {
  CONTINUATION_INVALID,
  QA_CONTINUATION_FAILED_MESSAGE,
  QA_GENERIC_FAILURE_MESSAGE,
} from '@/components/chat-unified/qaStreamErrors';
import { api } from '@/lib/api';
import {
  QA_EVENT_TYPES,
  type QaStreamEvent,
  type QaStreamRequest,
} from '@/lib/api/clients/chatClient';
import type { ChatThreadDto, ChatThreadMessageDto } from '@/lib/api/schemas/chat.schemas';
import type { AnswerIntent } from '@/lib/chat/answer-intent';

import { useGameChatStream, type UseGameChatStreamResult } from '../useGameChatStream';

const scripted = vi.hoisted(() => ({ stream: null as ScriptedQaStream | null }));

vi.mock('@/lib/api/clients/chatClient', async importOriginal => ({
  ...(await importOriginal<typeof import('@/lib/api/clients/chatClient')>()),
  qaStream: (request: QaStreamRequest, signal?: AbortSignal) => {
    if (!scripted.stream) throw new Error('scripted qaStream non preparato');
    return scripted.stream.qaStream(request, signal);
  },
}));

vi.mock('@/lib/api', () => ({
  api: {
    chat: {
      createThread: vi.fn(),
      addMessage: vi.fn(),
      replaceAssistantAnswer: vi.fn(),
    },
  },
}));

const HOUR = 60 * 60 * 1000;

let stream: ScriptedQaStream;

// ---------------------------------------------------------------------------------------------------------------------
// Eventi e thread
// ---------------------------------------------------------------------------------------------------------------------

function token(text: string): QaStreamEvent {
  return { type: QA_EVENT_TYPES.TOKEN, data: { token: text } };
}

function complete(fields: { answerMessageId?: string } = {}): QaStreamEvent {
  return {
    type: QA_EVENT_TYPES.COMPLETE,
    data: { totalTokens: 3, confidence: 0.9, references: [], ...fields },
  };
}

function continuationAvailable(continuationToken: string): QaStreamEvent {
  return {
    type: QA_EVENT_TYPES.CONTINUATION_AVAILABLE,
    data: { continuationToken, reason: 'length' },
  };
}

function followUp(questions: readonly string[]): QaStreamEvent {
  return { type: QA_EVENT_TYPES.FOLLOW_UP, data: { questions } };
}

function streamError(errorCode: string, extra: Record<string, unknown> = {}): QaStreamEvent {
  return {
    type: QA_EVENT_TYPES.ERROR,
    data: { errorMessage: `testo del server per ${errorCode}`, errorCode, ...extra },
  };
}

function messageOf(
  role: 'user' | 'assistant',
  content: string,
  backendMessageId: string
): ChatThreadMessageDto {
  return { content, role, timestamp: '2026-12-14T09:00:00Z', backendMessageId, references: [] };
}

function threadOf(id: string, messages: readonly ChatThreadMessageDto[] = []): ChatThreadDto {
  return {
    id,
    gameId: 'g1',
    privateGameId: null,
    agentId: null,
    agentType: 'tutor',
    title: null,
    createdAt: '2026-12-14T09:00:00Z',
    lastMessageAt: null,
    messageCount: messages.length,
    messages: [...messages],
  };
}

/** Il thread t1 com'è dopo che il server ha salvato la prima domanda e la sua risposta. */
const SAVED_T1 = threadOf('t1', [messageOf('user', 'Q', 'm1'), messageOf('assistant', 'A', 'm2')]);

/** Una promessa che il test risolve quando vuole. */
function deferred<T>(): { readonly promise: Promise<T>; readonly resolve: (value: T) => void } {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(settleWith => {
    resolve = settleWith;
  });
  return { promise, resolve };
}

// ---------------------------------------------------------------------------------------------------------------------
// L'hook col suo genitore
// ---------------------------------------------------------------------------------------------------------------------

interface Harness {
  readonly result: { readonly current: UseGameChatStreamResult };
  readonly unmount: () => void;
  readonly onThreadCreated: ReturnType<typeof vi.fn<(thread: ChatThreadDto) => void>>;
  readonly reloadThread: ReturnType<
    typeof vi.fn<(threadId: string) => Promise<ChatThreadDto | null>>
  >;
  readonly onAccessChanged: ReturnType<typeof vi.fn<() => void>>;
  readonly onQuestionReturned: ReturnType<typeof vi.fn<(question: string) => void>>;
}

interface RenderOptions {
  readonly thread?: ChatThreadDto | null;
  readonly intent?: AnswerIntent;
  readonly reload?: (threadId: string) => Promise<ChatThreadDto | null>;
  /** Il genitore adotta il thread creato e quello riletto; `false`: il suo `thread` resta quello di partenza. */
  readonly adopt?: boolean;
}

function renderStream({
  thread = null,
  intent = 'tutor',
  reload = async () => SAVED_T1,
  adopt = true,
}: RenderOptions = {}): Harness {
  const onThreadCreated = vi.fn<(created: ChatThreadDto) => void>();
  const reloadThread = vi.fn<(threadId: string) => Promise<ChatThreadDto | null>>(reload);
  const onAccessChanged = vi.fn<() => void>();
  const onQuestionReturned = vi.fn<(question: string) => void>();

  const { result, unmount } = renderHook(() => {
    // Il genitore adotta il thread creato e quello riletto, come la chat composta.
    const [shown, setShown] = useState<ChatThreadDto | null>(thread);
    return useGameChatStream({
      gameId: 'g1',
      thread: shown,
      intent,
      onThreadCreated: created => {
        onThreadCreated(created);
        if (adopt) setShown(created);
      },
      reloadThread: async threadId => {
        const reloaded = await reloadThread(threadId);
        if (reloaded && adopt) setShown(reloaded);
        return reloaded;
      },
      onAccessChanged,
      onQuestionReturned,
    });
  });
  return { result, unmount, onThreadCreated, reloadThread, onAccessChanged, onQuestionReturned };
}

/** Un invio, fino alla richiesta aperta (dopo la creazione del thread, se serve). */
async function send(h: Harness, question = 'Q'): Promise<void> {
  await act(async () => {
    h.result.current.send(question);
    await settle();
  });
}

async function continueAnswer(h: Harness): Promise<void> {
  await act(async () => {
    h.result.current.continueAnswer();
    await settle();
  });
}

/** «Ferma», e quello che restituisce. Aspetta anche che lo stream annullato abbia rifiutato. */
async function stop(h: Harness): Promise<string | null> {
  let returned: string | null = null;
  await act(async () => {
    returned = h.result.current.stop();
    await settle();
  });
  return returned;
}

/** Una domanda su una conversazione nuova, con risposta salvata (m2) e tagliata: il gettone `tok`. */
async function answerCutShort(h: Harness): Promise<void> {
  await send(h);
  await act(() => stream.push(token('A')));
  await act(() => stream.push(complete({ answerMessageId: 'm2' })));
  await act(() => stream.push(continuationAvailable('tok')));
  await act(() => stream.end());
}

beforeEach(() => {
  vi.resetAllMocks();
  stream = createScriptedQaStream();
  scripted.stream = stream;
  vi.mocked(api.chat.createThread).mockResolvedValue(threadOf('t1'));
});

afterEach(() => {
  vi.useRealTimers();
});

describe('useGameChatStream', () => {
  // -------------------------------------------------------------------------------------------------------------------
  // L'invio
  // -------------------------------------------------------------------------------------------------------------------

  it('al primo invio crea il thread col gioco e lo stile, poi chiede con quel chatId', async () => {
    const h = renderStream({ intent: 'tutor' });

    await send(h);

    expect(api.chat.createThread).toHaveBeenCalledTimes(1);
    expect(api.chat.createThread).toHaveBeenCalledWith({ gameId: 'g1', agentType: 'tutor' });
    expect(h.onThreadCreated).toHaveBeenCalledWith(threadOf('t1'));
    expect(stream.calls).toHaveLength(1);
    // toStrictEqual: nessuna chiave in più, nemmeno `responseStyle` (C-2). I riferimenti stanno sotto la risposta,
    // quindi il testo non scrive segni di pagina (#5408).
    expect(stream.calls[0].request).toStrictEqual({
      gameId: 'g1',
      query: 'Q',
      chatId: 't1',
      referencesAttached: true,
    });
    expect(h.result.current.turn).toMatchObject({
      kind: 'question',
      question: 'Q',
      phase: 'searching',
    });
    expect(h.result.current.busy).toBe(true);
  });

  it('con un thread aperto non ne crea un altro', async () => {
    const h = renderStream({
      thread: threadOf('t0', [messageOf('user', 'Prima', 'm0'), messageOf('assistant', 'R', 'm1')]),
    });

    await send(h);

    expect(api.chat.createThread).not.toHaveBeenCalled();
    expect(stream.calls).toHaveLength(1);
    expect(stream.calls[0].request.chatId).toBe('t0');
  });

  it('non salva niente dal client (D1)', async () => {
    const h = renderStream();

    await send(h);
    await act(() => stream.push(token('A')));
    await act(() => stream.push(complete({ answerMessageId: 'm2' })));
    await act(() => stream.push(followUp(['F1'])));
    await act(() => stream.end());

    expect(h.reloadThread).toHaveBeenCalledTimes(1);
    expect(api.chat.addMessage).not.toHaveBeenCalled();
    expect(api.chat.replaceAssistantAnswer).not.toHaveBeenCalled();
  });

  it('due invii ravvicinati mandano una sola domanda', async () => {
    const h = renderStream();

    await act(async () => {
      h.result.current.send('Q');
      h.result.current.send('Q2');
      await settle();
    });

    expect(stream.calls).toHaveLength(1);
    expect(stream.calls[0].request.query).toBe('Q');
    expect(api.chat.createThread).toHaveBeenCalledTimes(1);
  });

  it('una creazione del thread fallita dà un turno fallito', async () => {
    vi.mocked(api.chat.createThread).mockRejectedValue(new Error('HTTP 500'));
    const h = renderStream();

    await send(h);

    expect(stream.calls).toHaveLength(0);
    expect(h.onThreadCreated).not.toHaveBeenCalled();
    expect(h.result.current.turn).toMatchObject({
      kind: 'question',
      question: 'Q',
      phase: 'failed',
      errorMessage: QA_GENERIC_FAILURE_MESSAGE,
    });
    expect(h.result.current.busy).toBe(false);
  });

  // -------------------------------------------------------------------------------------------------------------------
  // «Ferma»
  // -------------------------------------------------------------------------------------------------------------------

  it('Ferma annulla la richiesta, toglie il turno e restituisce la domanda (D6)', async () => {
    const h = renderStream();
    await send(h);
    await act(() => stream.push(token('Una ri')));

    const returned = await stop(h);

    expect(returned).toBe('Q');
    expect(stream.calls[0].signal?.aborted).toBe(true);
    // Lo stream annullato ha rifiutato con AbortError, e questo non ha toccato lo stato.
    expect(h.result.current.turn).toBeNull();
    expect(h.result.current.busy).toBe(false);
    expect(h.reloadThread).not.toHaveBeenCalled();
  });

  it('Ferma mentre il thread si crea: nessuna domanda parte', async () => {
    const creation = deferred<ChatThreadDto>();
    vi.mocked(api.chat.createThread).mockReturnValue(creation.promise);
    const h = renderStream();
    await send(h);

    const returned = await stop(h);
    await act(async () => {
      creation.resolve(threadOf('t1'));
      await settle();
    });

    expect(returned).toBe('Q');
    expect(stream.calls).toHaveLength(0);
    expect(h.onThreadCreated).not.toHaveBeenCalled();
    expect(h.result.current.turn).toBeNull();
    expect(h.result.current.busy).toBe(false);
  });

  it('Ferma durante Continua: resta la risposta salvata, senza Continua', async () => {
    const h = renderStream();
    await answerCutShort(h);
    expect(h.result.current.continuable).toEqual({ messageId: 'm2', token: 'tok' });

    await continueAnswer(h);
    await act(() => stream.push(token(' e B')));
    const returned = await stop(h);

    expect(returned).toBeNull();
    expect(stream.calls[1].signal?.aborted).toBe(true);
    // Il turno se ne va: a schermo torna la risposta salvata del thread.
    expect(h.result.current.turn).toBeNull();
    // Il server ha già speso il gettone.
    expect(h.result.current.continuable).toBeNull();
    expect(h.result.current.busy).toBe(false);
    // Solo la rilettura della prima risposta: dopo «Ferma» non si rilegge.
    expect(h.reloadThread).toHaveBeenCalledTimes(1);
  });

  it('Ferma non c’è più dopo Complete', async () => {
    const h = renderStream();
    await send(h);
    await act(() => stream.push(token('A')));
    await act(() => stream.push(complete({ answerMessageId: 'm2' })));

    const returned = await stop(h);

    expect(returned).toBeNull();
    expect(stream.calls[0].signal?.aborted).toBe(false);
    expect(h.result.current.turn).toMatchObject({ phase: 'finishing', answer: 'A' });
    expect(h.result.current.busy).toBe(true);
  });

  // -------------------------------------------------------------------------------------------------------------------
  // La fine dello stream
  // -------------------------------------------------------------------------------------------------------------------

  it('a stream chiuso rilegge il thread; il turno se ne va quando il thread contiene answerMessageId', async () => {
    const reload = deferred<ChatThreadDto | null>();
    const h = renderStream({ reload: () => reload.promise });
    await send(h);
    await act(() => stream.push(token('A')));
    await act(() => stream.push(complete({ answerMessageId: 'm2' })));
    await act(() => stream.push(followUp(['Quanti punti vale?', 'E se pareggio?'])));
    await act(() => stream.end());

    // Durante la rilettura il turno resta, finito, e la chat è ancora occupata.
    expect(h.reloadThread).toHaveBeenCalledWith('t1');
    expect(h.result.current.turn).toMatchObject({ phase: 'done', answer: 'A' });
    expect(h.result.current.busy).toBe(true);
    expect(h.result.current.followUps).toEqual(['Quanti punti vale?', 'E se pareggio?']);

    await act(async () => {
      reload.resolve(SAVED_T1);
      await settle();
    });

    expect(h.result.current.turn).toBeNull();
    expect(h.result.current.busy).toBe(false);
    expect(h.result.current.followUps).toEqual(['Quanti punti vale?', 'E se pareggio?']);
  });

  it('senza answerMessageId, o se la rilettura fallisce, il turno resta, finito', async () => {
    // Il thread riletto è cresciuto, ma non contiene la risposta: il conteggio non conta (K1).
    const grown = threadOf('t1', [messageOf('user', 'Q', 'm1'), messageOf('assistant', 'A', 'm9')]);
    const withoutId = renderStream({ reload: async () => grown });
    await send(withoutId);
    await act(() => stream.push(token('A')));
    await act(() => stream.push(complete()));
    await act(() => stream.end());

    expect(withoutId.reloadThread).toHaveBeenCalledWith('t1');
    expect(withoutId.result.current.turn).toMatchObject({
      phase: 'done',
      answer: 'A',
      answerMessageId: null,
    });
    expect(withoutId.result.current.busy).toBe(false);

    const reloadFails = renderStream({ reload: () => Promise.reject(new Error('HTTP 503')) });
    await send(reloadFails);
    await act(() => stream.push(token('A')));
    await act(() => stream.push(complete({ answerMessageId: 'm2' })));
    await act(() => stream.end());

    expect(reloadFails.reloadThread).toHaveBeenCalledWith('t1');
    expect(reloadFails.result.current.turn).toMatchObject({
      phase: 'done',
      answer: 'A',
      answerMessageId: 'm2',
    });
    expect(reloadFails.result.current.busy).toBe(false);
  });

  it('una domanda nuova toglie seguito e Continua della risposta di prima', async () => {
    const h = renderStream();
    await send(h);
    await act(() => stream.push(token('A')));
    await act(() => stream.push(complete({ answerMessageId: 'm2' })));
    await act(() => stream.push(continuationAvailable('tok')));
    await act(() => stream.push(followUp(['F1', 'F2'])));
    await act(() => stream.end());
    expect(h.result.current.followUps).toEqual(['F1', 'F2']);
    expect(h.result.current.continuable).toEqual({ messageId: 'm2', token: 'tok' });

    await send(h, 'Q2');

    expect(h.result.current.followUps).toEqual([]);
    expect(h.result.current.continuable).toBeNull();
    expect(stream.calls[1].request).toStrictEqual({
      gameId: 'g1',
      query: 'Q2',
      chatId: 't1',
      referencesAttached: true,
    });
  });

  // -------------------------------------------------------------------------------------------------------------------
  // Quota e accesso
  // -------------------------------------------------------------------------------------------------------------------

  it('la quota spegne il campo fino a resetsAt, poi lo riaccende', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] });
    vi.setSystemTime(new Date('2026-12-14T22:00:00Z'));
    const h = renderStream();
    await send(h);

    await act(() =>
      stream.push(
        streamError('TIER_LIMIT_EXCEEDED', {
          limitType: 'queries',
          current: 20,
          max: 20,
          upgradeUrl: '/pricing',
          resetsAt: '2026-12-15T00:00:00Z',
        })
      )
    );
    await act(() => stream.end());

    expect(h.result.current.turn).toMatchObject({ phase: 'quota', question: 'Q' });
    expect(h.result.current.quotaUntil).toEqual(new Date('2026-12-15T00:00:00Z'));

    act(() => {
      vi.advanceTimersByTime(2 * HOUR - 1);
    });
    expect(h.result.current.quotaUntil).toEqual(new Date('2026-12-15T00:00:00Z'));

    act(() => {
      vi.advanceTimersByTime(1);
    });
    expect(h.result.current.quotaUntil).toBeNull();
  });

  it('senza resetsAt la quota vale fino alla prossima mezzanotte UTC', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] });
    vi.setSystemTime(new Date('2026-12-14T10:30:00Z'));
    const h = renderStream();
    await send(h);

    await act(() => stream.push(streamError('TIER_LIMIT_EXCEEDED', { current: 20, max: 20 })));
    await act(() => stream.end());

    expect(h.result.current.quotaUntil).toEqual(new Date('2026-12-15T00:00:00Z'));

    act(() => {
      vi.advanceTimersByTime(13.5 * HOUR);
    });
    expect(h.result.current.quotaUntil).toBeNull();
  });

  it('un invio durante la quota non parte', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] });
    vi.setSystemTime(new Date('2026-12-14T22:00:00Z'));
    const h = renderStream();
    await send(h);
    await act(() =>
      stream.push(streamError('TIER_LIMIT_EXCEEDED', { resetsAt: '2026-12-15T00:00:00Z' }))
    );
    await act(() => stream.end());
    expect(h.result.current.quotaUntil).not.toBeNull();

    await send(h, 'Q2');

    expect(stream.calls).toHaveLength(1);
    expect(api.chat.createThread).toHaveBeenCalledTimes(1);
    expect(h.result.current.turn).toMatchObject({ phase: 'quota', question: 'Q' });
    expect(h.result.current.busy).toBe(false);
  });

  it('un rifiuto che cambia l’accesso chiede di rileggere le regole', async () => {
    const h = renderStream();
    await send(h);

    await act(() => stream.push(streamError('DOCUMENT_PROCESSING')));
    await act(() => stream.end());

    expect(h.onAccessChanged).toHaveBeenCalledTimes(1);
    expect(h.result.current.turn).toMatchObject({
      phase: 'failed',
      errorCode: 'DOCUMENT_PROCESSING',
    });
  });

  // -------------------------------------------------------------------------------------------------------------------
  // «Continua»
  // -------------------------------------------------------------------------------------------------------------------

  it('Continua chiede col gettone e col thread, a domanda vuota', async () => {
    const h = renderStream();
    await answerCutShort(h);

    expect(h.result.current.turn).toBeNull();
    expect(h.result.current.continuable).toEqual({ messageId: 'm2', token: 'tok' });

    await continueAnswer(h);

    expect(stream.calls).toHaveLength(2);
    expect(stream.calls[1].request).toStrictEqual({
      gameId: 'g1',
      query: '',
      chatId: 't1',
      continuationToken: 'tok',
      referencesAttached: true,
    });
    // La continuazione parte dalla risposta salvata, com'è a schermo.
    expect(h.result.current.turn).toMatchObject({
      kind: 'continuation',
      baseMessageId: 'm2',
      baseAnswer: 'A',
      phase: 'searching',
    });
    expect(h.result.current.busy).toBe(true);
  });

  it('una continuazione arrivata al Complete offre solo il gettone nuovo', async () => {
    const h = renderStream({
      reload: async () =>
        threadOf('t1', [messageOf('user', 'Q', 'm1'), messageOf('assistant', 'A e B', 'm2')]),
    });
    await answerCutShort(h);

    await continueAnswer(h);
    await act(() => stream.push(token(' e B')));
    await act(() => stream.push(complete({ answerMessageId: 'm2' })));
    await act(() => stream.push(continuationAvailable('tok2')));
    await act(() => stream.end());

    expect(h.result.current.continuable).toEqual({ messageId: 'm2', token: 'tok2' });
    expect(h.result.current.turn).toBeNull();

    await continueAnswer(h);
    expect(stream.calls[2].request.continuationToken).toBe('tok2');
    expect(h.result.current.turn).toMatchObject({ baseAnswer: 'A e B' });
    await act(() => stream.push(token(' e C')));
    await act(() => stream.push(complete({ answerMessageId: 'm2' })));
    await act(() => stream.end());

    // Il gettone è stato speso, e la risposta non è più tagliata.
    expect(h.result.current.continuable).toBeNull();
  });

  it('senza answerMessageId non c’è Continua (C-11)', async () => {
    const h = renderStream();
    await send(h);
    await act(() => stream.push(token('A')));
    await act(() => stream.push(complete()));
    await act(() => stream.push(continuationAvailable('tok')));
    await act(() => stream.end());

    expect(h.result.current.turn).toMatchObject({ phase: 'done', continuationToken: 'tok' });
    expect(h.result.current.continuable).toBeNull();
  });

  it('CONTINUATION_INVALID toglie Continua', async () => {
    const h = renderStream();
    await answerCutShort(h);

    await continueAnswer(h);
    await act(() => stream.push(streamError(CONTINUATION_INVALID)));
    await act(() => stream.end());

    expect(h.result.current.continuable).toBeNull();
    expect(h.result.current.turn).toMatchObject({
      kind: 'continuation',
      phase: 'failed',
      errorCode: CONTINUATION_INVALID,
      baseAnswer: 'A',
    });
  });

  it('Continua rifiutato dal gateway prima del primo token: Continua resta', async () => {
    const h = renderStream();
    await answerCutShort(h);

    await continueAnswer(h);
    await act(() => stream.push(streamError('AI_PROVIDER_UNAVAILABLE')));
    await act(() => stream.end());

    expect(h.result.current.turn).toMatchObject({
      kind: 'continuation',
      phase: 'failed',
      errorCode: 'AI_PROVIDER_UNAVAILABLE',
    });
    // Il gateway che rifiuta prima del primo token rende il gettone (#4389).
    expect(h.result.current.continuable).toEqual({ messageId: 'm2', token: 'tok' });
  });

  // `IsGatewayRefusal` di `AiEndpoints`: il server rende il gettone solo per questi codici, prima del primo token.
  it.each(['AI_BUDGET_DAILY_EXHAUSTED', 'AI_BUDGET_UNAVAILABLE', 'AI_MODEL_NOT_IN_CATALOG'])(
    'Continua rifiutato con %s prima del primo token: il server rende il gettone, Continua resta',
    async code => {
      const h = renderStream();
      await answerCutShort(h);

      await continueAnswer(h);
      await act(() => stream.push(streamError(code)));
      await act(() => stream.end());

      expect(h.result.current.turn).toMatchObject({ phase: 'failed', errorCode: code });
      expect(h.result.current.continuable).toEqual({ messageId: 'm2', token: 'tok' });
    }
  );

  it.each(['INTERNAL_ERROR', 'DOCUMENTS_FAILED'])(
    'Continua rifiutato con %s: il gettone è speso, niente Continua',
    async code => {
      const h = renderStream();
      await answerCutShort(h);

      await continueAnswer(h);
      await act(() => stream.push(streamError(code)));
      await act(() => stream.end());

      expect(h.result.current.turn).toMatchObject({ phase: 'failed', errorCode: code });
      // Un altro tocco riceverebbe CONTINUATION_INVALID: il pulsante non si offre.
      expect(h.result.current.continuable).toBeNull();
    }
  );

  it('mentre Continua è in corso non c’è Continua, nemmeno al Complete', async () => {
    const h = renderStream({
      reload: async () =>
        threadOf('t1', [messageOf('user', 'Q', 'm1'), messageOf('assistant', 'A e B', 'm2')]),
    });
    await answerCutShort(h);

    await continueAnswer(h);
    expect(h.result.current.continuable).toBeNull();
    await act(() => stream.push(token(' e B')));
    await act(() => stream.push(complete({ answerMessageId: 'm2' })));
    // Il Complete della continuazione porta l'id della risposta di base: il vecchio gettone non deve tornare a offrirsi.
    expect(h.result.current.turn).toMatchObject({ phase: 'finishing', answerMessageId: 'm2' });
    expect(h.result.current.continuable).toBeNull();

    await act(() => stream.end());
    expect(h.result.current.continuable).toBeNull();
  });

  it('Continua interrotto dopo del testo: il gettone è speso, niente Continua', async () => {
    const h = renderStream();
    await answerCutShort(h);

    await continueAnswer(h);
    await act(() => stream.push(token(' e B')));
    await act(() => stream.end());

    expect(h.result.current.turn).toMatchObject({
      kind: 'continuation',
      phase: 'interrupted',
      answer: 'A e B',
    });
    expect(h.result.current.continuable).toBeNull();
  });

  it('Continua dopo una rilettura fallita parte dal testo a schermo', async () => {
    const h = renderStream({ reload: () => Promise.reject(new Error('HTTP 503')) });
    await answerCutShort(h);
    // Il thread a schermo è quello creato, ancora vuoto: la risposta c'è solo nel turno.
    expect(h.result.current.turn).toMatchObject({
      phase: 'done',
      answer: 'A',
      answerMessageId: 'm2',
    });

    await continueAnswer(h);

    expect(h.result.current.turn).toMatchObject({
      kind: 'continuation',
      baseMessageId: 'm2',
      baseAnswer: 'A',
    });
  });

  it('Continua non partito: Continua resta', async () => {
    const h = renderStream();
    await answerCutShort(h);

    await continueAnswer(h);
    await act(() => stream.fail(new TypeError('Failed to fetch')));

    expect(h.result.current.turn).toMatchObject({
      kind: 'continuation',
      phase: 'failed',
      errorMessage: QA_CONTINUATION_FAILED_MESSAGE,
    });
    expect(h.result.current.continuable).toEqual({ messageId: 'm2', token: 'tok' });
    expect(h.result.current.busy).toBe(false);
  });

  // -------------------------------------------------------------------------------------------------------------------
  // «Riprova», reset e smontaggio
  // -------------------------------------------------------------------------------------------------------------------

  it('Riprova rifà la stessa domanda', async () => {
    const h = renderStream();
    await send(h);
    await act(() => stream.push(streamError('INTERNAL_ERROR')));
    await act(() => stream.end());
    expect(h.result.current.turn).toMatchObject({
      phase: 'failed',
      errorMessage: QA_GENERIC_FAILURE_MESSAGE,
    });

    await act(async () => {
      h.result.current.retry();
      await settle();
    });

    expect(stream.calls).toHaveLength(2);
    expect(stream.calls[1].request).toStrictEqual({
      gameId: 'g1',
      query: 'Q',
      chatId: 't1',
      referencesAttached: true,
    });
    expect(api.chat.createThread).toHaveBeenCalledTimes(1);
    expect(h.result.current.turn).toMatchObject({ question: 'Q', phase: 'searching' });
    // Un guasto qualsiasi non fa rileggere le regole.
    expect(h.onAccessChanged).not.toHaveBeenCalled();
  });

  it('Riprova dopo un Continua interrotto rifà la domanda che precede la risposta nel thread', async () => {
    const h = renderStream();
    await answerCutShort(h);
    await continueAnswer(h);
    await act(() => stream.push(token(' e B')));
    await act(() => stream.end());
    expect(h.result.current.turn).toMatchObject({ kind: 'continuation', phase: 'interrupted' });

    await act(async () => {
      h.result.current.retry();
      await settle();
    });

    expect(stream.calls).toHaveLength(3);
    expect(stream.calls[2].request).toStrictEqual({
      gameId: 'g1',
      query: 'Q',
      chatId: 't1',
      referencesAttached: true,
    });
    expect(h.result.current.turn).toMatchObject({
      kind: 'question',
      question: 'Q',
      phase: 'searching',
    });
  });

  it('una domanda troppo corta (INVALID_QUERY) torna a chi la rimette nel campo; un altro rifiuto no', async () => {
    const h = renderStream();
    await send(h, 'ok');
    await act(() => stream.push(streamError('INVALID_QUERY')));
    await act(() => stream.end());

    expect(h.onQuestionReturned).toHaveBeenCalledTimes(1);
    expect(h.onQuestionReturned).toHaveBeenCalledWith('ok');
    expect(h.result.current.turn).toMatchObject({ phase: 'failed', errorCode: 'INVALID_QUERY' });
    expect(h.result.current.busy).toBe(false);

    await send(h, 'Q2');
    await act(() => stream.push(streamError('INTERNAL_ERROR')));
    await act(() => stream.end());
    expect(h.onQuestionReturned).toHaveBeenCalledTimes(1);
  });

  it('un callback di chi ospita la chat che lancia non la lascia occupata', async () => {
    const h = renderStream();
    h.onThreadCreated.mockImplementation(() => {
      throw new Error('router.replace non riuscito');
    });

    await send(h);

    expect(api.chat.createThread).toHaveBeenCalledTimes(1);
    expect(stream.calls).toHaveLength(0);
    expect(h.result.current.busy).toBe(false);
    expect(h.result.current.turn).toMatchObject({
      kind: 'question',
      question: 'Q',
      phase: 'failed',
      errorMessage: QA_GENERIC_FAILURE_MESSAGE,
    });
  });

  it('reset dimentica il thread creato dal primo invio: dopo, una domanda ne crea uno nuovo', async () => {
    vi.mocked(api.chat.createThread)
      .mockResolvedValueOnce(threadOf('t1'))
      .mockResolvedValueOnce(threadOf('t2'));
    // Il genitore non adotta il thread: la chat lo ricorda solo dal primo invio.
    const h = renderStream({ adopt: false });
    await send(h);
    await act(() => stream.end());

    // Senza reset, la domanda dopo resta nel thread creato.
    await send(h, 'Q2');
    await act(() => stream.end());
    expect(api.chat.createThread).toHaveBeenCalledTimes(1);
    expect(stream.calls[1].request.chatId).toBe('t1');

    await act(async () => {
      h.result.current.reset();
      await settle();
    });
    await send(h, 'Q3');

    expect(api.chat.createThread).toHaveBeenCalledTimes(2);
    expect(stream.calls[2].request).toStrictEqual({
      gameId: 'g1',
      query: 'Q3',
      chatId: 't2',
      referencesAttached: true,
    });
  });

  it('reset annulla lo stream e azzera turno, seguito e Continua', async () => {
    const h = renderStream();
    await send(h);
    await act(() => stream.push(token('A')));
    await act(() => stream.push(complete({ answerMessageId: 'm2' })));
    await act(() => stream.push(continuationAvailable('tok')));
    await act(() => stream.push(followUp(['F1'])));
    await act(() => stream.end());
    await continueAnswer(h);
    expect(h.result.current.followUps).toEqual(['F1']);

    await act(async () => {
      h.result.current.reset();
      await settle();
    });

    expect(stream.calls[1].signal?.aborted).toBe(true);
    expect(h.result.current.turn).toBeNull();
    expect(h.result.current.followUps).toEqual([]);
    expect(h.result.current.continuable).toBeNull();
    expect(h.result.current.busy).toBe(false);
  });

  it('lo smontaggio annulla la richiesta in corso', async () => {
    const h = renderStream();
    await send(h);
    expect(stream.calls[0].signal?.aborted).toBe(false);

    h.unmount();

    expect(stream.calls[0].signal?.aborted).toBe(true);
  });
});
