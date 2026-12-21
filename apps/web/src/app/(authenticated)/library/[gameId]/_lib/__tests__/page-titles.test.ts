/**
 * `/library/[gameId]` — le pagine con un titolo proprio (#5315, tappa 2 di #5297).
 *
 * Il layout del gioco tiene il titolo della scheda: per le pagine che conoscono il gioco solo dopo averlo letto (la
 * pagina del gioco, la chat, i documenti, il segnapunti) lo compone dal gioco; per le pagine del libro game, che hanno
 * il titolo nei metadata di Next, rivendica lo stesso testo (`LIBRO_GAME_TITLES`), perché con la navigazione del client
 * l'annunciatore di rotta legge il titolo prima che arrivi quello dei metadata. Questo test legge l'albero delle pagine:
 * ogni pagina con un titolo nei metadata è nell'elenco, al suo posto, e lo prende da lì; il layout la ritrova dai
 * segmenti che Next gli dà; e le altre pagine il layout le nomina dal gioco.
 */

import { readdirSync, readFileSync } from 'node:fs';
import { join, relative, sep } from 'node:path';

import { describe, expect, it } from 'vitest';

import * as titles from '../page-titles';
import { LIBRO_GAME_TITLES, ownPageTitle } from '../page-titles';

const GAME_DIR = join(__dirname, '..', '..');

/** Ogni `page.tsx` sotto `/library/[gameId]`: il suo posto (`play/[campaignId]`, `''` per la pagina del gioco). */
function gamePages(): { readonly place: string; readonly source: string }[] {
  const pages: { place: string; source: string }[] = [];
  const walk = (dir: string): void => {
    for (const entry of readdirSync(dir, { withFileTypes: true })) {
      const full = join(dir, entry.name);
      if (entry.isDirectory()) walk(full);
      else if (entry.name === 'page.tsx') {
        pages.push({
          place: relative(GAME_DIR, dir).split(sep).filter(Boolean).join('/'),
          source: readFileSync(full, 'utf8'),
        });
      }
    }
  };
  walk(GAME_DIR);
  return pages;
}

/**
 * Il nome della costante che la pagina mette come titolo nei suoi metadata, o null se il titolo non è una costante sola
 * (`title: PLAY_TITLE.toUpperCase()` non è `PLAY_TITLE`).
 */
function metadataTitleConstant(source: string): string | null {
  const match =
    /export\s+const\s+metadata\b[^=]*=\s*\{[^}]*\btitle\s*:\s*([A-Za-z_$][\w$]*)\s*[,}]/s.exec(
      source
    );
  return match ? match[1]! : null;
}

/** La pagina dichiara il suo titolo nei metadata di Next, in qualunque forma. */
function hasOwnTitle(source: string): boolean {
  return (
    /export\s+const\s+metadata\b[^=]*=\s*\{[^}]*\btitle\s*:/s.test(source) ||
    /export\s+(async\s+)?function\s+generateMetadata\b/.test(source)
  );
}

/** I segmenti che Next dà al layout per un posto: un segmento dinamico (`[campaignId]`) arriva col suo valore. */
function segmentsOf(place: string): string[] {
  return place
    .split('/')
    .filter(Boolean)
    .map(part => (part.startsWith('[') ? '9f0c2c55-6a4e-4a43-9d8e-1f3f7a7c0b11' : part));
}

describe('LIBRO_GAME_TITLES', () => {
  it('every page with a title in its metadata is in the list, at its place, and takes its title from it', () => {
    const pages = gamePages();
    // The tree is the one expected: the game page and the libro game are there.
    expect(pages.map(p => p.place)).toEqual(expect.arrayContaining(['', 'play']));

    const owned = pages.filter(p => hasOwnTitle(p.source));
    expect(owned.map(p => p.place).sort()).toEqual([...LIBRO_GAME_TITLES.keys()].sort());
    for (const { place, source } of owned) {
      const constant = metadataTitleConstant(source);
      const value = constant ? (titles as Record<string, unknown>)[constant] : undefined;
      expect({ place, title: value }).toEqual({ place, title: LIBRO_GAME_TITLES.get(place) });
    }
  });

  it('the layout finds the title of each page from the segments Next gives it, and none for the others', () => {
    for (const { place, source } of gamePages()) {
      const expected = hasOwnTitle(source) ? LIBRO_GAME_TITLES.get(place) : undefined;
      expect({ place, title: ownPageTitle(segmentsOf(place)) }).toEqual({ place, title: expected });
    }
  });

  it('the titles are the ones of the libro game, and a segment that is no page of it has none', () => {
    expect(ownPageTitle(['play'])).toBe('Riprendi campagna · Libro game');
    expect(ownPageTitle(['play', 'c1'])).toBe('Campagna libro game');
    expect(ownPageTitle(['play', 'c1', 'translate'])).toBe('Traduci pagina libro game');
    expect(ownPageTitle(['play', 'c1', 'encounter'])).toBe('Encounter Book | MeepleAI');
    for (const segments of [
      [],
      ['agent'],
      ['kb'],
      ['toolkit'],
      ['toolkit', 's1'],
      ['play', 'c1', 'other'],
    ]) {
      expect(ownPageTitle(segments)).toBeUndefined();
    }
  });
});
