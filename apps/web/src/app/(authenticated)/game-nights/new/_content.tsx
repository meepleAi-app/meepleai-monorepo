/**
 * NewGameNightContent — client-side orchestrator for `/game-nights/new`.
 *
 * Issue #950 W3 Commit 3. Spec §11 AC-O.1 through AC-O.5:
 *   - O.1: GameNightCreateWizard composed with all 6 feature components
 *   - O.2: page.tsx swaps the legacy form for this wizard
 *   - O.3: URL `?step=N` sync (URL → reducer on mount; reducer → URL on goToStep)
 *   - O.4: Autosave hook + restore + clear-on-success
 *   - O.5: useCreateGameNight mutation with retry [1s, 2s, 4s]
 */

'use client';

import { useEffect, useMemo, useReducer, useRef, useState, type ReactElement } from 'react';

import { useRouter, useSearchParams } from 'next/navigation';

import {
  GameNightCreateWizard,
  type GameNightCreateWizardLabels,
} from '@/components/features/game-night-create';
import { HubPageContainer } from '@/components/layout/PageContainer';
import { useCurrentUser } from '@/hooks/queries/useCurrentUser';
import { useCreateGameNight } from '@/hooks/queries/useGameNights';
import { useToast } from '@/hooks/useToast';
import { useTranslation } from '@/hooks/useTranslation';
import { useGameNightConflictCheck } from '@/lib/game-nights/hooks/useGameNightConflictCheck';
import { useGameNightDraftPersist } from '@/lib/game-nights/hooks/useGameNightDraftPersist';
import { usePlayerSearch } from '@/lib/game-nights/hooks/usePlayerSearch';
import { useRegularsForUser } from '@/lib/game-nights/hooks/useRegularsForUser';
import {
  IS_VISUAL_TEST_BUILD,
  getWizardFixture,
  parseFixtureParam,
} from '@/lib/game-nights/wizard-fixture';
import { initialWizardState, wizardReducer } from '@/lib/game-nights/wizard-reducer';
import type { WizardStep } from '@/lib/game-nights/wizard-types';
import { buildSubmitPayload } from '@/lib/game-nights/wizard-validators';
import { getBrowserTimeZone } from '@/lib/utils/browserTimeZone';

import { useGameNightCandidates } from './_lib/useGameNightCandidates';
import { usePreselectedGame } from './_lib/usePreselectedGame';

const _TOTAL_STEPS = 4 as const;
const SUBMIT_RETRY_DELAYS_MS: readonly number[] = [1000, 2000, 4000];

function parseStep(value: string | null): WizardStep {
  const n = value ? Number.parseInt(value, 10) : NaN;
  return n === 1 || n === 2 || n === 3 || n === 4 ? n : 1;
}

/**
 * Build the deeply-nested labels object the wizard expects from the flat
 * i18n catalog. Pure derivation; useMemo'd to avoid re-render churn.
 * Exported for __tests__/story-labels.test.ts (#5413), which holds the
 * Storybook fixture to the same keys.
 */
export function buildWizardLabels(
  t: (key: string, values?: Record<string, unknown>) => string
): GameNightCreateWizardLabels {
  return {
    title: t('gameNightCreate.title'),
    subtitle: t('gameNightCreate.subtitle'),
    nav: {
      back: t('gameNightCreate.nav.back'),
      next: t('gameNightCreate.nav.next'),
      submit: t('gameNightCreate.nav.submit'),
      cancel: t('gameNightCreate.nav.cancel'),
    },
    steps: {
      step1: t('gameNightCreate.steps.step1'),
      step2: t('gameNightCreate.steps.step2'),
      step3: t('gameNightCreate.steps.step3'),
      step4: t('gameNightCreate.steps.step4'),
      progress: (current, total) => t('gameNightCreate.steps.progress', { current, total }),
    },
    a11y: {
      wizardLabel: t('gameNightCreate.a11y.wizardLabel'),
      stepperLabel: t('gameNightCreate.a11y.stepperLabel'),
    },
    step1: {
      label: t('gameNightCreate.step1.label'),
      helper: t('gameNightCreate.step1.helper'),
      conflictWarningTitle: t('gameNightCreate.step1.conflictWarningTitle'),
      conflictWarningBody: count => t('gameNightCreate.step1.conflictWarningBody', { count }),
      conflictRoleOrganizer: t('gameNightCreate.step1.conflictRoleOrganizer'),
      conflictRoleInvitee: t('gameNightCreate.step1.conflictRoleInvitee'),
      continueAnyway: t('gameNightCreate.step1.continueAnyway'),
      // PR #1302 review fix: was reusing `continueAnyway` due to a
      // copy-paste — now wired to the dedicated `checking` key.
      checking: t('gameNightCreate.step1.checking'),
    },
    step2: {
      label: t('gameNightCreate.step2.label'),
      kindHome: t('gameNightCreate.step2.kindHome'),
      kindFriend: t('gameNightCreate.step2.kindFriend'),
      kindOnline: t('gameNightCreate.step2.kindOnline'),
      kindTbd: t('gameNightCreate.step2.kindTbd'),
      detailsLabel: t('gameNightCreate.step2.detailsLabel'),
      detailsPlaceholder: t('gameNightCreate.step2.detailsPlaceholder'),
      detailsHelper: t('gameNightCreate.step2.detailsHelper'),
    },
    step3: {
      label: t('gameNightCreate.step3.label'),
      searchPlaceholder: t('gameNightCreate.step3.searchPlaceholder'),
      searchAriaLabel: t('gameNightCreate.step3.searchAriaLabel'),
      regularsTitle: t('gameNightCreate.step3.regularsTitle'),
      regularsHelper: t('gameNightCreate.step3.regularsHelper'),
      regularsEmpty: t('gameNightCreate.step3.regularsEmpty'),
      addRegular: t('gameNightCreate.step3.addRegular'),
      remove: t('gameNightCreate.step3.remove'),
      addEmail: t('gameNightCreate.step3.addEmail'),
      emailInvalid: t('gameNightCreate.step3.emailInvalid'),
      emailDuplicate: t('gameNightCreate.step3.emailDuplicate'),
      inviteeCount: count => t('gameNightCreate.step3.inviteeCount', { count }),
      limitWarning: max => t('gameNightCreate.step3.limitWarning', { max }),
      searching: t('gameNightCreate.step3.searching'),
      noResults: t('gameNightCreate.step3.noResults'),
    },
    step4: {
      label: t('gameNightCreate.step4.label'),
      decideAtGroupLabel: t('gameNightCreate.step4.decideAtGroupLabel'),
      decideAtGroupHelper: t('gameNightCreate.step4.decideAtGroupHelper'),
      selectedCount: count => t('gameNightCreate.step4.selectedCount', { count }),
      libraryHeader: t('gameNightCreate.step4.libraryHeader'),
      libraryEmpty: t('gameNightCreate.step4.libraryEmpty'),
      selectGame: name => t('gameNightCreate.step4.selectGame', { name }),
      deselectGame: name => t('gameNightCreate.step4.deselectGame', { name }),
      searchLabel: t('gameNightCreate.step4.searchLabel'),
      searchEmpty: query => t('gameNightCreate.step4.searchEmpty', { query }),
    },
    preview: {
      title: t('gameNightCreate.preview.title'),
      subtitle: t('gameNightCreate.preview.subtitle'),
      rsvpAccept: t('gameNightCreate.preview.rsvpAccept'),
      rsvpDecline: t('gameNightCreate.preview.rsvpDecline'),
      noDate: t('gameNightCreate.preview.noDate'),
      noLocation: t('gameNightCreate.preview.noLocation'),
      gamesTbd: t('gameNightCreate.preview.gamesTbd'),
      gamesNone: t('gameNightCreate.preview.gamesNone'),
      sectionWhen: t('gameNightCreate.preview.sectionWhen'),
      sectionWhere: t('gameNightCreate.preview.sectionWhere'),
      sectionWhat: t('gameNightCreate.preview.sectionWhat'),
      sectionWho: t('gameNightCreate.preview.sectionWho'),
      kindHome: t('gameNightCreate.preview.kindHome'),
      kindFriend: t('gameNightCreate.preview.kindFriend'),
      kindOnline: t('gameNightCreate.preview.kindOnline'),
    },
  };
}

export function NewGameNightContent(): ReactElement {
  const router = useRouter();
  const searchParams = useSearchParams();
  const { t } = useTranslation();
  const { toast } = useToast();

  const currentUserQuery = useCurrentUser();
  const userId = currentUserQuery.data?.id ?? null;
  const organizerName = currentUserQuery.data?.displayName ?? currentUserQuery.data?.email ?? '';

  // URL → initial step. The wizard reducer source-of-truths the rest;
  // we only sync `?step=` (data is kept in reducer, not URL — spec §8).
  const initialStep = parseStep(searchParams.get('step'));

  // Visual-test hatch: when running under
  // `NEXT_PUBLIC_VISUAL_TEST_FIXTURE_ENABLED=1` (bootstrap-mockup-baselines
  // workflow), `?fixture=<state-id>` short-circuits the initial reducer
  // state to a deterministic FSM snapshot. Production builds constant-fold
  // `IS_VISUAL_TEST_BUILD` to `false` so this branch is dead code.
  const fixtureParam = parseFixtureParam(searchParams.get('fixture'));
  const fixtureState = IS_VISUAL_TEST_BUILD && fixtureParam ? getWizardFixture(fixtureParam) : null;

  const [state, dispatch] = useReducer(
    wizardReducer,
    fixtureState ?? { ...initialWizardState, step: initialStep }
  );

  const [title, setTitle] = useState('');
  const [playerSearchQuery, setPlayerSearchQuery] = useState('');

  // ─── Autosave: load draft on mount, persist on changes, clear on success
  // Disabled when the visual-test fixture is active so baselines stay
  // deterministic (no localStorage churn during workflow runs).
  const draftPersist = useGameNightDraftPersist({
    userId,
    state,
    enabled: fixtureState == null,
  });
  const draftRestoredRef = useRef(false);
  useEffect(() => {
    if (draftRestoredRef.current) return;
    if (draftPersist.initialDraft != null) {
      dispatch({ type: 'restoreFromDraft', draft: draftPersist.initialDraft });
    }
    draftRestoredRef.current = true;
  }, [draftPersist.initialDraft]);

  // ─── `?gameId`: «Programma per un altro giorno» of the «Chi gioca?» sheet (#5315)
  // The game is chosen once the library says the wizard offers it, after the draft above: on top of a restored draft,
  // never instead of it. Once: a game the user then takes away stays away.
  const preselectedGameId = usePreselectedGame(searchParams.get('gameId'));
  const preselectionDoneRef = useRef(false);
  useEffect(() => {
    if (preselectionDoneRef.current || preselectedGameId == null) return;
    preselectionDoneRef.current = true;
    dispatch({ type: 'selectGame', gameId: preselectedGameId });
  }, [preselectedGameId]);

  // ─── URL `?step=` sync (reducer → URL)
  // Once chosen, the game of `?gameId` leaves the address too: a reload would choose it again on top of the restored
  // draft, where the user may have taken it away. It runs again when the game is chosen (`preselectedGameId`).
  useEffect(() => {
    const params = new URLSearchParams(searchParams.toString());
    params.set('step', String(state.step));
    if (preselectionDoneRef.current) params.delete('gameId');
    const next = params.toString();
    if (next === searchParams.toString()) return;
    router.replace(`?${next}`, { scroll: false });
  }, [state.step, router, searchParams, preselectedGameId]);

  // ─── Step 3 hooks
  const playerSearch = usePlayerSearch({ query: playerSearchQuery });
  const regularsQuery = useRegularsForUser({ enabled: state.step === 3 });

  // ─── Step 1 conflict check effect — dispatch when result lands
  const conflictCheck = useGameNightConflictCheck({
    at: state.date.iso,
    enabled: state.date.iso != null,
  });
  const lastDispatchedIsoRef = useRef<string | null>(null);
  useEffect(() => {
    if (!conflictCheck.data) return;
    if (state.date.iso == null) return;
    if (lastDispatchedIsoRef.current === state.date.iso) return;
    dispatch({
      type: 'recordConflict',
      result: conflictCheck.data,
      checkedAt: new Date().toISOString(),
    });
    lastDispatchedIsoRef.current = state.date.iso;
  }, [conflictCheck.data, state.date.iso]);

  // ─── Step 4 library: searched on the server, chosen games kept by id (#4187)
  const [gameSearch, setGameSearch] = useState('');
  const { games: libraryGames } = useGameNightCandidates({
    search: gameSearch,
    selectedIds: state.games.selected,
    enabled: state.step === 4,
  });

  // ─── Submit with retry [1s, 2s, 4s]
  const createMutation = useCreateGameNight();
  const [isSubmittingWithRetry, setIsSubmittingWithRetry] = useState(false);

  // PR #1302 review fix: unmount guard for the multi-second retry loop.
  // Without this, a user navigating away mid-retry would still trigger
  // setIsSubmittingWithRetry(false) on the unmounted tree (React warning)
  // and the late `router.push` would fire on a route the user already left.
  const isMountedRef = useRef(true);
  useEffect(() => {
    isMountedRef.current = true;
    return () => {
      isMountedRef.current = false;
    };
  }, []);

  const handleSubmit = async (): Promise<void> => {
    if (isSubmittingWithRetry) return;
    const payloadResult = buildSubmitPayload(state, { title });
    if (!payloadResult.ok) {
      toast({
        title: t('gameNightCreate.submit.errorTitle'),
        description: t('gameNightCreate.submit.errorBody'),
        variant: 'destructive',
      });
      return;
    }

    // The buildSubmitPayload contract returns `null` for optional fields the
    // user didn't fill; the legacy `CreateGameNightInput` shape on the
    // mutation hook uses `undefined` for the same gate. Strip nulls so the
    // type check passes without widening the shared schema (a wider change
    // would touch unrelated callers).
    const p = payloadResult.payload;
    // #4754: the zone the organizer is scheduling in, so the invitation email can say 21:00 where they
    // meant 21:00. Left out when the browser cannot name one.
    const timeZoneId = getBrowserTimeZone();
    const mutationInput = {
      // #4692: one id per submission, the same for every attempt below (React Query no longer resends a
      // mutation on its own, #4735): the server then sees the repetitions as the same creation instead of
      // making a game night each.
      id: crypto.randomUUID(),
      title: p.title,
      scheduledAt: p.scheduledAt,
      ...(timeZoneId ? { timeZoneId } : {}),
      ...(p.description != null ? { description: p.description } : {}),
      ...(p.location != null ? { location: p.location } : {}),
      ...(p.maxPlayers != null ? { maxPlayers: p.maxPlayers } : {}),
      ...(p.gameIds != null ? { gameIds: p.gameIds } : {}),
      ...(p.invitedUserIds != null ? { invitedUserIds: p.invitedUserIds } : {}),
      ...(p.invitedEmails != null ? { invitedEmails: p.invitedEmails } : {}),
    };

    setIsSubmittingWithRetry(true);
    const delays = [0, ...SUBMIT_RETRY_DELAYS_MS]; // first try has no pre-wait
    let id: string | null = null;
    let lastError: unknown = null;

    for (let attempt = 0; attempt < delays.length; attempt++) {
      if (!isMountedRef.current) return;
      if (delays[attempt] > 0) {
        await new Promise<void>(r => setTimeout(r, delays[attempt]));
      }
      if (!isMountedRef.current) return;
      try {
        id = await createMutation.mutateAsync(mutationInput);
        break;
      } catch (err) {
        lastError = err;
      }
    }

    if (!isMountedRef.current) return;
    setIsSubmittingWithRetry(false);

    if (id) {
      toast({
        title: t('gameNightCreate.submit.successToast'),
      });
      draftPersist.clear();
      router.push(`/game-nights/${id}`);
      return;
    }

    toast({
      title: t('gameNightCreate.submit.errorTitle'),
      description: t('gameNightCreate.submit.errorBody'),
      variant: 'destructive',
    });
    // PR #1302 review fix: log retry exhaustion to console so SRE has a
    // breadcrumb when investigating client-side submit failures. The toast
    // is the user-facing surface.
    if (lastError) {
      console.error('[gamenight.create] retry exhausted', lastError);
    }
  };

  const labels = useMemo(() => buildWizardLabels(t), [t]);

  return (
    <HubPageContainer className="py-6">
      <div className="mb-4">
        <label htmlFor="game-night-title" className="text-sm font-medium text-foreground">
          {t('gameNightsIndex.header.ctaNew')}
        </label>
        <input
          id="game-night-title"
          type="text"
          value={title}
          onChange={e => setTitle(e.target.value)}
          placeholder={t('gameNightCreate.title')}
          maxLength={200}
          className="mt-1 w-full rounded-md border border-input bg-card px-3 py-2 text-foreground"
          data-slot="game-night-create-title-input"
        />
      </div>

      <GameNightCreateWizard
        state={state}
        dispatch={dispatch}
        title={title}
        organizerName={organizerName}
        labels={labels}
        playerSearchQuery={playerSearchQuery}
        onPlayerSearchQueryChange={setPlayerSearchQuery}
        playerSearchResults={playerSearch.data ?? []}
        isSearchingPlayers={playerSearch.isFetching}
        playerSearchFoundNobody={playerSearch.foundNobody}
        regulars={regularsQuery.data ?? []}
        libraryGames={libraryGames}
        gameSearch={gameSearch}
        onGameSearchChange={setGameSearch}
        onSubmit={() => {
          void handleSubmit();
        }}
        isSubmitting={isSubmittingWithRetry || createMutation.isPending}
        isCheckingConflict={conflictCheck.isFetching}
      />

      {draftPersist.isPending && (
        <p
          role="status"
          aria-live="polite"
          className="mt-4 text-xs text-muted-foreground"
          data-slot="game-night-create-draft-status"
        >
          {t('gameNightCreate.draft.savingStatus')}
        </p>
      )}
    </HubPageContainer>
  );
}
