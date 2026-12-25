'use client';

/**
 * «Tu» (`/me`, #5464 tappa 4): il contenuto della terza sezione.
 *
 * Sul telefono «Tu» è la scheda in basso che prende il posto del menu ☰, quindi qui trova tutto ciò che non è un
 * gioco né una serata: in cima l'intestazione con iniziali, nome ed email (porta a `/profile`); poi le voci di tutti
 * i giorni (`ME_DAILY_LINKS`, con il numero delle notifiche non lette); sotto «Altro» quelle rare
 * (`ME_MORE_LINKS` filtrate per ruolo); in fondo il tema (con il tema attuale accanto) e «Esci». Da `lg` in su ha due
 * colonne: nella prima riga le voci di tutti i giorni a sinistra e «Altro» a destra, nella seconda il tema e «Esci»
 * a sinistra.
 *
 * Mockup approvato: `admin-mockups/design_files/page-library-home-and-nav.html`, `state-04-tu`. I link e le
 * etichette vengono dalla stessa configurazione del menu dell'avatar (`config/navigation.ts`): una voce aggiunta
 * lì compare in entrambi. Il DOM è nell'ordine del telefono (voci, «Altro», tema, «Esci») e la griglia di `lg` lo
 * segue per righe (riga 1: voci, «Altro»; riga 2: tema, «Esci»): l'ordine del focus è quello della lettura, su
 * entrambi i layout. Niente `order-*` né `row-span-*`: un elemento che scavalca una riga rimette il focus in disordine
 * (WCAG 2.4.3), e `MePage.test.tsx` lo verifica sulle classi.
 */

import type { JSX } from 'react';

import { ChevronRight, LogOut, SunMoon } from 'lucide-react';
import Link from 'next/link';

import { SHOWN_BY_MOBILE_TOP_BAR } from '@/components/layout/AppNav/MobileTopBar';
import { ThemeToggle, useThemeToggle } from '@/components/ui/navigation/ThemeToggle';
import { ME_DAILY_LINKS, ME_MORE_LINKS, linksForRole, type MeLink } from '@/config/navigation';
import { useCurrentUser } from '@/hooks/queries/useCurrentUser';
import { useLogout } from '@/hooks/useLogout';
import { useTranslation } from '@/hooks/useTranslation';
import { cn } from '@/lib/utils';
import { useNotificationStore, selectUnreadCount } from '@/stores/notification/store';

// Niente colore del testo qui: ogni riga porta il suo (`text-foreground`, `text-destructive-text`). Due classi
// `text-*` di colore sullo stesso elemento le decide l'ordine del CSS compilato, non quello della stringa.
const ROW = 'flex min-h-[46px] items-center gap-3 px-3 text-sm font-bold transition-colors';
const ROW_INTERACTIVE =
  'hover:bg-muted focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-inset focus-visible:ring-ring';
const LIST = 'overflow-hidden rounded-lg border border-border bg-card divide-y divide-border';

/** Le iniziali: due lettere dal nome («Luca Rinaldi» → LR), una dall'email se il nome manca. */
function initialsOf(displayName: string | null | undefined, email: string): string {
  const words = (displayName ?? '').trim().split(/\s+/).filter(Boolean);
  if (words.length >= 2) {
    return `${words[0].charAt(0)}${words[1].charAt(0)}`.toUpperCase();
  }
  const first = words[0] ?? email.trim();
  return first.charAt(0).toUpperCase() || 'U';
}

interface LinkRowProps {
  readonly link: MeLink;
  /** Notifiche non lette: conta solo sulla riga «Notifiche». */
  readonly unreadCount: number;
}

function LinkRow({ link, unreadCount }: LinkRowProps): JSX.Element {
  const { t } = useTranslation();
  const Icon = link.icon;
  const unread = link.id === 'notifications' ? unreadCount : 0;

  return (
    <li>
      <Link
        href={link.href}
        data-testid={link.testId}
        aria-label={
          unread > 0 ? t('navigation.me.notificationsUnread', { count: unread }) : undefined
        }
        className={`${ROW} ${ROW_INTERACTIVE} text-foreground`}
      >
        <Icon aria-hidden="true" className="h-[18px] w-[18px] shrink-0 text-muted-foreground" />
        <span className="min-w-0 flex-1 truncate">{t(link.labelKey)}</span>
        {unread > 0 && (
          <span
            data-testid="me-unread-count"
            className="flex h-5 min-w-5 items-center justify-center rounded-full bg-destructive px-1.5 text-[11px] font-extrabold text-destructive-foreground"
          >
            {unread > 9 ? '9+' : unread}
          </span>
        )}
        <ChevronRight aria-hidden="true" className="h-4 w-4 shrink-0 text-muted-foreground" />
      </Link>
    </li>
  );
}

export function MePage(): JSX.Element {
  const { t } = useTranslation();
  const { data: user } = useCurrentUser();
  const { logout, isPending: isLoggingOut } = useLogout();
  const unreadCount = useNotificationStore(selectUnreadCount);
  const theme = useThemeToggle();

  const moreLinks = linksForRole(ME_MORE_LINKS, user?.role);
  const name = user?.displayName?.trim() || user?.email || '';

  return (
    <div data-testid="me-page" className="mx-auto w-full max-w-5xl px-4 py-4 lg:px-8 lg:py-6">
      {/* #5487: on the phone the top bar already says «Tu»; the h1 stays for screen readers. */}
      <h1
        className={cn(
          'font-heading text-2xl font-extrabold text-foreground',
          SHOWN_BY_MOBILE_TOP_BAR
        )}
      >
        {t('navigation.me.title')}
      </h1>

      {user && (
        <Link
          href="/profile"
          data-testid="me-profile-link"
          className="mt-3 flex min-w-0 items-center gap-3 rounded-lg focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2"
        >
          <span
            aria-hidden="true"
            className="flex h-12 w-12 shrink-0 items-center justify-center rounded-full bg-primary font-extrabold text-primary-foreground lg:h-16 lg:w-16 lg:text-lg"
          >
            {initialsOf(user.displayName, user.email)}
          </span>
          <span className="min-w-0">
            <span className="block truncate text-base font-bold text-foreground lg:text-2xl">
              {name}
            </span>
            <span className="block truncate text-xs font-bold text-muted-foreground">
              {user.email}
            </span>
          </span>
        </Link>
      )}

      <div
        data-testid="me-columns"
        className="mt-4 grid gap-4 lg:grid-cols-2 lg:items-start lg:gap-x-6"
      >
        <ul data-testid="me-daily" className={`${LIST} lg:col-start-1 lg:row-start-1`}>
          {ME_DAILY_LINKS.map(link => (
            <LinkRow key={link.id} link={link} unreadCount={unreadCount} />
          ))}
        </ul>

        <section data-testid="me-more" className="lg:col-start-2 lg:row-start-1">
          <h2 className="mb-2 text-xs font-extrabold uppercase tracking-wider text-muted-foreground">
            {t('navigation.me.more')}
          </h2>
          <ul className={LIST}>
            {moreLinks.map(link => (
              <LinkRow key={link.id} link={link} unreadCount={unreadCount} />
            ))}
          </ul>
        </section>

        <ul data-testid="me-account" className={`${LIST} lg:col-start-1 lg:row-start-2`}>
          <li className={`${ROW} text-foreground`}>
            <SunMoon
              aria-hidden="true"
              className="h-[18px] w-[18px] shrink-0 text-muted-foreground"
            />
            <span className="min-w-0 flex-1">{t('navigation.me.theme')}</span>
            {/* Il tema di adesso, come nel mockup; il pulsante accanto è l'unico elemento interattivo della riga
                e si chiama con l'azione («Attiva tema scuro»). Prima del montaggio il tema non si sa: niente valore. */}
            {theme.mounted && (
              <span
                data-testid="me-theme-value"
                className="text-xs font-bold text-muted-foreground"
              >
                {theme.isDark ? t('navigation.me.themeDark') : t('navigation.me.themeLight')}
              </span>
            )}
            <ThemeToggle />
          </li>
          <li>
            <button
              type="button"
              onClick={logout}
              disabled={isLoggingOut}
              data-testid="me-logout"
              className={`${ROW} ${ROW_INTERACTIVE} w-full text-left text-destructive-text disabled:cursor-not-allowed disabled:opacity-60`}
            >
              <LogOut aria-hidden="true" className="h-[18px] w-[18px] shrink-0" />
              <span className="min-w-0 flex-1">
                {isLoggingOut ? t('navigation.loggingOut') : t('navigation.logout')}
              </span>
            </button>
          </li>
        </ul>
      </div>
    </div>
  );
}
