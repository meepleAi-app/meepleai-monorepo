/**
 * Join Session Page
 *
 * Issue #5041 — Sessions Redesign Phase 1
 *
 * Enter a 6-character session code to join an existing session.
 * Calls liveSessionsClient.getPublicByCode() → redirects to /sessions/[id].
 *
 * #4939: the lookup is the PUBLIC lobby projection (#2590), which carries the id and nothing of the players'
 * identities. The full session by code is answered only to its participants now, and this page is used by
 * people who are not yet one.
 */

'use client';

import { useState, useRef, useCallback } from 'react';

import { ArrowLeft, Loader2, Users } from 'lucide-react';
import Link from 'next/link';
import { useRouter } from 'next/navigation';

import { Button } from '@/components/ui/primitives/button';
import { Input } from '@/components/ui/primitives/input';
import { useDocumentTitle } from '@/hooks/useDocumentTitle';
import { api } from '@/lib/api';
import { RateLimitError } from '@/lib/api/core/errors';

/**
 * #4912: the code routes answer 429 past 30 lookups (10 joins) a minute per user. A 429 is not a wrong
 * code, and «riprova» would keep the player inside the window: say how long to wait instead.
 */
function rateLimitedMessage(error: RateLimitError): string {
  const seconds = error.retryAfter;
  return seconds != null && seconds > 0
    ? `Troppi tentativi: riprova tra ${Math.ceil(seconds)} secondi.`
    : 'Troppi tentativi: aspetta un minuto prima di riprovare.';
}

export default function JoinSessionPage() {
  useDocumentTitle('Unisciti a una partita · MeepleAI');
  const router = useRouter();
  const [code, setCode] = useState('');
  const [isJoining, setIsJoining] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [joinedNightSession, setJoinedNightSession] = useState(false);
  const inputRef = useRef<HTMLInputElement>(null);

  const handleJoin = useCallback(async () => {
    const trimmed = code.trim().toUpperCase();
    if (trimmed.length < 4) {
      setError('Il codice deve avere almeno 4 caratteri');
      return;
    }

    setIsJoining(true);
    setError(null);

    try {
      // First try LiveSession code — the public lobby, which has the id (#4939).
      const session = await api.liveSessions.getPublicByCode(trimmed);
      router.push(`/sessions/${session.id}`);
    } catch (lookupError) {
      // #4912: a throttled lookup is not an unknown code. Falling through would spend the join bucket
      // on a guess the server has already refused to look at.
      if (lookupError instanceof RateLimitError) {
        setError(rateLimitedMessage(lookupError));
        setIsJoining(false);
        return;
      }
      // Fallback: a SessionTracking session — the games of a game night.
      try {
        await api.sessionTracking.joinByCode(trimmed);
        // #4156 (D7): a night's session has no LiveGameSession, so no page under /sessions/{id}: its
        // page is the night's, and the SessionTracking session does not carry the night id.
        setJoinedNightSession(true);
        setIsJoining(false);
      } catch (joinError) {
        setError(
          joinError instanceof RateLimitError
            ? rateLimitedMessage(joinError)
            : 'Sessione non trovata. Controlla il codice e riprova.'
        );
        setIsJoining(false);
      }
    }
  }, [code, router]);

  const handleCodeChange = (value: string) => {
    // Allow only alphanumeric characters, auto-uppercase
    const cleaned = value
      .replace(/[^a-zA-Z0-9]/g, '')
      .toUpperCase()
      .slice(0, 8);
    setCode(cleaned);
    setError(null);
  };

  return (
    <div className="container mx-auto px-4 py-6">
      <div className="mx-auto max-w-sm space-y-6">
        {/* Header */}
        <div className="text-center space-y-2">
          <div className="mx-auto flex h-14 w-14 items-center justify-center rounded-full bg-indigo-100 dark:bg-indigo-900/40">
            <Users className="h-7 w-7 text-indigo-600" />
          </div>
          <h1 className="text-xl font-bold">Unisciti a una Sessione</h1>
          <p className="text-sm text-muted-foreground">
            Inserisci il codice sessione condiviso dall&apos;organizzatore
          </p>
        </div>

        {joinedNightSession ? (
          <div
            role="status"
            data-testid="joined-night-session"
            className="space-y-3 rounded-lg border border-border bg-muted p-4 text-center"
          >
            <p className="text-sm font-medium text-foreground">Sei entrato nella partita.</p>
            <p className="text-sm text-muted-foreground">
              È una partita di una serata di gioco: la segui dalla pagina della serata.
            </p>
            <Button asChild className="w-full">
              <Link href="/game-nights">Vai alle serate</Link>
            </Button>
          </div>
        ) : (
          /* Code Input */
          <div className="space-y-3">
            <Input
              ref={inputRef}
              value={code}
              onChange={e => handleCodeChange(e.target.value)}
              onKeyDown={e => e.key === 'Enter' && handleJoin()}
              placeholder="Es. K7X2M9"
              className="text-center text-2xl font-mono tracking-[0.3em] h-14"
              maxLength={8}
              autoFocus
            />

            {error && <p className="text-sm text-red-600 dark:text-red-400 text-center">{error}</p>}

            <Button
              onClick={handleJoin}
              disabled={code.length < 4 || isJoining}
              className="w-full bg-indigo-600 hover:bg-indigo-700 text-white"
            >
              {isJoining ? (
                <>
                  <Loader2 className="h-4 w-4 mr-2 animate-spin" />
                  Connessione...
                </>
              ) : (
                'Unisciti'
              )}
            </Button>
          </div>
        )}

        {/* Back */}
        <div className="text-center">
          <Button variant="ghost" onClick={() => router.push('/sessions')}>
            <ArrowLeft className="h-4 w-4 mr-1" />
            Torna alle sessioni
          </Button>
        </div>
      </div>
    </div>
  );
}
