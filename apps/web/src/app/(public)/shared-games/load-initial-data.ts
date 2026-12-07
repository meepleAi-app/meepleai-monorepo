/**
 * La lettura del catalogo per la resa server di `/shared-games` (#5253).
 *
 * Sta fuori da `page.tsx` perché una pagina di Next può esportare solo i nomi che Next conosce, e
 * questa funzione si prova da sola.
 *
 * **Quando un errore del catalogo o delle categorie si tollera.** La pagina è ISR (`revalidate = 60`). A runtime ogni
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
 * **Le categorie seguono la regola del catalogo.** Sono la mappa nome → id del filtro per genere,
 * e arrivano al client solo da qui: con una mappa vuota in cache ogni genere scelto diventa «tutti»,
 * in silenzio, e il browser non la rilegge. Il rischio di fermare il catalogo è piccolo: la lettura
 * ha `revalidate: 3600` nella cache dei dati di Next, quindi in una rigenerazione va in rete solo una
 * volta l'ora.
 *
 * **I contributori si tollerano sempre.** Sono la classifica a lato, decorativa. Se un loro errore
 * facesse risalire la resa, un endpoint accessorio rotto in modo persistente fermerebbe per sempre
 * l'aggiornamento del catalogo: meglio un catalogo fresco con la classifica vuota, e un avviso nel
 * log.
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

function toleratesRequiredFailure(env: Env): boolean {
  return env.NEXT_PHASE === 'phase-production-build' || env.NODE_ENV !== 'production';
}

function warnDegraded(what: string, reason: unknown): void {
  console.warn(
    `[shared-games] lettura sul server non riuscita (${what}), la pagina esce senza: ${String(reason)}`
  );
}

/**
 * @param env L'ambiente da cui leggere la fase di Next: `process.env`, tranne nei test.
 * @returns Catalogo, contributori e categorie; dove una lettura fallita si tollera, il valore è vuoto.
 * @throws L'errore della lettura del catalogo o delle categorie, a runtime in produzione.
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
  } else if (toleratesRequiredFailure(env)) {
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
  } else if (toleratesRequiredFailure(env)) {
    warnDegraded('categories', categoriesResult.reason);
  } else {
    throw categoriesResult.reason;
  }

  return { initial, contributors, categories };
}
