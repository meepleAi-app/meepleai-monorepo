'use client';

import React, { useEffect, useState } from 'react';

import { Loader2 } from 'lucide-react';
import Link from 'next/link';
import { useParams, useRouter } from 'next/navigation';
import { toast } from 'sonner';

import {
  SessionHeader,
  MeepleParticipantCard,
  ScoreInput,
  Scoreboard,
  type SyncStatus,
} from '@/components/session';
import type { ScoreboardData } from '@/components/session/types';
import { SyncUnavailableBanner } from '@/components/toolkit/SyncUnavailableBanner';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/data-display/card';
import { Alert, AlertDescription, AlertTitle } from '@/components/ui/feedback/alert';
import { Button } from '@/components/ui/primitives/button';
import { useCurrentUser } from '@/hooks/queries/useCurrentUser';
import { useTranslation } from '@/hooks/useTranslation';
import { ApiError } from '@/lib/api/core/errors';
import { getGameTemplateByName } from '@/lib/config/game-templates';
import { useSessionSync } from '@/lib/domain-hooks/useSessionSync';
import { isSessionCreator } from '@/lib/session-live/session-creator';
import { liveSessionToUiSession } from '@/lib/sessions/live-session-to-ui';
import { useSessionStore } from '@/lib/stores/session-store';

/** Why the session did not load: what the user can do about it differs (#5351). */
type LoadFailure = 'notFound' | 'forbidden' | 'other';

/**
 * The route answers 404 for a session that is gone and 403 to anyone who is not one of its participants
 * (`RequireLiveSessionParticipant`). Anything else, a network failure included, may pass on a second try.
 */
function loadFailureOf(err: unknown): LoadFailure {
  if (err instanceof ApiError && err.statusCode === 404) return 'notFound';
  if (err instanceof ApiError && err.statusCode === 403) return 'forbidden';
  return 'other';
}

/**
 * Game-Specific Active Session Page
 *
 * Features:
 * - Reuses Generic Toolkit components
 * - Auto-loads game template (rounds, categories)
 * - Real-time SSE sync
 * - Game-specific scoring rules display
 *
 * #5351: a session that does not load keeps the user here, says why, and offers the way back to the game (and a
 * retry when one can help). Its words come from the catalogue, `pages.toolkitSession`.
 */
export default function GameSpecificSessionPage() {
  const params = useParams();
  const router = useRouter();
  const gameId = params?.gameId as string;
  const sessionId = params?.sessionId as string;

  if (!gameId || !sessionId) {
    throw new Error('Game ID and Session ID are required');
  }

  const {
    activeSession,
    scores,
    loadSession,
    recordScore,
    pauseSession,
    resumeSession: _resumeSession,
    completeSession,
    handleScoreUpdate,
    isLoading,
  } = useSessionStore();

  const { t } = useTranslation();
  const { data: currentUser } = useCurrentUser();
  const [syncStatus, setSyncStatus] = useState<SyncStatus>('idle');
  const [gameName, setGameName] = useState<string>('');
  const [loadFailure, setLoadFailure] = useState<LoadFailure | null>(null);
  const [loadAttempt, setLoadAttempt] = useState(0);

  // ── Derived data ──────────────────────────────────────────────────────────

  const participants = (activeSession?.players ?? []).map(p => ({
    id: p.id,
    displayName: p.displayName,
    isOwner: p.role === 'Host',
    isCurrentUser: p.userId !== null && p.userId === currentUser?.id,
    avatarColor: p.color,
    totalScore: p.totalScore,
    rank: p.currentRank,
  }));

  const derivedScoreboard: ScoreboardData = {
    participants,
    scores: scores.map(s => ({
      id: `${s.playerId}-${s.round}-${s.dimension}`,
      participantId: s.playerId,
      roundNumber: s.round,
      category: s.dimension,
      scoreValue: s.value,
      timestamp: new Date(s.recordedAt),
      createdBy: s.playerId,
    })),
    rounds: [...new Set(scores.map(s => s.round))].sort((a, b) => a - b),
    categories: [...new Set(scores.map(s => s.dimension))],
  };

  // Load session details. `loadAttempt` runs it again on «Riprova».
  useEffect(() => {
    let mounted = true;
    const load = async () => {
      try {
        await loadSession(sessionId);
      } catch (err) {
        // #5351: the page stays and says why. It used to toast the server's words and send the user back to the
        // game, who bounced without knowing what had happened.
        if (mounted) setLoadFailure(loadFailureOf(err));
        return;
      }

      // The game's name only picks the scoring template: without it the session is all there.
      try {
        const baseUrl = process.env.NEXT_PUBLIC_API_BASE || '';
        const gameResponse = await fetch(`${baseUrl}/api/v1/games/${gameId}`, {
          credentials: 'include',
        });

        if (gameResponse.ok) {
          const gameData = await gameResponse.json();
          if (mounted) setGameName(gameData.title ?? gameData.name ?? '');
        }
      } catch {
        // No template: the categories come from the session's scoring config.
      }
    };

    void load();
    return () => {
      mounted = false;
    };
  }, [sessionId, gameId, loadSession, loadAttempt]);

  const retryLoad = () => {
    setLoadFailure(null);
    setLoadAttempt(attempt => attempt + 1);
  };

  // Get game template
  const template = gameName ? getGameTemplateByName(gameName) : null;

  // #5315: the server records a score only on a dimension of the session's scoring config (LiveGameSession.RecordScore):
  // those are the categories, with one always chosen. The template found by the game's name, or the scores already
  // there, named categories the session may not have, and «score» without one was refused on every game.
  const scoringDimensions = activeSession?.scoringConfig?.enabledDimensions ?? [];

  // Initialize SSE
  const { isConnected, error: sseError } = useSessionSync({
    sessionId,
    onScoreUpdate: scoreEntry => {
      handleScoreUpdate({
        playerId: scoreEntry.participantId,
        round: scoreEntry.roundNumber ?? 1,
        dimension: scoreEntry.category ?? 'score',
        value: scoreEntry.scoreValue,
        unit: null,
        recordedAt: scoreEntry.timestamp.toISOString(),
      });

      const participant = participants.find(p => p.id === scoreEntry.participantId);
      if (participant) {
        toast.success(`${participant.displayName}: +${scoreEntry.scoreValue}`);
      }
    },
    onPaused: () => {
      toast.info(t('pages.toolkitSession.toast.paused'));
    },
    onResumed: () => {
      toast.info(t('pages.toolkitSession.toast.resumed'));
    },
    onFinalized: () => {
      toast.success(t('pages.toolkitSession.toast.finalized'));

      setTimeout(() => {
        router.push(`/library/${gameId}`);
      }, 2000);
    },
  });

  /**
   * Handle score submission
   */
  const handleScoreSubmit = async (data: {
    participantId: string;
    roundNumber: number | null;
    category: string | null;
    scoreValue: number;
  }) => {
    setSyncStatus('saving');

    try {
      await recordScore({
        playerId: data.participantId,
        round: data.roundNumber ?? 1,
        dimension: data.category ?? 'score',
        value: data.scoreValue,
      });
      setSyncStatus('synced');
      setTimeout(() => setSyncStatus('idle'), 2000);
    } catch {
      setSyncStatus('error');
      toast.error(t('pages.toolkitSession.toast.scoreFailed'));
    }
  };

  /**
   * Handle pause
   */
  const handlePause = async () => {
    try {
      await pauseSession();
    } catch {
      toast.error(t('pages.toolkitSession.toast.pauseFailed'));
    }
  };

  /**
   * Handle finalize
   */
  const handleFinalize = async () => {
    try {
      await completeSession();
      // #4114: back to the game right away. Waiting for the stream's session:endgame tied the
      // finalize action to the sync, and a page with the sync down stayed put.
      router.push(`/library/${gameId}`);
    } catch {
      toast.error(t('pages.toolkitSession.toast.finalizeFailed'));
    }
  };

  // Error state
  // #4114: only a failure to load the session replaces the page. A sync failure is shown next
  // to the content (SyncUnavailableBanner): the session's data answers either way.
  // #5351: checked before the loading state, which a failed load also satisfies (no session). And only the load:
  // the store's error is also what a refused score, pause or end leaves, and the action's toast already says it.
  if (loadFailure) {
    return (
      <div className="min-h-screen flex items-center justify-center px-4">
        <Alert variant="destructive" className="max-w-md">
          <AlertTitle>{t('pages.toolkitSession.loadError.title')}</AlertTitle>
          <AlertDescription>
            <p>{t(`pages.toolkitSession.loadError.${loadFailure}`)}</p>
            <div className="mt-4 flex flex-wrap gap-2">
              {loadFailure === 'other' && (
                <Button type="button" size="sm" onClick={retryLoad}>
                  {t('pages.toolkitSession.loadError.retry')}
                </Button>
              )}
              <Button asChild size="sm" variant="outline">
                <Link href={`/library/${gameId}`}>{t('pages.toolkitSession.loadError.back')}</Link>
              </Button>
            </div>
          </AlertDescription>
        </Alert>
      </div>
    );
  }

  // Loading state
  if (isLoading || !activeSession) {
    return (
      <div
        role="status"
        aria-label={t('pages.toolkitSession.loading')}
        className="min-h-screen flex items-center justify-center"
      >
        <Loader2 aria-hidden="true" className="w-8 h-8 animate-spin text-primary" />
      </div>
    );
  }

  return (
    <div className="min-h-screen bg-muted">
      {sseError && <SyncUnavailableBanner />}

      {/* Session Header */}
      <SessionHeader
        // #4113: qui c'era `activeSession as unknown as Session`. Il doppio cast faceva
        // accettare al compilatore due forme che differiscono in quattro campi, e a runtime
        // `sessionDate` era `undefined`: `SessionHeader` lanciava e la pagina mostrava
        // l'error boundary per QUALUNQUE sessione.
        session={liveSessionToUiSession(activeSession)}
        // #4763: pause and end are the creator's — the server answers 403 to any other participant,
        // and the store's error would replace this whole page.
        onPause={
          isSessionCreator(activeSession, currentUser?.id) && activeSession.status === 'InProgress'
            ? handlePause
            : undefined
        }
        onFinalize={isSessionCreator(activeSession, currentUser?.id) ? handleFinalize : undefined}
      />

      {/* Main Content */}
      <div className="container mx-auto px-4 py-6">
        <div className="grid lg:grid-cols-3 gap-6">
          {/* Left: Participants + Template Info */}
          <div className="lg:col-span-1 space-y-4">
            <h2 className="text-lg font-semibold mb-4">{t('pages.toolkitSession.participants')}</h2>
            {participants.map(participant => (
              <MeepleParticipantCard key={participant.id} participant={participant} />
            ))}

            {/* Template Info */}
            {template && (
              <Card className="mt-6">
                <CardHeader>
                  <CardTitle className="text-sm">
                    {t('pages.toolkitSession.scoringRules')}
                  </CardTitle>
                </CardHeader>
                <CardContent>
                  <p className="text-sm text-muted-foreground">{template.scoringRules}</p>
                </CardContent>
              </Card>
            )}
          </div>

          {/* Right: Scoreboard */}
          <div className="lg:col-span-2">
            <Scoreboard data={derivedScoreboard} isRealTime={isConnected} />
          </div>
        </div>
      </div>

      {/* Sticky Bottom: Score Input with Template */}
      <div className="fixed bottom-0 left-0 right-0 bg-card border-t border-border shadow-lg">
        <div className="container mx-auto px-4 py-4">
          <ScoreInput
            participants={participants}
            rounds={template?.rounds || derivedScoreboard.rounds}
            categories={
              scoringDimensions.length > 0 ? scoringDimensions : derivedScoreboard.categories
            }
            requireCategory={scoringDimensions.length > 0}
            onSubmit={handleScoreSubmit}
            syncStatus={syncStatus}
          />
        </div>
      </div>
    </div>
  );
}
