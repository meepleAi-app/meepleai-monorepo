/**
 * @vitest-environment jsdom
 *
 * AnswerBubble — la bolla di una risposta (#5367, tappa 3 di #5297, compito C16). Mockup approvato:
 * admin-mockups/design_files/page-game-chat.html (`.ai`, `.ai.miss` :116; state-04 mentre scrive, state-08 la risposta
 * interrotta).
 *
 * Il bordo tratteggiato (C-7) è l'unico segno, uguale dal vivo e riaprendo il thread, di una risposta senza riferimenti:
 * `GroundingStatus` non si salva. Vale solo per una risposta finita (`finished`: salvata, o turno chiuso); quale turno è
 * finito lo decide chi monta la bolla (ChatTranscript.test.tsx).
 */

import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import { AnswerBubble, type AnswerBubbleProps } from '../AnswerBubble';

vi.mock('@/lib/api', () => ({ api: { knowledgeBase: { submitKbFeedback: vi.fn() } } }));

const PDF_A = '3f2b8c1e-5a4d-4e6f-8a9b-0c1d2e3f4a5b';

function bubble(overrides: Partial<AnswerBubbleProps> = {}) {
  return (
    <AnswerBubble
      content="Al massimo cinque."
      references={[]}
      rating={null}
      referenceNames={new Map([[PDF_A, 'Regolamento (IT)']])}
      openReference={null}
      onOpenReference={vi.fn()}
      writing={false}
      finished={false}
      continuation={null}
      notice={null}
      {...overrides}
    />
  );
}

const answer = () => screen.getByRole('article', { name: 'Risposta' });

describe('AnswerBubble', () => {
  it('una risposta finita senza riferimenti è tratteggiata', () => {
    const { rerender } = render(bubble({ finished: true }));
    expect(answer()).toHaveAttribute('data-grounded', 'false');
    expect(answer()).toHaveAttribute('data-role', 'agent');

    rerender(bubble({ finished: true, references: [{ pdfId: PDF_A, page: 9 }] }));
    expect(answer()).toHaveAttribute('data-grounded', 'true');
  });

  it('il testo non mostra i segni di pagina: i riferimenti sono sotto (#5408)', () => {
    render(
      bubble({
        finished: true,
        content: '- Si scartano le carte in più [Page 9].\n- Poi si pesca [Pagina 11][Page 12].',
        references: [{ pdfId: PDF_A, page: 9 }],
      })
    );

    expect(answer()).not.toHaveTextContent(/\[pag/i);
    expect(screen.getByText('Si scartano le carte in più.')).toBeInTheDocument();
    expect(screen.getByText('Poi si pesca.')).toBeInTheDocument();
  });

  it('mentre scrive, un segno di pagina ancora aperto in fondo non si vede (#5408)', () => {
    render(bubble({ writing: true, content: 'Si pescano due carte [Pag' }));

    expect(answer()).toHaveTextContent('Si pescano due carte');
    expect(answer()).not.toHaveTextContent('[');
  });

  it('mentre scrive solo un segno di pagina, la bolla cerca ancora nel manuale (#5408)', () => {
    render(bubble({ writing: true, content: '[Page 3]' }));

    expect(screen.getByText('Cerco nel manuale…')).toBeInTheDocument();
  });

  it('mentre scrive la risposta non è tratteggiata', () => {
    render(bubble({ writing: true, content: 'Al massimo' }));

    expect(answer()).not.toHaveAttribute('data-grounded', 'false');
  });

  it('il riferimento aperto è premuto: stesso PDF e stessa pagina', () => {
    const references = [
      { pdfId: PDF_A, page: 9 },
      { pdfId: PDF_A, page: 14 },
    ];
    render(bubble({ finished: true, references, openReference: { pdfId: PDF_A, page: 14 } }));

    expect(screen.getByRole('button', { name: 'Regolamento (IT) · p. 9' })).toHaveAttribute(
      'aria-pressed',
      'false'
    );
    expect(screen.getByRole('button', { name: 'Regolamento (IT) · p. 14' })).toHaveAttribute(
      'aria-pressed',
      'true'
    );
  });

  it('una risposta interrotta non è tratteggiata', () => {
    render(
      bubble({
        content: 'All’inizio del round il primo giocatore mette all’asta una carta porto.',
        notice: <p>Risposta incompleta</p>,
      })
    );

    expect(answer()).not.toHaveAttribute('data-grounded', 'false');
    expect(answer()).toHaveTextContent('Risposta incompleta');
  });
});
