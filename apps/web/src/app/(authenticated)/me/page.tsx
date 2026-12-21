/**
 * `/me` — «Tu» (#5464, tappa 4).
 *
 * La terza sezione della navigazione, dopo Giochi e Serate. Sul telefono è la scheda in basso che prende il posto
 * del menu ☰: conversazioni, partite, giocatori, notifiche, impostazioni, le voci rare sotto «Altro», il tema e
 * «Esci». Sta sotto `(authenticated)`, che dà la cornice dell'app, e `/me` è fra le rotte protette
 * (`protected-routes.ts`).
 */

import { RequireRole } from '@/components/auth/RequireRole';
import { MePage } from '@/components/features/me/MePage';

import type { Metadata } from 'next';

export const metadata: Metadata = {
  title: 'Tu',
};

export default function MeRoute() {
  return (
    <RequireRole allowedRoles={['User', 'Editor', 'Admin']}>
      <MePage />
    </RequireRole>
  );
}
