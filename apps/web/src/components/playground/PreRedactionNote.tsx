import type { JSX } from 'react';

/**
 * #5462: the debug panel shows the text as the playground composed it. On its way to any provider other than the local
 * Ollama (#5466: DeepSeek too, not only OpenRouter) the gateway replaces what `PiiDetector` matches with placeholders,
 * so the model may receive something other than what is shown. The note names only what it matches, and says that names
 * and addresses pass unchanged, and numbers in other formats can, in whole or in part: redacted does not mean anonymous
 * (#5471, which also added IBANs, VAT numbers and Italian mobiles with no prefix, and checks card numbers with Luhn and
 * their first digit).
 */
export const PRE_REDACTION_NOTE =
  'Shown before personal-data redaction: on its way to any provider other than the local Ollama, emails, Italian tax codes and VAT numbers, IBANs, card numbers of the major networks that pass their check digit and phone numbers in the usual formats (with + or 00, Italian landlines and mobiles) are replaced with placeholders. Names and addresses pass unchanged, and so can numbers written in other formats, in whole or in part.';

export function PreRedactionNote(): JSX.Element {
  return <p className="text-[10px] text-muted-foreground leading-snug">{PRE_REDACTION_NOTE}</p>;
}
