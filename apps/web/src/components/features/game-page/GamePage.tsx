'use client';

/**
 * #5315 (tappa 2 di #5297): la pagina del gioco, una sola per i giochi del catalogo nella libreria e per quelli privati.
 * Mockup approvato: `admin-mockups/design_files/page-game-and-who-plays.html`, stati state-01-default … state-04-private.
 *
 * In alto la fascia (`GameBand`) con lo stato delle regole e i due pulsanti; sotto, in quest'ordine (decisione 12 del
 * piano): «Partita in corso» (se c'è), «Ultima partita», «Le tue domande», «Regole e documenti», «Regole della casa»
 * (solo catalogo), «Strumenti», «Informazioni». Su telefono una colonna; da `lg` due, come nel mockup desktop: le prime
 * tre sezioni a sinistra, le altre a destra. È la stessa pagina in un solo montaggio: cambiano solo le classi.
 *
 * - «Gioca adesso» apre il foglio «Chi gioca?» (`WhoPlaysSheet`), anche senza regole. `sheetOpenOnMount` lo apre da
 *   subito: è `/library/[gameId]?play=1`, dove porta `/sessions/new?gameId=` (decisione 11).
 * - «Chiedi alle regole» fa ciò che lo stato delle regole permette (`askRulesAction`, decisione 9): la chat; l'avviso che
 *   le regole sono in preparazione; il caricamento del PDF; la dichiarazione di possesso. Dopo la dichiarazione lo stato
 *   delle regole si rilegge, e la pastiglia della fascia lo dice.
 *
 * Chi monta la pagina (C3: `/library/[gameId]`; C4: `/library/private/[id]`) costruisce il modello con
 * `gamePageModelFromLibrary` o `gamePageModelFromPrivate`; la pagina legge da sé tutto il resto.
 */

import { useRef, useState, type JSX } from 'react';

import { useQueryClient } from '@tanstack/react-query';
import { useRouter } from 'next/navigation';

import { WhoPlaysSheet } from '@/components/features/play/WhoPlaysSheet';
import { toast } from '@/components/layout/Toast';
import { OwnershipDeclarationDialog } from '@/components/library/OwnershipDeclarationDialog';
import { GameTintScope } from '@/components/ui/game-tint';
import { useCurrentUser } from '@/hooks/queries/useCurrentUser';
import { useDocumentsByGame } from '@/hooks/queries/useDocumentsByGame';
import { useGamePlaySummary } from '@/hooks/queries/useGamePlaySummary';
import { useGameQuestions } from '@/hooks/queries/useGameQuestions';
import { useGameRulesStatus } from '@/hooks/queries/useGameRulesStatus';
import { libraryKeys } from '@/hooks/queries/useLibrary';
import { useChatPanel } from '@/hooks/useChatPanel';
import type { OwnershipResult } from '@/lib/api/schemas/ownership.schemas';

import { askRulesAction, type GamePageModel } from './game-page-model';
import { GameBand } from './GameBand';
import { ActiveGameSection } from './GamePageSections/ActiveGameSection';
import { sectionData } from './GamePageSections/GamePageSection';
import { HouseRulesSection } from './GamePageSections/HouseRulesSection';
import { InfoSection } from './GamePageSections/InfoSection';
import { LastPlayedSection } from './GamePageSections/LastPlayedSection';
import { QuestionsSection } from './GamePageSections/QuestionsSection';
import { RulesDocumentsSection } from './GamePageSections/RulesDocumentsSection';
import { ToolsSection } from './GamePageSections/ToolsSection';

export interface GamePageProps {
  /** Il gioco: da `gamePageModelFromLibrary` o `gamePageModelFromPrivate`. */
  readonly model: GamePageModel;
  /** Apre il foglio «Chi gioca?» al primo montaggio (`?play=1`). Letto solo allora. */
  readonly sheetOpenOnMount?: boolean;
}

/** L'avviso sotto la fascia che «Chiedi alle regole» mostra quando non può aprire niente. */
type AskNotice = 'processing' | 'wishlist';

function Notice({
  icon,
  title,
  children,
}: {
  readonly icon: string;
  readonly title: string;
  readonly children: string;
}): JSX.Element {
  return (
    <div className="mx-4 mt-3 flex items-start gap-2 rounded-lg border border-border-strong bg-card p-3 text-sm text-card-foreground lg:mx-8">
      <span aria-hidden="true">{icon}</span>
      <p>
        <span className="block font-bold">{title}</span>
        <span className="block text-muted-foreground">{children}</span>
      </p>
    </div>
  );
}

export function GamePage({ model, sheetOpenOnMount = false }: GamePageProps): JSX.Element {
  const router = useRouter();
  const queryClient = useQueryClient();
  const { open: openChatPanel } = useChatPanel();
  const { data: currentUser } = useCurrentUser();

  const rules = useGameRulesStatus(model.id);
  const summary = useGamePlaySummary({ kind: model.kind, id: model.id });
  const questions = useGameQuestions(model.id);
  // The list follows a PDF in processing until it is done, as the rules pill of the band does.
  const documents = useDocumentsByGame({ gameId: model.id, pollWhileProcessing: true });

  const [sheetOpen, setSheetOpen] = useState(sheetOpenOnMount);
  const [notice, setNotice] = useState<AskNotice | null>(null);
  const [declareOpen, setDeclareOpen] = useState(false);
  const uploadButtonRef = useRef<HTMLButtonElement>(null);

  const openChat = () => {
    if (model.links.chat) {
      router.push(model.links.chat);
      return;
    }
    // A private game asks in today's chat panel until stage 3 (decision 9). The panel reads the KB state live: the one
    // passed here is only its first label.
    const docs = documents.data;
    openChatPanel({
      id: model.id,
      name: model.title,
      pdfCount: docs?.length ?? 0,
      ...(docs ? { documentCount: docs.length } : {}),
      kbStatus: rules.status === 'ready' ? 'ready' : 'loading',
      ...(model.coverUrl ? { imageUrl: model.coverUrl } : {}),
    });
  };

  const handleAsk = () => {
    switch (askRulesAction(rules.status)) {
      case 'chat':
        setNotice(null);
        openChat();
        return;
      case 'wait':
        setNotice('processing');
        return;
      case 'upload':
        setNotice(null);
        if (model.links.upload) router.push(model.links.upload);
        else uploadButtonRef.current?.focus();
        return;
      case 'declare':
        if (model.canDeclareOwnership) {
          setNotice(null);
          setDeclareOpen(true);
        } else {
          setNotice('wishlist');
        }
        return;
    }
  };

  // #4155: the same words as /games/[id] after a declaration. The rules status is read again (the 404 becomes the
  // state of the game's rules), and so is the library detail, which carries hasRagAccess.
  const handleOwnershipDeclared = (result: OwnershipResult) => {
    toast.success(
      result.kbCardCount === 0
        ? `Possesso dichiarato. Per ${model.title} non c'è ancora un manuale caricato: finché non ne viene caricato uno, le risposte non potranno citare il regolamento.`
        : `Possesso dichiarato: l'assistente può consultare il manuale di ${model.title}.`
    );
    rules.refetch();
    void queryClient.invalidateQueries({ queryKey: libraryKeys.gameDetail(model.id) });
  };

  // A notice says what the rules are now: once they change (the PDF is ready, the possession declared) it goes away.
  const visibleNotice =
    (notice === 'processing' && rules.status === 'processing') ||
    (notice === 'wishlist' && rules.status === 'locked')
      ? notice
      : null;

  const summaryData = sectionData(summary);
  const active = summary.data?.active;

  return (
    <GameTintScope tint={model.tint} className="pb-10">
      <GameBand
        tint={model.tint}
        title={model.title}
        meta={model.meta || undefined}
        coverUrl={model.coverUrl}
        rules={rules.status}
        onPlay={() => setSheetOpen(true)}
        onAsk={handleAsk}
      />

      {/* Always mounted, so that what fills it is announced (WCAG 4.1.3). */}
      <div role="status">
        {visibleNotice === 'processing' ? (
          <Notice icon="⏳" title="Le regole sono in preparazione">
            Il PDF è arrivato e lo stiamo leggendo: quando è pronto potrai fare domande sulle
            regole.
          </Notice>
        ) : visibleNotice === 'wishlist' ? (
          <Notice icon="🔒" title="Le regole sono di chi ha il gioco">
            Questo gioco è nella tua lista dei desideri: quando sarà tuo, dichiara di possederlo per
            fare domande sulle regole.
          </Notice>
        ) : null}
      </div>

      <div className="mx-auto grid w-full max-w-6xl gap-4 px-4 pt-4 lg:grid-cols-2 lg:gap-6 lg:px-8 lg:pt-6">
        <div className="flex min-w-0 flex-col gap-4">
          <ActiveGameSection active={active} />
          <LastPlayedSection
            lastCompleted={
              summaryData.status === 'ready'
                ? { status: 'ready', data: summaryData.data.lastCompleted }
                : summaryData
            }
            currentUserId={currentUser?.id}
          />
          <QuestionsSection questions={sectionData(questions)} />
        </div>
        <div className="flex min-w-0 flex-col gap-4">
          <RulesDocumentsSection
            game={model}
            documents={sectionData(documents)}
            uploadButtonRef={uploadButtonRef}
          />
          {model.kind === 'catalog' ? <HouseRulesSection gameId={model.id} /> : null}
          <ToolsSection
            game={model}
            active={
              summaryData.status === 'ready'
                ? { status: 'ready', data: summaryData.data.active }
                : summaryData
            }
          />
          <InfoSection game={model} />
        </div>
      </div>

      <WhoPlaysSheet
        open={sheetOpen}
        onOpenChange={setSheetOpen}
        game={{
          kind: model.kind,
          id: model.id,
          title: model.title,
          tint: model.tint,
          coverUrl: model.coverUrl,
        }}
      />

      {model.canDeclareOwnership ? (
        <OwnershipDeclarationDialog
          gameId={model.id}
          gameName={model.title}
          open={declareOpen}
          onOpenChange={setDeclareOpen}
          onOwnershipDeclared={handleOwnershipDeclared}
        />
      ) : null}
    </GameTintScope>
  );
}
