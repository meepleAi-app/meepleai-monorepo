/**
 * #5315: the titles of the libro-game pages under `/library/[gameId]`. Each page puts its own in its `metadata`, from
 * here, and the layout of the game claims the same text (`useDocumentTitle`).
 *
 * Why the layout claims it too. On a client navigation (`router.push`, the way the app reaches the libro game) Next
 * mounts the `<title>` of the page's metadata in a later commit than the navigation's, and its route announcer reads
 * `document.title` in the navigation's: in the browser it read the generic title of the app, the one of the page left,
 * or nothing, and a screen reader did not hear where it had arrived. Only back and forward found the page's in time. The
 * layout is mounted already and renders again in the commit of the navigation, so its title is in the document when
 * the announcer reads it.
 *
 * `__tests__/page-titles.test.ts` reads the tree of the pages: every page with a title in its metadata is in
 * `LIBRO_GAME_TITLES`, at its place, takes its title from here, and `ownPageTitle` finds it from the segments.
 */

export const PLAY_TITLE = 'Riprendi campagna · Libro game';
export const CAMPAIGN_TITLE = 'Campagna libro game';
export const TRANSLATE_TITLE = 'Traduci pagina libro game';
export const ENCOUNTER_TITLE = 'Encounter Book | MeepleAI';

/** The pages with a title of their own, by their place under the game (`[name]`: a dynamic segment). */
export const LIBRO_GAME_TITLES: ReadonlyMap<string, string> = new Map([
  ['play', PLAY_TITLE],
  ['play/[campaignId]', CAMPAIGN_TITLE],
  ['play/[campaignId]/translate', TRANSLATE_TITLE],
  ['play/[campaignId]/encounter', ENCOUNTER_TITLE],
]);

/**
 * The title of the page that the segments below the layout of the game lead to (`useSelectedLayoutSegments`: a dynamic
 * segment comes with its value), if it has one of its own; `undefined` for the pages the layout names after the game.
 */
export function ownPageTitle(segments: readonly string[]): string | undefined {
  for (const [place, title] of LIBRO_GAME_TITLES) {
    const parts = place.split('/');
    const matches =
      parts.length === segments.length &&
      parts.every((part, index) => part.startsWith('[') || part === segments[index]);
    if (matches) return title;
  }
  return undefined;
}
