'use client';

/**
 * EmailChangeLinkContent (#5449)
 *
 * What a user sees after following one of the two links of an email change: the confirmation, sent to the new
 * address, or the cancellation, sent to the address the account was on. The cancellation stops a change still
 * waiting, and within 7 days of the confirmation it brings the account back (`reverted` in the answer). The link is
 * followed once, on mount, and the answer is read by its code (`error` in the body), not by its English message.
 */

import { useEffect, useRef, useState } from 'react';

import { AlertCircle, CheckCircle2 } from 'lucide-react';
import Link from 'next/link';

import { AuthCard } from '@/components/ui/auth-card';
import { useTranslation } from '@/hooks/useTranslation';
import { api } from '@/lib/api';
import { ApiError } from '@/lib/api/core/errors';

export type EmailChangeLinkKind = 'confirm' | 'cancel';

export interface EmailChangeLinkContentProps {
  readonly kind: EmailChangeLinkKind;
  /** `?token=` of the link; absent or empty, nothing is sent. */
  readonly token?: string | null;
}

type State =
  | { readonly phase: 'working' }
  | { readonly phase: 'done'; readonly messageKey: string }
  | { readonly phase: 'failed'; readonly messageKey: string };

// The codes the two endpoints answer with; anything else is the generic failure. `concurrent_edit` comes from the
// API's handler of a write that lost the race with another one on the same request (ADR-060).
const ERROR_KEYS: Record<string, string> = {
  email_change_link_invalid: 'auth.emailChange.error.invalid',
  email_taken: 'auth.emailChange.error.taken',
  email_change_account_moved: 'auth.emailChange.error.accountMoved',
  email_change_revert_expired: 'auth.emailChange.error.revertExpired',
  email_change_old_address_taken: 'auth.emailChange.error.oldAddressTaken',
  concurrent_edit: 'auth.emailChange.error.concurrent',
};

function messageKeyOf(error: unknown): string {
  if (error instanceof ApiError && error.code && ERROR_KEYS[error.code]) {
    return ERROR_KEYS[error.code];
  }
  return 'auth.emailChange.error.unknown';
}

export function EmailChangeLinkContent({
  kind,
  token = null,
}: EmailChangeLinkContentProps): React.JSX.Element {
  const { t } = useTranslation();
  const [state, setState] = useState<State>(
    token ? { phase: 'working' } : { phase: 'failed', messageKey: 'auth.emailChange.error.invalid' }
  );
  // Once per mount, also under StrictMode's double effect: a second confirmation is harmless, a second cancel is
  // not needed, and neither should race the first.
  const sent = useRef(false);
  // The answer is applied only to a page still on screen (#4132: no state update after the unmount). Its own effect,
  // so that StrictMode's simulated unmount does not drop the answer of the one request sent.
  const mounted = useRef(false);

  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
    };
  }, []);

  useEffect(() => {
    if (!token || sent.current) return;
    sent.current = true;

    const follow =
      kind === 'confirm'
        ? api.emailVerification.confirmEmailChange(token)
        : api.emailVerification.cancelEmailChange(token);

    follow
      .then(answer => {
        if (!mounted.current) return;
        const outcome = kind === 'cancel' && answer.reverted === true ? 'reverted' : 'success';
        setState({ phase: 'done', messageKey: `auth.emailChange.${kind}.${outcome}` });
      })
      .catch((error: unknown) => {
        if (mounted.current) setState({ phase: 'failed', messageKey: messageKeyOf(error) });
      });
  }, [kind, token]);

  const title = t(`auth.emailChange.${kind}.pageTitle`);

  return (
    <AuthCard title={title}>
      <div className="py-4 space-y-4" data-testid={`email-change-${kind}-page`}>
        {state.phase === 'working' && (
          <p
            className="animate-pulse text-center text-sm text-muted-foreground"
            role="status"
            aria-live="polite"
          >
            {t(`auth.emailChange.${kind}.working`)}
          </p>
        )}

        {state.phase === 'done' && (
          <div className="flex items-start gap-2 text-sm text-foreground" role="status">
            <CheckCircle2 className="h-5 w-5 shrink-0 text-[hsl(var(--c-success))]" aria-hidden />
            <p className="m-0">{t(state.messageKey)}</p>
          </div>
        )}

        {state.phase === 'failed' && (
          <div className="flex items-start gap-2 text-sm text-destructive-text" role="alert">
            <AlertCircle className="h-5 w-5 shrink-0" aria-hidden />
            <p className="m-0">{t(state.messageKey)}</p>
          </div>
        )}

        {state.phase !== 'working' && (
          <div className="flex justify-end">
            <Link
              href="/settings/profile"
              className="text-sm font-semibold text-primary underline-offset-4 hover:underline"
            >
              {t('auth.emailChange.continue')}
            </Link>
          </div>
        )}
      </div>
    </AuthCard>
  );
}
