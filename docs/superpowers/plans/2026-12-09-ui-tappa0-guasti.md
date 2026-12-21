# UI tappa 0 — guasti dei percorsi «chiedi» e «gioca» · Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** correggere i quattro guasti della tappa 0 (#5300, epic #5297) senza ridisegnare schermate.

**Architecture:** quattro correzioni indipendenti nel frontend (`apps/web`). Una destinazione di link sbagliata, pulsanti senza effetto, un parametro di query ignorato, e codice morto che contiene link a rotte che non esistono e che si cancella. Nessuna modifica al backend.

**Tech Stack:** Next.js 16 (App Router), React 19, TanStack Query, Vitest + Testing Library.

**Spec:** `docs/for-developers/specs/2026-12-09-ui-si-parte-dal-gioco-design.md` (§ «Le tappe», riga «0 · Guasti») e issue #5300 (criteri di accettazione).

## Global Constraints

- Niente alberi `v2/`; token semantici; `MeepleCard` per le entità; `SafeImg` per le immagini con `src` variabile.
- Testi dell'interfaccia in italiano.
- Commit `tipo(scope): descrizione`, oggetto ≤ 72 caratteri; mai `--no-verify`.
- Ogni test nuovo si verifica per perturbazione dopo un commit verificato: un mutante che non compila non conta come ucciso.

## Review Focus

- `?gameId=X` di un gioco che il server non risolve (non in libreria, id sbagliato): il wizard deve partire dalla scelta del gioco, non restare in caricamento né bloccarsi. → Task 3, test «gameId non risolto».
- `?gameId=X&gameName=Y`: nessuna richiesta per risolvere il titolo. → Task 3, test sul parametro `enabled` del hook.
- Mobile con `?gameId` senza nome (il link di `GameDetailView`): oggi salta la scelta del gioco e poi non crea niente. → Task 3, test sulla pagina mobile.
- «Resta qui» su una risposta non deve nascondere i pulsanti di un'altra risposta fuori contesto. → Task 2, test con due risposte.
- La cancellazione del codice morto non deve togliere niente di montato: typecheck e `git grep` dei nomi esportati. → Task 4.

---

### Task 1: le chat della libreria aprono `/chat/{id}`

**Files:**
- Modify: `apps/web/src/lib/library/hybrid-hub.mappers.ts` (`chatToHubItem`, `href`)
- Modify: `apps/web/src/lib/library/hybrid-hub.types.ts` (commento in testa: `/chats/{id}` → `/chat/{id}`)
- Test: `apps/web/src/lib/library/__tests__/hybrid-hub.mappers.test.ts`, `apps/web/src/lib/library/__tests__/hybrid-hub.derive.test.ts` (fixture `href: '/chats/c1'` → `'/chat/c1'`)

**Interfaces:** nessuna nuova. `ChatHubItem.href` resta `string | null`.

- [ ] **Step 1:** nel test di `chatToHubItem` l'asserzione diventa `expect(result.href).toBe(`/chat/${baseChat.id}`)`, e un test nuovo fissa che la rotta esista: `existsSync(join(process.cwd(), 'src/app/(chat)/chat/[threadId]/page.tsx'))` è `true`.
- [ ] **Step 2:** `pnpm vitest run src/lib/library/__tests__/hybrid-hub.mappers.test.ts` → FAIL su `href`.
- [ ] **Step 3:** `href: `/chat/${chat.id}`` nel mapper; commento dei tipi e fixture del test di derive allineati.
- [ ] **Step 4:** stesso comando → PASS.
- [ ] **Step 5:** commit `fix(library): le chat della libreria aprono /chat/{id} (#5300)`.

### Task 2: i pulsanti della risposta fuori contesto fanno qualcosa

**Files:**
- Modify: `apps/web/src/components/features/game-chat/OutOfContextActions.tsx`
- Modify: `apps/web/src/components/features/game-chat/GameChatTab.tsx` (`renderAgentExtras`)
- Test: `apps/web/src/components/features/game-chat/__tests__/OutOfContextActions.test.tsx`, `apps/web/src/components/features/game-chat/__tests__/GameChatTab.test.tsx`

**Interfaces:**
- `OutOfContextActionKind = 'switch-game' | 'stay'` (si toglie `'find-agent'` con la sua icona).
- `OutOfContextAction = { kind; label } & ({ href: string } | { onClick: () => void })`: con `href` il componente rende un `next/link` (ruolo `link`), con `onClick` un `button`.

- [ ] **Step 1: test di `OutOfContextActions`**: un'azione con `href: '/library'` è un `link` con quell'`href`; un'azione con `onClick` è un `button` che lo chiama. I test che usano `'find-agent'` si riscrivono sui due tipi rimasti.
- [ ] **Step 2: test di `GameChatTab`** (percorso fuori contesto di oggi):
  - `getByRole('link', { name: /cambia gioco/i })` ha `href="/library"`;
  - `queryByRole('button', { name: /cerca un agente/i })` è `null`;
  - clic su «Resta qui» → `queryByRole('link', { name: /cambia gioco/i })` e `queryByRole('button', { name: /resta qui/i })` diventano `null`, mentre il testo della risposta resta;
  - con due risposte fuori contesto, «Resta qui» sulla seconda lascia i pulsanti della prima (due domande di fila, `qaStream` restituisce due volte `oocEvents`; dopo il clic resta un solo link «Cambia gioco»).
- [ ] **Step 3:** run dei due file → FAIL.
- [ ] **Step 4:** `GameChatTab` tiene `const [dismissedOoc, setDismissedOoc] = useState<ReadonlySet<string>>(new Set())`, chiave `msg.id`. Le azioni: `{ kind: 'switch-game', label: 'Cambia gioco', href: '/library' }` e `{ kind: 'stay', label: 'Resta qui', onClick: () => setDismissedOoc(prev => new Set(prev).add(msg.id)) }`. Se `msg.id` è in `dismissedOoc`, `OutOfContextActions` non si rende.
- [ ] **Step 5:** run → PASS; `GameChatTab.stories.tsx` compila (nessun `find-agent`).
- [ ] **Step 6:** commit `fix(game-chat): «Cambia gioco» e «Resta qui» funzionano (#5300)`.

### Task 3: `/sessions/new` usa `?gameId`, su desktop e su mobile

**Files:**
- Modify: `apps/web/src/app/(authenticated)/sessions/new/page.tsx`
- Modify: `apps/web/src/components/session/SessionCreationWizard.tsx`
- Test (nuovo): `apps/web/src/app/(authenticated)/sessions/new/__tests__/page.test.tsx`
- Test: `apps/web/src/components/session/__tests__/SessionCreationWizard.test.tsx`

**Interfaces:**
- `SessionCreationWizard(props: SessionCreationWizardProps = {})` con `interface SessionCreationWizardProps { readonly prefilledGameId?: string; readonly prefilledGameName?: string }`. Con entrambi valorizzati: `selectedGame = { id, title }`, `gameName = title`, passo iniziale 1 («Configura Punteggi»). Altrimenti tutto come oggi.
- La pagina legge `gameId` e `gameName` da `useSearchParams` **una volta**, in un solo componente dentro `Suspense`, e passa `prefilledGameId`/`prefilledGameName` a `SessionCreationWizard` (desktop) e a `SessionWizardMobile` (mobile).
- Titolo mancante: `useLibraryGameDetail(gameId ?? '', !!gameId && !gameName)` (stesso hook e stessa chiave di cache della pagina del gioco). Mentre carica: `<p role="status">Caricamento del gioco…</p>`. Risolto con `data?.gameTitle` → prefill `{ gameId, gameName: data.gameTitle }`. Errore o `data` nullo → nessun prefill (né id né nome).
- Senza `gameId` ma con `gameName`: si passa solo il nome, come oggi.

- [ ] **Step 1: test della pagina** (`page.test.tsx`), con `next/navigation` (`useSearchParams` da un `URLSearchParams` del test), `@/hooks/useMediaQuery`, `@/hooks/queries/useLibrary` (`useLibraryGameDetail: vi.fn()` che restituisce `{ data, isLoading, isError }`) e i due wizard sostituiti da finti che scrivono le prop in `data-game-id` / `data-game-name`; `GameNightWizard` finto vuoto.
  - desktop, `?gameId=g1&gameName=Catan` → wizard desktop con `g1`/`Catan`; `useLibraryGameDetail` chiamato con `enabled === false`;
  - desktop, `?gameId=g1`, hook `{ data: { gameTitle: 'Catan' } }` → `g1`/`Catan`; hook chiamato con `('g1', true)`;
  - desktop, `?gameId=g1`, hook in caricamento → `status` «Caricamento del gioco…» e nessun wizard;
  - desktop, `?gameId=g1`, hook `{ data: null, isError: true }` → wizard senza prefill (attributi vuoti);
  - mobile, `?gameId=g1`, hook `{ data: { gameTitle: 'Catan' } }` → wizard mobile con `g1`/`Catan`;
  - nessun parametro → hook chiamato con `('', false)`, wizard senza prefill.
- [ ] **Step 2: test del wizard desktop**: `render(<SessionCreationWizard prefilledGameId="game-abc" prefilledGameName="Catan" />)` mostra «Configura Punteggi»; «Avanti» fino al riepilogo e «Crea Sessione» → `createSession` chiamato con `expect.objectContaining({ gameName: 'Catan', gameId: 'game-abc' })`; «Indietro» dal passo 1 mostra «Scegli il gioco».
- [ ] **Step 3:** run dei due file → FAIL.
- [ ] **Step 4:** prop del wizard e riscrittura della pagina come da Interfaces.
- [ ] **Step 5:** run → PASS, più `session-wizard-mobile.test.tsx` invariato e verde.
- [ ] **Step 6:** commit `fix(sessions): /sessions/new parte dal gioco di ?gameId (#5300)`.

### Task 4: via il codice morto con i link a rotte che non esistono

**Files (si cancellano):**
- `apps/web/src/components/layout/mobile/drawer/` (tutto il modulo) e `apps/web/src/__tests__/components/layout/mobile/DrawerContent.test.tsx`
- `apps/web/src/lib/utils/nav-cta.ts` e `apps/web/src/__tests__/lib/utils/nav-cta.test.ts`
- `apps/web/src/components/library/game-table/GameTableZoneSessions.tsx` e `apps/web/src/components/library/game-table/__tests__/GameTableZoneSessions.test.tsx`

**Files (si modificano):**
- `apps/web/src/components/library/game-table/index.ts` e `apps/web/src/components/library/index.ts` (riesportazioni di `GameTableZoneSessions`)
- `apps/web/src/__tests__/architecture/session-link-producers.test.ts` (via la voce `components/layout/mobile/drawer/SessionDrawerContent.tsx`: il gate rifiuta voci di file che non costruiscono più il link)

- [ ] **Step 1:** prima di cancellare, `git grep -nE "layout/mobile/drawer|utils/nav-cta|GameTableZoneSessions" -- apps/web/src` elenca solo i file qui sopra.
- [ ] **Step 2:** cancellazione e modifica dei barrel e del gate.
- [ ] **Step 3:** `pnpm typecheck` verde; `pnpm vitest run src/__tests__/architecture` verde; `git grep -nE "/chats/|sessions/new\`|\}/sessions/new" -- apps/web/src ':!*.md'` → nessun link a `/chats/…`, `/games/{id}/sessions/new`, `/library/{id}/sessions/new`.
- [ ] **Step 4:** commit `refactor(web): via il codice morto con link a rotte assenti (#5300)`.

### Task 5: verifica finale

- [ ] `pnpm lint`, `pnpm typecheck`, la suite unit dei file toccati.
- [ ] Perturbazione di ogni test nuovo dopo il commit verificato: `href` del mapper, `dismissedOoc` (stessa chiave per tutti i messaggi), `enabled` del hook (sempre `true`), passo iniziale del wizard (sempre 0), fallback senza titolo (passa l'id comunque). Ogni mutante deve compilare e far fallire almeno un test.
- [ ] Prova sul telefono: libreria → chat; pagina del gioco → «Nuova partita» con il gioco già scelto; risposta fuori contesto → «Cambia gioco» e «Resta qui».
