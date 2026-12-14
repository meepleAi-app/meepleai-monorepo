import { Content } from './_content';
import { CAMPAIGN_TITLE } from '../../_lib/page-titles';

import type { Metadata } from 'next';

export const metadata: Metadata = {
  title: CAMPAIGN_TITLE,
};

export default async function PlayCampaignPage({
  params,
}: {
  params: Promise<{ gameId: string; campaignId: string }>;
}) {
  const { gameId, campaignId } = await params;
  return <Content campaignId={campaignId} gameId={gameId} />;
}
