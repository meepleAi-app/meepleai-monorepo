/**
 * Toolkit Stats Page — server wrapper
 * Uses force-dynamic to avoid DOMMatrix SSR errors during build.
 */
export const dynamic = 'force-dynamic';

import SessionStatsPage from './client';

import type { Metadata } from 'next';

export const metadata: Metadata = {
  title: 'Statistiche delle sessioni · MeepleAI',
};

export default function Page() {
  return <SessionStatsPage />;
}
