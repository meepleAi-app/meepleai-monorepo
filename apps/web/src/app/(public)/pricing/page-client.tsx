/**
 * Pricing Page — il corpo client.
 *
 * 3-tier pricing (Free / Premium / Team) built with v2 primitives.
 * Source of truth: admin-mockups/design_files/public.jsx PricingPage.
 *
 * #4387: i limiti di Free e Premium non sono scritti qui. Vengono dalla rotta pubblica
 * `GET /api/v1/tiers`, cioè dai piani che il backend applica e che l'admin cambia da
 * `/admin/config/tiers`: domande al giorno (la stessa unità dell'avviso di quota della chat),
 * giochi in libreria, giochi privati. Anche il nome della card viene dal piano (D3-a).
 * La pagina scrive solo quello che il piano non porta: prezzo, descrizione, voci qualitative e CTA.
 * I piani arrivano già letti dal server (`./page.tsx`), così l'HTML ha le card; se la lettura sul
 * server non è riuscita, li legge il browser.
 * In caricamento e in errore le card di Free e Premium non ci sono: niente numeri né nomi inventati.
 * Team non ha un piano nel backend e resta com'è (D4-a, #5232).
 */

'use client';

import type { JSX } from 'react';

import { useRouter } from 'next/navigation';

import { Alert, AlertDescription } from '@/components/ui/feedback/alert';
import { Skeleton } from '@/components/ui/feedback/skeleton';
import { HeroGradient } from '@/components/ui/hero-gradient';
import {
  PricingCard,
  type PricingCardProps,
  type PricingFeature,
} from '@/components/ui/pricing-card/pricing-card';
import { Button } from '@/components/ui/primitives/button';
import { usePublicTiers } from '@/hooks/queries/usePublicTiers';
import type { PublicTierLimits } from '@/lib/api/schemas/tier.schemas';

type Card = Omit<PricingCardProps, 'className'>;

/** Quello che la pagina sa di un piano e il piano no. */
interface PlanCopy {
  readonly price: string;
  readonly description: string;
  readonly highlighted?: boolean;
  /** Le voci qualitative, dopo le righe con i limiti. */
  readonly features: readonly PricingFeature[];
  readonly cta: (displayName: string) => Card['cta'];
}

/**
 * Le card dei piani, nell'ordine della pagina. Un piano che non sta qui non ha un prezzo, quindi
 * non ha una card: `normal` non compare anche se la risposta lo portasse (D2-a).
 */
const PLANS: ReadonlyArray<readonly [name: string, copy: PlanCopy]> = [
  [
    'free',
    {
      price: '€0',
      description: 'Perfetto per esplorare MeepleAI con i tuoi giochi preferiti.',
      features: [
        { label: 'Session mode base', included: true },
        { label: 'Accesso community catalog', included: true },
        { label: 'Support community', included: true },
      ],
      cta: () => ({ label: 'Inizia gratis', href: '/register' }),
    },
  ],
  [
    'premium',
    {
      price: '€9/mese',
      description: 'Per il boardgamer serio che gioca spesso e vuole il massimo.',
      highlighted: true,
      features: [
        { label: 'RAG hybrid search', included: true },
        { label: 'Multi-agent completo', included: true },
        { label: 'Game nights & diary', included: true },
        { label: 'Priority support', included: true },
      ],
      // La destinazione resta `plan=pro` finché nessuno legge il parametro (D5-a, #5233);
      // l'etichetta segue il nome della card.
      cta: displayName => ({ label: `Scegli ${displayName}`, href: '/register?plan=pro' }),
    },
  ],
];

const TEAM: Card = {
  tier: 'Team',
  price: '€29/mese',
  description: 'Per boardgame café, club e gruppi organizzati.',
  features: [
    { label: '5 account inclusi', included: true },
    { label: 'KB condivisa del team', included: true },
    { label: 'Admin panel', included: true },
    { label: 'Game nights multi-account', included: true },
    { label: 'Dedicated support', included: true },
    { label: 'Early access funzionalità', included: true },
  ],
  cta: { label: 'Contattaci', href: '/contact' },
};

interface LimitRow {
  readonly read: (tier: PublicTierLimits) => number | null;
  readonly one: string;
  readonly many: string;
  /** `null` dalla rotta: il piano non ha un limite (`int.MaxValue` nel backend). */
  readonly unlimited: string;
}

const LIMIT_ROWS: readonly LimitRow[] = [
  {
    read: tier => tier.maxAgentQueriesPerDay,
    one: 'domanda al giorno',
    many: 'domande al giorno',
    unlimited: 'Domande al giorno senza limite',
  },
  {
    read: tier => tier.maxLibraryGames,
    one: 'gioco in libreria',
    many: 'giochi in libreria',
    unlimited: 'Giochi in libreria senza limite',
  },
  {
    read: tier => tier.maxPrivateGames,
    one: 'gioco privato',
    many: 'giochi privati',
    unlimited: 'Giochi privati senza limite',
  },
];

function limitLabel(row: LimitRow, value: number | null): string {
  if (value === null) return row.unlimited;
  return `${value} ${value === 1 ? row.one : row.many}`;
}

function planCard(tier: PublicTierLimits, copy: PlanCopy): Card {
  return {
    tier: tier.displayName,
    price: copy.price,
    description: copy.description,
    highlighted: copy.highlighted,
    features: [
      ...LIMIT_ROWS.map(row => ({ label: limitLabel(row, row.read(tier)), included: true })),
      ...copy.features,
    ],
    cta: copy.cta(tier.displayName),
  };
}

/** Le card di Free e Premium, o al loro posto il caricamento o l'errore. */
function PlanCards({ initialTiers, initialTiersFetchedAt }: PricingPageClientProps): JSX.Element {
  const { data, isPending, isError } = usePublicTiers({
    initialData: initialTiers,
    initialDataUpdatedAt: initialTiersFetchedAt,
  });

  if (isPending) {
    return (
      <div
        role="status"
        aria-live="polite"
        className="md:col-span-2 grid grid-cols-1 md:grid-cols-2 gap-6 md:gap-8"
      >
        <span className="sr-only">Carico i piani Free e a pagamento…</span>
        <Skeleton aria-hidden="true" className="min-h-[28rem] rounded-2xl" />
        <Skeleton aria-hidden="true" className="min-h-[28rem] rounded-2xl" />
      </div>
    );
  }

  if (isError) {
    return (
      <Alert variant="destructive" className="md:col-span-2 self-start">
        <AlertDescription>
          Non riesco a leggere i limiti dei piani in questo momento. Ricarica la pagina tra poco.
        </AlertDescription>
      </Alert>
    );
  }

  // Un piano dell'elenco che manca dalla risposta non ha una card: il backend non lo riempie con
  // numeri che nessuno ha scelto (#4387), e la pagina non gli inventa un nome.
  return (
    <>
      {PLANS.map(([name, copy]) => {
        const tier = data.find(candidate => candidate.name === name);
        return tier ? <PricingCard key={name} {...planCard(tier, copy)} /> : null;
      })}
    </>
  );
}

export interface PricingPageClientProps {
  /** I piani letti dal server per la prima resa; assenti se la lettura non è riuscita. */
  readonly initialTiers?: PublicTierLimits[];
  /** Quando il server li ha letti, in millisecondi dall'epoca. */
  readonly initialTiersFetchedAt?: number;
}

export function PricingPageClient({
  initialTiers,
  initialTiersFetchedAt,
}: PricingPageClientProps): JSX.Element {
  const router = useRouter();

  return (
    <div className="min-h-dvh bg-background">
      <HeroGradient
        title={
          <>
            Semplice, trasparente,
            <br />
            <span style={{ color: 'hsl(var(--c-game))' }}>board-game friendly</span>
          </>
        }
        subtitle="Nessun contratto. Cancella quando vuoi. Il piano Free rimane gratuito per sempre."
        className="py-12 md:py-16"
      />
      <div className="max-w-6xl mx-auto py-12 px-4">
        <div className="grid grid-cols-1 md:grid-cols-3 gap-6 md:gap-8 items-stretch">
          <PlanCards initialTiers={initialTiers} initialTiersFetchedAt={initialTiersFetchedAt} />
          <PricingCard {...TEAM} />
        </div>

        <p className="mt-12 text-center text-sm text-muted-foreground max-w-2xl mx-auto">
          Tutti i piani includono aggiornamenti gratuiti. Cambi idea? Puoi passare da un piano
          all&apos;altro in qualsiasi momento.
        </p>

        <div className="mt-12 flex flex-col sm:flex-row justify-between items-center gap-4 pt-8 border-t border-border">
          <Button variant="ghost" onClick={() => router.push('/')}>
            ← Torna alla Home
          </Button>
          <Button variant="outline" onClick={() => router.push('/faq')}>
            Domande frequenti →
          </Button>
        </div>
      </div>
    </div>
  );
}
