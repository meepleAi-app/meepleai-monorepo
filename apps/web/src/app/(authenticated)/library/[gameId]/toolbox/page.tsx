/**
 * Legacy toolbox address — #5315 (tappa 2 di #5297).
 *
 * This route used to open the "Toolkit" tab of the tabbed game page (`?tab=toolbox`), which is gone. It now goes to
 * the game page, where «Strumenti» opens the tools of the game in progress. Server-side 307, so bookmarks keep working.
 *
 * Note: `/library/[gameId]/toolkit/[sessionId]` is a different route (the toolkit of a live game) and stays.
 */

import { redirect } from 'next/navigation';

export default async function ToolboxLegacyRedirect({
  params,
}: {
  params: Promise<{ gameId: string }>;
}) {
  const { gameId } = await params;
  redirect(`/library/${gameId}`);
}
