/**
 * /pricing — i limiti dei piani letti dalla rotta pubblica (#4387).
 *
 * La pagina diceva «10 chat al mese» e «2 giochi salvati» mentre il backend applica i limiti di
 * `TierDefinition`: domande al giorno, giochi in libreria, giochi privati. Qui la pagina passa dal
 * client vero, dallo schema Zod vero e da React Query; il doppio è di rete (MSW) su
 * `GET /api/v1/tiers`, con la forma della risposta del backend.
 *
 * I valori del doppio NON sono quelli di seed (Free 20/5/3, Premium 200/50): un numero scritto a
 * mano nella pagina che coincidesse col seme passerebbe. Per lo stesso motivo il nome della card a
 * pagamento è «Premium Plus» e non «Premium» (D3-a: il nome viene dal `DisplayName`).
 *
 * Due percorsi. Il server legge i piani e rende la pagina con le card già nell'HTML (`page.tsx`):
 * lo fissano i test con `renderToString`. Se il server non ci riesce, li legge il browser
 * (`PricingPageClient` senza dati iniziali): caricamento, errore e risposta.
 */

import type { ReactElement } from 'react';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { renderToString } from 'react-dom/server';
import { describe, expect, it, vi } from 'vitest';

import { server } from '@/__tests__/mocks/server';
import { makeQueryClient } from '@/lib/queryClient';

import PricingPage from '../page';
import { PricingPageClient, type PricingPageClientProps } from '../page-client';

vi.mock('next/navigation', () => ({
  useRouter: () => ({ push: vi.fn(), replace: vi.fn() }),
}));

const API_BASE = process.env.NEXT_PUBLIC_API_BASE || 'http://localhost:8080';
const TIERS_URL = `${API_BASE}/api/v1/tiers`;

const FREE = {
  name: 'free',
  displayName: 'Free',
  maxAgentQueriesPerDay: 7,
  maxLibraryGames: 4,
  maxPrivateGames: 2,
};

const PREMIUM = {
  name: 'premium',
  displayName: 'Premium Plus',
  maxAgentQueriesPerDay: 150,
  maxLibraryGames: 40,
  maxPrivateGames: 12,
};

/**
 * Una riga con un limite, in qualunque forma: quella nuova («7 domande al giorno», «Giochi privati
 * senza limite») e quelle vecchie («10 chat al mese», «2 giochi salvati», «Giochi illimitati»).
 */
const LIMIT_ROW = /\d+\s+(domand[ae]|chat|gioc(o|hi))\b|illimitat|senza limite/i;

function expectNoLimitRows(): void {
  expect(screen.queryAllByText(LIMIT_ROW).map(el => el.textContent)).toEqual([]);
}

/**
 * Né il nome né il prezzo né la CTA della card a pagamento: senza la risposta la pagina non sa come
 * si chiama il piano (D3-a), e un nome scritto a mano («Premium», «Pro») o una card senza righe dei
 * limiti la farebbero ricomparire. Il testo per i lettori di schermo («Carico i piani Free e a
 * pagamento…») non contiene «premium» né «pro».
 */
function expectNoPaidCard(): void {
  expect(screen.queryByText(/premium|\bpro\b/i)).not.toBeInTheDocument();
  expect(screen.queryByText('€9/mese')).not.toBeInTheDocument();
  expect(screen.queryByRole('link', { name: /^Scegli/ })).not.toBeInTheDocument();
  expect(screen.queryByRole('button', { name: PAID_CTA })).not.toBeInTheDocument();
}

/** #5233: la CTA della card a pagamento, che non porta da nessuna parte. */
const PAID_CTA = 'Presto disponibile';

function answerWith(body: unknown): void {
  server.use(http.get(TIERS_URL, () => HttpResponse.json(body)));
}

/**
 * Il client con le opzioni della produzione (`lib/queryClient.ts`: `refetchOnMount: false`,
 * `staleTime` di cinque minuti…), tranne i tentativi: un test non riprova. Con un `new QueryClient()`
 * nudo una query si rilegge al montaggio, e un test scritto su quello prova un comportamento che
 * l'app non ha.
 */
function newQueryClient(): QueryClient {
  const queryClient = makeQueryClient();
  const defaults = queryClient.getDefaultOptions();
  queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retry: false } });
  return queryClient;
}

function withQueryClient(element: ReactElement, queryClient = newQueryClient()): ReactElement {
  return <QueryClientProvider client={queryClient}>{element}</QueryClientProvider>;
}

/** Il percorso del browser: nessun piano dal server, la pagina li chiede da sé. */
function renderPage(props: PricingPageClientProps = {}, queryClient = newQueryClient()) {
  return render(withQueryClient(<PricingPageClient {...props} />, queryClient));
}

/** L'HTML che il server manda: la pagina (server component) e poi la resa in stringa. */
async function renderServerHtml(): Promise<string> {
  return renderToString(withQueryClient(await PricingPage()));
}

/** Le richieste a `GET /api/v1/tiers`, con le credenziali con cui sono partite. */
function countRequests(body: unknown): { credentials: RequestCredentials[] } {
  const seen = { credentials: [] as RequestCredentials[] };
  server.use(
    http.get(TIERS_URL, ({ request }) => {
      seen.credentials.push(request.credentials);
      return HttpResponse.json(body);
    })
  );
  return seen;
}

/** La card che porta questo nome: la radice di `PricingCard`. */
function cardNamed(name: string): HTMLElement {
  const card = screen.getByText(name).closest<HTMLElement>('[data-highlighted]');
  if (!card) throw new Error(`Nessuna card col nome «${name}»`);
  return card;
}

describe('/pricing — i limiti dei piani (#4387)', () => {
  it('mostra, per Free e Premium, i numeri letti dalla rotta, in domande al giorno', async () => {
    answerWith([FREE, PREMIUM]);
    renderPage();

    const free = await screen.findByText('7 domande al giorno');
    const freeCard = cardNamed('Free');
    expect(freeCard).toContainElement(free);
    expect(within(freeCard).getByText('4 giochi in libreria')).toBeInTheDocument();
    expect(within(freeCard).getByText('2 giochi privati')).toBeInTheDocument();
    expect(within(freeCard).getByText('€0')).toBeInTheDocument();

    const premiumCard = cardNamed('Premium Plus');
    expect(within(premiumCard).getByText('150 domande al giorno')).toBeInTheDocument();
    expect(within(premiumCard).getByText('40 giochi in libreria')).toBeInTheDocument();
    expect(within(premiumCard).getByText('12 giochi privati')).toBeInTheDocument();
    expect(within(premiumCard).getByText('€9/mese')).toBeInTheDocument();
  });

  it('la card a pagamento prende il nome dal DisplayName (D3-a)', async () => {
    answerWith([FREE, PREMIUM]);
    renderPage();

    await screen.findByText('150 domande al giorno');
    expect(cardNamed('Premium Plus')).toHaveAttribute('data-highlighted', 'true');
    expect(screen.queryByText('Pro')).not.toBeInTheDocument();
  });

  /**
   * #5233: la CTA portava a `/register?plan=pro`, che nessuno legge, e registrava un utente Free. Chi era già
   * autenticato, cioè chi arriva dall'avviso di quota, tornava in libreria senza un messaggio. Oggi nessuno può
   * pagare: la CTA dice «Presto disponibile» e non porta da nessuna parte.
   */
  it('la CTA della card a pagamento dice «Presto disponibile» e non porta da nessuna parte (#5233)', async () => {
    answerWith([FREE, PREMIUM]);
    renderPage();

    await screen.findByText('150 domande al giorno');
    const paidCard = cardNamed('Premium Plus');
    const cta = within(paidCard).getByRole('button', { name: PAID_CTA });
    expect(cta).toBeDisabled();
    expect(within(paidCard).queryByRole('link')).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /^Scegli/ })).not.toBeInTheDocument();
    expect(document.querySelector('a[href*="plan="]')).toBeNull();
    // La card gratuita resta un link alla registrazione.
    expect(within(cardNamed('Free')).getByRole('link', { name: 'Inizia gratis' })).toHaveAttribute(
      'href',
      '/register'
    );
  });

  it('non promette disdetta né cambi di piano, che nessun meccanismo applica (#5233)', async () => {
    answerWith([FREE, PREMIUM]);
    renderPage();

    await screen.findByText('7 domande al giorno');
    expect(screen.queryByText(/cancella quando vuoi/i)).not.toBeInTheDocument();
    expect(screen.queryByText(/in qualsiasi momento/i)).not.toBeInTheDocument();
  });

  /**
   * #5268: «Multi-agent completo», «Priority support» e «Support community» non esistono; «RAG hybrid search» e
   * «Game nights & diary» valgono per tutti i piani, non per il Premium; «Session mode base» non diceva quale limite.
   * «Gratuito per sempre» e «aggiornamenti gratuiti» promettevano cose che nessuno ha deciso.
   */
  it('le card dicono solo ciò che il codice applica, e ciò che vale per tutti non sta nel Premium (#5268)', async () => {
    answerWith([FREE, PREMIUM]);
    renderPage();

    await screen.findByText('7 domande al giorno');
    for (const gone of [
      'Multi-agent completo',
      'Priority support',
      'Support community',
      'Session mode base',
      'RAG hybrid search',
      'Game nights & diary',
    ]) {
      expect(screen.queryByText(gone)).not.toBeInTheDocument();
    }
    expect(screen.queryByText(/per sempre|forever/i)).not.toBeInTheDocument();
    expect(screen.queryByText(/aggiornamenti gratuiti/i)).not.toBeInTheDocument();
  });

  it('dice ciò che vale in tutti i piani, e che durante l’alpha è gratuito (#5268)', async () => {
    answerWith([FREE, PREMIUM]);
    renderPage();

    await screen.findByText('7 domande al giorno');
    expect(screen.getByText(/^In tutti i piani: /)).toHaveTextContent(
      'In tutti i piani: le risposte sui regolamenti dei tuoi giochi, il catalogo della community, le serate di gioco e il diario.'
    );
    expect(
      screen.getByText("Nessun contratto. Durante l'alpha MeepleAI è gratuito.")
    ).toBeInTheDocument();
  });

  it('non promette più chat al mese, giochi salvati o limiti illimitati', async () => {
    answerWith([FREE, PREMIUM]);
    renderPage();

    await screen.findByText('7 domande al giorno');
    for (const old of [
      '10 chat al mese',
      '2 giochi salvati',
      'Giochi illimitati',
      'Chat illimitate',
    ]) {
      expect(screen.queryByText(old)).not.toBeInTheDocument();
    }
  });

  /**
   * #5232, decisione 1: il backend non ha un piano Team, e la card vendeva account multipli, una KB condivisa e un
   * pannello admin che nessun piano applica. La pagina mostra Free e Premium, su due colonne.
   */
  it('la card Team non c’è più: Free e Premium su due colonne (#5232)', async () => {
    answerWith([FREE, PREMIUM]);
    renderPage();

    await screen.findByText('7 domande al giorno');
    expect(screen.queryByText('Team')).not.toBeInTheDocument();
    expect(screen.queryByText('€29/mese')).not.toBeInTheDocument();
    expect(screen.queryByText('5 account inclusi')).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Contattaci' })).not.toBeInTheDocument();
    const cards = document.querySelectorAll('[data-highlighted]');
    expect(cards).toHaveLength(2);
    expect(cards[0].parentElement).toHaveClass('md:grid-cols-2');
  });

  it('un piano che non è free né premium non compare, anche se la risposta lo porta (D2-a)', async () => {
    // Il filtro vero è nel gestore del backend (D1-a). La pagina ha un prezzo solo per free e
    // premium, quindi un altro piano non ha una card in cui stare.
    answerWith([
      FREE,
      {
        name: 'normal',
        displayName: 'Normal',
        maxAgentQueriesPerDay: 33,
        maxLibraryGames: 21,
        maxPrivateGames: 9,
      },
      PREMIUM,
    ]);
    renderPage();

    await screen.findByText('150 domande al giorno');
    expect(screen.queryByText(/\bnormal\b/i)).not.toBeInTheDocument();
    expect(screen.queryByText('33 domande al giorno')).not.toBeInTheDocument();
  });

  it('un limite null è «senza limite», e 1 è al singolare', async () => {
    answerWith([
      { ...FREE, maxAgentQueriesPerDay: 1, maxLibraryGames: 1, maxPrivateGames: 1 },
      { ...PREMIUM, maxAgentQueriesPerDay: null, maxLibraryGames: null, maxPrivateGames: null },
    ]);
    renderPage();

    const unlimited = await screen.findByText('Domande al giorno senza limite');
    const premiumCard = cardNamed('Premium Plus');
    expect(premiumCard).toContainElement(unlimited);
    expect(within(premiumCard).getByText('Giochi in libreria senza limite')).toBeInTheDocument();
    expect(within(premiumCard).getByText('Giochi privati senza limite')).toBeInTheDocument();

    const freeCard = cardNamed('Free');
    expect(within(freeCard).getByText('1 domanda al giorno')).toBeInTheDocument();
    expect(within(freeCard).getByText('1 gioco in libreria')).toBeInTheDocument();
    expect(within(freeCard).getByText('1 gioco privato')).toBeInTheDocument();

    expect(screen.queryByText(/null|\b0 domand/i)).not.toBeInTheDocument();
  });

  it('un piano assente dalla risposta non ha una card: niente nome né numeri inventati', async () => {
    // Il backend non riempie un piano mancante con i default del codice (#4387): lo lascia fuori.
    answerWith([FREE]);
    renderPage();

    await screen.findByText('7 domande al giorno');
    expect(screen.queryByText('€9/mese')).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /^Scegli/ })).not.toBeInTheDocument();
  });

  it('in caricamento non mostra né i numeri né il nome della card a pagamento', async () => {
    let release!: () => void;
    const gate = new Promise<void>(resolve => {
      release = resolve;
    });
    let requested = false;
    server.use(
      http.get(TIERS_URL, async () => {
        requested = true;
        await gate;
        return HttpResponse.json([FREE, PREMIUM]);
      })
    );
    renderPage();

    // La richiesta è partita e resta aperta: quello che la pagina mostra ora è il caricamento.
    // I numeri si controllano prima di tutto il resto, così un segnaposto con numeri (per esempio
    // degli zeri) fa fallire proprio questa asserzione.
    await vi.waitFor(() => expect(requested).toBe(true));
    expectNoLimitRows();
    expect(screen.getByRole('status')).toHaveTextContent('Carico i piani');
    expectNoPaidCard();
    // #5232: senza i piani non c'è nessuna card; prima restava quella Team, scritta nella pagina.
    expect(document.querySelectorAll('[data-highlighted]')).toHaveLength(0);

    // La richiesta si chiude dentro il test: il caricamento era proprio il suo.
    release();
    expect(await screen.findByText('7 domande al giorno')).toBeInTheDocument();
    expect(screen.queryByRole('status')).not.toBeInTheDocument();
  });

  it('se la rotta fallisce lo dice, e non mostra numeri: niente «0 domande»', async () => {
    server.use(http.get(TIERS_URL, () => HttpResponse.json({ error: 'boom' }, { status: 500 })));
    renderPage();

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Non riesco a leggere i limiti dei piani'
    );
    expectNoLimitRows();
    expectNoPaidCard();
    // #5232: senza i piani non c'è nessuna card; prima restava quella Team, scritta nella pagina.
    expect(document.querySelectorAll('[data-highlighted]')).toHaveLength(0);
  });

  it('la richiesta del browser non porta la sessione: la risposta non ne dipende', async () => {
    // Un cookie che il backend ferma (email non verificata a grazia scaduta → 403) o rifiuta
    // (impersonificazione scaduta → 401) faceva di /pricing una pagina d'errore.
    const seen = countRequests([FREE, PREMIUM]);
    renderPage();

    await screen.findByText('7 domande al giorno');
    expect(seen.credentials).toEqual(['omit']);
  });

  it('con i piani letti dal server non li richiede subito di nuovo', async () => {
    // Dal guscio server vero: i piani e l'ora della lettura arrivano da `page.tsx`.
    answerWith([FREE, PREMIUM]);
    const element = await PricingPage();
    const seen = countRequests([{ ...FREE, maxAgentQueriesPerDay: 99 }, PREMIUM]);
    const queryClient = newQueryClient();
    render(withQueryClient(element, queryClient));

    // Subito, senza attese: i numeri sono quelli arrivati dal server. Gli effetti del montaggio
    // sono già girati, quindi una rilettura sarebbe già partita.
    expect(screen.getByText('7 domande al giorno')).toBeInTheDocument();
    expect(queryClient.isFetching()).toBe(0);
    expect(seen.credentials).toEqual([]);
  });

  it('se la lettura del server è più vecchia di un minuto, la rilegge appena montata', async () => {
    // Con l'ISR la pagina servita può avere un minuto o più: un limite cambiato dall'admin nel
    // frattempo arriva lo stesso, e senza ricaricare.
    // Il server ha letto i piani 61 secondi fa: `page.tsx` passa l'ora della lettura, e il client
    // la confronta con lo `staleTime` di un minuto.
    answerWith([FREE, PREMIUM]);
    const now = Date.now();
    const clock = vi.spyOn(Date, 'now').mockReturnValue(now - 61_000);
    const element = await PricingPage();
    clock.mockRestore();
    const seen = countRequests([{ ...FREE, maxAgentQueriesPerDay: 99 }, PREMIUM]);
    render(withQueryClient(element));

    expect(screen.getByText('7 domande al giorno')).toBeInTheDocument();
    expect(await screen.findByText('99 domande al giorno')).toBeInTheDocument();
    expect(seen.credentials).toEqual(['omit']);
  });

  it('un limite mancante nella risposta è un errore, non «senza limite»', async () => {
    // `null` vuol dire illimitato; un campo assente no. Lo schema lo rifiuta.
    const { maxPrivateGames: _omitted, ...premiumWithoutPrivate } = PREMIUM;
    answerWith([FREE, premiumWithoutPrivate]);
    renderPage();

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Non riesco a leggere i limiti dei piani'
    );
    expectNoLimitRows();
  });
});

describe('/pricing — l’HTML del server (#4387)', () => {
  it('ha già le card di Free e Premium, coi numeri e i nomi dei piani', async () => {
    answerWith([FREE, PREMIUM]);

    const html = await renderServerHtml();

    // Senza JavaScript (anteprime dei link, crawler, rete lenta) la pagina dice lo stesso.
    for (const text of [
      '7 domande al giorno',
      '4 giochi in libreria',
      '2 giochi privati',
      '150 domande al giorno',
      'Premium Plus',
      '€0',
      '€9/mese',
      'Inizia gratis',
      PAID_CTA,
    ]) {
      expect(html).toContain(text);
    }
    expect(html).toContain('href="/register"');
    for (const gone of ['plan=pro', '€29/mese', 'Contattaci', 'Cancella quando vuoi']) {
      expect(html).not.toContain(gone);
    }
    expect(html).not.toContain('Carico i piani');
  });

  it('se il server non legge i piani, l’HTML non inventa numeri e il browser li legge', async () => {
    let calls = 0;
    server.use(
      http.get(TIERS_URL, () => {
        calls += 1;
        return calls === 1
          ? HttpResponse.json({ error: 'boom' }, { status: 500 })
          : HttpResponse.json([FREE, PREMIUM]);
      })
    );

    const element = await PricingPage();
    const html = renderToString(withQueryClient(element));
    expect(html).toContain('Carico i piani');
    expect(html).not.toMatch(LIMIT_ROW);
    expect(html).not.toContain('€9/mese');

    render(withQueryClient(element));
    expect(await screen.findByText('7 domande al giorno')).toBeInTheDocument();
    expect(calls).toBe(2);
  });
});
