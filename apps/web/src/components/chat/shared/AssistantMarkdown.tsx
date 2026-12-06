/**
 * AssistantMarkdown — la risposta dell'assistente resa in Markdown (#4202).
 *
 * Un solo componente per tutte le superfici che mostrano una risposta: la bolla di
 * `ChatThreadView` (via l'atomo `ChatMessage`), `ChatMobile`, il pannello a scomparsa
 * (`chat/panel/ChatMessageBubble`) e il chat-in-game (`GameChatTab`, da cui viene: #4988).
 * Il testo dell'utente non passa di qui: resta testo letterale.
 *
 * La risposta è output del modello, nutrito da regolamenti caricati dagli utenti:
 * - niente `rehype-raw`: l'HTML nel testo resta testo (`MarkdownRenderBlock`);
 * - un'immagine Markdown mostra il suo testo alternativo: altrimenti il browser chiederebbe, senza un
 *   clic, qualunque URL https il testo nomini (`img-src` ammette `https:`);
 * - i link si aprono in una scheda nuova, senza referrer né opener.
 *
 * Le classi `prose-*` di `MarkdownRenderBlock` non fanno nulla, perché l'app non carica
 * `@tailwindcss/typography`: il preflight lascia gli elenchi senza pallini né rientro e i link con il
 * colore e la decorazione del testo intorno, quindi gli stili di elenchi, paragrafi e link sono
 * dichiarati qui. Un link si distingue dal testo per il colore (`text-primary`, come gli altri link
 * nel testo dell'app) e per la sottolineatura, sempre visibile: il colore da solo non basta.
 * Dimensione e interlinea del testo le decide la superficie.
 */

'use client';

import { type ReactElement } from 'react';

import { MarkdownRenderBlock } from '@/components/features/knowledge-base/MarkdownRenderBlock';
import { cn } from '@/lib/utils';

import type { Components } from 'react-markdown';

const ANSWER_LINK = 'text-primary underline underline-offset-2 hover:decoration-2';

const ASSISTANT_ANSWER_COMPONENTS: Components = {
  img: ({ alt }) => <span>{alt}</span>,
  a: ({ href, children }) => (
    <a href={href} target="_blank" rel="noopener noreferrer nofollow" className={ANSWER_LINK}>
      {children}
    </a>
  ),
};

const ANSWER_LAYOUT =
  '[&_ol]:list-decimal [&_ol]:pl-5 [&_p]:my-1.5 [&_ul]:list-disc [&_ul]:pl-5 [&>:first-child]:mt-0 [&>:last-child]:mb-0';

interface AssistantMarkdownProps {
  /** Il testo della risposta, in Markdown. */
  readonly content: string;
  /** Dimensione e interlinea del testo, propri della superficie. */
  readonly className?: string;
}

export function AssistantMarkdown({ content, className }: AssistantMarkdownProps): ReactElement {
  return (
    <MarkdownRenderBlock
      content={content}
      components={ASSISTANT_ANSWER_COMPONENTS}
      className={cn(className, ANSWER_LAYOUT)}
    />
  );
}
