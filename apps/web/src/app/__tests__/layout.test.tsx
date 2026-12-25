/**
 * #5315: the root layout and the scroll to the top of a new page.
 *
 * `globals.css` makes `<html>` scroll smoothly. On a client navigation Next brings the new page to the top with
 * `document.documentElement.scrollTop = 0`, and it turns smooth scrolling off for that write only when `<html>` says
 * `data-scroll-behavior="smooth"` (Next 16, `disableSmoothScrollDuringRouteTransition`). Without the attribute the write
 * starts an animation, the page is still down when Next checks where its first element is, and Next falls back to
 * `scrollIntoView()` on that element, the one under the sticky top bar: a game page opened from a card far down the
 * library started 56 px down, its band under the bar. Measured in the browser, it cannot be in jsdom, which neither
 * scrolls nor animates: this test holds the rule (the source is read, as the architecture gates do; vitest runs from
 * apps/web).
 */

import { readFileSync } from 'node:fs';
import { join } from 'node:path';

import { Children, type ReactElement, type ReactNode } from 'react';
import { describe, expect, it, vi } from 'vitest';

import { RouteTitleAnnouncer } from '@/components/accessible/RouteTitleAnnouncer';

import RootLayout from '../layout';

vi.mock('../providers', () => ({
  AppProviders: ({ children }: { children: ReactNode }) => children,
}));

const GLOBALS_CSS = join(process.cwd(), 'src', 'styles', 'globals.css');

describe('RootLayout — the scroll of a new page (#5315)', () => {
  it('<html> that scrolls smoothly tells Next so, and a new page opens from its top', () => {
    // The first `html { … }` rule of globals.css: the one that sets how the page scrolls.
    const smooth = /(^|\n)\s*html\s*\{[^}]*scroll-behavior:\s*smooth/.test(
      readFileSync(GLOBALS_CSS, 'utf8')
    );

    const html = RootLayout({ children: null }) as ReactElement<Record<string, unknown>>;

    expect(html.type).toBe('html');
    expect(html.props['data-scroll-behavior']).toBe(smooth ? 'smooth' : undefined);
  });
});

describe('RootLayout — the titles a page sets late (#5357)', () => {
  it('mounts the announcer of late titles once, in <body>, beside the app', () => {
    const html = RootLayout({ children: null }) as ReactElement<{
      children: ReactElement<{ children: ReactNode }>;
    }>;
    const body = html.props.children;

    expect(body.type).toBe('body');
    const inBody = Children.toArray(body.props.children) as ReactElement[];
    expect(inBody.filter(child => child.type === RouteTitleAnnouncer)).toHaveLength(1);
  });
});
