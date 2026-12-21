/**
 * #5407: un messaggio del catalogo italiano, formattato in italiano qualunque sia la lingua del browser.
 *
 * Serve alle schermate scritte in italiano nel codice, come la pagina del gioco di #5297. Lì `useTranslation()`
 * seguirebbe la lingua del browser in una sola parola: con un browser in inglese la scheda di un PDF diceva
 * «3 pages · pronto». Il messaggio resta nel catalogo, con il suo plurale ICU: cambia solo chi sceglie la lingua.
 * Quando quelle schermate passeranno al catalogo per intero, si torna a `useTranslation()`.
 */

import { createIntl, createIntlCache, type IntlShape } from 'react-intl';

import { flattenMessages } from '@/locales';
import itMessages from '@/locales/it.json';

type Values = Readonly<Record<string, string | number>>;

let italian: IntlShape | null = null;

function italianIntl(): IntlShape {
  italian ??= createIntl(
    { locale: 'it', messages: flattenMessages(itMessages as Record<string, unknown>) },
    createIntlCache()
  );
  return italian;
}

/** Il messaggio `id` del catalogo italiano, con i suoi valori. */
export function formatItalianMessage(id: string, values?: Values): string {
  return italianIntl().formatMessage({ id }, values);
}

/** «1 pagina», «24 pagine»: `common.pageCount` del catalogo italiano. */
export function italianPageCount(count: number): string {
  return formatItalianMessage('common.pageCount', { count });
}
