import type { ContinuationReplaceData } from '@/lib/api/clients/chatClient';

/**
 * #5247: «Continua» on an answer cut in the middle of a line. The server asks the model to write that line again
 * in full and, when it does, sends the line before the first token: the bubble drops it, and the tokens that
 * follow start with the rewritten line. Without this, the model restarted the line or the word, and the bubble
 * showed «((inclusa», «[Page - Se…» or «**10 punti- 10 punti…».
 *
 * The line goes only if the bubble ends with exactly that text. Otherwise nothing is removed, so no text already
 * read is ever lost: on mobile, for instance, a «not saved» notice may follow the answer.
 *
 * It lives here because `/chat/[threadId]` mounts two views, each with its own `handleContinue`.
 */
export function withoutReplacedLine(content: string, data: unknown): string {
  const replace = (data as Partial<ContinuationReplaceData> | null | undefined)?.replace;
  if (typeof replace !== 'string' || replace.length === 0 || !content.endsWith(replace)) {
    return content;
  }

  return content.slice(0, content.length - replace.length);
}
