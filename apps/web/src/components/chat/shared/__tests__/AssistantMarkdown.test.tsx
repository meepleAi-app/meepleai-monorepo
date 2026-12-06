/**
 * AssistantMarkdown (#4202) — la risposta dell'assistente in Markdown, con le cautele di #4988.
 *
 * Il contratto vale per ogni superficie che lo usa (bolla di ChatThreadView, ChatMobile, pannello a
 * scomparsa, chat-in-game): la risposta è output del modello, nutrito da regolamenti caricati dagli
 * utenti, quindi niente HTML interpretato, niente immagini caricate, link senza referrer né opener.
 */

import { render } from '@testing-library/react';
import { describe, expect, it } from 'vitest';

import { AssistantMarkdown } from '../AssistantMarkdown';

function rendered(content: string, className?: string): HTMLElement {
  const { container } = render(<AssistantMarkdown content={content} className={className} />);
  return container.firstElementChild as HTMLElement;
}

describe('AssistantMarkdown (#4202)', () => {
  it('rende grassetto ed elenchi', () => {
    const answer = rendered('**Risposta:** due casi.\n\n- primo\n- secondo\n\n1. uno\n2. due');

    expect(answer.querySelector('strong')).toHaveTextContent('Risposta:');
    expect(answer.querySelectorAll('ul > li')).toHaveLength(2);
    expect(answer.querySelectorAll('ol > li')).toHaveLength(2);
    expect(answer.textContent).not.toContain('**');
  });

  it("non carica un'immagine Markdown: ne mostra il testo alternativo", () => {
    const answer = rendered(
      'Vedi ![schema del mercato](https://evil.example/x.png?q=segreto) qui.'
    );

    expect(answer.querySelector('img')).toBeNull();
    expect(answer).toHaveTextContent('Vedi schema del mercato qui.');
  });

  it("non interpreta l'HTML nel testo", () => {
    const answer = rendered('Vedi <img src="x" alt="iniettata"> la <b>pagina</b> 3.');

    expect(answer.querySelector('img')).toBeNull();
    expect(answer.querySelector('b')).toBeNull();
  });

  it('apre i link in una scheda nuova, senza referrer né opener', () => {
    const link = rendered(
      'Il [regolamento](https://example.com/azul.pdf) lo spiega.'
    ).querySelector('a');

    expect(link).toHaveAttribute('href', 'https://example.com/azul.pdf');
    expect(link).toHaveAttribute('target', '_blank');
    expect(link?.getAttribute('rel')?.split(' ')).toEqual(
      expect.arrayContaining(['noopener', 'noreferrer', 'nofollow'])
    );
  });

  it('dichiara gli stili degli elenchi: le classi prose-* non hanno effetto senza il plugin typography', () => {
    const answer = rendered('- uno', 'text-base leading-relaxed');

    for (const cls of [
      '[&_ul]:list-disc',
      '[&_ul]:pl-5',
      '[&_ol]:list-decimal',
      '[&_ol]:pl-5',
      '[&_p]:my-1.5',
      'text-base',
      'leading-relaxed',
    ]) {
      expect(answer).toHaveClass(cls);
    }
  });
});
