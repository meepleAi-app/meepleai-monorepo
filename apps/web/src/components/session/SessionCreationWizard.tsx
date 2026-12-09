/**
 * Session Creation Wizard
 *
 * Issue #5041 — Sessions Redesign Phase 1
 *
 * 4-step wizard:
 *   1. Select game from library
 *   2. Configure scoring dimensions
 *   3. Add players (name, color, avatar)
 *   4. Review & Create
 *
 * Creates a LiveSession via liveSessionsClient.
 */

'use client';

import { useState, useCallback, useEffect, useRef } from 'react';

import { ArrowLeft, ArrowRight, Check, Dices, Loader2, Plus, Trash2, X } from 'lucide-react';
import { useRouter } from 'next/navigation';

import { GamePicker, type GameOption } from '@/components/features/game-picker';
import { AddSelfButton, OptOutButton, SelfBadge } from '@/components/session/SelfPlayerControls';
import { Badge } from '@/components/ui/badge';
import { SafeImg } from '@/components/ui/data-display/safe-img';
import { Button } from '@/components/ui/primitives/button';
import { Input } from '@/components/ui/primitives/input';
import { ownUserId, useSelfPlayer, type SelfPlayer } from '@/hooks/useSelfPlayer';
import { trackSessionCreated } from '@/lib/analytics/flywheel-events';
import { api } from '@/lib/api';
import type {
  PlayerColor,
  CreateLiveSessionRequest,
} from '@/lib/api/schemas/live-sessions.schemas';
import { PLAYER_NAME_MAX_LENGTH } from '@/lib/session-live/player-name';
import { playerColorsFullMessage } from '@/lib/sessions/player-colors';
import { duplicatePlayerNameMessage, findDuplicatePlayerName } from '@/lib/sessions/player-names';

// ========== Types ==========

interface ScoringDimension {
  name: string;
  unit: string;
}

interface PlayerEntry {
  id: string;
  displayName: string;
  color: PlayerColor;
  /** Set only for the creator's own entry (#4750): the other players are written by name. */
  userId?: string;
}

const SELF_PLAYER_ID = 'temp-self';

const PLAYER_COLORS: { value: PlayerColor; label: string; className: string }[] = [
  { value: 'Red', label: 'Rosso', className: 'bg-red-500' },
  { value: 'Blue', label: 'Blu', className: 'bg-blue-500' },
  { value: 'Green', label: 'Verde', className: 'bg-green-500' },
  { value: 'Yellow', label: 'Giallo', className: 'bg-yellow-400' },
  { value: 'Purple', label: 'Viola', className: 'bg-purple-500' },
  { value: 'Orange', label: 'Arancione', className: 'bg-orange-500' },
  { value: 'White', label: 'Bianco', className: 'bg-white border border-gray-300' },
  { value: 'Black', label: 'Nero', className: 'bg-gray-900' },
  { value: 'Pink', label: 'Rosa', className: 'bg-pink-400' },
  { value: 'Teal', label: 'Turchese', className: 'bg-teal-500' },
];

const DEFAULT_DIMENSIONS: ScoringDimension[] = [{ name: 'Punti', unit: 'PV' }];

// ========== Step Indicator ==========

function StepIndicator({ currentStep, totalSteps }: { currentStep: number; totalSteps: number }) {
  return (
    <div className="flex items-center justify-center gap-2 mb-6">
      {Array.from({ length: totalSteps }, (_, i) => (
        <div
          key={i}
          className={`h-2 rounded-full transition-all ${
            i === currentStep
              ? 'w-8 bg-indigo-500'
              : i < currentStep
                ? 'w-2 bg-indigo-300'
                : 'w-2 bg-muted'
          }`}
        />
      ))}
    </div>
  );
}

// ========== Step 1: Select Game ==========

function SelectGameStep({
  selectedGame,
  onSelectGame,
  onGameNameChange,
}: {
  selectedGame: GameOption | null;
  onSelectGame: (game: GameOption | null) => void;
  onGameNameChange: (name: string) => void;
}) {
  const handleChange = useCallback(
    (option: GameOption | null) => {
      onSelectGame(option);
      onGameNameChange(option?.title ?? '');
    },
    [onSelectGame, onGameNameChange]
  );

  return (
    <div className="space-y-4">
      <div>
        <h2 className="text-lg font-semibold font-quicksand">Scegli il gioco</h2>
        <p className="text-sm text-muted-foreground">
          Cerca nella tua libreria o inserisci un nome
        </p>
      </div>

      <GamePicker
        source="library"
        value={selectedGame}
        onChange={handleChange}
        allowManualEntry
        placeholder="Cerca nella tua libreria..."
        testId="session-creation-game-picker"
      />
    </div>
  );
}

// ========== Step 2: Configure Scoring ==========

function ConfigureScoringStep({
  dimensions,
  onDimensionsChange,
}: {
  dimensions: ScoringDimension[];
  onDimensionsChange: (dims: ScoringDimension[]) => void;
}) {
  const [newDimName, setNewDimName] = useState('');
  const [newDimUnit, setNewDimUnit] = useState('');

  const addDimension = () => {
    if (!newDimName.trim()) return;
    onDimensionsChange([
      ...dimensions,
      { name: newDimName.trim(), unit: newDimUnit.trim() || newDimName.trim() },
    ]);
    setNewDimName('');
    setNewDimUnit('');
  };

  const removeDimension = (index: number) => {
    onDimensionsChange(dimensions.filter((_, i) => i !== index));
  };

  return (
    <div className="space-y-4">
      <div>
        <h2 className="text-lg font-semibold font-quicksand">Configura Punteggi</h2>
        <p className="text-sm text-muted-foreground">
          Definisci le dimensioni di punteggio per la sessione
        </p>
      </div>

      {/* Current dimensions */}
      <div className="space-y-2">
        {dimensions.map((dim, i) => (
          <div
            key={i}
            className="flex items-center justify-between rounded-lg border border-border bg-card p-3"
          >
            <div className="flex items-center gap-2">
              <Dices className="h-4 w-4 text-indigo-500" />
              <span className="font-medium text-sm">{dim.name}</span>
              {dim.unit && dim.unit !== dim.name && (
                <Badge variant="outline" className="text-xs">
                  {dim.unit}
                </Badge>
              )}
            </div>
            {dimensions.length > 1 && (
              <Button variant="ghost" size="sm" onClick={() => removeDimension(i)}>
                <Trash2 className="h-4 w-4 text-muted-foreground" />
              </Button>
            )}
          </div>
        ))}
      </div>

      {/* Add new dimension */}
      <div className="flex gap-2">
        <Input
          placeholder="Nome dimensione (es. Risorse)"
          value={newDimName}
          onChange={e => setNewDimName(e.target.value)}
          className="flex-1"
          onKeyDown={e => e.key === 'Enter' && addDimension()}
        />
        <Input
          placeholder="Unità (es. R)"
          value={newDimUnit}
          onChange={e => setNewDimUnit(e.target.value)}
          className="w-24"
          onKeyDown={e => e.key === 'Enter' && addDimension()}
        />
        <Button
          variant="outline"
          size="icon"
          aria-label="Aggiungi dimensione"
          onClick={addDimension}
        >
          <Plus className="h-4 w-4" />
        </Button>
      </div>

      <p className="text-xs text-muted-foreground">
        Puoi sempre modificare le dimensioni durante la sessione.
      </p>
    </div>
  );
}

// ========== Step 3: Add Players ==========

function AddPlayersStep({
  players,
  onPlayersChange,
  self,
  duplicateName,
}: {
  players: PlayerEntry[];
  onPlayersChange: (players: PlayerEntry[]) => void;
  self: SelfPlayer | null;
  duplicateName: string | null;
}) {
  const [newName, setNewName] = useState('');

  const usedColors = players.map(p => p.color);
  // #4770: `undefined` when every color is taken — no fallback to the first one, which the server refuses.
  const nextAvailableColor = PLAYER_COLORS.find(c => !usedColors.includes(c.value))?.value;
  const isSelf = (player: PlayerEntry) => !!self && player.userId === self.userId;
  const selfInList = players.some(isSelf);

  // The creator goes first: this wizard has no turn-order step, so the list is the order.
  const addSelf = () => {
    if (!self || selfInList || !nextAvailableColor) return;
    onPlayersChange([
      {
        id: SELF_PLAYER_ID,
        displayName: self.displayName,
        color: nextAvailableColor,
        userId: self.userId,
      },
      ...players,
    ]);
  };

  const addPlayer = () => {
    if (!newName.trim() || !nextAvailableColor) return;
    onPlayersChange([
      ...players,
      {
        id: `temp-${crypto.randomUUID()}`,
        displayName: newName.trim(),
        color: nextAvailableColor,
      },
    ]);
    setNewName('');
  };

  const removePlayer = (id: string) => {
    onPlayersChange(players.filter(p => p.id !== id));
  };

  const changeColor = (id: string, color: PlayerColor) => {
    onPlayersChange(players.map(p => (p.id === id ? { ...p, color } : p)));
  };

  return (
    <div className="space-y-4">
      <div>
        <h2 className="text-lg font-semibold font-quicksand">Aggiungi Giocatori</h2>
        <p className="text-sm text-muted-foreground">Aggiungi i partecipanti alla sessione</p>
      </div>

      {/* Player list */}
      <div className="space-y-2">
        {players.map(player => (
          <div
            key={player.id}
            className="flex items-center gap-3 rounded-lg border border-border bg-card p-3"
          >
            <div
              className={`h-8 w-8 rounded-full shrink-0 ${
                PLAYER_COLORS.find(c => c.value === player.color)?.className ?? 'bg-gray-400'
              }`}
            />
            {/* The creator's own entry carries «Tu» and the way out (#4750) */}
            {isSelf(player) ? (
              <div className="flex-1 min-w-0">
                <div className="flex items-center gap-2">
                  <span className="font-medium text-sm truncate">{player.displayName}</span>
                  <SelfBadge />
                </div>
                <OptOutButton onClick={() => removePlayer(player.id)} />
              </div>
            ) : (
              <span className="font-medium text-sm flex-1 truncate">{player.displayName}</span>
            )}

            {/* Color selector */}
            <div className="flex gap-1">
              {PLAYER_COLORS.filter(c => c.value === player.color || !usedColors.includes(c.value))
                .slice(0, 5)
                .map(c => (
                  <button
                    key={c.value}
                    onClick={() => changeColor(player.id, c.value)}
                    className={`h-5 w-5 rounded-full transition-all ${c.className} ${
                      c.value === player.color ? 'ring-2 ring-offset-1 ring-indigo-500' : ''
                    }`}
                    title={c.label}
                  />
                ))}
            </div>

            {!isSelf(player) && (
              <Button
                variant="ghost"
                size="sm"
                onClick={() => removePlayer(player.id)}
                aria-label={`Rimuovi ${player.displayName}`}
              >
                <X className="h-4 w-4 text-muted-foreground" />
              </Button>
            )}
          </div>
        ))}
      </div>

      {/* Add player */}
      <div className="flex gap-2">
        <Input
          placeholder="Nome giocatore"
          value={newName}
          onChange={e => setNewName(e.target.value)}
          maxLength={PLAYER_NAME_MAX_LENGTH}
          className="flex-1"
          onKeyDown={e => e.key === 'Enter' && addPlayer()}
        />
        <Button variant="outline" onClick={addPlayer} disabled={!nextAvailableColor}>
          <Plus className="h-4 w-4 mr-1" />
          Aggiungi
        </Button>
      </div>

      {!nextAvailableColor && (
        <p className="text-sm text-muted-foreground" role="status">
          {playerColorsFullMessage(PLAYER_COLORS.length)}
        </p>
      )}

      {duplicateName && (
        <p className="text-sm text-destructive-text" role="status">
          {duplicatePlayerNameMessage(duplicateName)}
        </p>
      )}

      {/* The creator opted out and wants back in (#4750) */}
      {self && !selfInList && nextAvailableColor && <AddSelfButton onClick={addSelf} />}
    </div>
  );
}

// ========== Step 4: Review ==========

function ReviewStep({
  gameName,
  selectedGame,
  dimensions,
  players,
}: {
  gameName: string;
  selectedGame: GameOption | null;
  dimensions: ScoringDimension[];
  players: PlayerEntry[];
}) {
  return (
    <div className="space-y-4">
      <div>
        <h2 className="text-lg font-semibold font-quicksand">Riepilogo</h2>
        <p className="text-sm text-muted-foreground">
          Controlla i dettagli della sessione prima di crearla
        </p>
      </div>

      {/* Game */}
      <div className="rounded-xl border border-border bg-card p-4">
        <p className="text-xs text-muted-foreground uppercase tracking-wide mb-1">Gioco</p>
        <div className="flex items-center gap-3">
          {selectedGame?.imageUrl && (
            <SafeImg
              src={selectedGame.imageUrl}
              alt={gameName}
              className="h-10 w-10 rounded-lg object-cover"
            />
          )}
          <span className="font-semibold">{gameName}</span>
        </div>
      </div>

      {/* Scoring */}
      <div className="rounded-xl border border-border bg-card p-4">
        <p className="text-xs text-muted-foreground uppercase tracking-wide mb-2">Punteggi</p>
        <div className="flex flex-wrap gap-2">
          {dimensions.map((dim, i) => (
            <Badge key={i} variant="outline">
              {dim.name}
              {dim.unit && dim.unit !== dim.name ? ` (${dim.unit})` : ''}
            </Badge>
          ))}
        </div>
      </div>

      {/* Players */}
      <div className="rounded-xl border border-border bg-card p-4">
        <p className="text-xs text-muted-foreground uppercase tracking-wide mb-2">
          Giocatori ({players.length})
        </p>
        <div className="flex flex-wrap gap-2">
          {players.map(player => (
            <div
              key={player.id}
              className="flex items-center gap-2 rounded-full border border-border bg-muted/50 px-3 py-1"
            >
              <div
                className={`h-4 w-4 rounded-full ${
                  PLAYER_COLORS.find(c => c.value === player.color)?.className ?? 'bg-gray-400'
                }`}
              />
              <span className="text-sm font-medium">{player.displayName}</span>
            </div>
          ))}
        </div>
      </div>
    </div>
  );
}

// ========== Main Wizard ==========

export interface SessionCreationWizardProps {
  /** #5300: il gioco scelto prima di arrivare qui (`/sessions/new?gameId=`). Vale con il nome. */
  readonly prefilledGameId?: string;
  readonly prefilledGameName?: string;
}

export function SessionCreationWizard({
  prefilledGameId,
  prefilledGameName,
}: SessionCreationWizardProps = {}) {
  const router = useRouter();
  // #5300: con un gioco già scelto si parte dal punteggio; «Indietro» riporta alla scelta.
  const prefilledGame: GameOption | null =
    prefilledGameId && prefilledGameName ? { id: prefilledGameId, title: prefilledGameName } : null;
  const [step, setStep] = useState(prefilledGame ? 1 : 0);
  const [isCreating, setIsCreating] = useState(false);
  const [error, setError] = useState<string | null>(null);

  // Step 1: Game
  const [selectedGame, setSelectedGame] = useState<GameOption | null>(prefilledGame);
  const [gameName, setGameName] = useState(prefilledGame?.title ?? '');

  // Step 2: Scoring
  const [dimensions, setDimensions] = useState<ScoringDimension[]>(DEFAULT_DIMENSIONS);

  // Step 3: Players
  const self = useSelfPlayer();
  const [players, setPlayers] = useState<PlayerEntry[]>([]);

  // #4750: the creator is the first player, linked to their account. Seeded once, when the user
  // is known and the list is still empty: after «Io non gioco» the list is the user's.
  const seededSelf = useRef(false);
  useEffect(() => {
    if (!self || seededSelf.current) return;
    seededSelf.current = true;
    setPlayers(prev =>
      prev.length === 0
        ? [{ id: SELF_PLAYER_ID, displayName: self.displayName, color: 'Red', userId: self.userId }]
        : prev
    );
  }, [self]);

  const totalSteps = 4;

  // The server refuses two players with the same name: say so before the session exists.
  const duplicateName = findDuplicatePlayerName(players.map(p => p.displayName));

  const canProceed = (): boolean => {
    switch (step) {
      case 0:
        return !!gameName.trim();
      case 1:
        return dimensions.length > 0;
      case 2:
        return players.length >= 1 && !duplicateName;
      case 3:
        return true;
      default:
        return false;
    }
  };

  const handleCreate = useCallback(async () => {
    setIsCreating(true);
    setError(null);

    try {
      // Manual entries have synthetic ids (manual-<title>) — don't send those as gameId.
      const realGameId = selectedGame && !selectedGame.manual ? selectedGame.id : undefined;

      const request: CreateLiveSessionRequest = {
        gameName: gameName.trim(),
        gameId: realGameId,
        scoringDimensions: dimensions.map(d => d.name),
        dimensionUnits: Object.fromEntries(dimensions.map(d => [d.name, d.unit])),
      };

      const sessionId = await api.liveSessions.createSession(request);

      // Add players after session creation. The linked creator is first in the list (seeded, and
      // re-added, at the front), so the server makes them the Host (#4750).
      for (const player of players) {
        const userId = ownUserId(player.userId, self);
        await api.liveSessions.addPlayer(sessionId, {
          displayName: player.displayName,
          color: player.color,
          ...(userId ? { userId } : {}),
        });
      }

      // Start the session
      await api.liveSessions.startSession(sessionId);

      // Track flywheel event: session successfully created and started
      if (realGameId) {
        trackSessionCreated({ gameId: realGameId, playerCount: players.length });
      }

      // #4156: the id is a LiveGameSession id, and the page that plays it is /live — like the
      // mobile wizard. The root page is the post-game summary.
      router.push(`/sessions/${sessionId}/live`);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Errore nella creazione della sessione');
      setIsCreating(false);
    }
  }, [gameName, selectedGame, dimensions, players, self, router]);

  return (
    <div className="mx-auto max-w-lg space-y-6">
      <StepIndicator currentStep={step} totalSteps={totalSteps} />

      {/* Steps */}
      {step === 0 && (
        <SelectGameStep
          selectedGame={selectedGame}
          onSelectGame={setSelectedGame}
          onGameNameChange={setGameName}
        />
      )}
      {step === 1 && (
        <ConfigureScoringStep dimensions={dimensions} onDimensionsChange={setDimensions} />
      )}
      {step === 2 && (
        <AddPlayersStep
          players={players}
          onPlayersChange={setPlayers}
          self={self}
          duplicateName={duplicateName}
        />
      )}
      {step === 3 && (
        <ReviewStep
          gameName={gameName}
          selectedGame={selectedGame}
          dimensions={dimensions}
          players={players}
        />
      )}

      {/* Error */}
      {error && (
        <div className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700 dark:bg-red-950/20 dark:border-red-800 dark:text-red-300">
          {error}
        </div>
      )}

      {/* Navigation */}
      <div className="flex items-center justify-between pt-2">
        <Button
          variant="ghost"
          onClick={() => (step === 0 ? router.back() : setStep(s => s - 1))}
          disabled={isCreating}
        >
          <ArrowLeft className="h-4 w-4 mr-1" />
          {step === 0 ? 'Annulla' : 'Indietro'}
        </Button>

        {step < totalSteps - 1 ? (
          <Button onClick={() => setStep(s => s + 1)} disabled={!canProceed()}>
            Avanti
            <ArrowRight className="h-4 w-4 ml-1" />
          </Button>
        ) : (
          <Button
            onClick={handleCreate}
            disabled={!canProceed() || isCreating}
            className="bg-indigo-600 hover:bg-indigo-700 text-white"
          >
            {isCreating ? (
              <>
                <Loader2 className="h-4 w-4 mr-1 animate-spin" />
                Creazione...
              </>
            ) : (
              <>
                <Check className="h-4 w-4 mr-1" />
                Crea Sessione
              </>
            )}
          </Button>
        )}
      </div>
    </div>
  );
}
