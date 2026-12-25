/**
 * Public Shared Game Night Summary Page (#2702).
 *
 * Public route for viewing a shared game-night summary via its share-link token.
 * No authentication required — access is controlled by the token in the URL.
 *
 * Route: /game-nights/shared/{token}
 */
'use client';

import { useParams } from 'next/navigation';

import { SharedGameNightSummaryView } from '@/components/features/game-nights/summary/SharedGameNightSummaryView';
import { useDocumentTitle } from '@/hooks/useDocumentTitle';

export default function SharedGameNightSummaryPage() {
  useDocumentTitle('Serata condivisa · MeepleAI');
  const params = useParams();
  const token = typeof params?.token === 'string' ? params.token : '';

  return <SharedGameNightSummaryView token={token} />;
}
