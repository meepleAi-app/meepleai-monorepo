/* eslint-disable local/no-hardcoded-color-utility -- text-white / button color on style-prop colored bg or admin-decorative inline gradient; DS-13a admin scope, mockup .e-bg pattern. Future: extract --admin-* token family (deferred to DS-15 audit). */
/**
 * Game Detail Client Component - New Admin Dashboard
 *
 * Route: /admin/shared-games/[id]
 * Three tabs: Details (game info + image), Documents (PDF upload + list), Knowledge Base (indexing status).
 */

'use client';

import { use, useCallback, useState } from 'react';

import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertCircle,
  ArrowLeft,
  Bot,
  CheckCircle2,
  Download,
  ExternalLink,
  FileText,
  Image as ImageIcon,
  MoreHorizontal,
  Settings2,
  Trash2,
} from 'lucide-react';
import Image from 'next/image';
import Link from 'next/link';
import { useRouter } from 'next/navigation';

import { EditGameDrawer } from '@/components/admin/shared-games/EditGameDrawer';
import { GameProcessingQueue } from '@/components/admin/shared-games/GameProcessingQueue';
import { GameTintCard } from '@/components/admin/shared-games/GameTintCard';
import { PdfIndexingStatus } from '@/components/admin/shared-games/PdfIndexingStatus';
import { PdfUploadSection } from '@/components/admin/shared-games/PdfUploadSection';
import { CoverPagePicker } from '@/components/shared-games/CoverPagePicker';
import { Badge } from '@/components/ui/data-display/badge';
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from '@/components/ui/data-display/card';
import { Alert, AlertDescription } from '@/components/ui/feedback/alert';
import { Skeleton } from '@/components/ui/feedback/skeleton';
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/navigation/dropdown-menu';
import { Tabs, TabsContent, TabsList, TabsTrigger } from '@/components/ui/navigation/tabs';
import {
  Dialog,
  DialogContent,
  DialogHeader,
  DialogTitle,
  DialogDescription,
} from '@/components/ui/overlays/dialog';
import { Button } from '@/components/ui/primitives/button';
import { api, type SharedGameDocument } from '@/lib/api';

// ─── Sub-components ──────────────────────────────────────────────────────────

function StatusBadge({ status }: { status: string }) {
  const map: Record<
    string,
    { variant: 'default' | 'secondary' | 'destructive' | 'outline'; label: string }
  > = {
    Draft: { variant: 'secondary', label: 'Draft' },
    Published: { variant: 'default', label: 'Published' },
    Archived: { variant: 'outline', label: 'Archived' },
    PendingApproval: { variant: 'destructive', label: 'Pending Approval' },
  };
  const config = map[status] ?? { variant: 'secondary' as const, label: status };
  return <Badge variant={config.variant}>{config.label}</Badge>;
}

function DocTypeBadge({ documentType }: { documentType: number }) {
  const types: Record<number, { variant: 'default' | 'secondary' | 'outline'; label: string }> = {
    0: { variant: 'default', label: 'Rulebook' },
    1: { variant: 'secondary', label: 'Errata' },
    2: { variant: 'outline', label: 'Homerule' },
  };
  const config = types[documentType] ?? { variant: 'secondary' as const, label: 'Unknown' };
  return <Badge variant={config.variant}>{config.label}</Badge>;
}

/**
 * #5104: the backend writes a KB card's indexing status in lowercase ("completed", "processing", "failed"), and the
 * page compared it with "Completed": the completed count stayed at 0 and no card ever looked indexed.
 */
export function isKbCardCompleted(indexingStatus: string | null | undefined): boolean {
  return (indexingStatus ?? '').toLowerCase() === 'completed';
}

export function DocumentItem({
  document,
  onDelete,
  isDeleting,
  onSetCover,
}: {
  document: SharedGameDocument;
  onDelete: (id: string) => void;
  isDeleting: boolean;
  /** Opens the cover-da-PDF picker dialog for this document (Task 8). */
  onSetCover: (document: SharedGameDocument) => void;
}) {
  const handleDownload = useCallback(() => {
    // Download is not yet wired to a signed URL - placeholder
  }, []);

  return (
    <div className="rounded-lg border bg-card/60 dark:bg-zinc-800/60 p-4 space-y-3">
      <div className="flex items-center justify-between">
        <div className="flex items-center gap-3">
          <div className="flex h-10 w-10 items-center justify-center rounded-lg bg-muted">
            <FileText className="h-5 w-5 text-muted-foreground" />
          </div>
          <div>
            <div className="flex items-center gap-2">
              <DocTypeBadge documentType={document.documentType} />
              <span className="text-sm text-muted-foreground">v{document.version}</span>
              {document.isActive && (
                <Badge variant="outline" className="text-xs">
                  Active
                </Badge>
              )}
            </div>
            <p className="text-xs text-muted-foreground mt-1">
              {new Date(document.createdAt).toLocaleDateString()}
            </p>
          </div>
        </div>

        <DropdownMenu>
          <DropdownMenuTrigger asChild>
            <Button variant="ghost" size="icon" disabled={isDeleting}>
              <MoreHorizontal className="h-4 w-4" />
            </Button>
          </DropdownMenuTrigger>
          <DropdownMenuContent align="end">
            <DropdownMenuItem onClick={handleDownload}>
              <Download className="mr-2 h-4 w-4" />
              Download
            </DropdownMenuItem>
            <DropdownMenuItem onClick={() => onSetCover(document)}>
              <ImageIcon className="mr-2 h-4 w-4" />
              Imposta cover
            </DropdownMenuItem>
            <DropdownMenuSeparator />
            <DropdownMenuItem
              onClick={() => onDelete(document.id)}
              className="text-destructive-text focus:text-destructive-text"
            >
              <Trash2 className="mr-2 h-4 w-4" />
              Delete
            </DropdownMenuItem>
          </DropdownMenuContent>
        </DropdownMenu>
      </div>

      {/* Inline RAG indexing status. #5103: the PDF's id; document.id is the link between game and PDF. */}
      <PdfIndexingStatus pdfId={document.pdfDocumentId} compact={true} />
    </div>
  );
}

// ─── Main Component ───────────────────────────────────────────────────────────

interface GameDetailClientProps {
  params: Promise<{ id: string }>;
}

export function GameDetailClient({ params }: GameDetailClientProps) {
  const { id: gameId } = use(params);
  const router = useRouter();
  const queryClient = useQueryClient();

  const {
    data: game,
    isLoading,
    error,
  } = useQuery({
    queryKey: ['admin', 'shared-games', gameId],
    queryFn: () => api.sharedGames.getById(gameId),
  });

  const { data: documents, refetch: refetchDocuments } = useQuery({
    queryKey: ['admin', 'shared-games', gameId, 'documents'],
    queryFn: () => api.sharedGames.getDocuments(gameId),
    enabled: !!game,
  });

  const deleteDocMutation = useMutation({
    mutationFn: (documentId: string) => api.sharedGames.removeDocument(gameId, documentId),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['admin', 'shared-games', gameId, 'documents'] });
    },
  });

  // ── Edit Game drawer ─────────────────────────────────────────────────────
  const [editDrawerOpen, setEditDrawerOpen] = useState(false);

  // ── Cover-da-PDF picker dialog (Task 8: "Imposta cover" action) ──────────
  const [coverPickerDocument, setCoverPickerDocument] = useState<SharedGameDocument | null>(null);

  // Issue #2246 Block D: refetch kb-cards while any card is still indexing,
  // so the freshly-uploaded PDF transitions Completed without page reload.
  // Status comparison is case-insensitive because the backend writes lowercase
  // ("completed"/"failed") while some surfaces normalize to PascalCase.
  const { data: kbCards } = useQuery({
    queryKey: ['admin', 'shared-games', gameId, 'kb-cards'],
    queryFn: () => api.sharedGames.getKbCards(gameId),
    enabled: !!game,
    refetchInterval: query => {
      const list = query.state.data ?? [];
      const hasInProgress = list.some(c => {
        const s = (c.indexingStatus ?? '').toLowerCase();
        return s !== 'completed' && s !== 'failed';
      });
      return hasInProgress ? 5_000 : false;
    },
  });

  const kbCompletedCount = kbCards?.filter(k => isKbCardCompleted(k.indexingStatus)).length ?? 0;
  const kbTotalCount = kbCards?.length ?? 0;

  if (isLoading) {
    return (
      <div className="space-y-6">
        <div className="flex items-center gap-4">
          <Skeleton className="h-9 w-9 rounded-md" />
          <div className="space-y-2">
            <Skeleton className="h-8 w-64" />
            <Skeleton className="h-4 w-32" />
          </div>
        </div>
        <Skeleton className="h-10 w-80" />
        <Skeleton className="h-48 w-full rounded-xl" />
      </div>
    );
  }

  if (error || !game) {
    return (
      <div className="space-y-4">
        <Alert variant="destructive">
          <AlertCircle className="h-4 w-4" />
          <AlertDescription>
            {error instanceof Error ? error.message : 'Failed to load game details.'}
          </AlertDescription>
        </Alert>
        <Button variant="outline" onClick={() => router.push('/admin/shared-games/all')}>
          <ArrowLeft className="mr-2 h-4 w-4" />
          Back to All Games
        </Button>
      </div>
    );
  }

  const hasImage = !!game.imageUrl;

  return (
    <div className="space-y-6">
      {/* Header */}
      <div className="flex items-start gap-4">
        <Button
          variant="ghost"
          size="icon"
          onClick={() => router.push('/admin/shared-games/all')}
          className="mt-1 shrink-0"
        >
          <ArrowLeft className="h-5 w-5" />
        </Button>
        <div className="flex-1 min-w-0">
          <div className="flex items-center gap-3 flex-wrap">
            <h1 className="text-2xl font-bold tracking-tight truncate">{game.title}</h1>
            <StatusBadge status={game.status} />
          </div>
          <div className="flex items-center gap-4 mt-1 text-sm text-muted-foreground">
            <span>{game.yearPublished}</span>
            {game.bggId && (
              <a
                href={`https://boardgamegeek.com/boardgame/${game.bggId}`}
                target="_blank"
                rel="noopener noreferrer"
                className="flex items-center gap-1 hover:text-foreground transition-colors"
              >
                ID #{game.bggId}
                <ExternalLink className="h-3 w-3" />
              </a>
            )}
          </div>
        </div>

        <div className="flex items-center gap-2">
          <Link href={`/admin/shared-games/${gameId}/knowledge-base`}>
            <Button variant="outline" size="sm" className="gap-2">
              <Bot className="h-4 w-4" />
              Knowledge Base
            </Button>
          </Link>
          <Link href={`/admin/shared-games/${gameId}/rag-setup`}>
            <Button variant="outline" size="sm" className="gap-2">
              <Settings2 className="h-4 w-4" />
              RAG Setup
            </Button>
          </Link>
          <Button
            variant="outline"
            size="sm"
            onClick={() => setEditDrawerOpen(true)}
            data-testid="edit-game-trigger"
          >
            Edit Game
          </Button>
        </div>
      </div>

      {/* Tabs */}
      <Tabs defaultValue="details">
        <TabsList className="bg-card/60 dark:bg-zinc-800/60">
          <TabsTrigger value="details">Details</TabsTrigger>
          <TabsTrigger value="documents">
            Documents{documents && documents.length > 0 ? ` (${documents.length})` : ''}
          </TabsTrigger>
          <TabsTrigger value="knowledge-base">
            Knowledge Base{kbTotalCount > 0 ? ` (${kbCompletedCount}/${kbTotalCount})` : ''}
          </TabsTrigger>
        </TabsList>

        {/* ── Details Tab ─────────────────────────────────────────────────── */}
        <TabsContent value="details" className="space-y-6 mt-6">
          <div className="grid gap-6 md:grid-cols-3">
            {/* Left: description + info */}
            <div className="md:col-span-2 space-y-4">
              {/* Description */}
              <Card className="bg-card/70 dark:bg-zinc-800/70 backdrop-blur-md border-border/50 dark:border-zinc-700/50">
                <CardHeader>
                  <CardTitle>Description</CardTitle>
                </CardHeader>
                <CardContent>
                  <p className="text-muted-foreground whitespace-pre-wrap">
                    {game.description || 'No description available.'}
                  </p>
                </CardContent>
              </Card>

              {/* Game Info */}
              <Card className="bg-card/70 dark:bg-zinc-800/70 backdrop-blur-md border-border/50 dark:border-zinc-700/50">
                <CardHeader>
                  <CardTitle>Game Information</CardTitle>
                </CardHeader>
                <CardContent>
                  <dl className="grid grid-cols-2 gap-x-6 gap-y-3 text-sm">
                    <dt className="text-muted-foreground">Players</dt>
                    <dd className="font-medium">
                      {game.minPlayers === game.maxPlayers
                        ? game.minPlayers
                        : `${game.minPlayers}–${game.maxPlayers}`}
                    </dd>

                    <dt className="text-muted-foreground">Playing Time</dt>
                    <dd className="font-medium">{game.playingTimeMinutes} min</dd>

                    <dt className="text-muted-foreground">Min Age</dt>
                    <dd className="font-medium">{game.minAge}+</dd>

                    {game.averageRating && (
                      <>
                        <dt className="text-muted-foreground">Rating</dt>
                        <dd className="font-medium flex items-center gap-1">
                          <span className="text-amber-500">★</span>
                          {game.averageRating.toFixed(1)}
                        </dd>
                      </>
                    )}

                    {game.complexityRating && (
                      <>
                        <dt className="text-muted-foreground">Complexity</dt>
                        <dd className="font-medium">{game.complexityRating.toFixed(1)} / 5</dd>
                      </>
                    )}

                    {game.publishers && game.publishers.length > 0 && (
                      <>
                        <dt className="text-muted-foreground">Publisher</dt>
                        <dd className="font-medium">
                          {game.publishers.map(p => p.name).join(', ')}
                        </dd>
                      </>
                    )}

                    {game.designers && game.designers.length > 0 && (
                      <>
                        <dt className="text-muted-foreground">Designer</dt>
                        <dd className="font-medium">
                          {game.designers.map(d => d.name).join(', ')}
                        </dd>
                      </>
                    )}
                  </dl>
                </CardContent>
              </Card>
            </div>

            {/* Right: image + metadata */}
            <div className="space-y-4">
              <Card className="bg-card/70 dark:bg-zinc-800/70 backdrop-blur-md border-border/50 dark:border-zinc-700/50">
                <CardContent className="p-4">
                  <div className="relative aspect-square w-full overflow-hidden rounded-lg bg-muted">
                    {hasImage ? (
                      <Image
                        src={game.imageUrl}
                        alt={game.title}
                        fill
                        className="object-cover"
                        sizes="(max-width: 768px) 100vw, 33vw"
                      />
                    ) : (
                      <div className="flex h-full items-center justify-center">
                        <FileText className="h-16 w-16 text-muted-foreground/50" />
                      </div>
                    )}
                  </div>
                </CardContent>
              </Card>

              {/* #5305 — la tinta del gioco: automatica dalla copertina, o scelta a mano. */}
              <GameTintCard
                gameId={gameId}
                tint={game.tint}
                tintIsOverridden={game.tintIsOverridden}
                onSaved={() =>
                  queryClient.invalidateQueries({ queryKey: ['admin', 'shared-games', gameId] })
                }
              />

              <Card className="bg-card/70 dark:bg-zinc-800/70 backdrop-blur-md border-border/50 dark:border-zinc-700/50">
                <CardHeader>
                  <CardTitle className="text-sm">Metadata</CardTitle>
                </CardHeader>
                <CardContent className="text-sm space-y-2">
                  <div className="flex justify-between">
                    <span className="text-muted-foreground">Created</span>
                    <span>{new Date(game.createdAt).toLocaleDateString()}</span>
                  </div>
                  {game.modifiedAt && (
                    <div className="flex justify-between">
                      <span className="text-muted-foreground">Modified</span>
                      <span>{new Date(game.modifiedAt).toLocaleDateString()}</span>
                    </div>
                  )}
                </CardContent>
              </Card>
            </div>
          </div>
        </TabsContent>

        {/* ── Knowledge Base Tab ──────────────────────────────────────────── */}
        <TabsContent value="knowledge-base" className="space-y-6 mt-6">
          {/* KB Cards status */}
          <Card className="bg-card/70 dark:bg-zinc-800/70 backdrop-blur-md border-border/50 dark:border-zinc-700/50">
            <CardHeader>
              <CardTitle className="text-base flex items-center gap-2">
                Knowledge Base Status
                {kbTotalCount > 0 && (
                  <Badge variant={kbCompletedCount === kbTotalCount ? 'default' : 'secondary'}>
                    {kbCompletedCount}/{kbTotalCount} indexed
                  </Badge>
                )}
              </CardTitle>
              <CardDescription>Documents indexed and available for RAG retrieval.</CardDescription>
            </CardHeader>
            <CardContent>
              {kbTotalCount === 0 ? (
                <div className="text-center py-6 text-muted-foreground">
                  <FileText className="h-8 w-8 mx-auto mb-2 opacity-40" />
                  <p className="text-sm">
                    No KB cards yet. Upload and process documents in the Documents tab.
                  </p>
                </div>
              ) : (
                <div className="space-y-2">
                  {kbCards?.map(card => (
                    <div
                      key={card.id}
                      className="flex items-center justify-between rounded-lg border px-3 py-2 text-sm"
                    >
                      <div className="flex items-center gap-2 min-w-0">
                        <FileText className="h-4 w-4 text-muted-foreground shrink-0" />
                        <span className="truncate text-xs">{card.fileName}</span>
                      </div>
                      <div className="flex items-center gap-2 shrink-0 ml-2">
                        {isKbCardCompleted(card.indexingStatus) && (
                          <CheckCircle2 className="h-3.5 w-3.5 text-green-500" />
                        )}
                        <Badge
                          variant={isKbCardCompleted(card.indexingStatus) ? 'default' : 'secondary'}
                          className="text-xs"
                        >
                          {card.indexingStatus}
                        </Badge>
                        {card.chunkCount > 0 && (
                          <span className="text-xs text-muted-foreground">
                            {card.chunkCount} chunks
                          </span>
                        )}
                      </div>
                    </div>
                  ))}
                </div>
              )}
            </CardContent>
          </Card>
        </TabsContent>

        {/* ── Documents Tab ───────────────────────────────────────────────── */}
        <TabsContent value="documents" className="space-y-6 mt-6">
          {/* Link to RAG Setup dashboard (#256: deprecate inline wizard) */}
          <div className="flex justify-end">
            <Link href={`/admin/shared-games/${gameId}/rag-setup`}>
              <Button size="sm">
                <Settings2 className="mr-1.5 h-3.5 w-3.5" />
                RAG Setup Dashboard
              </Button>
            </Link>
          </div>

          {/* Upload */}
          <Card className="bg-card/70 dark:bg-zinc-800/70 backdrop-blur-md border-border/50 dark:border-zinc-700/50">
            <CardHeader>
              <CardTitle>Upload Document</CardTitle>
              <CardDescription>
                Upload PDF rulebooks and reference materials. They will be indexed for RAG search.
              </CardDescription>
            </CardHeader>
            <CardContent>
              <PdfUploadSection gameId={gameId} onPdfUploaded={() => refetchDocuments()} />
            </CardContent>
          </Card>

          {/* Processing queue mini-widget */}
          <GameProcessingQueue gameId={gameId} />

          {/* Document list */}
          <Card className="bg-card/70 dark:bg-zinc-800/70 backdrop-blur-md border-border/50 dark:border-zinc-700/50">
            <CardHeader>
              <CardTitle>Documents</CardTitle>
              <CardDescription>
                {documents?.length
                  ? `${documents.length} document${documents.length === 1 ? '' : 's'} linked to this game`
                  : 'No documents uploaded yet'}
              </CardDescription>
            </CardHeader>
            <CardContent>
              {documents && documents.length > 0 ? (
                <div className="space-y-3">
                  {documents.map(doc => (
                    <DocumentItem
                      key={doc.id}
                      document={doc}
                      onDelete={id => deleteDocMutation.mutate(id)}
                      isDeleting={
                        deleteDocMutation.isPending && deleteDocMutation.variables === doc.id
                      }
                      onSetCover={setCoverPickerDocument}
                    />
                  ))}
                  <div className="pt-2">
                    <Link href={`/admin/knowledge-base/queue?gameId=${gameId}`}>
                      <Button variant="outline" size="sm">
                        View in Processing Queue →
                      </Button>
                    </Link>
                  </div>
                </div>
              ) : (
                <div className="text-center py-10 text-muted-foreground">
                  <FileText className="h-12 w-12 mx-auto mb-3 opacity-40" />
                  <p className="font-medium">No documents yet.</p>
                  <p className="text-sm mt-1">Upload a PDF above to enable RAG search.</p>
                </div>
              )}
            </CardContent>
          </Card>
        </TabsContent>
      </Tabs>

      {game && (
        <EditGameDrawer open={editDrawerOpen} onOpenChange={setEditDrawerOpen} game={game} />
      )}

      {/* Cover-da-PDF picker dialog (Task 8: "Imposta cover" action) */}
      <Dialog
        open={coverPickerDocument !== null}
        onOpenChange={open => !open && setCoverPickerDocument(null)}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Imposta cover da PDF</DialogTitle>
            <DialogDescription>
              Scegli una pagina del PDF da proporre come copertina. La proposta richiede
              l&apos;approvazione di un amministratore.
            </DialogDescription>
          </DialogHeader>
          {coverPickerDocument && (
            <CoverPagePicker
              gameId={gameId}
              pdfDocumentId={coverPickerDocument.pdfDocumentId}
              onProposed={() => {
                setCoverPickerDocument(null);
                queryClient.invalidateQueries({
                  queryKey: ['admin', 'shared-games', gameId],
                });
              }}
            />
          )}
        </DialogContent>
      </Dialog>
    </div>
  );
}
