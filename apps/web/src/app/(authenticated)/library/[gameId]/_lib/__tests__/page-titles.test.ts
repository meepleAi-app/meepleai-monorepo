/**
 * `/library/[gameId]` — quali pagine hanno un titolo proprio (#5315, tappa 2 di #5297).
 *
 * Il layout del gioco tiene il titolo della scheda per le pagine che conoscono il gioco solo dopo averlo letto (la
 * pagina del gioco, la chat, i documenti, il segnapunti). Le pagine con il titolo nei metadata di Next (il libro game,
 * sotto `/play`) se lo tengono: lì il layout non rivendica niente (`SEGMENTS_WITH_OWN_TITLE`). Una pagina nuova con i
 * suoi metadata sotto un altro segmento sarebbe coperta dal layout, e una pagina senza metadata sotto `/play` avrebbe il
 * titolo generico: questo test legge l'albero delle pagine e tiene l'elenco uguale ai file.
 */

import { readdirSync, readFileSync } from 'node:fs';
import { join, relative, sep } from 'node:path';

import { describe, expect, it } from 'vitest';

import { SEGMENTS_WITH_OWN_TITLE } from '../page-titles';

const GAME_DIR = join(__dirname, '..', '..');

/** Ogni `page.tsx` sotto `/library/[gameId]`, col percorso relativo e il segmento subito sotto il layout. */
function gamePages(): {
  readonly page: string;
  readonly segment: string | null;
  readonly source: string;
}[] {
  const pages: { page: string; segment: string | null; source: string }[] = [];
  const walk = (dir: string): void => {
    for (const entry of readdirSync(dir, { withFileTypes: true })) {
      const full = join(dir, entry.name);
      if (entry.isDirectory()) walk(full);
      else if (entry.name === 'page.tsx') {
        const parts = relative(GAME_DIR, full).split(sep);
        pages.push({
          page: parts.join('/'),
          segment: parts.length > 1 ? parts[0]! : null,
          source: readFileSync(full, 'utf8'),
        });
      }
    }
  };
  walk(GAME_DIR);
  return pages;
}

/** La pagina dichiara il suo titolo nei metadata di Next. */
function hasOwnTitle(source: string): boolean {
  return (
    /export\s+const\s+metadata\b[^=]*=\s*\{[^}]*\btitle\s*:/s.test(source) ||
    /export\s+(async\s+)?function\s+generateMetadata\b/.test(source)
  );
}

describe('SEGMENTS_WITH_OWN_TITLE', () => {
  it('the layout leaves the title alone exactly under the pages that have one in their metadata', () => {
    const pages = gamePages();
    // The tree is the one expected: the game page and the libro game are there.
    expect(pages.map(p => p.page)).toEqual(expect.arrayContaining(['page.tsx', 'play/page.tsx']));

    const rows = pages.map(({ page, segment, source }) => ({
      page,
      ownTitle: hasOwnTitle(source),
      leftAlone: SEGMENTS_WITH_OWN_TITLE.has(segment ?? ''),
    }));
    for (const row of rows) expect(row).toEqual({ ...row, leftAlone: row.ownTitle });
  });

  it('the libro game is one of them, and the game page is not', () => {
    expect(SEGMENTS_WITH_OWN_TITLE.has('play')).toBe(true);
    for (const segment of ['', 'agent', 'kb', 'toolkit', 'toolbox']) {
      expect(SEGMENTS_WITH_OWN_TITLE.has(segment)).toBe(false);
    }
  });
});
