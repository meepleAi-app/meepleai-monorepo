/**
 * Admin Contact Messages Page (#5266)
 *
 * The messages sent from `/contact`, newest first. Read only: an admin answers by email, from the
 * `mailto:` on the sender's address. Every admin is also notified of each new message (in-app and
 * by email), with a link to this page. The backend deletes each message after 90 days.
 */

'use client';

import { useState } from 'react';

import { useQuery } from '@tanstack/react-query';
import {
  AlertCircleIcon,
  ChevronLeftIcon,
  ChevronRightIcon,
  InboxIcon,
  RefreshCwIcon,
} from 'lucide-react';

import { Skeleton } from '@/components/ui/feedback/skeleton';
import { Button } from '@/components/ui/primitives/button';
import { useTranslation } from '@/hooks/useTranslation';
import { api } from '@/lib/api';
import { isContactSubjectKey } from '@/lib/api/clients/contactClient';
import type { ContactMessageDto } from '@/lib/api/schemas/contact-messages.schemas';

const PAGE_SIZE = 20;

function formatReceivedAt(iso: string): string {
  return new Date(iso).toLocaleString(undefined, {
    year: 'numeric',
    month: 'short',
    day: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
  });
}

/**
 * `mailto:` to the sender, with the subject's label as the subject of the reply.
 *
 * The address is percent-encoded (keeping `@` readable): an address is text the sender typed, and a
 * `?` or `&` in it would otherwise add fields (`cc`, `body`…) to the admin's reply.
 */
function replyHref(email: string, subjectLabel: string): string {
  const address = encodeURIComponent(email).replace(/%40/g, '@');
  return `mailto:${address}?subject=${encodeURIComponent(`Re: ${subjectLabel}`)}`;
}

function MessageItem({
  item,
  subjectLabel,
}: {
  item: ContactMessageDto;
  subjectLabel: string;
}): React.JSX.Element {
  return (
    <li className="rounded-xl border border-border bg-card p-4" data-testid="contact-message">
      <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1">
        <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1 min-w-0">
          <span className="font-medium text-foreground">{item.name}</span>
          <a
            href={replyHref(item.email, subjectLabel)}
            className="text-sm text-primary underline-offset-2 hover:underline break-all"
          >
            {item.email}
          </a>
        </div>
        <time dateTime={item.receivedAt} className="text-xs text-muted-foreground">
          {formatReceivedAt(item.receivedAt)}
        </time>
      </div>
      <p className="mt-2">
        <span className="inline-flex items-center rounded-full bg-muted px-2 py-0.5 text-xs font-medium text-muted-foreground">
          {subjectLabel}
        </span>
      </p>
      {/* Plain text: React escapes it, and the line breaks the sender wrote are kept. */}
      <p className="mt-3 whitespace-pre-wrap break-words text-sm text-foreground">{item.message}</p>
    </li>
  );
}

export default function ContactMessagesPage(): React.JSX.Element {
  const { t } = useTranslation();
  const [page, setPage] = useState(1);

  const { data, isLoading, error, refetch, isRefetching } = useQuery({
    queryKey: ['admin', 'contact-messages', { page, pageSize: PAGE_SIZE }],
    queryFn: () => api.adminContactMessages.getMessages({ page, pageSize: PAGE_SIZE }),
    staleTime: 5_000,
  });

  const items = data?.items ?? [];
  const totalCount = data?.totalCount ?? 0;
  const totalPages = Math.ceil(totalCount / PAGE_SIZE);

  /** The label of a subject key; a key this build does not know is shown as it is. */
  function subjectLabel(subject: string): string {
    return isContactSubjectKey(subject) ? t(`pages.contact.subjects.${subject}`) : subject;
  }

  return (
    <div className="space-y-6">
      {/* Header */}
      <div className="flex items-center justify-between flex-wrap gap-4">
        <div>
          <h1 className="font-quicksand text-2xl font-bold tracking-tight text-foreground">
            Messaggi dal modulo contatti
          </h1>
          <p className="text-sm text-muted-foreground mt-1">
            I messaggi inviati dalla pagina Contatti, dal più recente. Si risponde per email dal
            link sull&apos;indirizzo; ogni messaggio si cancella da solo dopo 90 giorni.
          </p>
        </div>
        <Button
          variant="outline"
          size="sm"
          onClick={() => refetch()}
          disabled={isRefetching}
          className="gap-2"
        >
          <RefreshCwIcon className={`h-3.5 w-3.5 ${isRefetching ? 'animate-spin' : ''}`} />
          Aggiorna
        </Button>
      </div>

      {/* Error State */}
      {error ? (
        <div
          role="alert"
          className="rounded-lg border border-destructive/40 bg-destructive/10 p-4 flex items-center gap-3"
        >
          <AlertCircleIcon className="h-5 w-5 text-destructive-text shrink-0" />
          <p className="flex-1 text-sm font-medium text-destructive-text">
            Caricamento dei messaggi fallito.
          </p>
          <Button variant="outline" size="sm" onClick={() => refetch()}>
            Riprova
          </Button>
        </div>
      ) : isLoading ? (
        <ul className="space-y-3" aria-busy="true" aria-label="Caricamento dei messaggi">
          {Array.from({ length: 3 }).map((_, i) => (
            <li key={i} className="rounded-xl border border-border bg-card p-4 space-y-3">
              <Skeleton className="h-4 w-64" />
              <Skeleton className="h-4 w-24" />
              <Skeleton className="h-12 w-full" />
            </li>
          ))}
        </ul>
      ) : items.length === 0 ? (
        <div className="rounded-xl border border-border bg-card p-8 text-center text-muted-foreground">
          <InboxIcon className="mx-auto mb-2 h-8 w-8 opacity-50" />
          <p>Nessun messaggio dal modulo contatti.</p>
        </div>
      ) : (
        <ul className="space-y-3">
          {items.map(item => (
            <MessageItem key={item.id} item={item} subjectLabel={subjectLabel(item.subject)} />
          ))}
        </ul>
      )}

      {/* Pagination */}
      {!error && totalPages > 1 && (
        <div className="flex items-center justify-between">
          <p className="text-sm text-muted-foreground">
            Mostrati {(page - 1) * PAGE_SIZE + 1}&ndash;
            {Math.min(page * PAGE_SIZE, totalCount)} di {totalCount}
          </p>
          <div className="flex items-center gap-1">
            <Button
              variant="outline"
              size="icon"
              className="h-8 w-8"
              disabled={page <= 1}
              onClick={() => setPage(p => p - 1)}
              aria-label="Pagina precedente"
            >
              <ChevronLeftIcon className="h-4 w-4" />
            </Button>
            <span className="px-3 text-sm">
              Pagina {page} di {totalPages}
            </span>
            <Button
              variant="outline"
              size="icon"
              className="h-8 w-8"
              disabled={page >= totalPages}
              onClick={() => setPage(p => p + 1)}
              aria-label="Pagina successiva"
            >
              <ChevronRightIcon className="h-4 w-4" />
            </Button>
          </div>
        </div>
      )}
    </div>
  );
}
