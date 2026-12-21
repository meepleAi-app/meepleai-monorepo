/**
 * Tests for the navigation configuration (#5464): the three primary sections and the links
 * under «Tu» / «Altro». The flat `UNIFIED_NAV_ITEMS` list and the ActionBar helpers were
 * retired with the old navigation; the test below keeps them from coming back.
 */

import { describe, it, expect } from 'vitest';

import { LOCALES, flattenMessages, getMessages } from '@/locales';

import * as navigationModule from '../navigation';

import {
  ME_DAILY_LINKS,
  ME_MORE_LINKS,
  PRIMARY_SECTIONS,
  activeSection,
  linksForRole,
} from '../navigation';

describe('le esportazioni della navigazione (#5464)', () => {
  it('non ci sono più liste di id per superficie: la navigazione è PRIMARY_SECTIONS', () => {
    // The old placement lists (top bar, bottom tabs, user pill), their label overrides and the
    // picker that read them. Matched by shape, so a renamed copy would not slip through.
    const leftovers = Object.keys(navigationModule).filter(name =>
      /NAV_IDS$|LABEL_OVERRIDES$|^pick/.test(name)
    );
    expect(leftovers).toEqual([]);
  });

  it("la lista piatta e gli helper dell'ActionBar sono spariti", () => {
    // Read by nobody once the five-link bar and the phone drawer were gone (#5464).
    const retired = [
      'UNIFIED_NAV_ITEMS',
      'NAV_ITEMS',
      'MAX_NAV_ITEMS',
      'TOTAL_SLOTS',
      'filterNavItemsByRole',
      'isUnifiedNavItemActive',
      'isNavItemActive',
      'getNavItemsForBreakpoint',
      'getOverflowNavItems',
      'getContextActionSlots',
    ];
    expect(Object.keys(navigationModule).filter(name => retired.includes(name))).toEqual([]);
  });
});

// ---------------------------------------------------------------------------
// Tappa 4 (#5464): tre sezioni primarie — Giochi, Serate, Tu
// ---------------------------------------------------------------------------

describe('PRIMARY_SECTIONS', () => {
  it("ha le tre sezioni, nell'ordine Giochi, Serate, Tu", () => {
    expect(PRIMARY_SECTIONS.map(section => section.id)).toEqual(['games', 'nights', 'me']);
    expect(PRIMARY_SECTIONS.map(section => section.href)).toEqual([
      '/library',
      '/game-nights',
      '/me',
    ]);
  });

  it('ogni sezione ha etichetta, icona e testId propri', () => {
    expect(PRIMARY_SECTIONS.map(section => section.labelKey)).toEqual([
      'navigation.sections.games',
      'navigation.sections.nights',
      'navigation.sections.me',
    ]);
    expect(new Set(PRIMARY_SECTIONS.map(section => section.testId)).size).toBe(
      PRIMARY_SECTIONS.length
    );
    PRIMARY_SECTIONS.forEach(section => {
      expect(section.icon).toBeDefined();
    });
  });
});

describe('activeSection', () => {
  it.each([
    ['/library', 'games'],
    ['/library/abc', 'games'],
    ['/library/wishlist', 'games'],
    ['/games', 'games'],
    ['/games/abc', 'games'],
    ['/discover', 'games'],
    ['/game-nights', 'nights'],
    ['/game-nights/x', 'nights'],
    ['/me', 'me'],
    ['/chat', 'me'],
    ['/chat/abc', 'me'],
    ['/sessions', 'me'],
    ['/players', 'me'],
    ['/notifications', 'me'],
    ['/settings/account', 'me'],
    ['/profile', 'me'],
    ['/play-records', 'me'],
    ['/gamebook', 'me'],
    ['/toolkit', 'me'],
    ['/toolkits', 'me'],
    ['/editor', 'me'],
  ])('%s → %s', (pathname, expected) => {
    expect(activeSection(pathname)).toBe(expected);
  });

  it.each(['/admin', '/admin/overview', '/librarything', '/game-nightsfoo', '/', '/dashboard'])(
    '%s → null',
    pathname => {
      expect(activeSection(pathname)).toBeNull();
    }
  );
});

describe('linksForRole', () => {
  const ids = (links: readonly { id: string }[]): string[] => links.map(link => link.id);

  it('un utente semplice non vede editor né admin', () => {
    const visible = ids(linksForRole(ME_MORE_LINKS, 'User'));
    expect(visible).not.toContain('editor');
    expect(visible).not.toContain('admin');
    expect(visible).toContain('catalog');
  });

  it.each([null, undefined, '', 'unknown'])('il ruolo %p non vede editor né admin', role => {
    const visible = ids(linksForRole(ME_MORE_LINKS, role));
    expect(visible).not.toContain('editor');
    expect(visible).not.toContain('admin');
  });

  it('un editor vede editor ma non admin', () => {
    const visible = ids(linksForRole(ME_MORE_LINKS, 'Editor'));
    expect(visible).toContain('editor');
    expect(visible).not.toContain('admin');
  });

  it('un superadmin vede editor e admin', () => {
    const visible = ids(linksForRole(ME_MORE_LINKS, 'SuperAdmin'));
    expect(visible).toContain('editor');
    expect(visible).toContain('admin');
  });

  it('un admin vede editor e admin, senza badare alle maiuscole', () => {
    expect(ids(linksForRole(ME_MORE_LINKS, 'admin'))).toEqual(ids(ME_MORE_LINKS));
    expect(ids(linksForRole(ME_MORE_LINKS, 'ADMIN'))).toEqual(ids(ME_MORE_LINKS));
  });

  it("conserva l'ordine dell'elenco", () => {
    expect(ids(linksForRole(ME_MORE_LINKS, 'user'))).toEqual(
      ids(ME_MORE_LINKS.filter(link => link.minRole === undefined))
    );
  });

  it("non cambia l'elenco passato", () => {
    const before = ids(ME_MORE_LINKS);
    linksForRole(ME_MORE_LINKS, 'user');
    expect(ids(ME_MORE_LINKS)).toEqual(before);
  });
});

describe('ME_DAILY_LINKS e ME_MORE_LINKS', () => {
  it("i link quotidiani sono questi, in quest'ordine", () => {
    expect(ME_DAILY_LINKS.map(link => [link.id, link.href])).toEqual([
      ['chat', '/chat'],
      ['sessions', '/sessions'],
      ['players', '/players'],
      ['notifications', '/notifications'],
      ['settings', '/settings'],
    ]);
  });

  it("i link sotto «Altro» sono questi, in quest'ordine", () => {
    expect(ME_MORE_LINKS.map(link => [link.id, link.href, link.minRole])).toEqual([
      ['catalog', '/games', undefined],
      ['play-records', '/play-records', undefined],
      ['wishlist', '/library/wishlist', undefined],
      ['gamebook', '/gamebook', undefined],
      ['toolkit', '/toolkit', undefined],
      ['editor', '/editor', 'editor'],
      ['admin', '/admin/overview', 'admin'],
    ]);
  });

  it('id e testId sono unici nei due elenchi insieme', () => {
    const all = [...ME_DAILY_LINKS, ...ME_MORE_LINKS];
    expect(new Set(all.map(link => link.id)).size).toBe(all.length);
    expect(new Set(all.map(link => link.testId)).size).toBe(all.length);
  });
});

describe('etichette delle sezioni e dei link di «Tu»', () => {
  const itCatalog = flattenMessages(getMessages(LOCALES.IT) as Record<string, unknown>);
  const enCatalog = flattenMessages(getMessages(LOCALES.EN) as Record<string, unknown>);

  const expectedItalian: Record<string, string> = {
    'navigation.sections.games': 'Giochi',
    'navigation.sections.nights': 'Serate',
    'navigation.sections.me': 'Tu',
    'navigation.me.chat': 'Le tue conversazioni',
    'navigation.me.sessions': 'Partite',
    'navigation.me.players': 'Giocatori',
    'navigation.me.notifications': 'Notifiche',
    'navigation.me.settings': 'Impostazioni',
    'navigation.me.catalog': 'Catalogo',
    'navigation.me.playRecords': 'Storico partite',
    'navigation.me.wishlist': 'Wishlist',
    'navigation.me.gamebook': 'Librogame',
    'navigation.me.toolkit': 'Toolkit',
    'navigation.me.editor': 'Editor delle regole',
    'navigation.me.admin': 'Amministrazione',
    'navigation.me.more': 'Altro',
    'navigation.me.theme': 'Tema',
    'navigation.me.title': 'Tu',
  };

  const labelKeys = [
    ...PRIMARY_SECTIONS.map(section => section.labelKey),
    ...ME_DAILY_LINKS.map(link => link.labelKey),
    ...ME_MORE_LINKS.map(link => link.labelKey),
  ];

  it.each(labelKeys)('%s esiste in it.json e in en.json', key => {
    expect(itCatalog[key], `it.json non ha ${key}`).toBeTruthy();
    expect(enCatalog[key], `en.json non ha ${key}`).toBeTruthy();
  });

  it.each(Object.entries(expectedItalian))('%s in italiano dice «%s»', (key, text) => {
    expect(itCatalog[key]).toBe(text);
  });

  it('en.json ha le stesse chiavi di it.json sotto «navigation»', () => {
    const keysOf = (catalog: Record<string, unknown>): string[] =>
      Object.keys(catalog)
        .filter(key => key.startsWith('navigation.'))
        .sort();
    expect(keysOf(enCatalog)).toEqual(keysOf(itCatalog));
  });
});
