import type { JSX } from 'react';

/**
 * #5462: the debug panel shows the text as the playground composed it. On its way to OpenRouter the gateway replaces
 * what `PiiDetector` matches with placeholders, so the model may receive something other than what is shown. The note
 * names only what it matches, and says that names and addresses pass unchanged: redacted does not mean anonymous
 * (#5471, which also added IBANs, VAT numbers and Italian mobiles with no prefix, and checks card numbers with Luhn).
 */
export const PRE_REDACTION_NOTE =
  'Shown before personal-data redaction: on its way to OpenRouter, emails, phone numbers, Italian tax codes and VAT numbers, IBANs and card numbers are replaced with placeholders. Names and addresses are not recognised and pass unchanged.';

export function PreRedactionNote(): JSX.Element {
  return <p className="text-[10px] text-muted-foreground leading-snug">{PRE_REDACTION_NOTE}</p>;
}
