import { Content } from './_content';
import { TRANSLATE_TITLE } from '../../../_lib/page-titles';

import type { Metadata } from 'next';

export const metadata: Metadata = {
  title: TRANSLATE_TITLE,
};

export default async function TranslatePage({
  params,
}: {
  params: Promise<{ gameId: string; campaignId: string }>;
}) {
  const { gameId, campaignId } = await params;
  return <Content gameId={gameId} campaignId={campaignId} />;
}
