/**
 * Gate di architettura — #5305 (tappa 1 di #5297): un solo carattere, Nunito. JetBrains Mono resta per
 * il codice.
 *
 * **Prima.** Due sistemi: Quicksand per i titoli e Nunito per il testo nell'app, Chakra Petch e Inter
 * nell'area agenti (caricati da Google Fonts con un `@import`). In più centinaia di classi
 * `font-quicksand`, `font-nunito` e `font-display` che Tailwind 4 non genera: nessuna regola CSS, quindi
 * nessun effetto, ma nomi che dicono il contrario e che tornerebbero vivi il giorno in cui qualcuno
 * dichiarasse la variabile nel `@theme`.
 *
 * **Cosa controlla.** Nel sorgente (esclusi test e storie): nessuna menzione dei tre caratteri tolti né
 * di Google Fonts, e nei file TS/TSX nessuna delle classi senza effetto. Nei commenti compresi: un
 * commento che nomina un carattere tolto racconta un'interfaccia che non c'è più.
 */

import { existsSync, readFileSync } from 'node:fs';
import { join, relative } from 'node:path';

import { sync as globSync } from 'glob';
import { describe, expect, it } from 'vitest';

const WEB = process.cwd();
const SRC = join(WEB, 'src');

function sourceFiles(pattern: string): Array<{ file: string; text: string }> {
  return globSync(pattern, { cwd: SRC, absolute: true })
    .filter(file => !/[\\/]__tests__[\\/]|\.test\.|\.stories\./.test(file))
    .map(file => ({
      file: relative(SRC, file).replace(/\\/g, '/'),
      text: readFileSync(file, 'utf8'),
    }));
}

/** Una riga da segnalare: una regex, oppure un controllo qualunque sulla riga. */
type LineMatcher = { test(line: string): boolean };

function offending(files: Array<{ file: string; text: string }>, pattern: LineMatcher): string[] {
  const hits: string[] = [];
  for (const { file, text } of files) {
    text.split('\n').forEach((line, index) => {
      if (pattern.test(line)) hits.push(`${file}:${index + 1}: ${line.trim()}`);
    });
  }
  return hits;
}

describe('gate: un solo carattere, Nunito (#5305)', () => {
  const all = sourceFiles('**/*.{ts,tsx,css}');
  const code = sourceFiles('**/*.{ts,tsx}');

  it('scandisce davvero il sorgente', () => {
    // Guardia di non vacuità: se il glob si rompe, i controlli sotto passerebbero a vuoto.
    expect(all.length).toBeGreaterThan(500);
    expect(all.some(f => f.file === 'styles/fonts.css')).toBe(true);
    expect(readFileSync(join(SRC, 'styles/fonts.css'), 'utf8')).toMatch(/font-family: 'Nunito'/);
  });

  it('non nomina Quicksand, Chakra Petch o Inter', () => {
    expect(offending(all, /quicksand|chakra[ +]petch|['"]Inter['"]|family=Inter/i)).toEqual([]);
  });

  it('non carica niente da Google Fonts', () => {
    // Una ricerca di stringhe, non una regex su un host: qui non si valida un URL, si cerca nel sorgente.
    const googleFontHosts = ['fonts.googleapis.com', 'fonts.gstatic.com'];
    expect(
      offending(all, { test: line => googleFontHosts.some(host => line.includes(host)) })
    ).toEqual([]);
  });

  it('non usa classi di carattere che Tailwind non genera', () => {
    // Anche con un prefisso di variante (`md:`, `prose-headings:`): il prefisso non la fa esistere.
    expect(offending(code, /(?<=[\s"'`{:])font-(?:nunito|display)(?=[\s"'`}])/)).toEqual([]);
  });

  it('non tiene i file di Quicksand', () => {
    expect(existsSync(join(WEB, 'public/fonts/quicksand'))).toBe(false);
  });

  it('non nomina i caratteri tolti nemmeno in storie, documentazione, fixture e file pubblici', () => {
    // Le storie e le pagine MDX sono la documentazione del design system: un carattere tolto che resta
    // lì racconta un'interfaccia che non c'è più. `public/` è servita così com'è dall'app.
    const self = relative(SRC, __filename).replace(/\\/g, '/');
    const everywhere = [
      ...globSync('**/*.{ts,tsx,css,mdx}', { cwd: SRC, absolute: true }).map(file => ({
        file: relative(SRC, file).replace(/\\/g, '/'),
        text: readFileSync(file, 'utf8'),
      })),
      ...globSync('public/**/*.{html,css,js}', { cwd: WEB, absolute: true }).map(file => ({
        file: relative(WEB, file).replace(/\\/g, '/'),
        text: readFileSync(file, 'utf8'),
      })),
    ].filter(({ file }) => file !== self);

    expect(everywhere.some(f => f.file.endsWith('.stories.tsx'))).toBe(true);
    expect(everywhere.some(f => f.file.endsWith('.mdx'))).toBe(true);
    expect(everywhere.some(f => f.file.startsWith('public/'))).toBe(true);
    expect(
      offending(everywhere, /quicksand|chakra[ +_]?petch|['"]Inter['"]|family=Inter|font-inter/i)
    ).toEqual([]);
  });
});
