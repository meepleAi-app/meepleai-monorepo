/**
 * Le risposte dell'API che i test della lettura di `/shared-games` sul server usano (#5253).
 * Il catalogo ha un gioco vero: un catalogo vuoto avrebbe la stessa forma del difetto.
 */

import { http, HttpResponse } from 'msw';

import { server } from '@/__tests__/mocks/server';

const API_BASE = process.env.NEXT_PUBLIC_API_BASE || 'http://localhost:8080';
export const GAMES_URL = `${API_BASE}/api/v1/shared-games`;
export const CONTRIBUTORS_URL = `${API_BASE}/api/v1/shared-games/top-contributors`;
export const CATEGORIES_URL = `${API_BASE}/api/v1/shared-games/categories`;

export const CATALOG = {
  items: [
    {
      id: '33333333-3333-4333-8333-333333333333',
      bggId: null,
      title: 'Catan',
      yearPublished: 1995,
      description: 'Commercio e costruzioni sull’isola.',
      minPlayers: 3,
      maxPlayers: 4,
      playingTimeMinutes: 90,
      minAge: 10,
      complexityRating: 2.3,
      averageRating: 7.1,
      imageUrl: '',
      thumbnailUrl: '',
      status: 'Published',
      createdAt: '2026-01-01T00:00:00Z',
      modifiedAt: null,
    },
  ],
  total: 1,
  page: 1,
  pageSize: 100,
};

export const CONTRIBUTOR = {
  userId: '11111111-1111-4111-8111-111111111111',
  displayName: 'Ada',
  avatarUrl: null,
  totalSessions: 3,
  totalWins: 1,
  score: 7,
};

export const CATEGORY = {
  id: '22222222-2222-4222-8222-222222222222',
  name: 'Strategia',
  slug: 'strategia',
};

export const fail500 = () => HttpResponse.json({ error: 'boom' }, { status: 500 });

/** Le tre letture riuscite; ogni test rompe quella che gli serve. */
export function serveAll(): void {
  server.use(
    http.get(CONTRIBUTORS_URL, () => HttpResponse.json([CONTRIBUTOR])),
    http.get(CATEGORIES_URL, () => HttpResponse.json([CATEGORY])),
    http.get(GAMES_URL, () => HttpResponse.json(CATALOG))
  );
}
