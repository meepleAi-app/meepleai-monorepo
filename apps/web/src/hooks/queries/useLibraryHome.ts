/**
 * useLibraryHome — la libreria come home (#5464, tappa 4 di #5297): `GET /api/v1/library/home`, i giochi dell'utente
 * del catalogo e privati, in un solo elenco.
 *
 * La chiave sta sotto `libraryKeys.all`: chi aggiunge, toglie o cambia un gioco della libreria e invalida
 * `libraryKeys.all` rinnova anche la home. Chi cambia ciò che la home mostra senza passare di lì (il giorno
 * dell'ultima partita, la partita in corso) invalida questa chiave.
 */

import { useQuery, type UseQueryResult } from '@tanstack/react-query';

import { api } from '@/lib/api';
import type { LibraryHomeResponse } from '@/lib/api/schemas/library-home.schemas';

import { libraryKeys } from './useLibrary';

export const libraryHomeKey = [...libraryKeys.all, 'home'] as const;

export function useLibraryHome(): UseQueryResult<LibraryHomeResponse, Error> {
  return useQuery<LibraryHomeResponse, Error>({
    queryKey: libraryHomeKey,
    queryFn: () => api.library.getLibraryHome(),
    // Come la lista della libreria: cambia spesso, ma non a ogni schermata.
    staleTime: 2 * 60 * 1000,
  });
}
