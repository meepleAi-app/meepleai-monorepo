/**
 * Gate di architettura — #5464 (tappa 4 di #5297): chi cambia lo stato di una partita rinnova la barra **e** la home.
 *
 * **Il difetto.** La barra della partita in corso (`GET /live-sessions/in-progress`) e la home della libreria
 * (`GET /library/home`, «in corso» e giorno dell'ultima partita di una carta) leggono le stesse partite. Con i default
 * dell'app una lettura non si rilegge da sola: se chi avvia, mette in pausa, riprende o completa una partita ne
 * invalida una sola, la carta e la barra restano in disaccordo fino a due minuti. È successo davvero: i punti di
 * scrittura (store, foglio «Chi gioca?», hook di completamento…) invalidavano la sola barra.
 *
 * **Cosa controlla.** `inProgressLiveSessionKey` compare, sotto `src` (test e story esclusi), solo in
 * `hooks/queries/useInProgressLiveSession.ts`, dove la query la legge e `invalidateLiveSessionDependents` la invalida
 * insieme a `libraryHomeKey`. Un punto nuovo che la importa per invalidarla da sé fa fallire il gate: deve chiamare
 * `invalidateLiveSessionDependents` (o `useInvalidateInProgressLiveSession`).
 *
 * Un nome importato con un alias (`import { inProgressLiveSessionKey as k }`) si vede comunque: resta il nome.
 */

import { readFileSync } from 'node:fs';
import { join, relative } from 'node:path';

import { sync as globSync } from 'glob';
import { describe, expect, it } from 'vitest';

const SRC = join(process.cwd(), 'src');
const OWNER = 'hooks/queries/useInProgressLiveSession.ts';
const KEY_NAME = /\binProgressLiveSessionKey\b/;

function sourceFiles(): Map<string, string> {
  const files = globSync('**/*.{ts,tsx}', { cwd: SRC, absolute: true }).filter(
    file => !/[\\/]__tests__[\\/]|\.test\.|\.stories\./.test(file)
  );
  return new Map(
    files.map(file => [relative(SRC, file).replace(/\\/g, '/'), readFileSync(file, 'utf8')])
  );
}

function filesNaming(sources: Map<string, string>): string[] {
  return [...sources].filter(([, source]) => KEY_NAME.test(source)).map(([file]) => file);
}

describe('la barra e la home si rinnovano insieme (#5464)', () => {
  it('il rilevatore vede il nome, anche con un alias, e non scambia un nome più lungo', () => {
    expect(KEY_NAME.test("import { inProgressLiveSessionKey as k } from '@/x';")).toBe(true);
    expect(KEY_NAME.test('qc.invalidateQueries({ queryKey: inProgressLiveSessionKey })')).toBe(
      true
    );
    expect(KEY_NAME.test('const myinProgressLiveSessionKeys = 1;')).toBe(false);
  });

  it('solo il modulo della barra nomina la sua chiave: chi invalida chiama invalidateLiveSessionDependents', () => {
    expect(filesNaming(sourceFiles())).toEqual([OWNER]);
  });
});
