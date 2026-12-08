import { z } from 'zod';

import { api } from '@/lib/api';

/** La risposta completa di un turno di QA, così come va salvata nel thread. */
export interface AssistantAnswerToPersist {
  content: string;
  /** #4168: la versione del profilo che ha risposto, se l'evento Complete l'ha data. */
  profileVersionId: string | null;
  /** #4168: la lingua della risposta, se l'evento Complete l'ha data. */
  language: string | null;
}

/**
 * Salva nel thread la risposta dell'assistente alla fine di uno stream di QA (#4838).
 *
 * `/chat/[threadId]` monta due viste, una per larghezza (`ChatThreadView` da `lg`, `ChatMobile` sotto), e
 * ciascuna aveva il proprio ciclo di `qaStream`: solo il desktop salvava la risposta, quindi su telefono
 * sparivano ricaricando il thread. Il salvataggio sta qui perché non nasca una terza copia.
 *
 * Restituisce l'id che il backend ha dato alla risposta, o `null` se la risposta non lo riporta. Il
 * feedback sulla risposta parte con quell'id (#4168): con l'id provvisorio della bolla il backend non
 * trova il messaggio da valutare. Un rifiuto della richiesta propaga a chi chiama.
 */
export async function persistAssistantAnswer(
  threadId: string,
  answer: AssistantAnswerToPersist
): Promise<string | null> {
  const saved = await api.chat.addMessage(threadId, {
    content: answer.content,
    role: 'assistant',
    profileVersionId: answer.profileVersionId,
    language: answer.language,
  });

  return saved?.messages?.filter(m => m.role === 'assistant').at(-1)?.backendMessageId ?? null;
}

/** #5231: la coda dell'avviso quando il seguito di «Continua» è a schermo ma il thread non l'ha accettato. */
export const CONTINUATION_NOT_SAVED_MESSAGE =
  'Il seguito della risposta non è stato salvato nella conversazione: ricaricando la pagina ci sarà solo la prima parte.';

/** L'id di una risposta salvata è quello del backend, un UUID; quello provvisorio della bolla no. */
const SavedMessageId = z.string().uuid();

/**
 * Salva nel thread la risposta dopo «Continua» (#5231): il testo intero a schermo, nello stesso messaggio.
 *
 * Prima il seguito restava solo nella bolla, e ricaricando il thread c'era solo la prima metà. Si salva il testo
 * intero, non il seguito, e con qualunque raccordo di #5247: è quello che chi legge ha davanti.
 *
 * Restituisce `false` se il thread non ha il seguito: la bolla non porta l'id di una risposta salvata, oppure il
 * salvataggio è stato rifiutato. Chi chiama lo dice a schermo; il testo resta nella bolla in ogni caso.
 */
export async function persistContinuedAnswer(
  threadId: string,
  messageId: string,
  content: string
): Promise<boolean> {
  if (!SavedMessageId.safeParse(messageId).success) return false;
  try {
    await api.chat.replaceAssistantAnswer(threadId, messageId, content);
    return true;
  } catch {
    return false;
  }
}
