/**
 * Cancel Email Change Page (#5449)
 *
 * The user lands here from the notice sent to the address the account is on, when someone asked to move it to
 * another address. Following the link stops every change still waiting from that address.
 */

import { Metadata } from 'next';

import { EmailChangeLinkContent } from '@/components/auth/EmailChangeLinkContent';

export const metadata: Metadata = {
  title: 'Annulla il cambio email | MeepleAI',
  description: 'Annulla il cambio di indirizzo email del tuo account MeepleAI.',
  robots: { index: false, follow: false },
};

/** Same props pattern as `verify-email/page.tsx` (#2773): the token arrives as a prop, no `useSearchParams`. */
export default async function CancelEmailChangePage({
  searchParams,
}: {
  searchParams: Promise<{ [key: string]: string | string[] | undefined }>;
}) {
  const params = await searchParams;
  const token = typeof params.token === 'string' ? params.token : undefined;

  return <EmailChangeLinkContent kind="cancel" token={token} />;
}
