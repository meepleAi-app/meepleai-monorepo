/**
 * Tests for unified navigation configuration
 * Validates filterNavItemsByRole, isUnifiedNavItemActive, and NAV_ITEMS consistency
 */

import { describe, it, expect } from 'vitest';

import { LOCALES, flattenMessages, getMessages } from '@/locales';

import {
  ME_DAILY_LINKS,
  ME_MORE_LINKS,
  PRIMARY_SECTIONS,
  UNIFIED_NAV_ITEMS,
  NAV_ITEMS,
  TOP_BAR_NAV_IDS,
  BOTTOM_TAB_NAV_IDS,
  USER_PILL_NAV_IDS,
  BOTTOM_TAB_LABEL_OVERRIDES,
  filterNavItemsByRole,
  isUnifiedNavItemActive,
  isNavItemActive,
  getNavItemsForBreakpoint,
  getOverflowNavItems,
  getContextActionSlots,
  pickNavItemsByIds,
  activeSection,
  linksForRole,
} from '../navigation';

describe('UNIFIED_NAV_ITEMS', () => {
  it('has unique ids', () => {
    const ids = UNIFIED_NAV_ITEMS.map(item => item.id);
    expect(new Set(ids).size).toBe(ids.length);
  });

  it('has unique priorities', () => {
    const priorities = UNIFIED_NAV_ITEMS.map(item => item.priority);
    expect(new Set(priorities).size).toBe(priorities.length);
  });

  it('contains expected items', () => {
    const ids = UNIFIED_NAV_ITEMS.map(item => item.id);
    expect(ids).toContain('welcome');
    expect(ids).toContain('library');
    expect(ids).toContain('chat');
    expect(ids).toContain('profile');
    expect(ids).toContain('sessions');
    // Issue #4138: 'agents' is gone — the /agents section was retired with the
    // user-facing agent concept. Asserted as an absence so the entry cannot
    // come back without this test going red.
    expect(ids).not.toContain('agents');
  });

  it('library item has no children (Hub is the single landing)', () => {
    const library = UNIFIED_NAV_ITEMS.find(item => item.id === 'library');
    expect(library?.children).toBeUndefined();
  });

  it('welcome is anonOnly', () => {
    const welcome = UNIFIED_NAV_ITEMS.find(item => item.id === 'welcome');
    expect(welcome?.visibility?.anonOnly).toBe(true);
  });

  it('library is authOnly', () => {
    const library = UNIFIED_NAV_ITEMS.find(item => item.id === 'library');
    expect(library?.visibility?.authOnly).toBe(true);
  });

  it('profile has hideFromMainNav flag', () => {
    const profile = UNIFIED_NAV_ITEMS.find(item => item.id === 'profile');
    expect(profile?.hideFromMainNav).toBe(true);
  });

  it('sessions has group strumenti', () => {
    const sessions = UNIFIED_NAV_ITEMS.find(item => item.id === 'sessions');
    expect(sessions?.group).toBe('strumenti');
  });
});

describe('filterNavItemsByRole', () => {
  it('returns only non-auth items when not authenticated', () => {
    const result = filterNavItemsByRole(UNIFIED_NAV_ITEMS, {
      isAuthenticated: false,
    });

    const ids = result.map(item => item.id);
    expect(ids).toContain('welcome');
    expect(ids).not.toContain('library');
    expect(ids).not.toContain('profile');
  });

  it('returns auth items and hides anon items when authenticated', () => {
    const result = filterNavItemsByRole(UNIFIED_NAV_ITEMS, {
      isAuthenticated: true,
      userRole: 'User',
    });

    const ids = result.map(item => item.id);
    expect(ids).not.toContain('welcome');
    expect(ids).toContain('library');
    expect(ids).toContain('profile');
    expect(ids).toContain('sessions');
    expect(ids).not.toContain('agents');
  });

  it('returns only non-restricted items while auth is loading', () => {
    const result = filterNavItemsByRole(UNIFIED_NAV_ITEMS, {
      isAuthenticated: false,
      isAuthLoading: true,
    });

    const ids = result.map(item => item.id);
    // Only items with no auth restrictions
    expect(ids).not.toContain('welcome');
    expect(ids).not.toContain('library');
  });

  it('filters by minRole = Admin', () => {
    const itemsWithAdmin = [
      ...UNIFIED_NAV_ITEMS,
      {
        id: 'admin-only',
        href: '/admin',
        icon: UNIFIED_NAV_ITEMS[0].icon,
        iconName: 'shield',
        label: 'Admin',
        ariaLabel: 'Admin',
        priority: 99,
        testId: 'nav-admin',
        visibility: { authOnly: true as const, minRole: 'Admin' as const },
      },
    ];

    // Regular user should not see admin item
    const userResult = filterNavItemsByRole(itemsWithAdmin, {
      isAuthenticated: true,
      userRole: 'User',
    });
    expect(userResult.map(i => i.id)).not.toContain('admin-only');

    // Admin should see admin item
    const adminResult = filterNavItemsByRole(itemsWithAdmin, {
      isAuthenticated: true,
      userRole: 'Admin',
    });
    expect(adminResult.map(i => i.id)).toContain('admin-only');

    // SuperAdmin should also see admin item
    const superAdminResult = filterNavItemsByRole(itemsWithAdmin, {
      isAuthenticated: true,
      userRole: 'SuperAdmin',
    });
    expect(superAdminResult.map(i => i.id)).toContain('admin-only');
  });

  it('filters by minRole = Editor', () => {
    const itemsWithEditor = [
      ...UNIFIED_NAV_ITEMS,
      {
        id: 'editor-only',
        href: '/editor',
        icon: UNIFIED_NAV_ITEMS[0].icon,
        iconName: 'edit',
        label: 'Editor',
        ariaLabel: 'Editor',
        priority: 98,
        testId: 'nav-editor',
        visibility: { authOnly: true as const, minRole: 'Editor' as const },
      },
    ];

    // Regular user should not see editor item
    const userResult = filterNavItemsByRole(itemsWithEditor, {
      isAuthenticated: true,
      userRole: 'User',
    });
    expect(userResult.map(i => i.id)).not.toContain('editor-only');

    // Editor should see editor item
    const editorResult = filterNavItemsByRole(itemsWithEditor, {
      isAuthenticated: true,
      userRole: 'Editor',
    });
    expect(editorResult.map(i => i.id)).toContain('editor-only');

    // Admin should also see editor item
    const adminResult = filterNavItemsByRole(itemsWithEditor, {
      isAuthenticated: true,
      userRole: 'Admin',
    });
    expect(adminResult.map(i => i.id)).toContain('editor-only');
  });
});

describe('isUnifiedNavItemActive', () => {
  it('matches exact path for welcome', () => {
    const welcome = UNIFIED_NAV_ITEMS.find(item => item.id === 'welcome')!;
    expect(isUnifiedNavItemActive(welcome, '/')).toBe(true);
    expect(isUnifiedNavItemActive(welcome, '/dashboard')).toBe(false);
  });

  it('matches prefix for library', () => {
    const library = UNIFIED_NAV_ITEMS.find(item => item.id === 'library')!;
    expect(isUnifiedNavItemActive(library, '/library')).toBe(true);
    expect(isUnifiedNavItemActive(library, '/library/private')).toBe(true);
    expect(isUnifiedNavItemActive(library, '/library/wishlist')).toBe(true);
  });

  it('matches prefix for chat', () => {
    const chat = UNIFIED_NAV_ITEMS.find(item => item.id === 'chat')!;
    expect(isUnifiedNavItemActive(chat, '/chat')).toBe(true);
    expect(isUnifiedNavItemActive(chat, '/chat/123')).toBe(true);
    expect(isUnifiedNavItemActive(chat, '/library')).toBe(false);
  });
});

describe('Legacy NAV_ITEMS', () => {
  it('contains library item for ActionBar', () => {
    expect(NAV_ITEMS.length).toBeGreaterThan(0);
    const ids = NAV_ITEMS.map(item => item.id);
    expect(ids).toContain('library');
  });

  it('does not contain chat or profile', () => {
    const ids = NAV_ITEMS.map(item => item.id);
    expect(ids).not.toContain('chat');
    expect(ids).not.toContain('profile');
  });

  it('uses string icons', () => {
    NAV_ITEMS.forEach(item => {
      expect(typeof item.icon).toBe('string');
    });
  });
});

describe('getNavItemsForBreakpoint', () => {
  it('returns max 3 items for mobile', () => {
    const items = getNavItemsForBreakpoint('mobile');
    expect(items.length).toBeLessThanOrEqual(3);
  });

  it('returns max 5 items for tablet', () => {
    const items = getNavItemsForBreakpoint('tablet');
    expect(items.length).toBeLessThanOrEqual(5);
  });

  it('returns items sorted by priority', () => {
    const items = getNavItemsForBreakpoint('desktop');
    for (let i = 1; i < items.length; i++) {
      expect(items[i].priority).toBeGreaterThanOrEqual(items[i - 1].priority);
    }
  });
});

describe('getOverflowNavItems', () => {
  it('returns items not shown on mobile', () => {
    const visible = getNavItemsForBreakpoint('mobile');
    const overflow = getOverflowNavItems('mobile');
    const allIds = [...visible, ...overflow].map(i => i.id);
    const navIds = NAV_ITEMS.map(i => i.id);
    expect(allIds.sort()).toEqual(navIds.sort());
  });
});

describe('isNavItemActive (legacy)', () => {
  it('matches path for library', () => {
    const library = NAV_ITEMS.find(item => item.id === 'library');
    if (library) {
      expect(isNavItemActive(library, '/library')).toBe(true);
      expect(isNavItemActive(library, '/library/private')).toBe(true);
      expect(isNavItemActive(library, '/chat')).toBe(false);
    }
  });
});

describe('getContextActionSlots', () => {
  it('returns positive number for mobile', () => {
    expect(getContextActionSlots('mobile')).toBeGreaterThan(0);
  });

  it('returns positive number for tablet', () => {
    expect(getContextActionSlots('tablet')).toBeGreaterThan(0);
  });
});

describe('sp4 navbar placement', () => {
  it('includes hub and toolkit items', () => {
    const hub = UNIFIED_NAV_ITEMS.find(item => item.id === 'hub');
    const toolkit = UNIFIED_NAV_ITEMS.find(item => item.id === 'toolkit');
    // Issue #2190: hub now points to /games multi-tab hub (Asse D P2 #1899)
    expect(hub?.href).toBe('/games');
    expect(hub?.visibility?.authOnly).toBe(true);
    expect(toolkit?.href).toBe('/toolkit');
    expect(toolkit?.group).toBe('strumenti');
  });

  it('hub voice is labelled "Games" (Issue #2190 full cleanup)', () => {
    const hub = UNIFIED_NAV_ITEMS.find(item => item.id === 'hub');
    // Issue #2190: rename "Hub" voice to "Games" to disambiguate from the
    // legacy /hub/* route family that was retired by Stage 3 #1026.
    expect(hub?.label).toBe('Games');
  });

  it('hub activePattern matches /games or /hub routes', () => {
    const hub = UNIFIED_NAV_ITEMS.find(item => item.id === 'hub')!;
    // Issue #2190: /games is the canonical hub; /hub/* preserved for legacy bookmarks.
    expect(isUnifiedNavItemActive(hub, '/games')).toBe(true);
    expect(isUnifiedNavItemActive(hub, '/games?tab=discover')).toBe(true);
    expect(isUnifiedNavItemActive(hub, '/hub/games')).toBe(true);
    expect(isUnifiedNavItemActive(hub, '/hub/agents')).toBe(true);
    expect(isUnifiedNavItemActive(hub, '/library')).toBe(false);
  });

  it('toolkit activePattern matches /toolkit but not /toolkits', () => {
    const toolkit = UNIFIED_NAV_ITEMS.find(item => item.id === 'toolkit')!;
    expect(isUnifiedNavItemActive(toolkit, '/toolkit')).toBe(true);
    expect(isUnifiedNavItemActive(toolkit, '/toolkit/history')).toBe(true);
    expect(isUnifiedNavItemActive(toolkit, '/toolkits')).toBe(false);
  });

  it('placement id lists reference existing nav items', () => {
    const ids = new Set(UNIFIED_NAV_ITEMS.map(item => item.id));
    [...TOP_BAR_NAV_IDS, ...BOTTOM_TAB_NAV_IDS, ...USER_PILL_NAV_IDS].forEach(id => {
      expect(ids.has(id)).toBe(true);
    });
  });

  it('pickNavItemsByIds returns items ordered by ids, skipping missing', () => {
    const picked = pickNavItemsByIds(UNIFIED_NAV_ITEMS, ['library', 'dashboard', 'does-not-exist']);
    expect(picked.map(item => item.id)).toEqual(['library', 'dashboard']);
  });

  it('maps the dashboard bottom tab label to Home', () => {
    expect(BOTTOM_TAB_LABEL_OVERRIDES.dashboard).toBe('Home');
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
