/**
 * #5315 (tappa 2 di #5297): «Le tue domande» della pagina del gioco (mockup `page-game-and-who-plays.html`,
 * state-01-default). Le ultime domande che l'utente ha fatto sul gioco (`useGameQuestions`), ciascuna con il link alla
 * sua conversazione (`/chat/[threadId]`) e il momento in cui l'ha fatta.
 *
 * Il «Nuova ›» del mockup non c'è: né la chat del gioco di oggi (`GameChatTab`, `useGameChat`) né altro sulla pagina ha
 * un'azione «nuova conversazione» per un gioco; arriva con la chat per gioco della tappa 3.
 */

import type { JSX } from 'react';

import Link from 'next/link';

import type { GameQuestion } from '@/hooks/queries/useGameQuestions';
import { formatRelativeDate } from '@/lib/play-records/formatRelativeDate';

import {
  GamePageSection,
  SectionCard,
  SectionError,
  SectionLoading,
  type SectionData,
} from './GamePageSection';

export interface QuestionsSectionProps {
  readonly questions: SectionData<readonly GameQuestion[]>;
}

export function QuestionsSection({ questions }: QuestionsSectionProps): JSX.Element {
  return (
    <GamePageSection title="Le tue domande" busy={questions.status === 'loading'}>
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
                  href={`/chat/${question.threadId}`}
                  className="flex items-center gap-2 rounded-lg p-3 hover:bg-muted focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-ring"
                >
                  <span className="min-w-0 flex-1">
                    <span className="block truncate font-bold text-foreground">
                      {question.question}
                    </span>
                    <span className="block text-muted-foreground">
                      {formatRelativeDate(question.askedAt)}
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
