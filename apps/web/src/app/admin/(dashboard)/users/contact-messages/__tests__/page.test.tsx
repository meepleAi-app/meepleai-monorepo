/**
 * /admin/users/contact-messages — the messages sent from /contact, for the admins (#5266).
 *
 * The page goes through the real client, the real Zod schema and React Query with the production
 * defaults; the double is the network (MSW) on `GET /api/v1/admin/contact-messages`, with the shape
 * of the backend's answer. Words come from the real Italian catalogue.
 */

import type { ReactNode } from 'react';

import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { beforeEach, describe, expect, it } from 'vitest';

import { server } from '@/__tests__/mocks/server';
import { globalRequestCache } from '@/lib/api/core/requestCache';
import { makeQueryClient } from '@/lib/queryClient';
import { ItalianIntl } from '@/test-utils/intl-wrapper';

import ContactMessagesPage from '../page';

const API_BASE = process.env.NEXT_PUBLIC_API_BASE || 'http://localhost:8080';
const LIST_URL = `${API_BASE}/api/v1/admin/contact-messages`;

const ADA = {
  id: '3f2b8c1e-6d4a-4b9f-8e2c-1a7d5b9c0e21',
  name: 'Ada Lovelace',
  email: 'ada@example.com',
  subject: 'support',
  message: 'Il manuale di Azul\nnon si carica.\n\n<b>Grazie</b>',
  receivedAt: '2026-12-08T10:00:00Z',
};

const GRACE = {
  id: '9a1c4e7b-2f3d-4a8e-b6c5-0d9e8f7a6b54',
  name: 'Grace Hopper',
  email: 'grace@example.com',
  subject: 'press',
  message: 'Un articolo su MeepleAI.',
  receivedAt: '2026-12-07T09:30:00Z',
};

function page(items: unknown[], totalCount = items.length, pageNumber = 1) {
  return { items, totalCount, page: pageNumber, pageSize: 20 };
}

/** The production options (`refetchOnMount: false`…), without retries: a test does not retry. */
function newQueryClient(): QueryClient {
  const queryClient = makeQueryClient();
  const defaults = queryClient.getDefaultOptions();
  queryClient.setDefaultOptions({ ...defaults, queries: { ...defaults.queries, retry: false } });
  return queryClient;
}

function renderPage() {
  const queryClient = newQueryClient();
  const Wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={queryClient}>
      <ItalianIntl>{children}</ItalianIntl>
    </QueryClientProvider>
  );
  return render(<ContactMessagesPage />, { wrapper: Wrapper });
}

/** Answers every page request with `body`, and records the query strings it was asked with. */
function answerWith(body: unknown): URLSearchParams[] {
  const queries: URLSearchParams[] = [];
  server.use(
    http.get(LIST_URL, ({ request }) => {
      queries.push(new URL(request.url).searchParams);
      return HttpResponse.json(body);
    })
  );
  return queries;
}

describe('/admin/users/contact-messages (#5266)', () => {
  // Every test asks the same URL: the client's dedup cache would hand a test the previous test's
  // answer (vitest.setup clears the timers that expire its entries).
  beforeEach(() => {
    globalRequestCache.clear();
  });

  it('shows each message: sender, reply link, translated subject, date and text', async () => {
    const queries = answerWith(page([ADA, GRACE]));
    renderPage();

    const [ada, grace] = await screen.findAllByTestId('contact-message');

    expect(within(ada).getByText('Ada Lovelace')).toBeInTheDocument();
    expect(within(ada).getByRole('link', { name: 'ada@example.com' })).toHaveAttribute(
      'href',
      'mailto:ada@example.com?subject=Re%3A%20Supporto%20tecnico'
    );
    expect(within(ada).getByText('Supporto tecnico')).toBeInTheDocument();
    expect(ada.querySelector('time')).toHaveAttribute('datetime', '2026-12-08T10:00:00Z');

    expect(within(grace).getByText('Stampa e Media')).toBeInTheDocument();
    expect(within(grace).getByRole('link', { name: 'grace@example.com' })).toHaveAttribute(
      'href',
      'mailto:grace@example.com?subject=Re%3A%20Stampa%20e%20Media'
    );

    expect(queries.map(q => [q.get('page'), q.get('pageSize')])).toEqual([['1', '20']]);
  });

  it('shows the text as the sender wrote it: line breaks kept, no HTML interpreted', async () => {
    answerWith(page([ADA]));
    renderPage();

    const [ada] = await screen.findAllByTestId('contact-message');
    const text = within(ada).getByText(/Il manuale di Azul/);

    expect(text.textContent).toBe(ADA.message);
    expect(text).toHaveClass('whitespace-pre-wrap');
    expect(ada.querySelector('b')).toBeNull();
  });

  it('shows a key it does not know as it is, without losing the message', async () => {
    answerWith(page([{ ...ADA, subject: 'billing' }]));
    renderPage();

    const [ada] = await screen.findAllByTestId('contact-message');
    expect(within(ada).getByText('billing')).toBeInTheDocument();
    expect(within(ada).getByRole('link', { name: 'ada@example.com' })).toHaveAttribute(
      'href',
      'mailto:ada@example.com?subject=Re%3A%20billing'
    );
  });

  it('keeps a reply link to the sender only: a ? in the address adds no field', async () => {
    answerWith(page([{ ...ADA, email: 'ada@example.com?cc=eve@example.com' }]));
    renderPage();

    const [ada] = await screen.findAllByTestId('contact-message');
    const href = within(ada).getByRole('link').getAttribute('href') ?? '';
    const query = new URLSearchParams(href.slice(href.indexOf('?') + 1));

    expect([...query.keys()]).toEqual(['subject']);
  });

  it('says there is no message when the list is empty', async () => {
    answerWith(page([]));
    renderPage();

    expect(await screen.findByText('Nessun messaggio dal modulo contatti.')).toBeInTheDocument();
    expect(screen.queryAllByTestId('contact-message')).toEqual([]);
  });

  it('says the list could not be loaded when the backend fails', async () => {
    server.use(http.get(LIST_URL, () => HttpResponse.json({}, { status: 500 })));
    renderPage();

    expect(await screen.findByRole('alert')).toHaveTextContent('Caricamento dei messaggi fallito.');
    expect(screen.queryByText('Nessun messaggio dal modulo contatti.')).not.toBeInTheDocument();
  });

  it('pages through the list with the page number the backend reads', async () => {
    const queries = answerWith(page([ADA], 45));
    const user = userEvent.setup();
    renderPage();

    expect(await screen.findByText('Pagina 1 di 3')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Pagina successiva' }));

    expect(await screen.findByText('Pagina 2 di 3')).toBeInTheDocument();
    expect(queries.map(q => q.get('page'))).toEqual(['1', '2']);
  });
});
