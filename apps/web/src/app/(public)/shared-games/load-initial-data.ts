/**
 * La lettura del catalogo per la resa server di `/shared-games` (#5253).
 *
 * Sta fuori da `page.tsx` perché una pagina di Next può esportare solo i nomi che Next conosce, e
 * questa funzione si prova da sola.
 *
 * **Quando un errore del catalogo si tollera.** La pagina è ISR (`revalidate = 60`). A runtime ogni
 * rigenerazione ha già una pagina precedente, almeno quella della build: se la lettura del catalogo
 * fallisce e l'errore risale, Next tiene quella e riprova. Se l'errore venisse ingoiato, la resa
 * «riuscirebbe» senza giochi e Next metterebbe in cache, al posto della pagina buona, un catalogo
 * vuoto: misurato sullo stack locale, 298 KB con i giochi contro 39 KB senza, e il vuoto restava
 * anche dopo il ritorno dell'API. Chi esegue JavaScript recupera, perché il corpo client rilegge il
 * catalogo quando non lo riceve; anteprime dei link e crawler no. Quindi l'errore si tollera solo
 * dove una pagina precedente non c'è: durante la build (`next build` imposta `NEXT_PHASE` prima del
 * prerender), quando l'API di solito non è raggiungibile, e in sviluppo. È lo schema di `/pricing`
 * (`load-initial-tiers.ts`, #4387).
 *
 * **Contributori e categorie si tollerano sempre.** Sono di contorno (la classifica a lato e la
 * mappa dei generi del filtro). Se un loro errore facesse risalire la resa, un endpoint accessorio
 * rotto in modo persistente fermerebbe per sempre l'aggiornamento del catalogo: meglio una pagina
 * con il catalogo fresco e la classifica vuota, con un avviso nel log.
 */

import {
  getCategories,
  getTopContributors,
  searchSharedGames,
  type GameCategory,
  type PagedSharedGames,
  type TopContributor,
} from '@/lib/api/shared-games';

export interface SsrInitialData {
  readonly initial: PagedSharedGames | null;
  readonly contributors: readonly TopContributor[];
  readonly categories: readonly GameCategory[];
}

type Env = Readonly<Record<string, string | undefined>>;

function toleratesCatalogFailure(env: Env): boolean {
  return env.NEXT_PHASE === 'phase-production-build' || env.NODE_ENV !== 'production';
}

function warnDegraded(what: string, reason: unknown): void {
  console.warn(
    `[shared-games] lettura sul server non riuscita (${what}), la pagina esce senza: ${String(reason)}`
  );
}

/**
 * @param env L'ambiente da cui leggere la fase di Next: `process.env`, tranne nei test.
 * @returns Catalogo, contributori e categorie; un elemento accessorio illeggibile resta vuoto.
 * @throws L'errore della lettura del catalogo, a runtime in produzione.
 */
export async function loadInitialData(env: Env = process.env): Promise<SsrInitialData> {
  const [gamesResult, contributorsResult, categoriesResult] = await Promise.allSettled([
    searchSharedGames({ pageSize: 100 }, { next: { revalidate: 60 } }),
    getTopContributors(5, { next: { revalidate: 60 } }),
    getCategories({ next: { revalidate: 3600 } }),
  ]);

  let initial: PagedSharedGames | null = null;
  if (gamesResult.status === 'fulfilled') {
    initial = gamesResult.value;
  } else if (toleratesCatalogFailure(env)) {
    // Build o sviluppo: niente catalogo dal server, lo legge il browser.
    warnDegraded('catalogo', gamesResult.reason);
  } else {
    throw gamesResult.reason;
  }

  let contributors: readonly TopContributor[] = [];
  if (contributorsResult.status === 'fulfilled') {
    contributors = contributorsResult.value;
  } else {
    warnDegraded('top-contributors', contributorsResult.reason);
  }

  let categories: readonly GameCategory[] = [];
  if (categoriesResult.status === 'fulfilled') {
    categories = categoriesResult.value;
  } else {
    warnDegraded('categories', categoriesResult.reason);
  }

  return { initial, contributors, categories };
}
