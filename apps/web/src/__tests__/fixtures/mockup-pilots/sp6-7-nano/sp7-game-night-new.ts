/**
 * Game Night New page-mock fixtures (DS-17 Phase C-1 — argTypes matrix pattern).
 *
 * Consumed by `sp7-game-night-new` cluster Storybook story con axis matrix:
 *   step:    1 | 2 | 3 | 4
 *   variant: 'default' | 'conflict' | 'submitting' | 'error'
 *
 * Stage axis discovery: grep `STATES = [` in sp7-game-night-new.jsx
 * (config array lines 1475-1484: 8 mobile state + 1 mobile overview + 1 desktop).
 *
 * Refs: spec docs/superpowers/specs/2026-06-11-ds-17-11-sp6-7-nano-cluster-design.md,
 *       umbrella #2063, sub-issue #2166, follow-up #2366 (FE rename).
 *
 * NOTE: this is a SCAFFOLD draft. Co-located with the story under
 *   apps/web/src/__tests__/fixtures/mockup-pilots/sp6-7-nano/sp7-game-night-new.ts
 * for the Storybook tree.
 */

import { http, HttpResponse } from 'msw';

import type {
  GameCandidateOption,
  GameNightCreateWizardLabels,
} from '@/components/features/game-night-create';
import type { UserSearchResult } from '@/lib/api/schemas/auth.schemas';
import type { RegularDto } from '@/lib/api/schemas/game-nights.schemas';
import { initialWizardState } from '@/lib/game-nights/wizard-reducer';
import type { WizardState } from '@/lib/game-nights/wizard-types';

export type Sp7CreateState = 'default' | 'conflict' | 'submitting' | 'error';

// ── Library catalog (from mockup line 68-75 — INTERNAL catalog, NOT BGG) ──
// IMPORTANT: BGG ban ADR (#2123) — fixture uses local catalog only, never
// `useSearchBggGames` or `cf.geekdo-images.com` hosts.
export const MOCK_SP7_CREATE_LIBRARY_GAMES: readonly GameCandidateOption[] = [
  {
    id: 'g-twilight',
    title: 'Twilight Imperium 4',
    publisher: 'Fantasy Flight',
    coverUrl: undefined,
    minPlayers: 3,
    maxPlayers: 6,
    minPlayTimeMinutes: 240,
    maxPlayTimeMinutes: 480,
  },
  {
    id: 'g-brass',
    title: 'Brass: Birmingham',
    publisher: 'Roxley',
    coverUrl: undefined,
    minPlayers: 2,
    maxPlayers: 4,
    minPlayTimeMinutes: 120,
    maxPlayTimeMinutes: 180,
  },
  {
    id: 'g-spirit',
    title: 'Spirit Island',
    publisher: 'GMT',
    coverUrl: undefined,
    minPlayers: 1,
    maxPlayers: 4,
    minPlayTimeMinutes: 90,
    maxPlayTimeMinutes: 120,
  },
  {
    id: 'g-wingspan',
    title: 'Wingspan',
    publisher: 'Stonemaier',
    coverUrl: undefined,
    minPlayers: 1,
    maxPlayers: 5,
    minPlayTimeMinutes: 40,
    maxPlayTimeMinutes: 70,
  },
  {
    id: 'g-arknova',
    title: 'Ark Nova',
    publisher: 'Feuerland',
    coverUrl: undefined,
    minPlayers: 1,
    maxPlayers: 4,
    minPlayTimeMinutes: 90,
    maxPlayTimeMinutes: 150,
  },
  {
    id: 'g-azul',
    title: 'Azul',
    publisher: 'Plan B',
    coverUrl: undefined,
    minPlayers: 2,
    maxPlayers: 4,
    minPlayTimeMinutes: 30,
    maxPlayTimeMinutes: 45,
  },
] as const;

// ── Regulars from mockup line 56-65 (Marco host + 7 invited mix regulars) ──
export const MOCK_SP7_CREATE_REGULARS: readonly RegularDto[] = [
  {
    userId: 'usr-giulia',
    displayName: 'Giulia M.',
    avatarUrl: undefined,
    lastPlayedAt: '2026-05-10T20:00:00.000Z',
    playCount: 12,
  },
  {
    userId: 'usr-luca',
    displayName: 'Luca B.',
    avatarUrl: undefined,
    lastPlayedAt: '2026-05-08T20:00:00.000Z',
    playCount: 54,
  },
  {
    userId: 'usr-sara',
    displayName: 'Sara T.',
    avatarUrl: undefined,
    lastPlayedAt: '2026-05-12T20:00:00.000Z',
    playCount: 142,
  },
  {
    userId: 'usr-davide',
    displayName: 'Davide C.',
    avatarUrl: undefined,
    lastPlayedAt: '2026-05-05T20:00:00.000Z',
    playCount: 38,
  },
];

// ── Player search results for Step 3 typing-state (query "fede" → Federica) ──
export const MOCK_SP7_CREATE_PLAYER_SEARCH_TYPING: readonly UserSearchResult[] = [
  {
    id: 'usr-federica',
    displayName: 'Federica N.',
    email: 'federica.n@gmail.com',
    avatarUrl: undefined,
  },
];

// ── Wizard state variants (drives the step indicator + payload reducer) ──
// Built from the reducer's `initialWizardState`, so the fixture has the real
// `WizardState` shape (#5413). The old stub declared `date: '2026-05-17'` and
// `location: { label }` behind `as unknown as WizardState`, and the RSVP
// preview crashed on `details.trim()`; the typecheck does not see fixtures.
// 21:00 in Padova (CEST, UTC+2): the picker stores `toISOString()`.
export const MOCK_SP7_CREATE_WIZARD_STATE_DEFAULT: WizardState = {
  ...initialWizardState,
  step: 1,
  date: { iso: '2026-05-17T19:00:00.000Z', conflictCheckedAt: null, conflictResult: null },
  location: { kind: 'home', details: 'Casa Marco · Padova' },
};

export const MOCK_SP7_CREATE_WIZARD_STATE_STEP2: WizardState = {
  ...MOCK_SP7_CREATE_WIZARD_STATE_DEFAULT,
  step: 2,
};

export const MOCK_SP7_CREATE_WIZARD_STATE_STEP3_TYPING: WizardState = {
  ...MOCK_SP7_CREATE_WIZARD_STATE_DEFAULT,
  step: 3,
};

export const MOCK_SP7_CREATE_WIZARD_STATE_STEP3_FILLED: WizardState = {
  ...MOCK_SP7_CREATE_WIZARD_STATE_DEFAULT,
  step: 3,
  invitees: [
    { kind: 'user', id: 'usr-giulia', displayName: 'Giulia M.', email: 'giulia.m@example.com' },
    { kind: 'user', id: 'usr-luca', displayName: 'Luca B.', email: 'luca.b@example.com' },
    { kind: 'user', id: 'usr-sara', displayName: 'Sara T.', email: 'sara.t@example.com' },
    { kind: 'user', id: 'usr-davide', displayName: 'Davide C.', email: 'davide.c@example.com' },
    { kind: 'email', address: 'federica.n@gmail.com' },
  ],
};

export const MOCK_SP7_CREATE_WIZARD_STATE_STEP4_DECIDE_GROUP: WizardState = {
  ...MOCK_SP7_CREATE_WIZARD_STATE_STEP3_FILLED,
  step: 4,
  games: { decideAtGroup: true, selected: [] },
};

// ── Labels: the Italian strings of src/locales/it.json (gameNightCreate.*) ──
// Typed against the wizard's contract. The typecheck excludes __tests__, so
// it does not see this file: the guard is
// app/(authenticated)/game-nights/new/__tests__/story-labels.test.ts, which
// compares these labels, key by key, with the ones the page builds.
// Until #5413 step1…preview were `{} as never`: every story from step 3 on
// died on `labels.inviteeCount is not a function`.
const plural = (count: number, one: string, other: string) => (count === 1 ? one : other);

export const MOCK_SP7_CREATE_LABELS: GameNightCreateWizardLabels = {
  title: 'Nuova serata',
  subtitle: 'Pianifica una serata di gioco in 4 step.',
  nav: { back: 'Indietro', next: 'Avanti', submit: 'Crea evento', cancel: 'Annulla' },
  steps: {
    step1: 'Quando',
    step2: 'Dove',
    step3: 'Chi',
    step4: 'Cosa',
    progress: (current, total) => `Step ${current} di ${total}`,
  },
  a11y: {
    wizardLabel: 'Wizard creazione serata',
    stepperLabel: 'Avanzamento creazione serata',
  },
  step1: {
    label: 'Data e ora',
    helper: 'Almeno 1 ora nel futuro.',
    conflictWarningTitle: 'Hai già un impegno',
    conflictWarningBody: count =>
      `${plural(count, 'Un evento si sovrappone', `${count} eventi si sovrappongono`)} a questo orario.`,
    conflictRoleOrganizer: 'Organizzi',
    conflictRoleInvitee: 'Invitato',
    continueAnyway: 'Continua comunque',
    checking: 'Verifica conflitti in corso…',
  },
  step2: {
    label: 'Dove giocate',
    kindHome: 'Casa mia',
    kindFriend: 'Casa di un amico',
    kindOnline: 'Online',
    kindTbd: 'Da definire',
    detailsLabel: 'Dettagli',
    detailsPlaceholder: 'Indirizzo, link Zoom, indicazioni…',
    detailsHelper: 'Visibili solo agli invitati.',
  },
  step3: {
    label: 'Chi invitare',
    searchPlaceholder: "Cerca un giocatore o digita un'email…",
    searchAriaLabel: 'Cerca un giocatore',
    regularsTitle: 'I tuoi abituali',
    regularsHelper: 'Ordinati per frequenza nelle ultime serate.',
    regularsEmpty: 'Nessun giocatore abituale ancora.',
    addRegular: 'Aggiungi',
    remove: 'Rimuovi',
    addEmail: 'Invita per email',
    emailInvalid: 'Email non valida',
    emailDuplicate: 'Email già aggiunta',
    inviteeCount: count => `${count} ${plural(count, 'invitato', 'invitati')}`,
    limitWarning: max => `Massimo ${max} invitati totali.`,
    searching: 'Ricerca in corso…',
    noResults:
      'Nessuno trovato. La ricerca mostra solo chi ha già giocato con te o ha scelto di farsi trovare per nome. Per invitare qualcun altro, scrivi il suo indirizzo email.',
  },
  step4: {
    label: 'Cosa giocate',
    decideAtGroupLabel: 'Lascia decidere al gruppo',
    decideAtGroupHelper: 'Decideremo i giochi insieme la sera.',
    selectedCount: count => `${count} ${plural(count, 'gioco selezionato', 'giochi selezionati')}`,
    libraryHeader: 'Dalla tua libreria',
    libraryEmpty: 'La tua libreria è vuota. Aggiungi giochi per consigliarli.',
    selectGame: name => `Seleziona ${name}`,
    deselectGame: name => `Deseleziona ${name}`,
    searchLabel: 'Cerca nella tua libreria',
    searchEmpty: query => `Nessun gioco della tua libreria corrisponde a «${query}».`,
  },
  preview: {
    title: 'Anteprima invito',
    subtitle: 'Quello che vedranno gli invitati.',
    rsvpAccept: '✓ Partecipo',
    rsvpDecline: '✗ Non posso',
    noDate: 'Data da scegliere',
    noLocation: 'Luogo da definire',
    gamesTbd: 'Giochi: da decidere al gruppo',
    gamesNone: 'Nessun gioco selezionato',
    sectionWhen: 'Quando',
    sectionWhere: 'Dove',
    sectionWhat: 'Cosa',
    sectionWho: 'Chi',
    kindHome: 'Casa mia',
    kindFriend: 'Casa di un amico',
    kindOnline: 'Online',
  },
};

// ── MSW handlers ─────────────────────────────────────────────────────────
export function mswForSp7CreateState(state: Sp7CreateState) {
  if (state === 'submitting') {
    return [http.post('*/api/v1/game-nights', () => new Promise<Response>(() => {}))];
  }
  if (state === 'error') {
    return [
      http.post('*/api/v1/game-nights', () =>
        HttpResponse.json({ error: 'Conflict detected', code: 'CONFLICT' }, { status: 409 })
      ),
    ];
  }
  if (state === 'conflict') {
    return [
      http.get('*/api/v1/game-nights/conflict-check*', () =>
        HttpResponse.json({
          hasConflict: true,
          conflict: {
            eventId: 'gn-catan-may22',
            title: 'Catan Maratona',
            location: 'Casa Luca',
            overlappingPlayers: ['Giulia', 'Davide', 'Sara', 'Luca'],
          },
        })
      ),
      http.get('*/api/v1/game-nights/regulars*', () => HttpResponse.json(MOCK_SP7_CREATE_REGULARS)),
      http.get('*/api/v1/games*', () =>
        HttpResponse.json({
          items: MOCK_SP7_CREATE_LIBRARY_GAMES,
          total: MOCK_SP7_CREATE_LIBRARY_GAMES.length,
        })
      ),
    ];
  }
  // default
  return [
    http.post('*/api/v1/game-nights', () =>
      HttpResponse.json({ id: 'gn-new-001', status: 'Draft' }, { status: 201 })
    ),
    http.get('*/api/v1/game-nights/conflict-check*', () =>
      HttpResponse.json({ hasConflict: false })
    ),
    http.get('*/api/v1/game-nights/regulars*', () => HttpResponse.json(MOCK_SP7_CREATE_REGULARS)),
    http.get('*/api/v1/games*', () =>
      HttpResponse.json({
        items: MOCK_SP7_CREATE_LIBRARY_GAMES,
        total: MOCK_SP7_CREATE_LIBRARY_GAMES.length,
      })
    ),
    http.get('*/api/v1/users/search*', ({ request }) => {
      const url = new URL(request.url);
      const q = (url.searchParams.get('q') ?? '').toLowerCase();
      if (q.startsWith('fede')) {
        return HttpResponse.json(MOCK_SP7_CREATE_PLAYER_SEARCH_TYPING);
      }
      return HttpResponse.json([]);
    }),
  ];
}
