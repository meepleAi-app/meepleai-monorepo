/**
 * Loading state of the chat of a game (`/library/[gameId]/agent`, #5315).
 * Issue #3237 (FRONT-001)
 */

export default function AgentLoading() {
  return (
    <div className="flex min-h-[50vh] items-center justify-center">
      <div aria-busy="true" className="flex flex-col items-center gap-4">
        <div className="h-12 w-12 animate-spin rounded-full border-4 border-primary border-t-transparent motion-reduce:animate-none" />
        <p role="status" className="text-muted-foreground">
          Caricamento della chat…
        </p>
      </div>
    </div>
  );
}
