/**
 * #5515: shown where the name of someone who deleted the account would go: the author of a live-session diary
 * entry (`compose-session-live-state.ts`) and the organizer of a game night (`GameNightDetailView`). The backend
 * sends `null` for that person, never a name.
 */
export const DELETED_AUTHOR_LABEL = 'Account eliminato';
