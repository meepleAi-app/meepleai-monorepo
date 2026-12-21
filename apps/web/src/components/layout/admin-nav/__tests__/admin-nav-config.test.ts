import { existsSync } from 'node:fs';
import { resolve } from 'node:path';

import { describe, it, expect } from 'vitest';

import type { UserRole } from '@/types/auth';

import { ADMIN_NAV_GROUPS } from '../admin-nav-config';

const VALID_ROLES: UserRole[] = ['superadmin', 'admin', 'editor', 'user'];

const ANALYSES_HREF = '/admin/knowledge-base/mechanic-extractor/analyses';
const CONTACT_MESSAGES_HREF = '/admin/users/contact-messages';

describe('ADMIN_NAV_GROUPS', () => {
  it('declares exactly the four groups A, B, C, D in order', () => {
    expect(ADMIN_NAV_GROUPS.map(g => g.id)).toEqual(['A', 'B', 'C', 'D']);
  });

  it('every group has a non-empty label and at least one item', () => {
    for (const group of ADMIN_NAV_GROUPS) {
      expect(group.label.length).toBeGreaterThan(0);
      expect(group.items.length).toBeGreaterThan(0);
    }
  });

  it('every item has a non-empty label and an /admin href', () => {
    for (const group of ADMIN_NAV_GROUPS) {
      for (const item of group.items) {
        expect(item.label.length).toBeGreaterThan(0);
        expect(item.href.startsWith('/admin')).toBe(true);
      }
    }
  });

  it('every declared minRole is a valid UserRole', () => {
    for (const group of ADMIN_NAV_GROUPS) {
      for (const item of group.items) {
        if (item.minRole !== undefined) {
          expect(VALID_ROLES).toContain(item.minRole);
        }
      }
    }
  });

  it('has no duplicate hrefs across all groups', () => {
    const hrefs = ADMIN_NAV_GROUPS.flatMap(g => g.items.map(i => i.href));
    expect(new Set(hrefs).size).toBe(hrefs.length);
  });

  it('always exposes the AI-first Mechanic Analyses entry', () => {
    const hrefs = ADMIN_NAV_GROUPS.flatMap(g => g.items.map(i => i.href));
    expect(hrefs).toContain(ANALYSES_HREF);
  });

  // #5266: the admin notification of a new contact message links to this page; the menu must too,
  // and the path must be a page of the app (`src/config/__tests__/static-hrefs` does not read this file).
  it('exposes the contact messages page, and the page exists', () => {
    const hrefs = ADMIN_NAV_GROUPS.flatMap(g => g.items.map(i => i.href));
    expect(hrefs).toContain(CONTACT_MESSAGES_HREF);

    const page = resolve(
      process.cwd(),
      'src/app/admin/(dashboard)/users/contact-messages/page.tsx'
    );
    expect(existsSync(page)).toBe(true);
  });
});
