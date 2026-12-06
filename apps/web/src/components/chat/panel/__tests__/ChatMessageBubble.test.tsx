import { render, screen } from '@testing-library/react';
import { describe, it, expect } from 'vitest';

import { ChatMessageBubble } from '../ChatMessageBubble';

describe('ChatMessageBubble', () => {
  it('renders user message with initials', () => {
    render(
      <ChatMessageBubble
        role="user"
        content="Come si vince?"
        authorName="Marco Rossi"
        timestamp="14:32"
      />
    );
    expect(screen.getByText('Come si vince?')).toBeInTheDocument();
    expect(screen.getByText('MR')).toBeInTheDocument();
  });

  it('renders assistant message with dice avatar', () => {
    render(
      <ChatMessageBubble
        role="assistant"
        content="Per vincere devi…"
        authorName="MeepleAI"
        timestamp="14:33"
      />
    );
    expect(screen.getByText(/Per vincere devi/i)).toBeInTheDocument();
    expect(screen.getByText('🎲')).toBeInTheDocument();
  });

  it('applies data-role attribute', () => {
    render(<ChatMessageBubble role="assistant" content="hi" authorName="AI" timestamp="00:00" />);
    const bubble = screen.getByTestId('chat-message-bubble');
    expect(bubble).toHaveAttribute('data-role', 'assistant');
  });
});

// #4202 (assorbe #4351): nel pannello a scomparsa la risposta compariva col Markdown grezzo, dentro un
// `whitespace-pre-wrap`. L'assistente ora si legge in Markdown, come nelle altre superfici della chat;
// il testo dell'utente resta testo letterale.
describe('ChatMessageBubble — Markdown della risposta (#4202)', () => {
  function bubbleOf(role: 'user' | 'assistant', content: string): HTMLElement {
    render(
      <ChatMessageBubble role={role} content={content} authorName="Marco Rossi" timestamp="14:33" />
    );
    return screen.getByTestId('chat-message-bubble');
  }

  it('rende grassetto ed elenco nella risposta', () => {
    const bubble = bubbleOf(
      'assistant',
      '**Risposta:** 4 piastrelle per espositore.\n\n- Pesca dal sacchetto.\n- Riempi gli espositori.'
    );

    expect(bubble.querySelector('strong')).toHaveTextContent('Risposta:');
    expect(bubble.querySelectorAll('li')).toHaveLength(2);
    expect(bubble.textContent).not.toContain('**');
  });

  it("un'immagine Markdown nella risposta non diventa un <img>: resta il suo testo alternativo", () => {
    const bubble = bubbleOf(
      'assistant',
      'Vedi ![schema del mercato](https://evil.example/x.png?q=segreto) qui.'
    );

    expect(bubble.querySelector('img')).toBeNull();
    expect(bubble).toHaveTextContent('schema del mercato');
    expect(bubble.textContent).not.toContain('evil.example');
  });

  it('apre i link della risposta in una scheda nuova, senza referrer né opener', () => {
    const bubble = bubbleOf(
      'assistant',
      'Il [regolamento](https://example.com/azul.pdf) lo spiega.'
    );
    const link = bubble.querySelector('a');

    expect(link).toHaveAttribute('target', '_blank');
    expect(link?.getAttribute('rel')?.split(' ')).toEqual(
      expect.arrayContaining(['noopener', 'noreferrer', 'nofollow'])
    );
  });

  it("il messaggio dell'utente resta testo letterale", () => {
    const bubble = bubbleOf('user', 'posso **pescare** due volte?');

    expect(bubble).toHaveTextContent('posso **pescare** due volte?');
    expect(bubble.querySelector('strong')).toBeNull();
  });
});
