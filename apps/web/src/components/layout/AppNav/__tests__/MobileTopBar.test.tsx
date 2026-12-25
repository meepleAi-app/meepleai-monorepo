import { render, screen, fireEvent } from '@testing-library/react';
import { describe, it, expect, vi } from 'vitest';

vi.mock('next/link', () => ({
  default: ({ children, href, ...props }: any) => (
    <a href={href} {...props}>
      {children}
    </a>
  ),
}));

let mockPathname = '/library';
vi.mock('next/navigation', () => ({
  usePathname: () => mockPathname,
}));

vi.mock('@/stores/notification/store', () => ({
  // Exercise the real selector pattern: useNotificationStore(selectUnreadCount).
  useNotificationStore: (selector: (s: { unreadCount: number }) => unknown) =>
    selector({ unreadCount: 3 }),
  selectUnreadCount: (s: { unreadCount: number }) => s.unreadCount,
}));

import { MobileTopBar, SHOWN_BY_MOBILE_TOP_BAR } from '@/components/layout/AppNav/MobileTopBar';
import { ItalianIntl } from '@/test-utils/intl-wrapper';

function renderBar(props: Partial<React.ComponentProps<typeof MobileTopBar>> = {}) {
  const onHamburgerClick = props.onHamburgerClick ?? vi.fn();
  render(<MobileTopBar {...props} onHamburgerClick={onHamburgerClick} />, {
    wrapper: ItalianIntl,
  });
  return { onHamburgerClick };
}

describe('MobileTopBar — utente (#5464)', () => {
  it('non ha il pulsante «Menu navigazione»: il telefono non ha più il ☰', () => {
    mockPathname = '/library';
    renderBar();
    expect(screen.queryByRole('button', { name: /menu/i })).toBeNull();
    expect(screen.queryByLabelText('Menu navigazione')).toBeNull();
  });

  it('mostra come titolo la sezione corrente', () => {
    mockPathname = '/game-nights/n1';
    renderBar();
    expect(screen.getByText('Serate')).toBeDefined();
  });

  it('su una rotta senza sezione il titolo è MeepleAI', () => {
    mockPathname = '/dashboard';
    renderBar();
    expect(screen.getByText('MeepleAI')).toBeDefined();
  });

  it('renders the notifications link with the unread badge', () => {
    mockPathname = '/library';
    renderBar();
    const bell = screen.getByTestId('mobile-top-bar-notifications');
    expect(bell.getAttribute('href')).toBe('/notifications');
    expect(screen.getByText('3')).toBeDefined();
  });
});

describe('MobileTopBar — admin (#5464)', () => {
  it('con adminMode il ☰ c’è e chiama onHamburgerClick', () => {
    mockPathname = '/admin/overview';
    const { onHamburgerClick } = renderBar({ adminMode: true });
    const btn = screen.getByRole('button', { name: 'Menu navigazione' });
    fireEvent.click(btn);
    expect(onHamburgerClick).toHaveBeenCalledTimes(1);
  });

  it('forces the title to "Admin" in adminMode', () => {
    mockPathname = '/admin/overview';
    renderBar({ adminMode: true });
    expect(screen.getByText('Admin')).toBeDefined();
  });

  it('con adminMode il link delle notifiche resta', () => {
    mockPathname = '/admin/overview';
    renderBar({ adminMode: true });
    expect(screen.getByTestId('mobile-top-bar-notifications')).toBeDefined();
  });
});

describe('MobileTopBar — una sola riga di titolo sul telefono (#5487)', () => {
  // The root page of a section has an h1 with the title the bar already shows («Tu» on /me): on the phone the h1 takes
  // `SHOWN_BY_MOBILE_TOP_BAR`, out of view but in the document, for screen readers and the route announcer.
  it("la classe dell'h1 lo toglie alla vista dove la barra si vede, cioè sotto md", () => {
    renderBar();

    expect(screen.getByTestId('mobile-top-bar')).toHaveClass('md:hidden');
    expect(SHOWN_BY_MOBILE_TOP_BAR).toBe('max-md:sr-only');
  });
});
