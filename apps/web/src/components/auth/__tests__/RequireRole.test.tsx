/**
 * RequireRole — chi entra, chi va al login, e quando il contenuto c'è.
 *
 * #5354: quando la guardia non trova una sessione, manda al login con la pagina chiesta nel `from`. La query ne fa
 * parte: `/library/<id>?play=1` apre il foglio «Chi gioca?», e senza la query dopo il login si torna alla pagina del
 * gioco a foglio chiuso.
 *
 * #5358: con l'utente già letto, il contenuto è nel primo render. Con Indietro, React esegue la navigazione dentro il
 * `popstate`, e il browser rimette lo scroll subito dopo: se in quel momento la guardia mostra ancora l'attesa, la
 * pagina è alta quanto la finestra e lo scroll torna a 0. La guardia legge l'utente da `useCurrentUser`, la query che
 * `AuthProvider` tiene viva per tutta l'app; al montaggio la rilegge comunque.
 *
 * Il client è quello dell'app (`makeQueryClient`), non uno nudo: `useCurrentUser` dichiara da sé `refetchOnMount` e
 * `staleTime`, e qui si prova che rilegge anche sotto le opzioni di produzione.
 */

import { useLayoutEffect, type ReactElement, type ReactNode } from 'react';

import { QueryClientProvider, type QueryClient } from '@tanstack/react-query';
import { render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { userKeys } from '@/hooks/queries/useCurrentUser';
import { makeQueryClient } from '@/lib/queryClient';
import type { AuthUser } from '@/types/auth';

const { replaceMock, getCurrentUserMock } = vi.hoisted(() => ({
  replaceMock: vi.fn(),
  getCurrentUserMock: vi.fn(),
}));

vi.mock('next/navigation', () => ({
  useRouter: () => ({ replace: replaceMock, push: vi.fn(), refresh: vi.fn() }),
}));

vi.mock('@/actions/auth', () => ({
  getCurrentUser: () => getCurrentUserMock(),
}));

vi.mock('@/lib/logger', () => ({
  logger: { error: vi.fn(), warn: vi.fn(), info: vi.fn(), debug: vi.fn() },
}));

import { RequireRole } from '../RequireRole';

const PAGE = '/library/g1?play=1';
const LOGIN = `/login?from=${encodeURIComponent(PAGE)}`;
const USER = { id: 'u1', email: 'u@example.com', role: 'User' } as AuthUser;
const WAITING = 'Verifica autorizzazioni...';

/** A read of `/auth/me` that never answers: what the guard shows before it, or without it. */
const neverAnswers = () => new Promise(() => {});

let client: QueryClient;

/**
 * The text of the document in the first commit of the mount: a sibling's layout effect runs once the whole commit is in
 * the DOM, before any effect can render again. `render` runs inside `act`, which flushes the effects before it returns:
 * what the document holds after it is the last commit, not the first.
 */
function FirstCommitProbe({ seen }: { seen: string[] }): null {
  useLayoutEffect(() => {
    seen.push(document.body.textContent ?? '');
  }, [seen]);
  return null;
}

function renderGuard(
  allowedRoles: string[],
  options: { known?: AuthUser | null; firstCommit?: string[] } = {}
) {
  if (options.known !== undefined) client.setQueryData(userKeys.current(), options.known);
  const wrapper = ({ children }: { children: ReactNode }): ReactElement => (
    <QueryClientProvider client={client}>{children}</QueryClientProvider>
  );
  return render(
    <>
      <RequireRole allowedRoles={allowedRoles}>
        <p>contenuto</p>
      </RequireRole>
      {options.firstCommit && <FirstCommitProbe seen={options.firstCommit} />}
    </>,
    { wrapper }
  );
}

beforeEach(() => {
  replaceMock.mockReset();
  getCurrentUserMock.mockReset();
  client = makeQueryClient();
  window.history.pushState({}, '', PAGE);
});

afterEach(() => {
  client.clear();
  window.history.pushState({}, '', '/');
});

describe('RequireRole — la query della pagina passa dal login (#5354)', () => {
  it('senza sessione manda al login con percorso e query nel from', async () => {
    getCurrentUserMock.mockResolvedValue({ success: false, user: undefined });

    renderGuard(['User']);

    await waitFor(() => {
      expect(replaceMock).toHaveBeenCalledWith(LOGIN);
    });
    expect(screen.queryByText('contenuto')).not.toBeInTheDocument();
  });

  it('se il controllo fallisce manda al login con percorso e query nel from', async () => {
    // getCurrentUser never throws: a failed read comes back with `error`. useCurrentUser tries once more, a second
    // later, before it gives up.
    getCurrentUserMock.mockResolvedValue({
      success: false,
      error: { type: 'network', message: 'rete giù' },
    });

    renderGuard(['User']);

    await waitFor(
      () => {
        expect(replaceMock).toHaveBeenCalledWith(LOGIN);
      },
      { timeout: 4000 }
    );
    expect(screen.queryByText('contenuto')).not.toBeInTheDocument();
  });

  it('con una sessione e il ruolo giusto non manda da nessuna parte', async () => {
    getCurrentUserMock.mockResolvedValue({ success: true, user: USER });

    renderGuard(['User']);

    expect(await screen.findByText('contenuto')).toBeInTheDocument();
    expect(replaceMock).not.toHaveBeenCalled();
  });
});

describe("RequireRole — con l'utente già letto il contenuto è nel primo render (#5358)", () => {
  it('il contenuto è nel primo commit del montaggio, senza l’attesa', () => {
    getCurrentUserMock.mockImplementation(neverAnswers);
    const firstCommit: string[] = [];

    renderGuard(['User'], { known: USER, firstCommit });

    // The commit of the mount is the one React makes inside the `popstate`, and the browser restores the scroll after.
    expect(firstCommit).toHaveLength(1);
    expect(firstCommit[0]).toContain('contenuto');
    expect(firstCommit[0]).not.toContain(WAITING);
  });

  it('senza un utente letto, il primo commit è l’attesa', () => {
    getCurrentUserMock.mockImplementation(neverAnswers);
    const firstCommit: string[] = [];

    renderGuard(['User'], { firstCommit });

    // The probe's other direction: it tells the waiting state from the content.
    expect(firstCommit).toEqual([WAITING]);
  });

  it('al montaggio rilegge comunque la sessione', async () => {
    getCurrentUserMock.mockResolvedValue({ success: true, user: USER });

    renderGuard(['User'], { known: USER });

    await waitFor(() => {
      expect(getCurrentUserMock).toHaveBeenCalledTimes(1);
    });
  });

  it('se la rilettura dice che la sessione non c’è più, manda al login e toglie il contenuto', async () => {
    getCurrentUserMock.mockResolvedValue({ success: false, user: undefined });

    renderGuard(['User'], { known: USER });

    await waitFor(() => {
      expect(replaceMock).toHaveBeenCalledWith(LOGIN);
    });
    expect(screen.queryByText('contenuto')).not.toBeInTheDocument();
  });

  it('una rilettura fallita non butta fuori chi era già dentro', async () => {
    getCurrentUserMock.mockResolvedValue({
      success: false,
      error: { type: 'network', message: 'rete giù' },
    });

    renderGuard(['User'], { known: USER });

    // Both tries of useCurrentUser fail, and the query settles on the error: the user TanStack has stays, as in
    // AuthProvider (#4190).
    await waitFor(
      () => {
        expect(client.getQueryState(userKeys.current())?.status).toBe('error');
      },
      { timeout: 4000 }
    );
    expect(getCurrentUserMock).toHaveBeenCalledTimes(2);
    expect(screen.getByText('contenuto')).toBeInTheDocument();
    expect(replaceMock).not.toHaveBeenCalled();
  });
});

describe('RequireRole — un rifiuto in cache aspetta la rilettura (#5358)', () => {
  it('con il ruolo sbagliato in cache non manda via finché la rilettura non risponde', () => {
    getCurrentUserMock.mockImplementation(neverAnswers);
    const firstCommit: string[] = [];

    renderGuard(['Admin'], { known: USER, firstCommit });

    // `render` has flushed the effects: a redirect decided on the cache would be there already.
    expect(firstCommit).toEqual([WAITING]);
    expect(screen.queryByText('contenuto')).not.toBeInTheDocument();
    expect(replaceMock).not.toHaveBeenCalled();
  });

  it('se la rilettura conferma il ruolo sbagliato, il contenuto non si vede e si va alla destinazione dei non autorizzati', async () => {
    getCurrentUserMock.mockResolvedValue({ success: true, user: USER });

    renderGuard(['Admin'], { known: USER });

    await waitFor(() => {
      expect(replaceMock).toHaveBeenCalledWith('/');
    });
    expect(screen.queryByText('contenuto')).not.toBeInTheDocument();
  });

  it('un ruolo concesso nel frattempo: la rilettura lo trova e il contenuto si vede, senza redirect', async () => {
    getCurrentUserMock.mockResolvedValue({ success: true, user: { ...USER, role: 'Admin' } });

    renderGuard(['Admin'], { known: USER });

    expect(await screen.findByText('contenuto')).toBeInTheDocument();
    expect(replaceMock).not.toHaveBeenCalled();
  });

  it('un anonimo in cache non va al login finché la rilettura non risponde', () => {
    getCurrentUserMock.mockImplementation(neverAnswers);

    renderGuard(['User'], { known: null });

    expect(screen.getByText(WAITING)).toBeInTheDocument();
    expect(replaceMock).not.toHaveBeenCalled();
  });

  it('se la rilettura conferma l’anonimo, va al login senza vedere il contenuto', async () => {
    getCurrentUserMock.mockResolvedValue({ success: false, user: undefined });

    renderGuard(['User'], { known: null });

    await waitFor(() => {
      expect(replaceMock).toHaveBeenCalledWith(LOGIN);
    });
    expect(screen.queryByText('contenuto')).not.toBeInTheDocument();
  });

  it('un anonimo in cache che nel frattempo è entrato vede il contenuto, senza passare dal login', async () => {
    getCurrentUserMock.mockResolvedValue({ success: true, user: USER });

    renderGuard(['User'], { known: null });

    expect(await screen.findByText('contenuto')).toBeInTheDocument();
    expect(replaceMock).not.toHaveBeenCalled();
  });
});

describe('RequireRole — i ruoli', () => {
  it('un SuperAdmin passa ogni ruolo', () => {
    getCurrentUserMock.mockImplementation(neverAnswers);

    renderGuard(['Admin'], { known: { ...USER, role: 'SuperAdmin' } as AuthUser });

    expect(screen.getByText('contenuto')).toBeInTheDocument();
  });
});
