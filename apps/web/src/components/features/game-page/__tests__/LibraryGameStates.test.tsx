/**
 * #5406: gli stati delle pagine del gioco restano larghi quanto la colonna anche dentro un `main` a colonna flex, come
 * sulle rotte della chat. Con `mx-auto` e senza `w-full` si stringevano al contenuto. La larghezza la misura nel browser
 * `e2e/flows/game-chat-fits-viewport.spec.ts`; qui si fissa la classe, per i tre stati.
 */

import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';

import { LibraryGameError, LibraryGameNotFound, LibraryGamePageError } from '../LibraryGameStates';

describe('LibraryGameStates: as wide as the column, also in a flex column (#5406)', () => {
  it.each([
    ['not found', () => <LibraryGameNotFound />, 'not-found-state'],
    ['read failed', () => <LibraryGameError onRetry={vi.fn()} />, 'error-state'],
    ['page broke', () => <LibraryGamePageError onRetry={vi.fn()} />, 'error-state'],
  ])('%s takes the full width, up to max-w-6xl', (_name, renderState, testId) => {
    render(renderState());
    expect(screen.getByTestId(testId)).toHaveClass('w-full', 'max-w-6xl', 'mx-auto');
  });
});
