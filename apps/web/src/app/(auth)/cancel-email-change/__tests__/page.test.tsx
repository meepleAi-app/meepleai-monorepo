/**
 * cancel-email-change page (#5449): the token of the link reaches the content as a prop.
 */

import { describe, expect, it, vi } from 'vitest';

vi.mock('@/components/auth/EmailChangeLinkContent', () => ({
  EmailChangeLinkContent: () => null,
}));

import CancelEmailChangePage from '../page';

describe('CancelEmailChangePage', () => {
  it('passes the token of the link', async () => {
    const page = await CancelEmailChangePage({
      searchParams: Promise.resolve({ token: 'tok-cancel' }),
    });

    expect(page.props).toEqual({ kind: 'cancel', token: 'tok-cancel' });
  });

  it('passes no token when the link carries none, or carries it twice', async () => {
    const none = await CancelEmailChangePage({ searchParams: Promise.resolve({}) });
    const twice = await CancelEmailChangePage({
      searchParams: Promise.resolve({ token: ['a', 'b'] }),
    });

    expect(none.props).toEqual({ kind: 'cancel', token: undefined });
    expect(twice.props).toEqual({ kind: 'cancel', token: undefined });
  });
});
