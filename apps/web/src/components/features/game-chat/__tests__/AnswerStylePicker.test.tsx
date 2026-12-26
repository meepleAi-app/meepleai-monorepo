/**
 * @vitest-environment jsdom
 *
 * AnswerStylePicker — lo stile delle risposte di una conversazione (#5367, tappa 3 di #5297, compito C15). Mockup
 * approvato: admin-mockups/design_files/page-game-chat.html (state-03-thread-controls: «Stile: Auto ▾» nel campo, e il
 * menu «Stile delle risposte · vale per questa conversazione» con le tre scelte e le loro descrizioni).
 */

import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';

import {
  ANSWER_INTENT_DESCRIPTIONS,
  ANSWER_INTENT_LABELS,
  ANSWER_INTENTS,
  type AnswerIntent,
} from '@/lib/chat/answer-intent';

import { AnswerStylePicker } from '../AnswerStylePicker';

function renderPicker(overrides: Partial<{ value: AnswerIntent; disabled: boolean }> = {}) {
  const onChange = vi.fn();
  render(<AnswerStylePicker value="auto" disabled={false} onChange={onChange} {...overrides} />);
  return { onChange, user: userEvent.setup() };
}

describe('AnswerStylePicker', () => {
  it('lo stile si legge «Stile: Auto»', () => {
    renderPicker();
    expect(screen.getByRole('button', { name: 'Stile: Auto' })).toBeInTheDocument();
  });

  it.each(ANSWER_INTENTS)('il pulsante dice lo stile scelto: %s', intent => {
    renderPicker({ value: intent });
    expect(
      screen.getByRole('button', { name: `Stile: ${ANSWER_INTENT_LABELS[intent]}` })
    ).toBeInTheDocument();
  });

  it('aperto: il gruppo «Stile delle risposte», la sua intestazione e le tre scelte con le descrizioni', async () => {
    const { user } = renderPicker();
    await user.click(screen.getByRole('button', { name: 'Stile: Auto' }));

    const group = await screen.findByRole('group', { name: 'Stile delle risposte' });
    expect(
      screen.getByText('Stile delle risposte · vale per questa conversazione')
    ).toBeInTheDocument();

    const radios = within(group).getAllByRole('menuitemradio');
    expect(radios).toHaveLength(ANSWER_INTENTS.length);
    ANSWER_INTENTS.forEach((intent, i) => {
      expect(radios[i]).toHaveTextContent(ANSWER_INTENT_LABELS[intent]);
      expect(radios[i]).toHaveTextContent(ANSWER_INTENT_DESCRIPTIONS[intent]);
    });
  });

  it('lo stile in uso è quello segnato', async () => {
    const { user } = renderPicker({ value: 'tutor' });
    await user.click(screen.getByRole('button', { name: 'Stile: Tutor' }));

    expect(await screen.findByRole('menuitemradio', { name: /^Tutor/ })).toBeChecked();
    expect(screen.getByRole('menuitemradio', { name: /^Auto/ })).not.toBeChecked();
    expect(screen.getByRole('menuitemradio', { name: /^Risposta secca/ })).not.toBeChecked();
  });

  it('la scelta passa a onChange', async () => {
    const { user, onChange } = renderPicker();
    await user.click(screen.getByRole('button', { name: 'Stile: Auto' }));
    await user.click(await screen.findByRole('menuitemradio', { name: /^Risposta secca/ }));

    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange).toHaveBeenCalledWith('secca');
  });

  it('scegliere lo stile già in uso non chiama onChange', async () => {
    const { user, onChange } = renderPicker({ value: 'tutor' });
    await user.click(screen.getByRole('button', { name: 'Stile: Tutor' }));
    await user.click(await screen.findByRole('menuitemradio', { name: /^Tutor/ }));

    expect(onChange).not.toHaveBeenCalled();
  });

  it('con le frecce e Invio si sceglie senza il mouse', async () => {
    const { user, onChange } = renderPicker();
    screen.getByRole('button', { name: 'Stile: Auto' }).focus();
    await user.keyboard('{Enter}');
    await screen.findByRole('group', { name: 'Stile delle risposte' });
    await user.keyboard('{ArrowDown}{Enter}');

    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange).toHaveBeenCalledWith('tutor');
  });

  it('spento: il pulsante è disabilitato e non apre il menu', async () => {
    const { user } = renderPicker({ disabled: true });
    const trigger = screen.getByRole('button', { name: 'Stile: Auto' });

    expect(trigger).toBeDisabled();
    await user.click(trigger);
    expect(screen.queryByRole('group', { name: 'Stile delle risposte' })).not.toBeInTheDocument();
  });

  // Tema scuro: `text-muted-foreground` su `bg-muted` faceva 4,43:1, sotto il 4,5:1 di WCAG 1.4.3 (la stessa coppia di
  // ManualReferenceButton, D16); da #5396 fa 5,01:1. jsdom non calcola i contrasti, quindi si fissa la coppia: dove
  // il fondo diventa `bg-muted`, in hover e da aperto, il testo prende il colore pieno, che segnala lo stato.
  it('in hover e da aperto il fondo è muted, e il testo non è attenuato', async () => {
    const { user } = renderPicker();
    const trigger = screen.getByRole('button', { name: 'Stile: Auto' });
    expect(trigger).toHaveClass('text-muted-foreground', 'hover:bg-muted', 'hover:text-foreground');

    await user.click(trigger);
    await screen.findByRole('group', { name: 'Stile delle risposte' });

    expect(trigger).toHaveAttribute('data-state', 'open');
    expect(trigger).toHaveClass('data-[state=open]:bg-muted', 'data-[state=open]:text-foreground');
  });

  // #5441: la voce evidenziata (dal mouse o dalle frecce: Radix le dà il fuoco) prende `focus:bg-accent` e
  // `focus:text-accent-foreground`, ma la descrizione aveva una classe sua e restava `text-muted-foreground` sull'accento:
  // 1,22:1 nel chiaro, 1,54:1 nello scuro. jsdom non calcola i contrasti, quindi si fissa la coppia: la descrizione
  // prende `accent-foreground` alla stessa condizione per cui la voce prende `accent`, cioè il fuoco della voce.
  it.each(ANSWER_INTENTS)(
    'evidenziata, la descrizione di %s segue il colore della voce, non resta attenuata sull’accento',
    async intent => {
      const { user } = renderPicker();
      await user.click(screen.getByRole('button', { name: 'Stile: Auto' }));
      await screen.findByRole('group', { name: 'Stile delle risposte' });

      const description = screen.getByText(ANSWER_INTENT_DESCRIPTIONS[intent]);
      const item = description.closest('[role="menuitemradio"]');
      expect(item).not.toBeNull();
      expect(item).toHaveClass('group', 'focus:bg-accent');
      expect(description).toHaveClass(
        'text-muted-foreground',
        'group-focus:text-accent-foreground'
      );
    }
  );

  it('il bersaglio è alto almeno 44 px', () => {
    renderPicker();
    expect(screen.getByRole('button', { name: 'Stile: Auto' })).toHaveClass('min-h-11');
  });
});
