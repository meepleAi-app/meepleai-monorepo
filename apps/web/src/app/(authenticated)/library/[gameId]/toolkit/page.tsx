/**
 * Legacy toolkit launcher address — #5315 (tappa 2 di #5297, decision 13 of the plan).
 *
 * This route was the toolkit launcher: a template preview and a player form that created, seated and started a live game
 * in three requests, the seventh way to start one. A game now starts from the «Chi gioca?» sheet of the game page, and the
 * toolkit of a game in progress (`/library/[gameId]/toolkit/[sessionId]`, which stays) opens from its «Strumenti».
 * The bare address goes to the game page, like `/toolbox`, for old bookmarks. Server-side 307. (The «Toolkit» tab of
 * the libro-game view linked here too: it is gone, as a link that came back to the same view.)
 */

import { redirect } from 'next/navigation';

export default async function ToolkitLegacyRedirect({
  params,
}: {
  params: Promise<{ gameId: string }>;
}) {
  const { gameId } = await params;
  redirect(`/library/${gameId}`);
}
