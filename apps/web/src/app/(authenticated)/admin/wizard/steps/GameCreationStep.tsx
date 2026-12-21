/* eslint-disable local/no-hardcoded-color-utility -- text-white / button color on style-prop colored bg or decorative inline gradient; mockup .e-bg pattern. Will be re-evaluated in DS-15 finalization audit. */
'use client';

/**
 * Step 2: Game Creation
 *
 * Creates the user's private game (`POST /api/v1/private-games`) for the add-game wizard of
 * `/library/private/add`, its only caller.
 *
 * #3954: the admin branch is gone. It created a shared game with `POST /api/v1/games` and then
 * linked icon and cover with `PUT /api/v1/games/{id}`, routes the backend does not expose, and
 * nothing mounted it in that mode: `/admin/wizard` has no page.
 */

import { useState, useCallback } from 'react';

import Image from 'next/image';

import { toast } from '@/components/layout';
import { Spinner } from '@/components/loading';
import { Card } from '@/components/ui/data-display/card';
import { SafeImg } from '@/components/ui/data-display/safe-img';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/navigation/tabs';
import { Button } from '@/components/ui/primitives/button';
import { Input } from '@/components/ui/primitives/input';
import { Label } from '@/components/ui/primitives/label';
import { api } from '@/lib/api';
import { isPrivateGameQuotaError, PRIVATE_GAMES_FULL_MESSAGE } from '@/lib/library/add-game-errors';
import { invalidateLibraryHome } from '@/lib/library/library-home-cache';

interface GameCreationStepProps {
  pdfFileName?: string | null; // Optional for user wizard
  allowSkipPdf?: boolean; // Show "Skip PDF" button for user wizard
  onComplete: (gameId: string, gameName: string) => void;
  onSkipPdf?: () => void; // Callback for skip PDF button
  onBack: () => void;
}

type ImageInputMode = 'url' | 'upload';

export function GameCreationStep({
  pdfFileName,
  allowSkipPdf = false,
  onComplete,
  onSkipPdf,
  onBack,
}: GameCreationStepProps) {
  const [gameName, setGameName] = useState('');
  const [publisher, setPublisher] = useState('');
  const [yearPublished, setYearPublished] = useState<number | undefined>();

  // Icon. Like the publisher, it is shown but not sent: only the admin branch, removed in #3954, used it.
  const [iconMode, setIconMode] = useState<ImageInputMode>('url');
  const [iconUrl, setIconUrl] = useState('');
  const [iconPreview, setIconPreview] = useState<string | null>(null);

  const [creating, setCreating] = useState(false);

  const handleIconFileChange = useCallback((e: React.ChangeEvent<HTMLInputElement>) => {
    const file = e.target.files?.[0];
    if (file) {
      if (!file.type.startsWith('image/')) {
        toast.error('Seleziona un file immagine');
        return;
      }

      // SECURITY FIX: Client-side file size validation (icon max 2MB)
      // Code review finding: Validate early for better UX
      const maxIconSize = 2 * 1024 * 1024; // 2MB
      if (file.size > maxIconSize) {
        toast.error('Icona troppo grande (max 2MB)');
        return;
      }

      // Create preview
      const reader = new FileReader();
      reader.onload = () => setIconPreview(reader.result as string);
      reader.readAsDataURL(file);
    }
  }, []);

  const handleCreate = useCallback(async () => {
    if (!gameName.trim()) {
      toast.error('Inserisci il nome del gioco');
      return;
    }

    setCreating(true);

    try {
      // No external image URL is sent: the private-game cover is materialized
      // by the cover-from-PDF flow (#2943), never from user input
      // (BGG freeze #2123 / ADR-059).
      const result = await api.library.addPrivateGame({
        source: 'Manual',
        title: gameName.trim(),
        yearPublished: yearPublished ?? null,
        // Required fields — user can edit them later
        minPlayers: 1,
        maxPlayers: 99,
      });
      const gameId = result.id;
      // La home «I miei giochi» (#5464) legge l'elenco in cache: il gioco privato nuovo deve comparirci.
      void invalidateLibraryHome();

      toast.success(`Gioco "${gameName}" creato con successo!`);
      onComplete(gameId, gameName.trim());
    } catch (err) {
      // #5397: the private games at the limit are said in the app's words, without «Creazione fallita:», which would
      // say the app failed.
      if (isPrivateGameQuotaError(err)) {
        toast.error(PRIVATE_GAMES_FULL_MESSAGE);
        return;
      }
      const message = err instanceof Error ? err.message : 'Errore sconosciuto';
      toast.error(`Creazione fallita: ${message}`);
    } finally {
      setCreating(false);
    }
  }, [gameName, yearPublished, onComplete]);

  return (
    <div className="space-y-6">
      <div>
        <h2 className="text-2xl font-semibold text-foreground dark:text-white mb-2">
          Crea il Gioco
        </h2>
        <p className="text-muted-foreground">
          {pdfFileName
            ? `Inserisci i dettagli del gioco. Il PDF "${pdfFileName}" verra' associato a questo gioco.`
            : 'Inserisci i dettagli del gioco. Potrai aggiungere un PDF in seguito.'}
        </p>
      </div>

      {/* Game Name */}
      <div className="space-y-2">
        <Label htmlFor="game-name" className="text-base font-medium">
          Nome del Gioco *
        </Label>
        <Input
          id="game-name"
          value={gameName}
          onChange={e => setGameName(e.target.value)}
          placeholder="es. Catan, Ticket to Ride, Wingspan..."
          className="text-lg"
          autoFocus
        />
      </div>

      {/* Optional Info */}
      <div className="grid grid-cols-2 gap-4">
        <div className="space-y-2">
          <Label htmlFor="publisher">Editore</Label>
          <Input
            id="publisher"
            value={publisher}
            onChange={e => setPublisher(e.target.value)}
            placeholder="es. Asmodee, Stonemaier..."
          />
        </div>
        <div className="space-y-2">
          <Label htmlFor="year">Anno di Pubblicazione</Label>
          <Input
            id="year"
            type="number"
            min={1900}
            max={new Date().getFullYear() + 1}
            value={yearPublished ?? ''}
            onChange={e =>
              setYearPublished(e.target.value ? parseInt(e.target.value, 10) : undefined)
            }
            placeholder="es. 2023"
          />
        </div>
      </div>

      {/* Icon */}
      <Card className="p-4 space-y-4">
        <Label className="text-base font-medium">Icona del Gioco</Label>
        <Tabs value={iconMode} onValueChange={v => setIconMode(v as ImageInputMode)}>
          <TabsList className="grid w-full grid-cols-2">
            <TabsTrigger value="url">URL</TabsTrigger>
            <TabsTrigger value="upload">Upload</TabsTrigger>
          </TabsList>
          <TabsContent value="url" className="space-y-2">
            <Input
              value={iconUrl}
              onChange={e => setIconUrl(e.target.value)}
              placeholder="https://example.com/icon.png"
              type="url"
            />
            {iconUrl && (
              <div className="flex justify-center">
                <div className="relative w-16 h-16 rounded-lg border overflow-hidden">
                  <Image
                    src={iconUrl}
                    alt="Icon preview"
                    fill
                    className="object-cover"
                    sizes="64px"
                    onError={e => {
                      (e.target as HTMLImageElement).style.display = 'none';
                    }}
                  />
                </div>
              </div>
            )}
          </TabsContent>
          <TabsContent value="upload" className="space-y-2">
            <Input type="file" accept="image/*" onChange={handleIconFileChange} />
            {iconPreview && (
              <div className="flex justify-center">
                <div className="relative w-16 h-16 rounded-lg border overflow-hidden">
                  <SafeImg
                    src={iconPreview}
                    alt="Icon preview"
                    className="absolute inset-0 h-full w-full object-cover"
                  />
                </div>
              </div>
            )}
          </TabsContent>
        </Tabs>
      </Card>

      {/* #3954: the cover image card was admin-only, and the admin branch is gone. User covers come from the PDF flow
          (#2943), never from a user-supplied URL/upload (BGG freeze #2123 / ADR-059). */}

      {/* Actions */}
      {/* Wraps on a phone: [← Indietro] [Salta PDF →] [Crea e Continua →] is 512px wide, and the page clips sideways
          overflow, so the primary button used to sit mostly off screen. */}
      <div className="flex flex-wrap justify-between gap-3">
        <Button variant="outline" onClick={onBack} disabled={creating}>
          ← Indietro
        </Button>
        <div className="flex flex-wrap gap-2">
          {allowSkipPdf && onSkipPdf && (
            <Button variant="outline" onClick={onSkipPdf} disabled={creating}>
              Salta PDF →
            </Button>
          )}
          <Button
            onClick={handleCreate}
            disabled={!gameName.trim() || creating}
            className="min-w-32"
          >
            {creating ? (
              <>
                <Spinner size="sm" className="mr-2" />
                Creazione...
              </>
            ) : allowSkipPdf ? (
              'Crea e Continua →'
            ) : (
              'Crea Gioco →'
            )}
          </Button>
        </div>
      </div>
    </div>
  );
}
