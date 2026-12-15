/**
 * @vitest-environment jsdom
 *
 * AnswerRating — «utile» e «non utile» sotto una risposta salvata (#5367, tappa 3 di #5297, compito C16, D14). Mockup
 * approvato: admin-mockups/design_files/page-game-chat.html (state-01, :343).
 *
 * La valutazione vive nella sessione: nessuna lettura la restituisce (decisione dell'utente del 2026-12-14, «Da
 * verificare» 3), quindi conta solo ciò che il server ha confermato. Il client è finto (`@/lib/api`).
 *
 * Montata com'è nella chat: lo stato in chi monta l'elenco (`useAnswerRatings`), i pulsanti nella bolla. Che la
 * valutazione regga al rimontaggio della bolla lo prova ChatTranscript.test.tsx.
 */

import { act, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { AnswerRating, useAnswerRatings } from '../AnswerRating';

const submitKbFeedback = vi.hoisted(() => vi.fn());
vi.mock('@/lib/api', () => ({ api: { knowledgeBase: { submitKbFeedback } } }));

beforeEach(() => {
  submitKbFeedback.mockReset();
});

/** Le risposte salvate del thread t1, ognuna coi suoi pulsanti, e una sola raccolta di valutazioni sopra. */
function Ratings({ messageIds }: { readonly messageIds: readonly string[] }) {
  const ratings = useAnswerRatings('g1');
  return (
    <>
      {messageIds.map(messageId => (
        <section key={messageId} aria-label={messageId}>
          <AnswerRating
            rated={ratings.ratedOf(messageId)}
            onRate={outcome => ratings.rate({ threadId: 't1', messageId }, outcome)}
          />
        </section>
      ))}
    </>
  );
}

function renderRating() {
  render(<Ratings messageIds={['m2']} />);
  return {
    helpful: screen.getByRole('button', { name: 'Risposta utile' }),
    notHelpful: screen.getByRole('button', { name: 'Risposta non utile' }),
  };
}

describe('AnswerRating', () => {
  it('utile: manda il feedback del messaggio salvato e dice «Grazie!»', async () => {
    submitKbFeedback.mockResolvedValue(undefined);
    const user = userEvent.setup();
    const { helpful, notHelpful } = renderRating();
    expect(helpful).toHaveAttribute('aria-pressed', 'false');
    expect(notHelpful).toHaveAttribute('aria-pressed', 'false');

    await user.click(helpful);

    expect(submitKbFeedback).toHaveBeenCalledWith('g1', {
      chatSessionId: 't1',
      messageId: 'm2',
      outcome: 'helpful',
    });
    expect(await screen.findByText('Grazie!')).toBeInTheDocument();
    expect(helpful).toHaveAttribute('aria-pressed', 'true');
    expect(notHelpful).toHaveAttribute('aria-pressed', 'false');

    // Un secondo tocco sulla stessa valutazione non rimanda: ogni POST aggiunge una riga (#5377).
    await user.click(helpful);
    expect(submitKbFeedback).toHaveBeenCalledTimes(1);
  });

  it('non utile manda not_helpful, e prende il posto di utile', async () => {
    submitKbFeedback.mockResolvedValue(undefined);
    const user = userEvent.setup();
    const { helpful, notHelpful } = renderRating();
    await user.click(helpful);
    await screen.findByText('Grazie!');

    await user.click(notHelpful);

    expect(submitKbFeedback).toHaveBeenLastCalledWith('g1', {
      chatSessionId: 't1',
      messageId: 'm2',
      outcome: 'not_helpful',
    });
    await vi.waitFor(() => expect(notHelpful).toHaveAttribute('aria-pressed', 'true'));
    expect(helpful).toHaveAttribute('aria-pressed', 'false');
  });

  it('se il feedback fallisce nessuna voce resta premuta e niente «Grazie!»', async () => {
    let fail: (error: unknown) => void = () => {};
    submitKbFeedback.mockReturnValue(
      new Promise((_resolve, reject) => {
        fail = reject;
      })
    );
    const user = userEvent.setup();
    const { helpful, notHelpful } = renderRating();

    await user.click(helpful);
    // La risposta del server arriva qui: dopo, lo stato è quello definitivo.
    await act(async () => {
      fail(new Error('500'));
    });

    expect(helpful).toHaveAttribute('aria-pressed', 'false');
    expect(notHelpful).toHaveAttribute('aria-pressed', 'false');
    expect(screen.queryByText('Grazie!')).not.toBeInTheDocument();

    // La valutazione non è persa: si può ritoccare.
    submitKbFeedback.mockResolvedValue(undefined);
    await user.click(helpful);
    expect(submitKbFeedback).toHaveBeenCalledTimes(2);
    expect(await screen.findByText('Grazie!')).toBeInTheDocument();
  });

  it('ogni risposta ha la sua valutazione: un invio in corso su una non ferma l’altra', async () => {
    let confirm: () => void = () => {};
    submitKbFeedback.mockReturnValueOnce(
      new Promise<void>(resolve => {
        confirm = resolve;
      })
    );
    submitKbFeedback.mockResolvedValue(undefined);
    const user = userEvent.setup();
    render(<Ratings messageIds={['m2', 'm4']} />);
    const first = within(screen.getByRole('region', { name: 'm2' }));
    const second = within(screen.getByRole('region', { name: 'm4' }));

    await user.click(first.getByRole('button', { name: 'Risposta utile' }));
    await user.click(second.getByRole('button', { name: 'Risposta non utile' }));

    expect(submitKbFeedback).toHaveBeenCalledTimes(2);
    expect(submitKbFeedback).toHaveBeenLastCalledWith('g1', {
      chatSessionId: 't1',
      messageId: 'm4',
      outcome: 'not_helpful',
    });
    expect(await second.findByText('Grazie!')).toBeInTheDocument();
    expect(first.getByRole('button', { name: 'Risposta utile' })).toHaveAttribute(
      'aria-pressed',
      'false'
    );
    expect(first.queryByText('Grazie!')).not.toBeInTheDocument();

    await act(async () => {
      confirm();
    });
    expect(first.getByRole('button', { name: 'Risposta utile' })).toHaveAttribute(
      'aria-pressed',
      'true'
    );
    expect(second.getByRole('button', { name: 'Risposta utile' })).toHaveAttribute(
      'aria-pressed',
      'false'
    );
    // La conferma di m2 arriva dopo quella di m4, e non se la porta via.
    expect(second.getByRole('button', { name: 'Risposta non utile' })).toHaveAttribute(
      'aria-pressed',
      'true'
    );
    expect(second.getByText('Grazie!')).toBeInTheDocument();
  });

  it('con l’invio in volo, altri tocchi sulla stessa risposta non mandano niente, nemmeno sull’altra voce', async () => {
    let confirm: () => void = () => {};
    submitKbFeedback.mockReturnValueOnce(
      new Promise<void>(resolve => {
        confirm = resolve;
      })
    );
    const user = userEvent.setup();
    const { helpful, notHelpful } = renderRating();

    await user.click(helpful);
    await user.click(helpful);
    await user.click(notHelpful);
    expect(submitKbFeedback).toHaveBeenCalledTimes(1);

    await act(async () => {
      confirm();
    });
    expect(helpful).toHaveAttribute('aria-pressed', 'true');
    expect(notHelpful).toHaveAttribute('aria-pressed', 'false');
    expect(screen.getByText('Grazie!')).toBeInTheDocument();
  });
});

/**
 * La conferma del server può arrivare a elenco smontato (un'altra pagina): lo stato allora non si tocca. Con React 19
 * un `setState` dopo lo smontaggio non avvisa, quindi si guarda ciò che fa sempre: per scegliere la priorità
 * dell'aggiornamento React legge `window.event`. Contano solo le letture col codice dell'app nello stack, come in
 * `login/__tests__/_content.test.tsx` (#4134); le due direzioni tengono onesto il rilevatore su questo stesso invio.
 */
describe('AnswerRating — la conferma a elenco smontato', () => {
  let originalWindowEvent: PropertyDescriptor | undefined;

  /** Un frame del codice dell'app: sotto `src/`, non un test, non il getter qui sotto. */
  const isAppFrame = (frame: string) =>
    /[\\/]src[\\/]/.test(frame) &&
    !/__tests__/.test(frame) &&
    !frame.includes('node_modules') &&
    !frame.includes('readWindowEvent');

  function watchReadsOfWindowEvent() {
    const stacks: string[] = [];
    originalWindowEvent = Object.getOwnPropertyDescriptor(window, 'event');
    Object.defineProperty(window, 'event', {
      configurable: true,
      get: function readWindowEvent() {
        const limit = Error.stackTraceLimit;
        Error.stackTraceLimit = 50;
        try {
          stacks.push(new Error('window.event').stack ?? '');
        } finally {
          Error.stackTraceLimit = limit;
        }
        return undefined;
      },
    });
    return {
      requestedByTheApp: () => stacks.filter(stack => stack.split('\n').some(isAppFrame)),
    };
  }

  /** Un invio di «utile» su m2 rimasto in volo, e chi lo conclude. */
  async function rateInFlight() {
    let confirm: () => void = () => {};
    submitKbFeedback.mockReturnValueOnce(
      new Promise<void>(resolve => {
        confirm = resolve;
      })
    );
    const view = render(<Ratings messageIds={['m2']} />);
    await userEvent.setup().click(screen.getByRole('button', { name: 'Risposta utile' }));
    expect(submitKbFeedback).toHaveBeenCalledTimes(1);
    return { ...view, confirm: () => confirm() };
  }

  const settle = () => new Promise(resolve => setTimeout(resolve, 0));

  afterEach(() => {
    delete (window as unknown as { event?: unknown }).event;
    if (originalWindowEvent) {
      Object.defineProperty(window, 'event', originalWindowEvent);
      originalWindowEvent = undefined;
    }
  });

  it('a elenco montato la conferma aggiorna lo stato, e il rilevatore lo vede', async () => {
    const { confirm } = await rateInFlight();
    const reads = watchReadsOfWindowEvent();

    await act(async () => {
      confirm();
      await settle();
    });

    expect(reads.requestedByTheApp().length).toBeGreaterThanOrEqual(1);
    expect(screen.getByText('Grazie!')).toBeInTheDocument();
  });

  it('a elenco smontato la conferma non chiede nessun aggiornamento', async () => {
    const { confirm, unmount } = await rateInFlight();
    unmount();
    const reads = watchReadsOfWindowEvent();

    confirm();
    await settle();

    expect(reads.requestedByTheApp()).toEqual([]);
  });
});
