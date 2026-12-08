/**
 * #5266 — /contact and the FAQ promise nothing the contact form does not do.
 *
 * The form kept nothing, while the copy promised a reply «entro 24-48 ore lavorative» (en «Within 48
 * hours»), «Il nostro team risponde entro 24 ore» in the FAQ footer, «Valutiamo le richieste
 * settimanalmente» for a suggested game, «Ti risponderemo il prima possibile», and a mailbox
 * (`support@meepleai.com` in Italian, `info@meepleai.com` in English) nobody had confirmed. Now the
 * message is kept for 90 days and shown to the admins, who are notified: there is no response time to
 * promise, and the only way in is the form.
 *
 * Scope: every string of `pages.contact`, every string of `pages.faq` outside the answers, and the
 * paragraphs of the answers that send the reader to `/contact`. Other answers state other times (the
 * reset link, the data export) that are not about the form.
 */

import { describe, expect, it } from 'vitest';

import en from '@/locales/en.json';
import it_ from '@/locales/it.json';

const LOCALES = { it: it_, en } as const;
type Locale = keyof typeof LOCALES;

type FaqItem = { question: string; short: string; long: string };
type Catalogue = {
  pages: { contact: unknown; faq: { items: Record<string, FaqItem> } & Record<string, unknown> };
  legal: { privacy: { sections: { dataCollected: { content: string } } } };
};

/** A response time, a review cadence, or a mailbox. */
const PROMISES: readonly RegExp[] = [
  // Any count of hours: «24-48 ore lavorative», «Within 48 hours», «24h».
  /\d+\s*(?:[-–]\s*\d+\s*)?(?:ore|hours?|h)\b/i,
  // Days or weeks after «entro/within/in»: a deadline. «Per 90 giorni» (how long it is kept) is not one.
  /\b(?:entro|within|in|tra|fra)\s+(?:\d+\s*[-–]\s*)?\d+\s*(?:giorn[oi]|days?|settiman[ae]|weeks?)\b/i,
  /settimanalmente|ogni settimana|weekly|every week/i,
  /prima possibile|as soon as possible|\basap\b/i,
  /mailto/i,
  /@meepleai\./i,
];

function promisesIn(text: string): string[] {
  return PROMISES.filter(re => re.test(text)).map(re => re.source);
}

function catalogue(locale: Locale): Catalogue {
  return LOCALES[locale] as unknown as Catalogue;
}

function strings(node: unknown, path: string, out: Array<[string, string]>): void {
  if (typeof node === 'string') {
    out.push([path, node]);
  } else if (node && typeof node === 'object') {
    for (const [key, value] of Object.entries(node)) strings(value, `${path}.${key}`, out);
  }
}

/** The texts in scope, each with the key it comes from. */
function scannedTexts(locale: Locale): Array<[string, string]> {
  const { contact, faq } = catalogue(locale).pages;
  const out: Array<[string, string]> = [];

  strings(contact, 'pages.contact', out);

  const { items, ...rest } = faq;
  strings(rest, 'pages.faq', out);

  for (const [id, item] of Object.entries(items)) {
    for (const field of ['question', 'short', 'long'] as const) {
      item[field]
        .split(/\n\s*\n/)
        .filter(paragraph => paragraph.includes('/contact'))
        .forEach((paragraph, i) => out.push([`pages.faq.items.${id}.${field}[${i}]`, paragraph]));
    }
  }
  return out;
}

describe('the detector (#5266)', () => {
  it.each([
    'Rispondiamo solitamente entro 24-48 ore lavorative',
    'Within 48 hours',
    'Il nostro team risponde entro 24 ore.',
    'Our team responds within 24 hours.',
    'Valutiamo le richieste settimanalmente.',
    'We review requests weekly.',
    'Messaggio inviato con successo! Ti risponderemo il prima possibile.',
    "Message sent successfully! We'll respond as soon as possible.",
    'support@meepleai.com',
    'info@meepleai.com',
    'Ti rispondiamo entro 3 giorni.',
  ])('catches the old copy: %s', text => {
    expect(promisesIn(text)).not.toEqual([]);
  });

  it.each([
    'Arriva al team di MeepleAI. Lo conserviamo per 90 giorni, poi lo cancelliamo.',
    'It reaches the MeepleAI team. We keep it for 90 days, then delete it.',
  ])('does not take how long a message is kept for a promise: %s', text => {
    expect(promisesIn(text)).toEqual([]);
  });
});

describe.each(['it', 'en'] as const)('/contact and the FAQ in %s (#5266)', locale => {
  it('promise no response time, no review cadence and no mailbox', () => {
    const found = scannedTexts(locale)
      .map(([key, text]) => [key, promisesIn(text)] as const)
      .filter(([, matches]) => matches.length > 0);

    expect(found).toEqual([]);
  });

  it('scan the answers that send the reader to /contact', () => {
    const keys = scannedTexts(locale).map(([key]) => key);

    // q5: the answer that said «Valutiamo le richieste settimanalmente».
    expect(keys).toContain('pages.faq.items.q5.long[0]');
    expect(keys).toContain('pages.faq.footer.subtitle');
  });

  it('say where the message goes and how long it is kept, as the backend does', () => {
    const contact = catalogue(locale).pages.contact as {
      form: { success: string };
      info: { content: string };
    };

    expect(contact.form.success).toContain('MeepleAI');
    expect(contact.info.content).toMatch(/90 (giorni|days)/);
  });
});

describe.each(['it', 'en'] as const)('the privacy policy in %s (#5266)', locale => {
  it('names the contact form, what it keeps and for how long, among the data collected', () => {
    const content = catalogue(locale).legal.privacy.sections.dataCollected.content;

    expect(content).toMatch(
      locale === 'it' ? /\*\*Modulo di contatto\*\*/ : /\*\*Contact form\*\*/
    );
    expect(content).toContain('](/contact)');
    expect(content).toMatch(/90 (giorni|days)/);
  });
});
