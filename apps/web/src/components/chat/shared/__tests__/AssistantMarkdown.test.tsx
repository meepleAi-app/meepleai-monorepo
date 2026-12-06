/**
 * AssistantMarkdown (#4202) — la risposta dell'assistente in Markdown, con le cautele di #4988.
 *
 * Il contratto vale per ogni superficie che lo usa (bolla di ChatThreadView, ChatMobile, pannello a
 * scomparsa, chat-in-game): la risposta è output del modello, nutrito da regolamenti caricati dagli
 * utenti, quindi niente HTML interpretato, niente immagini caricate, link senza referrer né opener.
 */

import { render, screen } from '@testing-library/react';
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

  // jsdom non calcola il CSS di Tailwind: che il link si distingua dal testo (colore, sottolineatura)
  // non si misura qui, si verifica nel browser. Qui c'è ciò che jsdom vede: un link vero, esposto come
  // tale, con la sua destinazione e le cautele, anche quando il modello scrive un indirizzo nudo.
  it.each([
    [
      'un link Markdown',
      'Il [regolamento](https://example.com/azul.pdf) lo spiega.',
      'regolamento',
    ],
    [
      'un indirizzo nudo',
      'Il regolamento è su https://example.com/azul.pdf qui.',
      'https://example.com/azul.pdf',
    ],
  ])('espone %s come link, con href e rel', (_label, content, name) => {
    render(<AssistantMarkdown content={content} />);

    const link = screen.getByRole('link', { name });
    expect(link).toHaveAttribute('href', 'https://example.com/azul.pdf');
    expect(link.getAttribute('rel')?.split(' ')).toEqual(
      expect.arrayContaining(['noopener', 'noreferrer', 'nofollow'])
    );
  });

  // Rilevatore di modifiche, non misura della resa: jsdom non calcola il CSS di Tailwind, quindi qui si
  // vede solo che le classi restano dichiarate. Servono perché le prose-* non hanno effetto senza il
  // plugin typography; pallini, rientri e aspetto dei link si verificano nel browser.
  it('rilevatore di modifiche: restano dichiarate le classi di elenchi, paragrafi e link', () => {
    const answer = rendered('- uno, [due](https://example.com)', 'text-base leading-relaxed');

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
    expect(answer.querySelector('a')).toHaveClass('text-primary', 'underline');
  });
});
