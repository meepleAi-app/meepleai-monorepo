'use client';

import type { ReactNode } from 'react';

import { usePathname } from 'next/navigation';

import { AppTopBar } from '@/components/layout/AppNav/AppTopBar';
import { fillsViewport, isImmersiveRoute } from '@/components/layout/AppNav/immersive-routes';
import { MobileBottomBar } from '@/components/layout/AppNav/MobileBottomBar';
import { MobileTopBar } from '@/components/layout/AppNav/MobileTopBar';
import { LiveSessionBar } from '@/components/layout/LiveSessionBar';
import { cn } from '@/lib/utils';

import { EmailVerificationBanner } from './EmailVerificationBanner';
import { MiniNavSlot } from './MiniNavSlot';
import { SessionBanner } from './SessionBanner';

interface DesktopShellProps {
  children: ReactNode;
}

/**
 * Authenticated user shell (sp4-dashboard navbar).
 * Desktop/tablet: {@link AppTopBar}. Mobile: {@link MobileTopBar} (title + 🔔) +
 * {@link MobileBottomBar}, the three primary sections Giochi, Serate and Tu.
 *
 * #5464: the phone has no ☰ menu and the shell mounts no drawer. The bottom bar holds
 * the three sections and the «Tu» page holds the rest of the destinations. The only
 * hamburger left is the admin shell's (`MobileTopBar adminMode` → `AdminSideDrawer`).
 *
 * #5464: {@link LiveSessionBar}, the game in progress, sits right under the top bars on every page of the shell.
 *
 * #1977 (audit follow-up of umbrella #1974, finding F18): the topbar is the single
 * source-of-truth for primary navigation on desktop; a persistent left sidebar
 * duplicated it and was removed (#2158 deleted the orphaned `MainSidebar/` too).
 * Do not re-introduce one.
 *
 * The bottom-bar clearance padding is dropped on immersive routes, where the
 * bottom bar hides itself (kept in sync via {@link isImmersiveRoute}).
 *
 * #5406: on the routes that fill the window ({@link fillsViewport}, the chat of a
 * game) the root is as tall as the window, not taller, and `main` is a flex
 * column that can shrink (`min-h-0`): the page takes what is left under the bars
 * and the banners, and the document does not scroll. The bottom padding stays,
 * so the page still ends above the bottom bar on the phone.
 *
 * The bottom padding is the height of `MobileBottomBar`, the same token
 * (`--size-mobile-nav-height`, #5406): with `pb-16` it was 64 px against a bar of
 * 68, and the last 4 px of every page ended under the bar.
 *
 * #4060: "the window" is the window minus the cookie banner. While the banner is
 * on screen the page scrolls in an area that ends where the banner begins
 * (globals.css), as tall as `100dvh - --cookie-banner-height`, and the root
 * measures itself on that area: at `h-dvh` the chat would be taller than it, and
 * its field would end out of view. The var is 0px without the banner.
 */
export function DesktopShell({ children }: DesktopShellProps) {
  const pathname = usePathname();
  const immersive = isImmersiveRoute(pathname);
  const fills = fillsViewport(pathname);

  return (
    <div
      className={cn(
        'flex flex-col bg-[var(--bg)]',
        fills
          ? 'h-[calc(100dvh-var(--cookie-banner-height,0px))]'
          : 'min-h-[calc(100dvh-var(--cookie-banner-height,0px))]'
      )}
    >
      <AppTopBar />
      <MobileTopBar />

      {/*
        #5464: the game in progress, read from the server: «Wingspan · In corso da 45 min · 3 giocatori · Riprendi».
        In the flow, under the top bar and above the banners, not over the content. It renders nothing on the immersive
        routes (the live page has its own bar) and on the page of the game it is about (which has its own «Partita in
        corso»). It replaces the top-bar pill, the «Live» slot of the bottom bar, the «back to the game» button and
        the contextual hand.
      */}
      <LiveSessionBar />

      {/*
        F23a #1974 (audit 2026-06-07): mount MiniNavSlot so pages that call
        `useMiniNavConfig(...)` (e.g. `/games`, `/library`, `/discover`) get
        their tab strip rendered. The component is a no-op when no page has
        registered a config — safe to keep mounted globally. Pre-fix, the
        store was being updated but no consumer rendered it.
      */}
      <MiniNavSlot />

      {/*
        F1 #1974 (audit 2026-06-07): render the verify-email banner while the
        BE-reported `emailVerified` flag is `false`. Hidden when the field is
        true, undefined, or the user query is still loading.
      */}
      <EmailVerificationBanner />

      <SessionBanner />

      <main
        id="main-content"
        className={cn(
          'flex-1 overflow-y-auto overflow-x-clip min-w-0',
          fills && 'flex min-h-0 flex-col',
          !immersive && 'pb-[var(--size-mobile-nav-height)] md:pb-0'
        )}
      >
        {children}
      </main>

      <MobileBottomBar />
    </div>
  );
}
