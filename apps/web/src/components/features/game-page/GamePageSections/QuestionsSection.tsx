/**
 * #5315 (tappa 2 di #5297): «Le tue domande» della pagina del gioco (mockup `page-game-and-who-plays.html`,
 * state-01-default). Le ultime domande che l'utente ha fatto sul gioco (`useGameQuestions`), ciascuna con il link alla
 * sua conversazione (`/chat/[threadId]`) e il giorno in cui l'ha fatta, come nel mockup: «oggi», «ieri», poi la data
 * breve («4 dic»), con l'anno se non è quello in corso.
 *
 * «Nuova ›» apre una conversazione nuova sul gioco: `/chat/new?game=<id>` (`ChatEntryOrchestrator`, che con il gioco
 * già scelto crea il thread e lo apre), finché la chat per gioco della tappa 3 non la sostituisce. La pagina la passa
 * solo con le regole pronte: altrimenti la conversazione nuova rifiuterebbe la prima domanda.
 */

import type { JSX } from 'react';

import { differenceInCalendarDays, format, isSameYear, isValid } from 'date-fns';
import { it } from 'date-fns/locale';
import Link from 'next/link';

import type { GameQuestion } from '@/hooks/queries/useGameQuestions';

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
  /** Dove si apre una conversazione nuova sul gioco; assente o null: «Nuova ›» non c'è. */
  readonly newConversationHref?: string | null;
}

/** «oggi», «ieri», «4 dic», «4 dic 2025»: il giorno, nel fuso di chi guarda. */
function askedOn(askedAt: string, now: Date = new Date()): string {
  const date = new Date(askedAt);
  if (!isValid(date)) return '—';
  const days = differenceInCalendarDays(now, date);
  if (days === 0) return 'oggi';
  if (days === 1) return 'ieri';
  return format(date, isSameYear(date, now) ? 'd MMM' : 'd MMM yyyy', { locale: it });
}

export function QuestionsSection({
  questions,
  newConversationHref,
}: QuestionsSectionProps): JSX.Element {
  const newConversation = newConversationHref ? (
    <Link href={newConversationHref} className={SECTION_ACTION_CLASS}>
      Nuova <span className="sr-only">conversazione</span>
      <span aria-hidden="true">›</span>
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
                  href={`/chat/${question.threadId}`}
                  // `hover:bg-background`, not `bg-muted`: the date stays `muted-foreground`, which on the dark muted is
                  // 4.43:1 (#999 on #333), under AA; on the background it is 6.1:1 dark and 6.4:1 light.
                  className="flex items-center gap-2 rounded-lg p-3 hover:bg-background focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-ring"
                >
                  <span className="min-w-0 flex-1">
                    <span className="block truncate font-bold text-foreground">
                      {question.question}
                    </span>
                    <span className="block text-muted-foreground">{askedOn(question.askedAt)}</span>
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
