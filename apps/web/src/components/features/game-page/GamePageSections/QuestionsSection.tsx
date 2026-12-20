/**
 * #5315 (tappa 2 di #5297): «Le tue domande» della pagina del gioco (mockup `page-game-and-who-plays.html`,
 * state-01-default). Le ultime domande che l'utente ha fatto sul gioco (`useGameQuestions`), ciascuna con il giorno in
 * cui l'ha fatta, come nel mockup: «oggi», «ieri», poi la data breve («4 dic»), con l'anno se non è quello in corso.
 *
 * #5367 (tappa 3): un tocco su una domanda apre il suo thread nella chat del gioco (`?thread=`), e «Nuova
 * conversazione ›» ne apre una pulita (`?new=1`). Gli indirizzi li scrive `gameChatHref`, uno per il catalogo e uno per
 * il gioco privato. La pagina passa `canStartNew` solo con le regole pronte: altrimenti la conversazione nuova
 * rifiuterebbe la prima domanda.
 */

import type { JSX } from 'react';

import Link from 'next/link';

import type { GameQuestion } from '@/hooks/queries/useGameQuestions';
import { gameChatHref, type ChatGameRef } from '@/lib/chat/game-chat-href';
import { formatShortDay } from '@/lib/format/short-day';

import {
  GamePageSection,
  SECTION_ACTION_CLASS,
  SectionCard,
  SectionError,
  SectionLoading,
  type SectionData,
} from './GamePageSection';

export interface QuestionsSectionProps {
  readonly questions: SectionData<readonly GameQuestion[]>;
  /** Il gioco della chat: del catalogo o privato. */
  readonly game: ChatGameRef;
  /** Si può aprire una conversazione nuova (le regole sono pronte). Falso: «Nuova conversazione ›» non c'è. */
  readonly canStartNew: boolean;
}

export function QuestionsSection({
  questions,
  game,
  canStartNew,
}: QuestionsSectionProps): JSX.Element {
  const newConversation = canStartNew ? (
    <Link href={gameChatHref(game, { fresh: true })} className={SECTION_ACTION_CLASS}>
      Nuova conversazione <span aria-hidden="true">›</span>
    </Link>
  ) : null;

  return (
    <GamePageSection
      title="Le tue domande"
      action={newConversation}
      busy={questions.status === 'loading'}
    >
      {questions.status === 'loading' ? (
        <SectionLoading />
      ) : questions.status === 'error' ? (
        <SectionError>Non è stato possibile leggere le tue domande.</SectionError>
      ) : questions.data.length === 0 ? (
        <SectionCard>
          <p className="text-muted-foreground">Non hai ancora fatto domande su questo gioco.</p>
        </SectionCard>
      ) : (
        <SectionCard className="p-0">
          <ul className="divide-y divide-border">
            {questions.data.map((question, index) => (
              // Two questions of the same thread share its id: the position tells them apart.
              <li key={`${question.threadId}-${index}`}>
                <Link
                  href={gameChatHref(game, { thread: question.threadId })}
                  // `hover:bg-background`, not `bg-muted`: the date stays `muted-foreground`, which on the dark muted was
                  // 4.43:1 until #5396 (5.01:1 now, a thin margin); on the background it is 6.90:1 dark and 6.4:1 light.
                  className="flex items-center gap-2 rounded-lg p-3 hover:bg-background focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-ring"
                >
                  <span className="min-w-0 flex-1">
                    <span className="block truncate font-bold text-foreground">
                      {question.question}
                    </span>
                    <span className="block text-muted-foreground">
                      {formatShortDay(question.askedAt)}
                    </span>
                  </span>
                  <span aria-hidden="true" className="text-muted-foreground">
                    ›
                  </span>
                </Link>
              </li>
            ))}
          </ul>
        </SectionCard>
      )}
    </GamePageSection>
  );
}
