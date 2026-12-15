/**
 * `/chat` — «Le tue conversazioni» (#5367, tappa 3 di #5297, compito D5; D8, D9, D-1 del piano).
 *
 * L'elenco delle conversazioni dell'utente, di tutti i giochi (`ConversationsPage`, D3). Qui non si inizia una
 * conversazione: si inizia dal gioco, e un tocco su una riga la riapre nella chat del suo gioco.
 *
 * Sta sotto `(authenticated)`, che dà la cornice dell'app: il gruppo `(chat)` di prima, che faceva solo questo, non c'è
 * più, perché Next non ammette due gruppi sullo stesso indirizzo. `/chat` resta fra le rotte protette
 * (`protected-routes.ts`).
 */

import type { JSX } from 'react';

import { ConversationsPage } from '@/components/features/conversations/ConversationsPage';

import type { Metadata } from 'next';

export const metadata: Metadata = {
  title: 'Le tue conversazioni',
};

export default function ChatPage(): JSX.Element {
  return <ConversationsPage />;
}
