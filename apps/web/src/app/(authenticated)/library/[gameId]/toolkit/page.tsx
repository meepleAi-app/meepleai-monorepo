/**
 * Legacy toolkit launcher address — #5315 (tappa 2 di #5297, decision 13 of the plan).
 *
 * This route was the toolkit launcher: a template preview and a player form that created, seated and started a live game
 * in three requests, the seventh way to start one. A game now starts from the «Chi gioca?» sheet of the game page, and the
 * toolkit of a game in progress (`/library/[gameId]/toolkit/[sessionId]`, which stays) opens from its «Strumenti».
 * The bare address goes to the game page, like `/toolbox`: the «Toolkit» tab of the libro-game view and old bookmarks
 * still point here. Server-side 307.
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
