import type { JSX } from 'react';

/**
 * #5462: the debug panel shows the text as the playground composed it. On its way to OpenRouter the gateway replaces
 * what `PiiDetector` matches with placeholders, so the model may receive something other than what is shown. The note
 * names only what it matches. A phone number with neither + nor 0 in front (an Italian mobile such as 347 1234567),
 * names and addresses pass unchanged (#5471).
 */
export const PRE_REDACTION_NOTE =
  'Shown before personal-data redaction: on its way to OpenRouter, emails, phone numbers starting with + or 0, Italian tax codes and card-like numbers are replaced with placeholders.';

export function PreRedactionNote(): JSX.Element {
  return <p className="text-[10px] text-muted-foreground leading-snug">{PRE_REDACTION_NOTE}</p>;
}
