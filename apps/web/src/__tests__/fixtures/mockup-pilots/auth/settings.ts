/**
 * Settings page-mock fixtures (DS-17 Phase C-1 — argTypes matrix pattern).
 *
 * Consumed by `settings` cluster Storybook story con axis matrix:
 *   section: 'profile' | 'security' | 'preferences' | 'notifications' |
 *            'ai-consent' | 'services'
 *   state:   'default' | 'loading' | 'error'
 *
 * Refs: spec docs/superpowers/specs/2026-06-11-ds-17-phase-c-pilot-migration-design.md,
 *       umbrella #2063, sub-issue #2160.
 */

import { http, HttpResponse } from 'msw';

export type SettingsState = 'default' | 'loading' | 'error';

export function mswForSettingsState(state: SettingsState) {
  if (state === 'loading') {
    return [
      http.get('*/api/v1/auth/2fa/status', () => new Promise<Response>(() => {})),
      http.get('*/api/v1/users/me/preferences', () => new Promise<Response>(() => {})),
      http.get('*/api/v1/users/preferences', () => new Promise<Response>(() => {})),
    ];
  }
  if (state === 'error') {
    return [
      http.get('*/api/v1/auth/2fa/status', () =>
        HttpResponse.json({ error: 'Server error' }, { status: 500 })
      ),
    ];
  }
  return [
    http.get('*/api/v1/auth/2fa/status', () => HttpResponse.json({ enabled: false, methods: [] })),
    http.get('*/api/v1/users/me/preferences', () =>
      HttpResponse.json({
        theme: 'light',
        language: 'it',
        timezone: 'Europe/Rome',
      })
    ),
    // #5447: the profile section reads «they can find me by name» from here (UserPreferencesDto).
    http.get('*/api/v1/users/preferences', () =>
      HttpResponse.json({
        language: 'it',
        theme: 'light',
        emailNotifications: true,
        dataRetentionDays: 90,
        showProfile: true,
        showActivity: true,
        showLibrary: true,
        findableByName: false,
      })
    ),
    http.get('*/api/v1/auth/me', () =>
      HttpResponse.json({
        id: 'usr_meeple_demo',
        email: 'marco@example.com',
        displayName: 'Marco',
        role: 'User' as const,
        emailVerified: true,
      })
    ),
  ];
}
