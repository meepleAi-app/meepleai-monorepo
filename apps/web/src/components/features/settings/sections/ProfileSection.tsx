'use client';

import { useEffect, useState } from 'react';

import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { Loader2, Check, AlertCircle, Mail } from 'lucide-react';

import { Button } from '@/components/ui/primitives/button';
import { Input } from '@/components/ui/primitives/input';
import { useTranslation } from '@/hooks/useTranslation';
import { api } from '@/lib/api';
import { ApiError } from '@/lib/api/core/errors';

// #5449: the refusals of an email change the user can act on, by the code the server puts in `error`.
const EMAIL_CHANGE_ERRORS: Record<string, string> = {
  current_password_required: 'settings.profile.emailChange.errorPasswordRequired',
  current_password_incorrect: 'settings.profile.emailChange.errorPasswordIncorrect',
  email_change_rate_limited: 'settings.profile.emailChange.errorRateLimited',
};

const sameAddress = (a: string, b: string): boolean =>
  a.trim().toLowerCase() === b.trim().toLowerCase();

export function ProfileSection(): React.JSX.Element {
  const queryClient = useQueryClient();
  const { t } = useTranslation();
  const profileQuery = useQuery({
    queryKey: ['profile'],
    queryFn: () => api.auth.getProfile(),
  });

  const [displayName, setDisplayName] = useState('');
  const [email, setEmail] = useState('');
  const [currentPassword, setCurrentPassword] = useState('');
  const [feedback, setFeedback] = useState<{ kind: 'ok' | 'error'; msg: string } | null>(null);

  // Hydrate local form state when profile loads / refetches.
  useEffect(() => {
    if (profileQuery.data) {
      setDisplayName(profileQuery.data.displayName ?? '');
      setEmail(profileQuery.data.email ?? '');
    }
  }, [profileQuery.data]);

  const currentEmail = profileQuery.data?.email ?? '';
  const pendingEmail = profileQuery.data?.pendingEmail ?? null;
  // #5449: a new address needs the current password, unless the account has none (made with OAuth alone). Without
  // the field in the profile the form asks for it: the server decides, and a missing password is a refusal it explains.
  const emailChanged = email.trim() !== '' && !sameAddress(email, currentEmail);
  const needsPassword = emailChanged && profileQuery.data?.hasPassword !== false;

  const update = useMutation({
    mutationFn: () =>
      api.auth.updateProfile({
        displayName,
        email,
        ...(needsPassword ? { currentPassword } : {}),
      }),
    onSuccess: result => {
      if (result.ok) {
        // The same words for a free address and for one that is taken: the server answers both the same way.
        setFeedback({
          kind: 'ok',
          msg: result.emailChangePending
            ? t('settings.profile.emailChange.sent')
            : result.message || 'Profile updated',
        });
        setCurrentPassword('');
        void queryClient.invalidateQueries({ queryKey: ['profile'] });
      } else {
        setFeedback({ kind: 'error', msg: result.message || 'Update failed' });
      }
    },
    onError: (err: Error) => {
      const known = err instanceof ApiError && err.code ? EMAIL_CHANGE_ERRORS[err.code] : undefined;
      setFeedback({ kind: 'error', msg: known ? t(known) : (err.message ?? 'Update failed') });
    },
  });

  if (profileQuery.isLoading) {
    return (
      <div className="bg-card border border-border rounded-lg p-5 flex items-center justify-center">
        <Loader2 className="h-5 w-5 animate-spin text-muted-foreground" aria-label="Loading" />
      </div>
    );
  }

  if (profileQuery.isError) {
    return (
      <div
        role="alert"
        className="bg-destructive/5 border border-destructive/30 rounded-lg p-5 text-destructive-text"
      >
        Errore caricamento profilo.
      </div>
    );
  }

  return (
    <div className="space-y-6">
      <section className="bg-card border border-border rounded-lg p-5 space-y-4">
        <h3 className="font-bold text-foreground">Profile</h3>

        <div className="space-y-2">
          <label
            htmlFor="profile-display-name"
            className="text-xs font-mono font-bold uppercase text-muted-foreground tracking-wide"
          >
            Display name
          </label>
          <Input
            id="profile-display-name"
            value={displayName}
            onChange={e => setDisplayName(e.target.value)}
            maxLength={64}
          />
        </div>

        <div className="space-y-2">
          <label
            htmlFor="profile-email"
            className="text-xs font-mono font-bold uppercase text-muted-foreground tracking-wide"
          >
            Email
          </label>
          <Input
            id="profile-email"
            type="email"
            value={email}
            onChange={e => setEmail(e.target.value)}
          />
          {pendingEmail && (
            <p
              data-testid="profile-pending-email"
              className="flex items-start gap-2 text-sm text-muted-foreground"
            >
              <Mail className="h-4 w-4 shrink-0 mt-0.5" aria-hidden />
              <span>
                {t('settings.profile.emailChange.pending', {
                  email: pendingEmail,
                  current: currentEmail,
                })}
              </span>
            </p>
          )}
        </div>

        {needsPassword && (
          <div className="space-y-2">
            <label
              htmlFor="profile-current-password"
              className="text-xs font-mono font-bold uppercase text-muted-foreground tracking-wide"
            >
              {t('settings.profile.currentPassword')}
            </label>
            <Input
              id="profile-current-password"
              type="password"
              value={currentPassword}
              onChange={e => setCurrentPassword(e.target.value)}
              autoComplete="current-password"
              aria-describedby="profile-current-password-hint"
            />
            <p id="profile-current-password-hint" className="text-xs text-muted-foreground">
              {t('settings.profile.emailChange.passwordHint')}
            </p>
          </div>
        )}

        {feedback && (
          <div
            role="alert"
            className={
              feedback.kind === 'ok'
                ? 'flex items-center gap-2 p-2 rounded-md bg-[hsl(var(--c-success)/0.1)] text-[hsl(var(--c-success-ink))] text-sm'
                : 'flex items-center gap-2 p-2 rounded-md bg-destructive/10 text-destructive-text text-sm'
            }
          >
            {feedback.kind === 'ok' ? (
              <Check className="h-4 w-4 shrink-0" aria-hidden />
            ) : (
              <AlertCircle className="h-4 w-4 shrink-0" aria-hidden />
            )}
            <span>{feedback.msg}</span>
          </div>
        )}

        <div className="flex justify-end pt-2">
          <Button
            data-testid="save-profile-button"
            onClick={() => {
              setFeedback(null);
              update.mutate();
            }}
            disabled={update.isPending}
          >
            {update.isPending && <Loader2 className="h-4 w-4 animate-spin mr-2" />}
            Save changes
          </Button>
        </div>
      </section>
    </div>
  );
}
