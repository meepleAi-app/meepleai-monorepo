/**
 * confirm-email-change page (#5449): the token of the link reaches the content as a prop.
 */

import { describe, expect, it, vi } from 'vitest';

vi.mock('@/components/auth/EmailChangeLinkContent', () => ({
  EmailChangeLinkContent: () => null,
}));

import ConfirmEmailChangePage from '../page';

describe('ConfirmEmailChangePage', () => {
  it('passes the token of the link', async () => {
    const page = await ConfirmEmailChangePage({
      searchParams: Promise.resolve({ token: 'tok-confirm' }),
    });

    expect(page.props).toEqual({ kind: 'confirm', token: 'tok-confirm' });
  });

  it('passes no token when the link carries none, or carries it twice', async () => {
    const none = await ConfirmEmailChangePage({ searchParams: Promise.resolve({}) });
    const twice = await ConfirmEmailChangePage({
      searchParams: Promise.resolve({ token: ['a', 'b'] }),
    });

    expect(none.props).toEqual({ kind: 'confirm', token: undefined });
    expect(twice.props).toEqual({ kind: 'confirm', token: undefined });
  });
});
