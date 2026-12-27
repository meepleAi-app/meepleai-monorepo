/**
 * @vitest-environment jsdom
 *
 * #4755: le schede di «Le tue partite». «Attive» è la pagina stessa, le partite live dell'utente; «Storico» porta al
 * registro, dove le partite concluse hanno vincitore e durata. Prima puntava a `/sessions?tab=history`, che la pagina
 * ignorava: mostrava la stessa lista.
 */

import { render } from '@testing-library/react';
import { beforeEach, describe, expect, it, vi } from 'vitest';

const useMiniNavConfig = vi.hoisted(() => vi.fn());
vi.mock('@/hooks/useMiniNavConfig', () => ({ useMiniNavConfig }));

const tabParam = vi.hoisted(() => ({ value: null as string | null }));
vi.mock('next/navigation', () => ({
  useSearchParams: () => ({ get: (key: string) => (key === 'tab' ? tabParam.value : null) }),
}));

import SessionsLayout from '../layout';

type MiniNavTab = { id: string; label: string; href: string };

function lastTabs(): MiniNavTab[] {
  const config = useMiniNavConfig.mock.calls.at(-1)?.[0] as { tabs: MiniNavTab[] } | undefined;
  return config?.tabs ?? [];
}

beforeEach(() => {
  useMiniNavConfig.mockReset();
  tabParam.value = null;
});

describe('SessionsLayout — schede (#4755)', () => {
  it('«Storico» porta al registro delle partite', () => {
    render(<SessionsLayout>contenuto</SessionsLayout>);
    expect(lastTabs().find(tab => tab.id === 'history')?.href).toBe('/play-records');
  });

  it('«Attive» resta la pagina stessa, ed è la scheda accesa anche con un vecchio ?tab=history', () => {
    tabParam.value = 'history';
    render(<SessionsLayout>contenuto</SessionsLayout>);
    expect(lastTabs().find(tab => tab.id === 'active')?.href).toBe('/sessions');
    const config = useMiniNavConfig.mock.calls.at(-1)?.[0] as { activeTabId: string };
    expect(config.activeTabId).toBe('active');
  });
});
