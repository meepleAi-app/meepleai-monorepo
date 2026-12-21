/**
 * Confirm Email Change Page (#5449)
 *
 * The user lands here from the link sent to the NEW address of an email change. The account moves to that address
 * only now, and the address is verified by the same click.
 */

import { Metadata } from 'next';

import { EmailChangeLinkContent } from '@/components/auth/EmailChangeLinkContent';

export const metadata: Metadata = {
  title: 'Conferma la nuova email | MeepleAI',
  description: 'Conferma il nuovo indirizzo email del tuo account MeepleAI.',
  robots: { index: false, follow: false },
};

/** Same props pattern as `verify-email/page.tsx` (#2773): the token arrives as a prop, no `useSearchParams`. */
export default async function ConfirmEmailChangePage({
  searchParams,
}: {
  searchParams: Promise<{ [key: string]: string | string[] | undefined }>;
}) {
  const params = await searchParams;
  const token = typeof params.token === 'string' ? params.token : undefined;

  return <EmailChangeLinkContent kind="confirm" token={token} />;
}
