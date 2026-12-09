'use client';

/**
 * New Session Page
 *
 * Issue #5041 — Sessions Redesign Phase 1
 * Issue #123 — Game Night Quick Start Wizard entry point
 * Phase 5: Game Night — Task 3 (SessionWizardMobile on mobile)
 * Issue #2089 — Task 3.9: replaced `lg:hidden` / `hidden lg:block` dual render with
 *   `useMediaQuery` conditional render. Previously BOTH wizards lived in the DOM:
 *   confusing for a11y/screen-readers, E2E selectors, and bumped first-paint cost.
 *
 * Shows "Serata di Gioco" quick start option + existing 5-step wizard.
 * On mobile (<lg), renders the simplified SessionWizardMobile instead.
 *
 * Issue #5300: `?gameId` (and `?gameName`) are read once here and reach both wizards. The desktop
 * one used to ignore them. When the name is missing it comes from the server: a wizard with an id
 * and no name skipped the game step and then created nothing.
 */

import { useCallback, useState, Suspense, type ReactElement } from 'react';

import { PartyPopper } from 'lucide-react';
import { useRouter, useSearchParams } from 'next/navigation';

import { GameNightWizard } from '@/components/game-night/GameNightWizard';
import { SessionCreationWizard } from '@/components/session/SessionCreationWizard';
import { Button } from '@/components/ui/primitives/button';
import { useLibraryGameDetail } from '@/hooks/queries/useLibrary';
import { useMediaQuery } from '@/hooks/useMediaQuery';

import { SessionWizardMobile } from './session-wizard-mobile';

const DESKTOP_BREAKPOINT_QUERY = '(min-width: 1024px)';

interface GamePrefill {
  readonly prefilledGameId?: string;
  readonly prefilledGameName?: string;
}

/**
 * The game of `?gameId`, with its name. An id is passed only together with a name: the link's,
 * or the title the server knows. An id the server does not resolve is dropped, and the wizard
 * starts from the game step.
 */
function useGamePrefill(): { readonly isLoading: boolean; readonly prefill: GamePrefill } {
  const searchParams = useSearchParams();
  // A name made of spaces is no name: the desktop wizard would skip the game step with it.
  const gameId = searchParams.get('gameId')?.trim() || undefined;
  const gameName = searchParams.get('gameName')?.trim() || undefined;
  const lookup = useLibraryGameDetail(gameId ?? '', !!gameId && !gameName);

  if (!gameId) return { isLoading: false, prefill: { prefilledGameName: gameName } };
  if (gameName) {
    return { isLoading: false, prefill: { prefilledGameId: gameId, prefilledGameName: gameName } };
  }
  if (lookup.isLoading) return { isLoading: true, prefill: {} };
  const title = lookup.data?.gameTitle;
  return {
    isLoading: false,
    prefill: title ? { prefilledGameId: gameId, prefilledGameName: title } : {},
  };
}

function DesktopWizardSection({ prefill }: { readonly prefill: GamePrefill }) {
  const [showWizard, setShowWizard] = useState(false);
  const router = useRouter();

  const handleWizardComplete = useCallback(
    (sessionId: string) => {
      router.push(`/sessions/${sessionId}/live`);
    },
    [router]
  );

  return (
    <div className="container mx-auto px-4 py-6 space-y-6">
      {/* Game Night Quick Start */}
      {!showWizard ? (
        <div
          className="rounded-xl border-2 border-amber-500/30 bg-amber-500/5 p-6"
          data-testid="game-night-entry"
        >
          <h2 className="font-quicksand font-bold text-xl mb-2">Serata di Gioco</h2>
          <p className="text-sm text-muted-foreground mb-4">
            Trova un gioco, carica il regolamento e inizia subito — l&apos;agente AI ti assiste.
          </p>
          <Button
            onClick={() => setShowWizard(true)}
            className="bg-amber-600 hover:bg-amber-700 text-white"
            data-testid="start-game-night-button"
          >
            <PartyPopper className="h-4 w-4 mr-2" aria-hidden="true" />
            Inizia Serata di Gioco
          </Button>
        </div>
      ) : (
        <div className="rounded-xl border border-border p-6">
          <div className="flex items-center justify-between mb-4">
            <h2 className="font-quicksand font-bold text-xl">Serata di Gioco</h2>
            <Button
              variant="ghost"
              size="sm"
              onClick={() => setShowWizard(false)}
              data-testid="close-wizard-button"
            >
              Chiudi
            </Button>
          </div>
          <GameNightWizard onComplete={handleWizardComplete} />
        </div>
      )}

      {/* Existing Session Creation Wizard */}
      {/* The wizards read the game only when they mount: a new game is a new wizard. */}
      {!showWizard && <SessionCreationWizard key={prefill.prefilledGameId} {...prefill} />}
    </div>
  );
}

function NewSessionContent(): ReactElement {
  // Issue #2089: viewport-aware conditional render eliminates DOM duplication.
  const isDesktop = useMediaQuery(DESKTOP_BREAKPOINT_QUERY);
  const { isLoading, prefill } = useGamePrefill();

  if (isLoading) {
    return (
      <div className="container mx-auto px-4 py-6">
        <p role="status" className="text-sm text-muted-foreground">
          Caricamento del gioco…
        </p>
      </div>
    );
  }

  return isDesktop ? (
    <DesktopWizardSection prefill={prefill} />
  ) : (
    <div className="container mx-auto px-4 py-6">
      <SessionWizardMobile key={prefill.prefilledGameId} {...prefill} />
    </div>
  );
}

export default function NewSessionPage() {
  // useSearchParams needs a Suspense boundary.
  return (
    <Suspense fallback={null}>
      <NewSessionContent />
    </Suspense>
  );
}
