/**
 * /contact — the form sends what the backend keeps, and the page promises nothing else (#5266).
 *
 * The form said «Ti risponderemo il prima possibile» and «entro 24-48 ore lavorative», showed a
 * `mailto:` to an unverified mailbox and two social buttons that went nowhere, while the backend
 * kept nothing. Now the message is kept and shown to the admins; the page says that and only that.
 *
 * The page goes through the real client (`api.contact.send`); the double is the network (MSW) on
 * `POST /api/v1/contact`, so the asserted body is the one the backend receives. Words come from
 * the real catalogues.
 */

import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { http, HttpResponse } from 'msw';
import { describe, expect, it, vi } from 'vitest';

import { server } from '@/__tests__/mocks/server';
import en from '@/locales/en.json';
import it_ from '@/locales/it.json';
import { EnglishIntl, ItalianIntl } from '@/test-utils/intl-wrapper';

import ContactPage from '../page';

vi.mock('next/navigation', () => ({
  useRouter: () => ({ push: vi.fn(), replace: vi.fn() }),
}));

const API_BASE = process.env.NEXT_PUBLIC_API_BASE || 'http://localhost:8080';
const CONTACT_URL = `${API_BASE}/api/v1/contact`;
const MESSAGE_ID = '7b0c1f9e-3a4d-4c2b-9f1e-2d6a8b5c4e10';

/** The bodies of the `POST /api/v1/contact` requests, answered as the backend does (200, the id). */
function captureSends(): unknown[] {
  const bodies: unknown[] = [];
  server.use(
    http.post(CONTACT_URL, async ({ request }) => {
      bodies.push(await request.json());
      return HttpResponse.json(MESSAGE_ID);
    })
  );
  return bodies;
}

async function fillAndSend(user: ReturnType<typeof userEvent.setup>, labels: typeof it_) {
  const form = labels.pages.contact.form;
  await user.type(screen.getByLabelText(form.name), 'Ada Lovelace');
  await user.type(screen.getByLabelText(form.email), 'ada@example.com');
  await user.selectOptions(screen.getByLabelText(form.subject), 'support');
  await user.type(screen.getByLabelText(form.message), 'Il manuale di Azul{enter}non si carica.');
  await user.click(screen.getByRole('button', { name: form.submit }));
}

describe('/contact (#5266)', () => {
  it('sends the fields and an empty honeypot, then says what happens to the message', async () => {
    const bodies = captureSends();
    const user = userEvent.setup();
    render(<ContactPage />, { wrapper: ItalianIntl });

    await fillAndSend(user, it_);

    expect(await screen.findByRole('status')).toHaveTextContent(
      "Messaggio ricevuto. Lo legge il team di MeepleAI; se serve una risposta, ti scriviamo all'indirizzo che hai indicato."
    );
    expect(bodies).toEqual([
      {
        name: 'Ada Lovelace',
        email: 'ada@example.com',
        subject: 'support',
        message: 'Il manuale di Azul\nnon si carica.',
        website: '',
      },
    ]);
  });

  it('says the same in English', async () => {
    captureSends();
    const user = userEvent.setup();
    render(<ContactPage />, { wrapper: EnglishIntl });

    await fillAndSend(user, en as unknown as typeof it_);

    expect(await screen.findByRole('status')).toHaveTextContent(
      "Message received. The MeepleAI team reads it; if a reply is needed, we'll write to the address you gave."
    );
  });

  it('shows the error, and no success, when the backend refuses the message', async () => {
    server.use(http.post(CONTACT_URL, () => HttpResponse.json({}, { status: 422 })));
    const user = userEvent.setup();
    render(<ContactPage />, { wrapper: ItalianIntl });

    await fillAndSend(user, it_);

    expect(await screen.findByRole('alert')).toHaveTextContent(it_.pages.contact.form.error);
    expect(screen.queryByRole('status')).not.toBeInTheDocument();
  });

  it('keeps the honeypot away from people: hidden, out of the tab order, not autofilled', () => {
    render(<ContactPage />, { wrapper: ItalianIntl });

    const honeypot = screen.getByTestId('contact-honeypot');
    expect(honeypot).toHaveAttribute('aria-hidden', 'true');
    expect(honeypot).toHaveClass('sr-only');

    const input = within(honeypot).getByLabelText(it_.pages.contact.form.honeypot);
    expect(input).toHaveAttribute('name', 'website');
    expect(input).toHaveAttribute('tabindex', '-1');
    expect(input).toHaveAttribute('autocomplete', 'off');

    // Not in the accessibility tree: the textboxes a person meets are the name, the email and the message.
    expect(screen.getAllByRole('textbox')).toHaveLength(3);
  });

  it('promises no response time, no mailbox and no social channel', () => {
    const { container } = render(<ContactPage />, { wrapper: ItalianIntl });

    expect(container.querySelector('a[href^="mailto:"]')).toBeNull();
    const text = container.textContent ?? '';
    expect(text).not.toMatch(/24|48/);
    expect(text).not.toMatch(/twitter|discord/i);
    expect(text).not.toMatch(/@meepleai\./i);

    // What it says instead: where the message goes and how long it is kept.
    expect(screen.getByTestId('contact-what-happens')).toHaveTextContent(
      'Arriva al team di MeepleAI. Lo conserviamo per 90 giorni, poi lo cancelliamo.'
    );
  });
});
