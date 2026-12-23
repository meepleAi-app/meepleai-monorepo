/**
 * RequireRole — la destinazione che porta al login (#5354).
 *
 * Quando la guardia lato client non trova una sessione, manda al login con la pagina chiesta nel
 * `from`. La query ne fa parte: `/library/<id>?play=1` apre il foglio «Chi gioca?», e senza la
 * query dopo il login si torna alla pagina del gioco a foglio chiuso.
 */

import { render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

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

describe('RequireRole — la query della pagina passa dal login (#5354)', () => {
  beforeEach(() => {
    replaceMock.mockReset();
    getCurrentUserMock.mockReset();
    window.history.pushState({}, '', PAGE);
  });

  afterEach(() => {
    window.history.pushState({}, '', '/');
  });

  it('senza sessione manda al login con percorso e query nel from', async () => {
    getCurrentUserMock.mockResolvedValue({ success: false, user: null });

    render(
      <RequireRole allowedRoles={['User']}>
        <p>contenuto</p>
      </RequireRole>
    );

    await waitFor(() => {
      expect(replaceMock).toHaveBeenCalledWith(`/login?from=${encodeURIComponent(PAGE)}`);
    });
    expect(screen.queryByText('contenuto')).not.toBeInTheDocument();
  });

  it('se il controllo fallisce manda al login con percorso e query nel from', async () => {
    getCurrentUserMock.mockRejectedValue(new Error('rete giù'));

    render(
      <RequireRole allowedRoles={['User']}>
        <p>contenuto</p>
      </RequireRole>
    );

    await waitFor(() => {
      expect(replaceMock).toHaveBeenCalledWith(`/login?from=${encodeURIComponent(PAGE)}`);
    });
  });

  it('con una sessione e il ruolo giusto non manda da nessuna parte', async () => {
    getCurrentUserMock.mockResolvedValue({
      success: true,
      user: { id: 'u1', email: 'u@example.com', role: 'User' },
    });

    render(
      <RequireRole allowedRoles={['User']}>
        <p>contenuto</p>
      </RequireRole>
    );

    expect(await screen.findByText('contenuto')).toBeInTheDocument();
    expect(replaceMock).not.toHaveBeenCalled();
  });
});
