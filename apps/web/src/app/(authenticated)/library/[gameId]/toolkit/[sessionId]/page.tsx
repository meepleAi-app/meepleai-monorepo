'use client';

import React, { useEffect, useState } from 'react';

import { Loader2 } from 'lucide-react';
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
import { useCurrentUser } from '@/hooks/queries/useCurrentUser';
import { getGameTemplateByName } from '@/lib/config/game-templates';
import { useSessionSync } from '@/lib/domain-hooks/useSessionSync';
import { isSessionCreator } from '@/lib/session-live/session-creator';
import { liveSessionToUiSession } from '@/lib/sessions/live-session-to-ui';
import { useSessionStore } from '@/lib/stores/session-store';

/**
 * Game-Specific Active Session Page
 *
 * Features:
 * - Reuses Generic Toolkit components
 * - Auto-loads game template (rounds, categories)
 * - Real-time SSE sync
 * - Game-specific scoring rules display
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
    error,
  } = useSessionStore();

  const { data: currentUser } = useCurrentUser();
  const [syncStatus, setSyncStatus] = useState<SyncStatus>('idle');
  const [gameName, setGameName] = useState<string>('');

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

  // Load session details
  useEffect(() => {
    const load = async () => {
      try {
        await loadSession(sessionId);

        // Fetch game name for template lookup
        const baseUrl = process.env.NEXT_PUBLIC_API_BASE || '';
        const gameResponse = await fetch(`${baseUrl}/api/v1/games/${gameId}`, {
          credentials: 'include',
        });

        if (gameResponse.ok) {
          const gameData = await gameResponse.json();
          setGameName(gameData.title ?? gameData.name ?? '');
        }
      } catch (err) {
        toast.error(err instanceof Error ? err.message : 'Failed to load session');
        router.push(`/library/${gameId}`);
      }
    };

    void load();
  }, [sessionId, gameId, loadSession, router]);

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
      toast.info('Session paused');
    },
    onResumed: () => {
      toast.info('Session resumed');
    },
    onFinalized: () => {
      toast.success('Session finalized');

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
    } catch (err) {
      setSyncStatus('error');
      toast.error(err instanceof Error ? err.message : 'Failed to update score');
    }
  };

  /**
   * Handle pause
   */
  const handlePause = async () => {
    try {
      await pauseSession();
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to pause session');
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
    } catch (err) {
      toast.error(err instanceof Error ? err.message : 'Failed to finalize session');
    }
  };

  // Loading state
  if (isLoading || !activeSession) {
    return (
      <div className="min-h-screen flex items-center justify-center">
        <Loader2 className="w-8 h-8 animate-spin text-blue-600" />
      </div>
    );
  }

  // Error state
  // #4114: only a failure to load the session replaces the page. A sync failure is shown next
  // to the content (SyncUnavailableBanner): the session's data answers either way.
  if (error) {
    return (
      <div className="min-h-screen flex items-center justify-center">
        <div className="bg-red-50 dark:bg-red-900/20 border border-red-200 dark:border-red-800 rounded-lg p-6 max-w-md">
          <p className="font-semibold text-red-800 dark:text-red-200">Error</p>
          <p className="text-sm text-red-700 dark:text-red-300">{error}</p>
        </div>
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
            <h2 className="text-lg font-semibold mb-4">Participants</h2>
            {participants.map(participant => (
              <MeepleParticipantCard key={participant.id} participant={participant} />
            ))}

            {/* Template Info */}
            {template && (
              <Card className="mt-6">
                <CardHeader>
                  <CardTitle className="text-sm">Scoring Rules</CardTitle>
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
