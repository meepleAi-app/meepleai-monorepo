'use client';

/**
 * #5315 (tappa 2 di #5297): «Regole e documenti» della pagina del gioco (mockup `page-game-and-who-plays.html`,
 * state-01-default e state-04-private). I PDF del gioco che l'utente può vedere (`GET /api/v1/games/{id}/pdfs`, che per
 * un gioco privato risponde solo al proprietario), ciascuno con le pagine e lo stato.
 *
 * L'elenco è ciò che l'utente può scaricare, più largo di ciò che le sue risposte leggono: chi ha dichiarato il possesso
 * vede anche i PDF privati degli altri, l'admin tutti. Per questo (decisioni dell'utente del 2026-12-13, e del
 * 2026-12-14 per `NoText`) lo stato di un PDF segue le risposte di chi guarda, come la fascia, coi valori di
 * `viewerAnswers`:
 *
 * - `Read`, le leggono adesso: «pronto», qualunque sia lo stato di elaborazione (una rielaborazione in coda o fallita
 *   lascia cercabile l'indice di prima).
 * - `NotYet`, le leggeranno quando avrà un indice cercabile: l'etichetta dello stato di elaborazione, mai «pronto». Un
 *   PDF `Ready` che è `NotYet` ha l'indice in scrittura: è «in attesa». Un PDF fallito aspetta un nuovo tentativo.
 * - `NoText` (#5363, mockup `page-game-chat.html`, state-12), il PDF è pronto ma non se ne è ricavato testo: l'indice è
 *   vuoto, mai costruito o non finito, e nessun lavoro lo rielabora da solo. «nessun testo letto», e sotto una riga che
 *   dice perché le risposte non lo leggono. Descrive senza dare ordini: il PDF può essere di un altro, che chi guarda non
 *   può sostituire, e una scansione senza testo ricaricata così com'è darebbe di nuovo un indice vuoto. L'azione resta
 *   «Carica PDF», con la regola qui sotto.
 * - `Never`, nessuna elaborazione lo farà leggere (di un altro, tolto dalle risposte, un gioco su cui non puoi fare
 *   domande senza dichiarare il possesso): «non usato per le tue risposte», in ogni stato di elaborazione.
 *
 * Senza il dato (un'altra rotta, o il backend di prima) resta l'etichetta dello stato di elaborazione.
 *
 * - Gioco del catalogo: «Gestisci ›» e il caricamento stanno sulla pagina dei documenti (`/library/[id]/kb`). «Carica PDF»
 *   compare quando l'elenco è vuoto o la fascia dice «Regole da caricare»: un elenco di PDF che le risposte non leggono
 *   non toglie il caricamento.
 * - Gioco privato: il caricamento è qui, come nella pagina del gioco privato di prima della tappa 2 (decisione 12):
 *   prima la dichiarazione sul copyright, poi il file, inviato come PDF del gioco privato. Finito il
 *   caricamento si rileggono i documenti e lo stato delle regole: il PDF in lavorazione lo dicono l'elenco e la
 *   pastiglia della fascia, che si rileggono da soli finché la lavorazione non finisce.
 *
 * Il pulsante di caricamento del gioco privato si raggiunge da fuori (`uploadButtonRef`): «Chiedi alle regole» senza
 * regole mostra un avviso sotto la fascia, e l'azione dell'avviso preme questo pulsante, cioè apre la dichiarazione sul
 * copyright di questo caricamento.
 */

import { useRef, useState, type ChangeEvent, type JSX, type Ref } from 'react';

import { useQueryClient } from '@tanstack/react-query';
import { FileText } from 'lucide-react';
import Link from 'next/link';

import { CopyrightDisclaimerModal } from '@/components/pdf/CopyrightDisclaimerModal';
import { Skeleton } from '@/components/ui/feedback/skeleton';
import { Button } from '@/components/ui/primitives/button';
import { documentsByGameKeys } from '@/hooks/queries/useDocumentsByGame';
import { gameRulesStatusKeys } from '@/hooks/queries/useGameRulesStatus';
import { api } from '@/lib/api';
import type { PdfDocumentDto } from '@/lib/api/schemas/pdf.schemas';
import type { PageRulesStatus } from '@/lib/games/game-rules-status';
import { italianPageCount } from '@/lib/i18n/italian-message';
import {
  mapProcessingStateToDisplayStatus,
  type KbDisplayStatus,
} from '@/lib/kb/processing-status';

import {
  GamePageSection,
  SECTION_ACTION_CLASS,
  SectionCard,
  SectionError,
  SectionLoading,
  type SectionData,
} from './GamePageSection';

import type { GamePageLinks, GamePageModel } from '../game-page-model';

export interface RulesDocumentsSectionProps {
  readonly game: Pick<GamePageModel, 'kind' | 'id'> & {
    readonly links: Pick<GamePageLinks, 'documents' | 'upload'>;
  };
  readonly documents: SectionData<readonly PdfDocumentDto[]>;
  /** Il pulsante «Carica PDF» del gioco privato, per chi deve aprire il caricamento da fuori. */
  readonly uploadButtonRef?: Ref<HTMLButtonElement>;
  /**
   * Lo stato delle regole che dice la fascia (`pageRulesStatus`). Con `missing` un gioco del catalogo offre «Carica PDF»
   * anche con l'elenco pieno. Assente: nessuno stato noto, e il caricamento solo con l'elenco vuoto.
   */
  readonly rulesStatus?: PageRulesStatus;
}

const STATUS_LABEL: Record<KbDisplayStatus, string> = {
  indexed: 'pronto',
  processing: 'in lavorazione',
  failed: 'non riuscito',
  none: 'in attesa',
};

/** Un PDF che le risposte di chi guarda non leggeranno mai, così come stanno le cose (`viewerAnswers` `Never`). */
const NEVER_READ_BY_YOUR_ANSWERS = 'non usato per le tue risposte';

/** Un PDF pronto da cui non si è ricavato testo (`viewerAnswers` `NoText`, #5363). */
const NO_TEXT_READ = 'nessun testo letto';

/** La riga sotto un PDF `NoText`: perché le risposte non lo leggono (mockup `page-game-chat.html`, state-12). */
const NO_TEXT_EXPLANATION =
  "Il PDF c'è, ma non ne abbiamo ricavato testo: le risposte non lo leggono.";

function statusLabel(doc: PdfDocumentDto): string {
  const status = mapProcessingStateToDisplayStatus(doc.processingState);
  switch (doc.viewerAnswers) {
    // Read by the viewer's answers: ready, whatever the processing state. A queued reindex puts the PDF back to `Pending`
    // and a failed one leaves it `Failed`, while its previous index stays searchable and the band says the rules are
    // ready.
    case 'Read':
      return STATUS_LABEL.indexed;
    // No processing makes the answers read it: the processing state says nothing the viewer can wait for.
    case 'Never':
      return NEVER_READ_BY_YOUR_ANSWERS;
    // Ready, and no text was got out of it: nothing to wait for, and the label does not promise it.
    case 'NoText':
      return NO_TEXT_READ;
    // Read once it has a searchable index: its state, never «pronto». A `Ready` PDF that is `NotYet` has its index
    // being written, and says «in attesa».
    case 'NotYet':
      return status === 'indexed' ? STATUS_LABEL.none : STATUS_LABEL[status];
    // Not known (another route, or the backend before #5315): the processing state.
    default:
      return STATUS_LABEL[status];
  }
}

function DocumentList({ documents }: { readonly documents: readonly PdfDocumentDto[] }) {
  return (
    <ul className="flex flex-col divide-y divide-border">
      {documents.map(doc => {
        const label = statusLabel(doc);
        return (
          <li key={doc.id} className="flex items-center gap-2 py-2 first:pt-0 last:pb-0">
            <FileText aria-hidden="true" className="h-4 w-4 shrink-0 text-muted-foreground" />
            <span className="min-w-0 flex-1">
              <span className="block truncate font-bold">{doc.fileName}</span>
              <span className="block text-muted-foreground">
                {/* #5407: «1 pagina», not «1 pagine». In Italian like the rest of the page, whatever the browser's
                    language. */}
                {doc.pageCount ? `${italianPageCount(doc.pageCount)} · ` : null}
                {/* The `.flag` of the mockup (state-12): not one state among the others, so it has the weight of
                    the text. */}
                {doc.viewerAnswers === 'NoText' ? (
                  <span className="font-extrabold text-foreground">{label}</span>
                ) : (
                  label
                )}
              </span>
              {doc.viewerAnswers === 'NoText' ? (
                <span className="block text-muted-foreground">{NO_TEXT_EXPLANATION}</span>
              ) : null}
            </span>
          </li>
        );
      })}
    </ul>
  );
}

function NoDocuments() {
  return (
    <p>
      <span className="block font-bold">Nessun regolamento</span>
      <span className="block text-muted-foreground">
        Carica il PDF per fare domande sulle regole.
      </span>
    </p>
  );
}

/** Il caricamento in linea del gioco privato: dichiarazione sul copyright, file, avanzamento. */
function PrivateUpload({
  gameId,
  buttonRef,
}: {
  readonly gameId: string;
  readonly buttonRef?: Ref<HTMLButtonElement>;
}) {
  const queryClient = useQueryClient();
  const fileInputRef = useRef<HTMLInputElement>(null);
  const [disclaimerOpen, setDisclaimerOpen] = useState(false);
  const [progress, setProgress] = useState<number | null>(null);
  const [failed, setFailed] = useState(false);
  const isUploading = progress !== null;

  const handleAccept = () => {
    setDisclaimerOpen(false);
    fileInputRef.current?.click();
  };

  const handleFile = async (event: ChangeEvent<HTMLInputElement>) => {
    const file = event.target.files?.[0];
    // The same file chosen again must fire a change: the input forgets it.
    event.target.value = '';
    if (!file || isUploading) return;

    setFailed(false);
    setProgress(0);
    try {
      await api.pdf.uploadPdf(gameId, file, setProgress, { isPrivateGame: true });
      void queryClient.invalidateQueries({ queryKey: documentsByGameKeys.byGame(gameId) });
      void queryClient.invalidateQueries({ queryKey: gameRulesStatusKeys.byGame(gameId) });
    } catch {
      setFailed(true);
    } finally {
      setProgress(null);
    }
  };

  return (
    <div className="mt-3 flex flex-col gap-2">
      {isUploading ? (
        <div className="flex flex-col gap-1">
          <p className="text-muted-foreground">Caricamento in corso… {progress}%</p>
          <div
            role="progressbar"
            aria-label="Caricamento del PDF"
            aria-valuemin={0}
            aria-valuemax={100}
            aria-valuenow={progress}
            className="h-2 w-full overflow-hidden rounded-full bg-muted"
          >
            <div className="h-full rounded-full bg-primary" style={{ width: `${progress}%` }} />
          </div>
        </div>
      ) : null}
      {failed ? (
        <p role="alert" className="text-destructive-text">
          Il caricamento non è riuscito. Riprova.
        </p>
      ) : null}
      <div>
        <Button
          ref={buttonRef}
          type="button"
          variant="outline"
          size="sm"
          disabled={isUploading}
          onClick={() => setDisclaimerOpen(true)}
        >
          Carica PDF
        </Button>
      </div>
      <input
        ref={fileInputRef}
        type="file"
        accept=".pdf,application/pdf"
        aria-label="PDF del regolamento"
        className="hidden"
        onChange={event => void handleFile(event)}
      />
      <CopyrightDisclaimerModal
        open={disclaimerOpen}
        onAccept={handleAccept}
        onCancel={() => setDisclaimerOpen(false)}
      />
    </div>
  );
}

export function RulesDocumentsSection({
  game,
  documents,
  uploadButtonRef,
  rulesStatus,
}: RulesDocumentsSectionProps): JSX.Element {
  const manageLink = game.links.documents ? (
    <Link href={game.links.documents} className={SECTION_ACTION_CLASS}>
      Gestisci <span aria-hidden="true">›</span>
    </Link>
  ) : null;

  const list =
    documents.status === 'loading' ? (
      <Skeleton className="h-4 w-2/3" />
    ) : documents.status === 'error' ? (
      <p className="text-muted-foreground">Non è stato possibile leggere i documenti.</p>
    ) : documents.data.length === 0 ? (
      <NoDocuments />
    ) : (
      <DocumentList documents={documents.data} />
    );

  if (game.kind === 'private') {
    return (
      <GamePageSection
        title="Regole e documenti"
        action={manageLink}
        busy={documents.status === 'loading'}
      >
        <SectionCard>
          {list}
          <PrivateUpload gameId={game.id} buttonRef={uploadButtonRef} />
        </SectionCard>
      </GamePageSection>
    );
  }

  return (
    <GamePageSection
      title="Regole e documenti"
      action={manageLink}
      busy={documents.status === 'loading'}
    >
      {documents.status === 'loading' ? (
        <SectionLoading />
      ) : documents.status === 'error' ? (
        <SectionError>Non è stato possibile leggere i documenti.</SectionError>
      ) : (
        <SectionCard>
          {list}
          {(documents.data.length === 0 || rulesStatus === 'missing') && game.links.upload ? (
            <Link
              href={game.links.upload}
              className="mt-3 inline-flex rounded-full border border-border-strong px-3 py-1.5 text-xs font-extrabold text-foreground hover:bg-muted focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
            >
              Carica PDF
            </Link>
          ) : null}
        </SectionCard>
      )}
    </GamePageSection>
  );
}
