/**
 * UserShellClient tests — #3146 Slice 2 review fix, redone for #5464.
 *
 * The shell used to mount two fixed bottom surfaces of its own (the «back to the game» button and the contextual hand)
 * and had to suppress them on the immersive routes. Both are gone: the game in progress is the bar `DesktopShell`
 * mounts under the top bars, which hides itself on the immersive routes (its own tests). What is left to hold here is
 * the shape of the shell: the status banner and the page inside `DesktopShell`, and nothing beside it.
 */

import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import { UserShellClient } from '../UserShellClient';

vi.mock('../DesktopShell', () => ({
  DesktopShell: ({ children }: { children: React.ReactNode }) => (
    <div data-testid="desktop-shell">{children}</div>
  ),
}));
vi.mock('@/components/features/status-banner', () => ({
  StatusBanner: () => <div data-testid="status-banner" />,
}));
vi.mock('@/components/dashboard', () => ({
  DashboardEngineProvider: ({ children }: { children: React.ReactNode }) => <>{children}</>,
}));

describe('UserShellClient', () => {
  it('renders the status banner, then the page, inside the shell', () => {
    render(<UserShellClient>content</UserShellClient>);

    const shell = screen.getByTestId('desktop-shell');
    expect(shell).toContainElement(screen.getByTestId('status-banner'));
    expect(shell).toHaveTextContent('content');
    // The banner comes first: the page sits under it.
    expect(shell.firstElementChild).toBe(screen.getByTestId('status-banner'));
  });

  it('mounts nothing beside the shell, so nothing floats over the page (#5464)', () => {
    const { container } = render(<UserShellClient>content</UserShellClient>);

    expect(container.children).toHaveLength(1);
    expect(container.firstElementChild).toBe(screen.getByTestId('desktop-shell'));
  });
});
