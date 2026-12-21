/**
 * Gate di architettura — #5464 (tappa 4 di #5297): `/dashboard` è ritirata, la home è la libreria.
 *
 * **Il difetto.** Fino alla tappa 4 `/dashboard` era la home dell'utente: un'altra pagina, con i
 * suoi carosello e la sua timeline, che faceva concorrenza a `/library`. Il logo e la sezione
 * «Giochi» puntano già alla libreria, quindi la pagina non ha più un ruolo. Un indirizzo salvato
 * nei segnalibri però esiste ancora: per questo `/dashboard` resta come redirect, e l'albero della
 * pagina se ne va.
 *
 * **Cosa controlla.**
 *  1. `next.config.js` manda `/dashboard` a `/library` con un 307 (`permanent: false`): un 308
 *     resta nella cache del browser e non si annulla.
 *  2. `src/app/(authenticated)/dashboard/**` non esiste: nemmeno una pagina che il redirect
 *     oscurerebbe senza che nessuno se ne accorga.
 *  3. Sotto `src`, test e story esclusi, nessun letterale di rotta `/dashboard` «chiuso», cioè
 *     seguito da apice, `?`, `#`, `/` o fine stringa, e preceduto da un apice: è il modo in cui si
 *     scrive un link alla pagina ritirata. `'/admin/dashboard'` non conta: l'apice deve stare
 *     subito prima di `/dashboard`, e il cruscotto dell'admin non è questa pagina.
 *
 * Un percorso costruito in altro modo (concatenazione, template con espressione) non si vede.
 *
 * L'elenco dei siti si rigenera con:
 *   git grep -n -E "['\"\`]/dashboard(['\"\`?#/]|$)" -- apps/web/src ':!**\/__tests__/**'
 */

import { readFileSync } from 'node:fs';
import { join, relative } from 'node:path';

import { sync as globSync } from 'glob';
import { describe, expect, it } from 'vitest';

import nextConfig from '../../../next.config.js';

interface RedirectEntry {
  source: string;
  destination: string;
  permanent?: boolean;
}

type ConfigWithRedirects = {
  redirects?: () => Promise<RedirectEntry[]>;
};

const SRC = join(process.cwd(), 'src');

// Apice, virgolette o backtick, poi `/dashboard`, poi un carattere che la chiude (apice, `?`, `#`, `/`)
// o la fine della riga. Niente quantificatori annidati, niente flag `u`.
const CLOSED_DASHBOARD_LITERAL = /['"\x60]\/dashboard(?:['"\x60?#/]|$)/;

function sourceFiles(): Map<string, string> {
  const files = globSync('**/*.{ts,tsx}', { cwd: SRC, absolute: true }).filter(
    file => !/[\\/]__tests__[\\/]|\.test\.|\.stories\./.test(file)
  );
  return new Map(
    files.map(file => [relative(SRC, file).replace(/\\/g, '/'), readFileSync(file, 'utf8')])
  );
}

/** Per file, le righe (1-based) con un letterale `/dashboard` chiuso. */
function dashboardLiteralSites(sources: Map<string, string>): string[] {
  const sites: string[] = [];
  for (const [file, source] of sources) {
    source.split('\n').forEach((line, i) => {
      if (CLOSED_DASHBOARD_LITERAL.test(line)) sites.push(`${file}:${i + 1}: ${line.trim()}`);
    });
  }
  return sites;
}

describe('/dashboard è ritirata, la home è la libreria (#5464)', () => {
  it('next.config.js manda /dashboard a /library con un 307, non con un 308 che il browser ricorda', async () => {
    const redirects = (nextConfig as ConfigWithRedirects).redirects;
    expect(typeof redirects).toBe('function');

    const entries = (await redirects!()) ?? [];

    expect(entries).toContainEqual({
      source: '/dashboard',
      destination: '/library',
      permanent: false,
    });
  });

  it('la cartella della pagina è sparita: un redirect non deve oscurare un page.tsx ancora vivo', () => {
    const left = globSync('app/(authenticated)/dashboard/**', { cwd: SRC, dot: true });

    expect(left).toEqual([]);
  });

  it('nessun file sotto src, test e story esclusi, scrive un letterale /dashboard chiuso', () => {
    const sources = sourceFiles();

    // Un gate che non legge niente passerebbe sempre: la raccolta dei file deve trovarne.
    expect(sources.size).toBeGreaterThan(100);

    expect(dashboardLiteralSites(sources)).toEqual([]);
  });

  it('il rilevatore vede i letterali che deve vedere e lascia stare il cruscotto dell’admin', () => {
    const sees = (line: string): boolean => CLOSED_DASHBOARD_LITERAL.test(line);

    // Le forme che un link alla pagina ritirata assume.
    expect(sees("href: '/dashboard'")).toBe(true);
    expect(sees('push("/dashboard")')).toBe(true);
    expect(sees('router.push(`/dashboard`)')).toBe(true);
    expect(sees("redirect('/dashboard?from=login')")).toBe(true);
    expect(sees("'/dashboard#sessioni'")).toBe(true);
    expect(sees("'/dashboard/giochi'")).toBe(true);
    expect(sees("const HOME = '/dashboard")).toBe(true);

    // Il cruscotto dell'admin e i nomi che solo somigliano.
    expect(sees("href: '/admin/dashboard'")).toBe(false);
    expect(sees("'/dashboards'")).toBe(false);
    expect(sees("'/dashboard-legacy'")).toBe(false);
    expect(sees('// la pagina dashboard è ritirata')).toBe(false);
  });
});
