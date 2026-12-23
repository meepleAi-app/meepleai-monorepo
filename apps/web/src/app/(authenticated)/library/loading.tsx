/**
 * The loading state of `/library` and of the pages below it that have none of their own (`/library/private`,
 * `/library/private/add`, `/library/wishlist`). #5487: it had the shape of the hub that #5464 took away (a row of
 * tabs, a search with a button, a grid of eight). Now it has the grid of the library home while it is read
 * (`LibraryHomeGridSkeleton`), and a bar where the title goes: the pages below have titles of their own, so it does
 * not say «I miei giochi», and it announces «Caricamento», not «Carico la tua libreria». Below `/library` the grid
 * still differs from the page that comes (the wishlist has its own, the wizard has none): a page that wants its own
 * shape needs a `loading.tsx` of its own.
 */

import { LibraryHomeGridSkeleton } from '@/components/features/library-home';
import { HubPageContainer } from '@/components/layout/PageContainer';
import { Skeleton } from '@/components/ui/feedback/skeleton';

export default function LibraryLoading() {
  return (
    <HubPageContainer className="gap-4 pb-20 sm:pb-8">
      <Skeleton className="h-8 w-48 sm:h-9" />
      <LibraryHomeGridSkeleton label="Caricamento" />
    </HubPageContainer>
  );
}
