import type { JSX } from 'react';

/**
 * #5462: the debug panel shows the text as the playground composed it. On its way to OpenRouter the gateway replaces
 * emails, phone numbers, tax codes and card-like numbers with placeholders, so the model may receive something other
 * than what is shown. Names and addresses are not replaced.
 */
export const PRE_REDACTION_NOTE =
  'Shown before personal-data redaction: on its way to OpenRouter, emails, phone numbers, tax codes and card-like numbers are replaced with placeholders.';

export function PreRedactionNote(): JSX.Element {
  return <p className="text-[10px] text-muted-foreground leading-snug">{PRE_REDACTION_NOTE}</p>;
}
