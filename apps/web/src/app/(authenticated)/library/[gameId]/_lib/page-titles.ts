/**
 * #5315: the segments under `/library/[gameId]` whose pages have their title in their own metadata: the libro game
 * (`/play` and below: «Riprendi campagna · Libro game», «Campagna libro game», «Encounter Book | MeepleAI», «Traduci
 * pagina libro game»). The layout of the game claims no title there, and the tab and Next's route announcer read the
 * page's. The other pages under the game know it only once it is read, and the layout names them.
 *
 * `__tests__/page-titles.test.ts` reads the tree of the pages and keeps this list equal to the ones with metadata.
 */
export const SEGMENTS_WITH_OWN_TITLE: ReadonlySet<string> = new Set(['play']);
