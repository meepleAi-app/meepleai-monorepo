/**
 * Cosa mostra la chat del gioco di un thread salvato (#5367, tappa 3 di #5297, compito C11).
 *
 * Funzioni pure sul thread come lo legge il client. Un messaggio cancellato resta nel thread con `isDeleted` vero
 * (#5315): la chat non lo mostra, e non conta né come prima domanda né come ultima risposta.
 */

import type { ChatThreadDto, ChatThreadMessageDto } from '@/lib/api/schemas/chat.schemas';
import type { PdfDocumentDto } from '@/lib/api/schemas/pdf.schemas';
import { conversationTitle } from '@/lib/chat/conversation-title';

/** I messaggi da mostrare, nel loro ordine: tutti tranne i cancellati. Senza thread, nessuno. */
export function visibleMessages(thread: ChatThreadDto | null): ChatThreadMessageDto[] {
  return thread?.messages.filter(message => !message.isDeleted) ?? [];
}

/**
 * Il titolo della testata (K11): la regola è di `conversationTitle`. Qui si sceglie solo la domanda che le arriva: la
 * prima domanda visibile del thread, e se non ce n'è, quella appena inviata, che il server non ha ancora salvato.
 *
 * @param pendingQuestion - La domanda del turno in corso, `null` se non ce n'è.
 */
export function threadHeaderTitle(
  thread: ChatThreadDto | null,
  pendingQuestion: string | null
): string {
  const firstQuestion = visibleMessages(thread).find(message => message.role === 'user');
  return conversationTitle({
    title: thread?.title ?? null,
    firstQuestion: firstQuestion?.content ?? pendingQuestion,
  });
}

/**
 * La domanda che precede nel thread la risposta `messageId`: quella che «Riprova» rifà dopo un «Continua» che non è
 * finito. `null` se la risposta non è fra i messaggi visibili, o se prima non c'è una domanda.
 */
export function questionBefore(
  thread: ChatThreadDto | null,
  messageId: string | null
): string | null {
  if (messageId === null) return null;
  const messages = visibleMessages(thread);
  const at = messages.findIndex(message => message.backendMessageId === messageId);
  if (at < 0) return null;
  return messages.slice(0, at).findLast(message => message.role === 'user')?.content ?? null;
}

/** L'ultima risposta visibile del thread, `null` se non ce n'è. */
export function lastAssistantMessage(thread: ChatThreadDto | null): ChatThreadMessageDto | null {
  return visibleMessages(thread).findLast(message => message.role === 'assistant') ?? null;
}

/**
 * I nomi dei manuali a cui puntano i riferimenti: dall'id del PDF al suo `fileName`. I PDF vengono dalla lista del gioco
 * (`GET /games/{id}/pdfs`); finché non è arrivata (`undefined`) non c'è nessun nome.
 */
export function referenceNames(
  documents: readonly PdfDocumentDto[] | undefined
): ReadonlyMap<string, string> {
  return new Map((documents ?? []).map(document => [document.id, document.fileName]));
}
