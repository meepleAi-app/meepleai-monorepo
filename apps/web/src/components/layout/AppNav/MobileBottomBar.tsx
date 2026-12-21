'use client';

import Link from 'next/link';
import { usePathname } from 'next/navigation';

import { PRIMARY_SECTIONS, activeSection } from '@/config/navigation';
import { useTranslation } from '@/hooks/useTranslation';
import { cn } from '@/lib/utils';

import { isImmersiveRoute } from './immersive-routes';

// Re-exported for the existing MobileBottomBar test + the AppNav barrel.
export { isImmersiveRoute };

interface MobileBottomBarProps {
  className?: string;
}

/**
 * Mobile bottom tab bar: the three primary sections of the app — Giochi, Serate, Tu
 * (`PRIMARY_SECTIONS`, #5464). Hidden at `md`+ and on immersive in-session routes.
 *
 * It is the whole of the phone's navigation: there is no ☰ menu for a user, and
 * everything that is not a section lives under «Tu». The «Live» slot that used to
 * replace a tab while a session was running is gone with the five tabs: the game in
 * progress gets its own bar, not a link in this one.
 */
export function MobileBottomBar({ className }: MobileBottomBarProps) {
  const pathname = usePathname();
  const { t } = useTranslation();

  if (isImmersiveRoute(pathname)) {
    return null;
  }

  const current = activeSection(pathname);

  return (
    <nav
      data-testid="mobile-bottom-bar"
      aria-label="Navigazione principale"
      className={cn(
        // 🔴 #4060 — `bottom` consuma `--cookie-banner-height`, non e' `bottom-0`.
        //
        // Misurato a 390x844 con `document.elementFromPoint` sul centro della barra: con
        // `bottom-0` il banner cookie (`fixed bottom-0 z-50`, 281px a questa larghezza
        // perche' la riga dei pulsanti va a capo) la copriva su TUTTE e sei le rotte
        // provate — dashboard, library, games, play-records, settings, game-nights/new.
        // Non e' un controllo secondario nascosto: e' la navigazione primaria mobile, e
        // finche' il consenso non e' dato l'utente non puo' cambiare sezione.
        //
        // Il banner e' a `z-50` e questa barra a `z-40`, quindi nessun ordine di DOM la
        // salva: va spostata, non sovrapposta. La variabile vale `0px` quando il banner
        // non e' montato (default in design-tokens.css), quindi a consenso dato la barra
        // torna esattamente dov'era.
        //
        // #5406: l'altezza e' il token che `main` tiene libero in fondo (`DesktopShell`). Data
        // dal contenuto la barra era di 68 px (1 + 8 + 47 + 12, misurata), contro i 64 di
        // `pb-16`: gli ultimi 4 px di ogni pagina le finivano sotto, e sulla chat del gioco, che
        // riempie la finestra, era il fondo del campo della domanda.
        'fixed inset-x-0 bottom-[var(--cookie-banner-height,0px)] z-40 flex h-[var(--size-mobile-nav-height)] border-t px-2 pb-3 pt-2 md:hidden',
        className
      )}
      style={{
        backdropFilter: 'blur(14px)',
        WebkitBackdropFilter: 'blur(14px)',
        background: 'var(--glass-bg)',
        borderColor: 'var(--border)',
      }}
    >
      {PRIMARY_SECTIONS.map(section => {
        const Icon = section.icon;
        const active = section.id === current;
        return (
          <Link
            key={section.id}
            href={section.href}
            // `bottom-tab-<id>`, not `section.testId`: the top bar shows the same sections, and
            // two elements with one test id in the page make `getByTestId` ambiguous.
            data-testid={`bottom-tab-${section.id}`}
            aria-current={active ? 'page' : undefined}
            className={cn(
              'flex min-h-[44px] flex-1 flex-col items-center justify-center gap-0.5 rounded-md py-1 text-[10px] font-bold transition-colors focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring',
              active ? 'text-entity-game-text' : 'text-muted-foreground hover:text-foreground'
            )}
          >
            <Icon className={cn('h-[22px] w-[22px] transition-transform', active && 'scale-105')} />
            <span>{t(section.labelKey)}</span>
          </Link>
        );
      })}
    </nav>
  );
}
