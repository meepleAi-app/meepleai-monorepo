# UI tappa 4 — navigazione e home · Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** dopo il login si arriva alla libreria, che è la home: la griglia delle copertine dei giochi dell'utente, del catalogo e privati, con ricerca, i filtri «Tutti», «Regole pronte» e «Giocati di recente», e un pallino sui giochi con le regole pronte. La navigazione ha tre sezioni, **Giochi · Serate · Tu**, uguali su telefono (barra in basso a tre schede, niente ☰) e su desktop (`AppTopBar`, più «Altro» e il menu dell'avatar). «Tu» è una pagina-elenco nuova. Su ogni schermata della shell, una barra mostra la partita in corso letta dal server, con «Riprendi». `/dashboard`, la pillola, lo slot «Live», il bottone «torna alla sessione», la mano della partita, il drawer ☰ e l'hub misto della libreria spariscono.

**Architecture:** una sola PR verso `main-dev`, un commit per compito, in tre fasi.
- **(A) Backend**, quattro letture CQRS:
  - le regole pronte per più giochi (KnowledgeBase), con lo stesso criterio della fascia;
  - l'attività di gioco per gioco (GameManagement), con la stessa fonte di «Ultima partita»;
  - la lettura della home (UserLibrary), che usa le due di sopra via `IMediator`;
  - la partita in corso del chiamante (GameManagement).
- **(B) Frontend:**
  - la configurazione delle tre sezioni;
  - la shell del telefono, poi quella del desktop;
  - la pagina «Tu»;
  - la barra della partita;
  - la libreria come home;
  - la cancellazione di `/dashboard`.
- **(C) Chiusura:** e2e e axe, mockup obsoleti, documenti, prove, PR.

Il mockup è già approvato (`5a71fe2148`).

**Tech Stack:** .NET 10, EF Core + Postgres, MediatR, xUnit (InMemory e Testcontainers); Next.js 16, React 19, React Query, zod, date-fns, Tailwind 4; Vitest, Playwright, axe.

**Spec:**
- il disegno `docs/for-developers/specs/2026-12-09-ui-si-parte-dal-gioco-design.md`: § «Navigazione», § «Libreria (la home)», § «Stile» (dove va il colore), § «Come si verifica una tappa», § «Vincoli»;
- la issue #5464, con le decisioni dell'utente del 2026-12-20;
- il mockup approvato `admin-mockups/design_files/page-library-home-and-nav.html`: le stringhe e le descrizioni degli otto stati sono vincolanti.

Convenzione: un conteggio che cambia da solo non si scrive. Si scrive `xx`, col comando che lo misura accanto.

## Global Constraints

- **CQRS.** Le rotte chiamano solo `IMediator.Send`. Un contesto legge le regole di un altro via `IMediator`, mai iniettandone i servizi (ADR-090).
- **Regole pronte: un solo criterio.** Il pallino della libreria è vero esattamente quando la fascia della pagina del gioco direbbe «Regole pronte». Nel frontend è `useGameRulesStatus` → `ready`, cioè `GET /knowledge-base/{id}/status` che risponde (non 404) con `readinessErrorCode === null` e `indexedDocumentCount > 0`.
- **Le partite «tue»** sono quelle che hai creato (`LiveSessionParticipation.CreatedBy`, decisione del 2026-12-13).
- **AppTopBar** resta l'unica navigazione primaria su desktop; niente barra laterale persistente (#1977, #2158).
- **Etichette** dalle chiavi i18n di `src/locales/it.json` (e la stessa chiave in `en.json`), non scritte a mano nei componenti.
- **Stile.** Token semantici, mai colori neutri a mano (ESLint `local/no-hardcoded-color-utility`). La tinta sta solo dentro `GameTintScope`, con le utility `bg-tint`, `text-tint-fg`, `bg-tint-chip`. Le immagini con `src` variabile passano da `SafeImg`. Le entità si mostrano con `MeepleCard`: un file nuovo che la rende va nella tabella `docs/for-developers/frontend/card-decision-table.md`.
- **Regex del frontend**: niente flag `u` (target es5); `security/detect-unsafe-regex` rifiuta quantificatori annidati.
- **Cancellazioni.** Ogni pezzo sostituito si cancella con i suoi test e le sue stories. La PR lo dichiara con un `git grep` che dà 0.
- **Commit**: `feat|fix|refactor|test|docs(scope): …`, righe di al massimo 72 caratteri, trailer `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Mai `--no-verify`.

## Review Focus

1. **Un admin con un suo gioco privato indicizzato.** La fascia dice «Regole pronte», perché la regola 1 di `CanAccessRagAsync` gli dà accesso e i PDF si leggono senza override admin. Il pallino deve dire lo stesso, anche se `GetAccessibleGameIdsAsync` per un admin elenca solo i giochi del catalogo. Test in Task 1, caso (10).
2. **Il PDF privato di un altro utente, ancora in lavorazione, su un gioco del catalogo indicizzato.** Il pallino resta, come la fascia (ADR-101). Test in Task 1, caso (2).
3. **Finire o mettere in pausa la partita e poi uscire dalla pagina live.** La barra cambia subito, non dopo il prossimo giro di polling: l'app ha `refetchOnMount: false`, quindi la barra montata nella shell non si rilegge da sola. Test in Task 9, step 3.
4. **Una partita a nome libero, o sul gioco del catalogo poi cancellato.** La barra c'è lo stesso, con il nome della partita, in Terracotta e senza copertina; la lettura non risponde 500. Test in Task 4.
5. **Ricerca con maiuscole, accenti o spazi** («CATAN», «citta» per «Città», « azul »): il gioco si trova. Test in Task 10, step 1.

---

## Fase A — Backend

### Task 1: KnowledgeBase — le regole pronte per più giochi

**Files:**
- Create: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Application/Queries/GetRulesReadyGameIds/GetRulesReadyGameIdsQuery.cs`
- Create: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Application/Queries/GetRulesReadyGameIds/GetRulesReadyGameIdsQueryHandler.cs`
- Test: `apps/api/tests/Api.Tests/BoundedContexts/KnowledgeBase/Application/Queries/GetRulesReadyGameIds/GetRulesReadyGameIdsQueryHandlerTests.cs` (Unit, `TestDbContextFactory.CreateInMemoryDbContext()`, come `GetKnowledgeBaseStatusReadinessTests`)

**Interfaces:**
- Produces:
  ```csharp
  internal sealed record GetRulesReadyGameIdsQuery(
      Guid UserId, string UserRole,
      IReadOnlyCollection<Guid> SharedGameIds, IReadOnlyCollection<Guid> PrivateGameIds)
      : IRequest<IReadOnlySet<Guid>>;
  ```
  Restituisce gli id, fra quelli chiesti, dei giochi con le regole pronte per il chiamante.

La regola, per il gioco `g`, è la stessa di `GetKnowledgeBaseStatusQueryHandler`, che il test confronta. `g` è nell'insieme quando valgono tutte e tre:
- **(a) accesso:** il ruolo è Admin o SuperAdmin; oppure, per un gioco del catalogo, `g` è nel risultato di `IRagAccessService.GetAccessibleGameIdsAsync`; oppure, per un gioco privato, `PrivateGames` ha `Id == g && OwnerId == UserId`;
- **(b) nessun blocco:** `DocumentReadiness.OfFacts(fatti, PdfViewer.Of(UserId)).ErrorCode is null`. I fatti sono i `PdfReadinessFacts` dei PDF con `SharedGameId == g || PrivateGameId == g`;
- **(c) un indice visibile:** almeno un PDF passa `PdfVisibility.VisibleTo(viewer)` e `KbIndex.IndexedPdfIds` lo contiene. Per un gioco del catalogo vale `SharedGameId == g && PrivateGameId == null`, per un privato `PrivateGameId == g`.

Tre letture in tutto, per tutti gli id insieme: accesso, fatti, indicizzati. Mai una lettura per gioco.

- [ ] **Step 1: Scrivi il test di concordanza, rosso**

`[Theory] Agrees_with_the_kb_status(string caseName)`: per ogni caso costruisce i dati, chiama il nuovo handler con l'id del caso, e chiama `GetKnowledgeBaseStatusQueryHandler` sullo stesso gioco, con lo stesso utente e lo stesso ruolo. Poi:

```csharp
var status = await statusHandler.Handle(new GetKnowledgeBaseStatusQuery(...), ct);
var bandSaysReady = status is { ReadinessErrorCode: null, IndexedDocumentCount: > 0 };
Assert.Equal(expected, result.Contains(gameId));   // l'atteso del caso
Assert.Equal(bandSaysReady, result.Contains(gameId)); // e la fascia
```

I casi, con l'atteso:
1. catalogo con `IsRagPublic` e un PDF pubblico indicizzato → pronto;
2. il caso 1 più il PDF privato di un altro utente `Pending` senza indice → pronto;
3. il caso 1 più un PDF del chiamante `Pending` senza indice → non pronto;
4. catalogo non pubblico, possesso non dichiarato, PDF pubblico indicizzato → non pronto;
5. il caso 4 con il possesso dichiarato → pronto;
6. tutti i PDF `Failed` senza indice → non pronto;
7. nessun PDF → non pronto;
8. gioco privato del chiamante con un PDF indicizzato → pronto;
9. gioco privato di un altro utente, passato fra i `PrivateGameIds` → non pronto;
10. chiamante Admin, suo gioco privato indicizzato → pronto;
11. un solo PDF indicizzato, con `IsActiveForRag = false` → quello che dice la fascia.

`[Fact] Answers_every_requested_id_in_one_call`: i casi 1, 4 e 8 in una sola chiamata → `{1, 8}`.

- [ ] **Step 2: Lancia i test, rossi**

Run: `cd apps/api/src/Api && dotnet test ../../tests/Api.Tests --filter "FullyQualifiedName~GetRulesReadyGameIdsQueryHandlerTests"`
Expected: errore di compilazione, il tipo non esiste.

- [ ] **Step 3: Implementa query e handler**

L'handler dipende da `MeepleAiDbContext` e `IRagAccessService`. Il ruolo si interpreta come nell'handler dello stato (`Enum.TryParse<UserRole>`, default `User`).

- [ ] **Step 4: Lancia i test, verdi**

Stesso comando. Expected: PASS, tutti i casi.

- [ ] **Step 5: Commit** — `feat(kb): regole pronte per più giochi, col criterio della fascia (#5464)`

### Task 2: GameManagement — l'attività di gioco per gioco

**Files:**
- Create: `apps/api/src/Api/BoundedContexts/GameManagement/Application/Queries/LiveSessions/LiveSessionStatusSets.cs`
- Modify: `apps/api/src/Api/BoundedContexts/GameManagement/Application/Queries/LiveSessions/GetGamePlaySummaryQueryHandler.cs` (la sua `UnfinishedStatuses` passa a `LiveSessionStatusSets.Unfinished`)
- Create: `.../Queries/LiveSessions/GetMyPlayActivityByGameQuery.cs`, `GetMyPlayActivityByGameQueryHandler.cs`
- Test: `apps/api/tests/Api.Tests/Integration/GameManagement/GamePlaySummaryQueryTests.cs`, un metodo in più nella classe che c'è, che usa già `GamePlaySummaryHostFixture`

**Interfaces:**
- Produces:
  ```csharp
  internal static class LiveSessionStatusSets {
      public static readonly int[] Unfinished; // Created, Setup, InProgress, Paused
      public static readonly int[] Started;    // InProgress, Paused
  }
  internal sealed record GetMyPlayActivityByGameQuery(Guid UserId)
      : IRequest<IReadOnlyList<GamePlayActivityDto>>;
  internal sealed record GamePlayActivityDto(
      Guid? GameId, Guid? PrivateGameId, DateTime? LastCompletedAt, bool HasUnfinished);
  ```
  Una riga per ogni gioco su cui il chiamante ha creato almeno una partita. Esattamente uno fra `GameId` e `PrivateGameId` è valorizzato; le partite a nome libero non ci sono. `LastCompletedAt` è il massimo `CompletedAt` delle `Completed` con `CompletedAt != null`. `HasUnfinished` dice se c'è una partita in `Unfinished`.

- [ ] **Step 1: Scrivi il test, rosso**

`Play_activity_agrees_with_the_game_summary`. Le partite create dal chiamante:
- gioco A: due completate, a `t1` e a `t2 > t1`;
- gioco B: una in pausa;
- gioco privato C: una completata;
- gioco E: una in `Setup`;
- una partita a nome libero.

Il gioco D ha solo una partita creata da un altro utente, in cui il chiamante siede. Per A, B, C ed E chiama anche `GetGamePlaySummaryQuery`, e asserisce:

```csharp
Assert.Equal(summary.LastCompleted?.CompletedAt, row.LastCompletedAt);
Assert.Equal(summary.Active is not null, row.HasUnfinished);
```

In più: nessuna riga per D, nessuna riga con entrambi gli id null, e `A.LastCompletedAt == t2`.

- [ ] **Step 2: Lancia il test, rosso**

Run: `dotnet test ../../tests/Api.Tests --filter "FullyQualifiedName~GamePlaySummaryQueryTests"`
Expected: compilazione fallita.

- [ ] **Step 3: Implementa** `LiveSessionStatusSets`, poi la query (un `GroupBy` su `GameId`/`PrivateGameId`, sopra `CreatedBy(UserId)`). Sposta su `Unfinished` l'handler del riepilogo.

- [ ] **Step 4: Lancia l'intera classe, verde**

Stesso comando. Expected: PASS, anche i test che c'erano.

- [ ] **Step 5: Commit** — `feat(live-sessions): attività di gioco per gioco del chiamante (#5464)`

### Task 3: UserLibrary — la lettura della home

**Files:**
- Create: `apps/api/src/Api/BoundedContexts/UserLibrary/Application/Queries/GetLibraryHome/GetLibraryHomeQuery.cs`, `GetLibraryHomeQueryHandler.cs`, `LibraryHomeDtos.cs`
- Modify: `apps/api/src/Api/Routing/UserLibrary/UserLibraryCoreEndpoints.cs` (la rotta `GET /library/home`, accanto a `/library/stats`)
- Test: `apps/api/tests/Api.Tests/BoundedContexts/UserLibrary/Application/Queries/GetLibraryHome/GetLibraryHomeQueryHandlerTests.cs` (Unit, InMemory, `IMediator` finto con Moq)
- Test: `apps/api/tests/Api.Tests/Integration/UserLibrary/LibraryHomeEndpointTests.cs` (Integration, `IClassFixture<IntegrationHostFixture>`, due test)

**Interfaces:**
- Consumes: `GetRulesReadyGameIdsQuery` (Task 1), `GetMyPlayActivityByGameQuery` (Task 2).
- Produces:
  ```csharp
  internal sealed record GetLibraryHomeQuery(Guid UserId, string UserRole) : IRequest<LibraryHomeDto>;
  internal sealed record LibraryHomeDto(IReadOnlyList<LibraryHomeGameDto> Games);
  internal sealed record LibraryHomeGameDto(
      Guid GameId, bool IsPrivate, string Title, GameTint Tint, string? CoverUrl,
      int? MinPlayers, int? MaxPlayers, bool RulesReady, DateTime? LastCompletedAt, bool InProgress);
  ```
  `GET /api/v1/library/home` → 200 `LibraryHomeDto`; 401 senza autenticazione.

Le fonti:
- **giochi del catalogo**: le `UserLibraryEntries` del chiamante con `SharedGameId != null`, se il gioco del catalogo non è cancellato (come `GetUserLibraryQueryHandler`). La copertina viene da `CoverUrlResolver.ResolveForUserAsync(entità con CoverAssignments, voce, CoverContext.Card, blob)`. La tinta è `GameTintPicker.Effective(TintOverride, TintAuto)`.
- **giochi privati**: `PrivateGames` con `OwnerId == UserId`. La copertina è `ImageUrl ?? ThumbnailUrl`, la tinta `GameTint.Terracotta`, come `GetMyConversationsQueryHandler`.
- **regole pronte e attività**: una `Send` ciascuna, con tutti gli id.

Nessuna paginazione: la libreria ha il tetto della quota. L'ordine lo decide il client.

Il ruolo arriva dalla rotta, come lo legge la rotta dello stato della KB (`GetKnowledgeBaseStatusQuery.RequestingUserRole`).

- [ ] **Step 1: Scrivi i test dell'handler, rossi**
  - `Lists_the_callers_catalog_and_private_games_only`: assenti il gioco privato di un altro utente, la voce di libreria di un altro utente e un gioco del catalogo cancellato.
  - `Private_game_is_terracotta_with_its_own_image`: `Tint == GameTint.Terracotta`; `CoverUrl == ImageUrl`, e `ThumbnailUrl` quando `ImageUrl` è null.
  - `Catalog_game_carries_its_effective_tint`: con `TintOverride = Bosco` e `TintAuto = Notte` → `Bosco`.
  - `Rules_ready_and_activity_come_from_the_two_queries`. Il mediator finto risponde `{A}` per le regole e `[A: completata a t, B: HasUnfinished]` per l'attività. Atteso: A con `RulesReady = true` e `LastCompletedAt = t`; B con `InProgress = true`; gli altri con `false` e `null`.
  - `Asks_each_query_once_with_every_id`: `Verify(m => m.Send(It.Is<GetRulesReadyGameIdsQuery>(q => q.SharedGameIds` contiene gli id del catalogo `&& q.PrivateGameIds` contiene i privati`), …), Times.Once)`, e lo stesso per l'attività.
- [ ] **Step 2: Scrivi i test della rotta, rossi**: `Home_answers_200_with_the_callers_games` e `Home_answers_401_without_a_session`.
- [ ] **Step 3: Lancia i test, rossi**

Run: `dotnet test ../../tests/Api.Tests --filter "FullyQualifiedName~GetLibraryHome|FullyQualifiedName~LibraryHomeEndpoint"`
Expected: compilazione fallita.

- [ ] **Step 4: Implementa query, handler, DTO e rotta**
- [ ] **Step 5: Lancia i test, verdi** — stesso comando, PASS.
- [ ] **Step 6: Commit** — `feat(library): la lettura della home, catalogo e privati (#5464)`

### Task 4: GameManagement — la partita in corso del chiamante

**Files:**
- Create: `.../Application/Queries/LiveSessions/GetInProgressLiveSessionQuery.cs`, `GetInProgressLiveSessionQueryHandler.cs`, `apps/api/src/Api/BoundedContexts/GameManagement/Application/DTOs/LiveSessions/InProgressLiveSessionDto.cs`
- Modify: `apps/api/src/Api/Routing/LiveSessionEndpoints.cs` (rotta letterale accanto a `/live-sessions/game-summary`, prima di quelle con `{sessionId}`)
- Test: `apps/api/tests/Api.Tests/Integration/GameManagement/InProgressLiveSessionQueryTests.cs` (`IClassFixture<GamePlaySummaryHostFixture>`)

**Interfaces:**
- Consumes: `LiveSessionStatusSets.Started` (Task 2).
- Produces:
  ```csharp
  internal sealed record GetInProgressLiveSessionQuery(Guid UserId) : IRequest<InProgressLiveSessionDto?>;
  internal sealed record InProgressLiveSessionDto(
      Guid Id, string Status, DateTime StartedAt, DateTime? PausedAt, int PlayerCount, InProgressGameDto Game);
  internal sealed record InProgressGameDto(Guid? Id, bool IsPrivate, string Title, GameTint Tint, string? CoverUrl);
  ```
  `GET /api/v1/live-sessions/in-progress` → 200 con il DTO, 204 se non c'è una partita, 401 senza autenticazione.

Come sceglie la partita:
- **quali partite:** `CreatedBy(UserId)`, con lo stato in `Started` e `StartedAt != null`;
- **quale delle due:** la più recente per `UpdatedAt`, poi `CreatedAt` decrescente, poi `Id`: lo stesso ordine del riepilogo;
- **`Status`:** il nome dell'enum, `"InProgress"` o `"Paused"`;
- **`PlayerCount`:** la stessa espressione del riepilogo (`p.IsActive && p.Role != LiveSessionParticipation.SpectatorRole`).

Il gioco della partita:
- **`GameId`:** il gioco del catalogo, con titolo, tinta effettiva e copertina `ResolveForUserAsync`, usando la voce di libreria del chiamante se c'è;
- **`PrivateGameId`:** titolo e immagine del gioco privato, in Terracotta;
- **gioco assente o cancellato, oppure partita a nome libero:** `Id = null`, `IsPrivate` com'era, `Title = GameName` della partita, Terracotta, `CoverUrl = null`.

Scelta mia: `Created` e `Setup` non contano. La barra mostra da quanto dura la partita, e queste due non hanno un inizio. Restano il «Riprendi» della pagina del gioco e la scritta «in corso» della griglia (Task 10), che usano `Unfinished`.

- [ ] **Step 1: Scrivi i test, rossi**
  - `Returns_the_most_recently_touched_started_session`: due `InProgress` (vince l'`UpdatedAt` più recente) e una `Paused` più vecchia; una `Setup` e una `Completed` più recenti di tutte vengono ignorate.
  - `Ignores_sessions_created_by_someone_else`: il chiamante siede con il suo account nella partita di un altro → null.
  - `Paused_session_carries_its_pause_time`: `Status == "Paused"` e `PausedAt` uguale a quello salvato.
  - `Name_only_and_deleted_game_fall_back_to_the_session_name`: per tutti e due i casi, `Game.Id == null`, `Title == GameName`, `Tint == Terracotta`, `CoverUrl == null`.
  - `Private_game_session_is_private_and_terracotta`.
  - `Endpoint_answers_204_without_a_session_and_401_anonymous`.
- [ ] **Step 2: Lancia i test, rossi**

Run: `dotnet test ../../tests/Api.Tests --filter "FullyQualifiedName~InProgressLiveSessionQueryTests"`. Expected: compilazione fallita.

- [ ] **Step 3: Implementa query, handler, DTO e rotta** (`Results.Ok(dto)` oppure `Results.NoContent()`)
- [ ] **Step 4: Lancia i test, verdi** — stesso comando, PASS.
- [ ] **Step 5: Commit** — `feat(live-sessions): la partita in corso del chiamante (#5464)`

---

## Fase B — Frontend

### Task 5: Le tre sezioni nella configurazione

**Files:**
- Modify: `apps/web/src/config/navigation.ts` (solo aggiunte: le esportazioni vecchie le toglie il Task 7)
- Modify: `apps/web/src/locales/it.json`, `apps/web/src/locales/en.json`
- Test: `apps/web/src/config/__tests__/navigation.test.ts`

**Interfaces:**
- Produces:
  ```ts
  export type PrimarySectionId = 'games' | 'nights' | 'me';
  export interface PrimarySection {
    readonly id: PrimarySectionId; readonly href: string; readonly labelKey: string;
    readonly icon: LucideIcon; readonly testId: string; readonly activePattern: RegExp;
  }
  export const PRIMARY_SECTIONS: readonly PrimarySection[];
  export interface MeLink {
    readonly id: string; readonly href: string; readonly labelKey: string;
    readonly icon: LucideIcon; readonly testId: string; readonly minRole?: 'editor' | 'admin';
  }
  export const ME_DAILY_LINKS: readonly MeLink[];
  export const ME_MORE_LINKS: readonly MeLink[];
  export function activeSection(pathname: string): PrimarySectionId | null;
  export function linksForRole(links: readonly MeLink[], role: string | null | undefined): MeLink[];
  ```

Valori, nell'ordine:

| elenco | id → href → it |
|---|---|
| `PRIMARY_SECTIONS` | `games` → `/library` → «Giochi» · `nights` → `/game-nights` → «Serate» · `me` → `/me` → «Tu» |
| `ME_DAILY_LINKS` | `chat` → `/chat` → «Le tue conversazioni» · `sessions` → `/sessions` → «Partite» · `players` → `/players` → «Giocatori» · `notifications` → `/notifications` → «Notifiche» · `settings` → `/settings` → «Impostazioni» |
| `ME_MORE_LINKS` | `catalog` → `/games` → «Catalogo» · `play-records` → `/play-records` → «Storico partite» · `wishlist` → `/library/wishlist` → «Wishlist» · `gamebook` → `/gamebook` → «Librogame» · `toolkit` → `/toolkit` → «Toolkit» · `editor` → `/editor` → «Editor delle regole» (`minRole: 'editor'`) · `admin` → `/admin/overview` → «Amministrazione» (`minRole: 'admin'`) |

Altri dettagli:
- **Chiavi:** `navigation.sections.<id>` e `navigation.me.<id>` (`playRecords` in camelCase), più `navigation.me.more` = «Altro», `navigation.me.theme` = «Tema», `navigation.me.title` = «Tu». Esci riusa `navigation.logout`.
- **Le sezioni attive:**
  - `games`: `^/(library|games|discover)(/|$)`;
  - `nights`: `^/game-nights(/|$)`;
  - `me`: `^/(me|chat|sessions|players|notifications|settings|profile|play-records|gamebook|toolkit|toolkits|editor)(/|$)`.
- **I ruoli** (senza distinguere maiuscole, come `UserMenuDropdown`): `editor` vale per editor, admin e superadmin; `admin` per admin e superadmin.

- [ ] **Step 1: Scrivi i test, rossi**
  - Gli id delle sezioni sono `['games', 'nights', 'me']`, e gli href `['/library', '/game-nights', '/me']`.
  - `activeSection`:
    - `/library`, `/library/abc`, `/games` → `games`;
    - `/game-nights/x` → `nights`;
    - `/chat`, `/settings/account`, `/me` → `me`;
    - `/admin` e `/librarything` → `null`.
  - `linksForRole(ME_MORE_LINKS, …)`:
    - `'User'` → niente `editor` né `admin`;
    - `'Editor'` → `editor` sì, `admin` no;
    - `'SuperAdmin'` → tutti e due.
  - Ogni `labelKey` dei tre elenchi esiste in `it.json` e in `en.json`, e il testo italiano è quello della tabella.
- [ ] **Step 2: Lancia i test, rossi** — `cd apps/web && pnpm exec vitest run src/config/__tests__/navigation.test.ts` → FAIL.
- [ ] **Step 3: Implementa le esportazioni e le chiavi**
- [ ] **Step 4: Lancia i test, verdi** — stesso comando, PASS.
- [ ] **Step 5: Commit** — `feat(nav): le tre sezioni Giochi, Serate e Tu (#5464)`

### Task 6: Il telefono — tre schede, niente ☰

**Files:**
- Modify: `apps/web/src/components/layout/AppNav/MobileBottomBar.tsx`, `MobileTopBar.tsx`, `apps/web/src/components/layout/UserShell/DesktopShell.tsx`
- Delete: `apps/web/src/components/layout/SideDrawer/**`. `MainSidebar` va solo se, dopo, `git grep -l MainSidebar -- apps/web/src` elenca solo file cancellati.
- Test: `AppNav/__tests__/MobileBottomBar.test.tsx`, `AppNav/__tests__/MobileTopBar.test.tsx`, `UserShell/__tests__/DesktopShell.test.tsx` (si cancellano i test del drawer)

**Interfaces:**
- Consumes: `PRIMARY_SECTIONS` e `activeSection` (Task 5).
- Produces: `MobileTopBar`. Il prop `onHamburgerClick` resta, e il ☰ si vede solo con `adminMode` (lo usa `AdminShell` per `AdminSideDrawer`).

- [ ] **Step 1: Aggiorna i test, rossi**
  - `MobileBottomBar`:
    - tre link, «Giochi», «Serate» e «Tu», con gli href del Task 5;
    - `aria-current="page"` su quello di `activeSection(pathname)`;
    - nessun link che cominci con `/sessions/`, nemmeno con `useLiveSessionStore.sessionId` valorizzato;
    - la barra resta nascosta sulle rotte immersive.
  - `MobileTopBar`: senza `adminMode`, nessun pulsante «Menu navigazione», e il link delle notifiche c'è; con `adminMode`, il ☰ c'è e chiama `onHamburgerClick`.
  - `DesktopShell`: nessun drawer montato.
- [ ] **Step 2: Lancia i test, rossi** — `pnpm exec vitest run src/components/layout/AppNav src/components/layout/UserShell` → FAIL.
- [ ] **Step 3: Implementa** (le etichette con `useTranslation().t(labelKey)`), poi cancella `SideDrawer`.
- [ ] **Step 4: Lancia i test, verdi** — stesso comando, PASS; poi `pnpm typecheck`.
- [ ] **Step 5: Commit** — `feat(nav): il telefono con tre schede, senza il menu ☰ (#5464)`

### Task 7: Il desktop — tre sezioni, «Altro», menu dell'avatar

**Files:**
- Modify: `apps/web/src/components/layout/AppNav/AppTopBar.tsx`, `apps/web/src/components/layout/UserMenuDropdown.tsx`
- Create: `apps/web/src/hooks/useLogout.ts`
- Delete: `apps/web/src/components/layout/AppNav/LiveSessionPill.tsx`, con test e stories
- Modify: `apps/web/src/config/navigation.ts`
  - cancella `TOP_BAR_NAV_IDS`, `BOTTOM_TAB_NAV_IDS`, `USER_PILL_NAV_IDS`, `BOTTOM_TAB_LABEL_OVERRIDES` e la voce `dashboard`;
  - cancella `pickNavItemsByIds` se resta senza chiamanti;
  - `UNIFIED_NAV_ITEMS` resta, perché lo usa l'intestazione pubblica.
- Modify: `apps/web/src/hooks/useNavigationItems.ts`, ridotto a ciò che i chiamanti rimasti importano (`git grep -n useNavigationItems -- apps/web/src`)
- Test: `AppNav/__tests__/AppTopBar.test.tsx`, il test di `UserMenuDropdown` (`git grep -l UserMenuDropdown -- apps/web/src/**/__tests__`), `src/config/__tests__/navigation.test.ts`

**Interfaces:**
- Consumes: Task 5.
- Produces: `useLogout(): { logout: () => void; isPending: boolean }`. Chiama `logoutAction()`; se riesce, `router.push('/login')`. Lo usano `UserMenuDropdown` e la pagina «Tu» (Task 8).

Comportamento:
- **senza `adminMode`:**
  - il logo porta a `/library`;
  - poi le tre sezioni;
  - «Altro» con `linksForRole(ME_MORE_LINKS, role)`;
  - `SearchPill` e `UserMenuDropdown variant="pill"`.
- **con `adminMode`:** come oggi, salvo il logo, che porta a `/library`.
- **il menu dell'avatar**, in ordine:
  - un'intestazione con nome ed email, che porta a `/profile`;
  - `ME_DAILY_LINKS`, con il numero delle non lette sulle notifiche come oggi;
  - `ThemeToggle`;
  - «Esci».
  Editor e Admin escono dal menu: stanno in «Altro».

- [ ] **Step 1: Aggiorna i test, rossi**
  - `AppTopBar`:
    - i link «Giochi», «Serate» e «Tu», con i loro href;
    - il logo con `href="/library"`;
    - «Altro» aperto mostra «Catalogo», «Storico partite», «Wishlist», «Librogame» e «Toolkit» per un utente, più «Editor delle regole» e «Amministrazione» per un admin;
    - nessun `data-testid="live-session-pill"`.
  - `UserMenuDropdown`:
    - le voci «Le tue conversazioni», «Partite», «Giocatori», «Notifiche», «Impostazioni», il tema ed «Esci», in quest'ordine;
    - nessuna voce «Admin» o «Editor»;
    - «Esci» chiama `logoutAction`.
  - `navigation.test.ts`: tolti i casi delle esportazioni cancellate.
- [ ] **Step 2: Lancia i test, rossi** — `pnpm exec vitest run src/components/layout src/config` → FAIL.
- [ ] **Step 3: Implementa**, poi cancella la pillola e le esportazioni vecchie.
- [ ] **Step 4: Verifica**
  - `pnpm exec vitest run src/components/layout src/config` → PASS;
  - `pnpm typecheck` → 0 errori;
  - `git grep -n "TOP_BAR_NAV_IDS\|BOTTOM_TAB_NAV_IDS\|LiveSessionPill" -- apps/web/src` → 0 righe.
- [ ] **Step 5: Commit** — `feat(nav): il desktop con tre sezioni, «Altro» e l'avatar (#5464)`

### Task 8: La pagina «Tu»

**Files:**
- Create: `apps/web/src/app/(authenticated)/me/page.tsx` (con `RequireRole` come `library/page.tsx`), `apps/web/src/components/features/me/MePage.tsx`
- Test: `apps/web/src/components/features/me/__tests__/MePage.test.tsx`

**Interfaces:**
- Consumes: `ME_DAILY_LINKS`, `ME_MORE_LINKS` e `linksForRole` (Task 5); `useLogout` (Task 7); `useCurrentUser`; `useNotificationStore(selectUnreadCount)`.

Il contenuto, secondo lo stato 04 del mockup:
- **in cima:** h1 «Tu» e l'intestazione con iniziali, nome ed email, che porta a `/profile`;
- **le voci di tutti i giorni:** `ME_DAILY_LINKS`. Se ci sono notifiche non lette, il link «Notifiche» ha `aria-label` «Notifiche, N nuove» e mostra il numero;
- **«Altro»:** un h2 con `linksForRole(ME_MORE_LINKS, role)`;
- **in fondo:** la riga «Tema» con `ThemeToggle`, poi il pulsante «Esci»;
- **su desktop:** due colonne da `lg` in su (`lg:grid-cols-2`), con le voci di tutti i giorni a sinistra e «Altro» a destra.

- [ ] **Step 1: Scrivi i test, rossi**
  - I link con i loro href, nell'ordine.
  - I link dei ruoli: un utente non li vede, un admin vede «Editor delle regole» e «Amministrazione».
  - Con 2 notifiche non lette, il link si chiama «Notifiche, 2 nuove».
  - «Esci» chiama `logoutAction` e poi `router.push('/login')`.
  - L'intestazione porta a `/profile`.
- [ ] **Step 2: Lancia i test, rossi** — `pnpm exec vitest run src/components/features/me` → FAIL.
- [ ] **Step 3: Implementa pagina e componente**
- [ ] **Step 4: Lancia i test, verdi** — stesso comando, PASS.
- [ ] **Step 5: Commit** — `feat(me): la pagina «Tu» (#5464)`

### Task 9: La barra della partita in corso

**Files:**
- Create: `apps/web/src/lib/api/schemas/in-progress-live-session.schemas.ts`
- Modify: `apps/web/src/lib/api/clients/liveSessionsClient.ts` (metodo `getInProgress`)
- Create: `apps/web/src/hooks/queries/useInProgressLiveSession.ts`
- Create: `apps/web/src/lib/live-sessions/live-session-bar-label.ts`
- Create: `apps/web/src/components/layout/LiveSessionBar/LiveSessionBar.tsx`, `index.ts`
- Modify: `apps/web/src/components/layout/UserShell/DesktopShell.tsx` (la barra subito dopo `<MobileTopBar />`, nel flusso, mai sulle rotte immersive)
- Modify: `apps/web/src/components/layout/UserShell/UserShellClient.tsx` (via `BackToSessionFAB` e `ContextualHandBottomBar`)
- Delete:
  - `apps/web/src/components/session/BackToSessionFAB.tsx`;
  - `apps/web/src/components/layout/ContextualHand/**` (barra, slot e indice);
  - il loro export dai barrel, i loro test e le loro stories;
  - `useActiveSessions`, se resta senza chiamanti.

  Lo store `stores/contextual-hand` **resta**, perché lo usano `components/session/SessionDiaryTimeline.tsx` e `SessionQuickActions.tsx`.
- Modify: `apps/web/src/__tests__/architecture/session-link-producers.test.ts`
  - in `PRODUCERS` entra `components/layout/LiveSessionBar/LiveSessionBar.tsx` con `{ live: 'InProgressLiveSessionDto.id, la partita in corso creata dal chiamante (GET /api/v1/live-sessions/in-progress, #5464)' }`;
  - escono `LiveSessionPill.tsx`, `MobileBottomBar.tsx` e `BackToSessionFAB.tsx`.
- Modify: ogni chiamata di `api.liveSessions.(start|pause|resume|complete)Session` e l'avvio dal foglio «Chi gioca?», che a buon fine devono invalidare `inProgressLiveSessionKey`. Le chiamate si trovano con `git grep -n "liveSessions\.\(start\|pause\|resume\|complete\)Session(" -- apps/web/src`; oggi sono `SessionLiveView.tsx` e `hooks/mutations/useCompleteLiveSession.ts`. L'avvio è in `components/features/play/WhoPlaysSheet.tsx`.
- Test: `lib/live-sessions/__tests__/live-session-bar-label.test.ts`, `components/layout/LiveSessionBar/__tests__/LiveSessionBar.test.tsx`, `lib/api/clients/__tests__/liveSessionsClient.inProgress.test.ts`, e i test delle mutazioni toccate

**Interfaces:**
- Consumes: `GET /api/v1/live-sessions/in-progress` (Task 4).
- Produces:
  ```ts
  export const InProgressLiveSessionSchema: z.ZodType<InProgressLiveSession>;
  // { id, status: 'InProgress' | 'Paused', startedAt, pausedAt: string | null, playerCount,
  //   game: { id: string | null, isPrivate, title, tint: GameTint /* .catch(DEFAULT_GAME_TINT) */, coverUrl: string | null } }
  getInProgress(): Promise<InProgressLiveSession | null>; // 204 → null
  export const inProgressLiveSessionKey = ['live-sessions', 'in-progress'] as const;
  export function useInProgressLiveSession(): UseQueryResult<InProgressLiveSession | null>;
  // staleTime 30_000, refetchInterval 60_000, refetchOnWindowFocus true, retry 1
  export function formatElapsed(ms: number): string;
  export function liveSessionBarLabel(session: InProgressLiveSession, now: Date): string;
  export function playersLabel(count: number): string;
  export function LiveSessionBar(): JSX.Element | null;
  ```

Le stringhe:
- **`formatElapsed`** (minuti interi, per difetto):
  - sotto il minuto, e per un valore negativo (orologi sfasati) → «meno di un minuto»;
  - sotto l'ora → `N min`;
  - ore intere → «1 ora», `N ore`;
  - altrimenti → `H h M min`.
- **`liveSessionBarLabel`:** in corso → `In corso da ${formatElapsed(now − startedAt)}`; in pausa → `In pausa da ${formatElapsed(now − pausedAt)}`, e se `pausedAt` è null il conto parte da `startedAt`.
- **`playersLabel`:** «1 giocatore», `N giocatori`.

Scelta mia: i giocatori si vedono anche su desktop, dove il mockup li omette, per avere una barra sola.

Quando la barra **non** si vede:
- mentre carica, dopo un errore, e con la risposta null;
- sulle rotte immersive (`isImmersiveRoute`);
- sulla pagina del gioco di quella partita, cioè `^/library/<id>/?$` per il catalogo e `^/library/private/<id>/?$` per un privato. Le sottopagine, come la chat del gioco, la mostrano.

Il contenuto:
- `GameTintScope tint` intorno a un `<aside aria-label="Partita in corso" data-slot="live-session-bar">`;
- la miniatura: `SafeImg` con `coverUrl`, o un quadrato `bg-tint`;
- il titolo, troncato;
- il testo `liveSessionBarLabel · playersLabel`;
- il link «Riprendi» a `` `/sessions/${id}/live` ``.

Il testo si ridisegna ogni 30 s, con un `setInterval` in un effetto che si cancella allo smontaggio.

- [ ] **Step 1: Scrivi i test delle stringhe, rossi**

`formatElapsed`, in minuti:

| input | atteso |
|---|---|
| 0 | «meno di un minuto» |
| −5 | «meno di un minuto» |
| 3 | «3 min» |
| 45 | «45 min» |
| 60 | «1 ora» |
| 70 | «1 h 10 min» |
| 120 | «2 ore» |
| 125 | «2 h 5 min» |

Poi:
- `liveSessionBarLabel`: in corso da 45 min → «In corso da 45 min»; in pausa da 2 h → «In pausa da 2 ore»;
- `playersLabel`: 1 → «1 giocatore», 3 → «3 giocatori».

- [ ] **Step 2: Scrivi i test di schema, client e componente, rossi**
  - **schema e client:** una tinta sconosciuta → `Terracotta`; un 204 → `null`.
  - **`LiveSessionBar`**, con il client finto:
    - mostra titolo, testo e «Riprendi» con `href="/sessions/s1/live"`;
    - con `null` non rende niente, e lo stesso se la lettura fallisce;
    - non rende niente su `/sessions/s1/live` né su `/library/g1`, quando la partita è sul gioco `g1`;
    - si vede su `/library/g2`, su `/library` e su `/library/g1/agent`.
- [ ] **Step 3: Scrivi il test d'invalidazione, rosso** (Review Focus 3): per ogni mutazione toccata, dopo il successo di completa, pausa, riprendi e avvia, `queryClient.invalidateQueries` riceve `{ queryKey: inProgressLiveSessionKey }`. Usa `makeQueryClient`, non `new QueryClient()`.
- [ ] **Step 4: Lancia i test, rossi** — `pnpm exec vitest run src/lib/live-sessions src/components/layout/LiveSessionBar src/lib/api/clients/__tests__/liveSessionsClient.inProgress.test.ts` → FAIL.
- [ ] **Step 5: Implementa**: schema, client, hook, stringhe, componente, montaggio e invalidazioni. Poi cancella FAB, mano della partita e voci di `PRODUCERS`.
- [ ] **Step 6: Verifica**
  - i test dello step 4 e quelli delle mutazioni → PASS;
  - `pnpm exec vitest run src/__tests__/architecture/session-link-producers.test.ts` → PASS;
  - `pnpm typecheck` → 0 errori;
  - `git grep -n "BackToSessionFAB\|ContextualHandBottomBar\|ContextualHandSlot" -- apps/web/src` → 0 righe.
- [ ] **Step 7: Commit** — `feat(shell): la barra della partita in corso, letta dal server (#5464)`

### Task 10: La libreria come home

**Files:**
- Create: `apps/web/src/lib/api/schemas/library-home.schemas.ts`
- Modify: `apps/web/src/lib/api/clients/libraryClient.ts` (`getLibraryHome`)
- Create: `apps/web/src/hooks/queries/useLibraryHome.ts`
- Create: `apps/web/src/lib/games/played-on.ts`
- Modify: `apps/web/src/components/features/game-page/GamePageSections/LastPlayedSection.tsx` (usa `formatPlayedOn`)
- Create: `apps/web/src/components/features/library-home/library-home-filters.ts`, `LibraryHomeGrid.tsx`, `LibraryHome.tsx`, `index.ts`
- Modify: `apps/web/src/app/(authenticated)/library/_content.tsx` (`LibraryHome` al posto di `LibraryHub`; `AddGameDrawerController` resta)
- Modify: `apps/web/src/app/(authenticated)/library/_content.stories.tsx`, `page.stories.tsx` (gli handler MSW servono `GET /api/v1/library/home`, con giochi e vuoto)
- Modify: `docs/for-developers/frontend/card-decision-table.md` (riga di `LibraryHomeGrid`)
- Delete: `app/(authenticated)/library/_components/LibraryHub.tsx`, i suoi test (`LibraryHub.test.tsx`, `i18n-library-hubtab-label.test.ts`) e ogni modulo rimasto senza chiamanti. Un modulo è senza chiamanti quando `git grep -l <export> -- apps/web/src` elenca solo lui, i suoi test e le sue stories. Da verificare uno per uno:
  - `components/features/library` (`AdvancedFiltersDrawer`, `CrossEntityFilters`, `EmptyLibrary`, `LibraryHeroDesktop`, `LibraryHybridGrid`, `LibraryTabs`, `RecentActivityRail`);
  - `hooks/queries/useHybridHubItems`;
  - `lib/library/hybrid-hub.*` (e la sua voce in `PRODUCERS`);
  - `lib/library/games-tab-filters`, `lib/library/use-library-view`.
  L'elenco va nella PR.
- Test:
  - `components/features/library-home/__tests__/library-home-filters.test.ts`
  - `components/features/library-home/__tests__/LibraryHome.test.tsx`
  - `lib/games/__tests__/played-on.test.ts`
  - `lib/api/clients/__tests__/libraryClient.home.test.ts`

**Interfaces:**
- Consumes: `GET /api/v1/library/home` (Task 3).
- Produces:
  ```ts
  export interface LibraryHomeGame { gameId: string; isPrivate: boolean; title: string; tint: GameTint;
    coverUrl: string | null; minPlayers: number | null; maxPlayers: number | null;
    rulesReady: boolean; lastCompletedAt: string | null; inProgress: boolean }
  getLibraryHome(): Promise<{ games: LibraryHomeGame[] }>;
  export const libraryHomeKey = [...libraryKeys.all, 'home'] as const; // le invalidazioni di libraryKeys.all la rileggono
  export function useLibraryHome(): UseQueryResult<{ games: LibraryHomeGame[] }>;
  export function formatPlayedOn(date: Date, now: Date): string; // date-fns, it: 'EEEE d MMMM', con ' yyyy' se l'anno è un altro
  export type LibraryHomeFilter = 'all' | 'rules-ready' | 'recent';
  export function filterLibraryHome(games: readonly LibraryHomeGame[], filter: LibraryHomeFilter, query: string): LibraryHomeGame[];
  export function LibraryHomeGrid(props: { games: readonly LibraryHomeGame[]; filter: LibraryHomeFilter; now: Date }): JSX.Element;
  export function LibraryHome(): JSX.Element;
  ```

**I filtri** (`filterLibraryHome`):
- **ricerca:** titolo e testo cercato, senza spazi agli estremi, `normalize('NFD').replace(/[\u0300-\u036f]/g, '')` e `toLocaleLowerCase('it')`; poi `includes`. Vale con qualunque filtro;
- **`all`:** ordine per titolo con `Intl.Collator('it', { sensitivity: 'base' })`;
- **`rules-ready`:** solo `rulesReady`, stesso ordine;
- **`recent`:** solo `inProgress || lastCompletedAt !== null`. Prima quelli in corso, poi per `lastCompletedAt` decrescente, poi per titolo.

**La card** (`LibraryHomeGrid`) è un `Link` con:
- `href`: `/library/<id>` per il catalogo, `/library/private/<id>` per un privato;
- `data-slot="library-grid-card"`, che gli e2e usano;
- `aria-label`: il titolo, più «, regole pronte» e «, gioco privato» quando valgono.

Dentro:
- `<MeepleCard entity="game" variant="grid" headingLevel={2}>` senza `href`, con `title`, `imageUrl={coverUrl ?? undefined}` e `coverLabels={isPrivate ? [{ text: 'privato' }] : undefined}`;
- il pallino `<span aria-hidden data-slot="rules-ready-dot">` quando `rulesReady`;
- il sottotitolo: con il filtro `recent`, «in corso» oppure `formatPlayedOn`; altrimenti «2–4 giocatori», «2 giocatori» se min e max sono uguali, niente se mancano.

Il pallino è il verde del mockup, con il bordo bianco. Se nei token canonici non c'è un verde di stato, il token si aggiunge (niente esadecimali nei componenti).

Scelta mia: `/library/private` resta com'è, anche se i giochi privati ora stanno nella griglia. È la pagina dove si aggiungono, modificano e cancellano, e le sue pagine la richiamano (`add/client.tsx`, `toolkit/configure`, `LibraryGameStates`).

Scelta mia: la data è quella di «Ultima partita» («martedì 2 dicembre»), non il «28 novembre» del mockup, perché la fonte dichiarata è la stessa.

**La pagina** (`LibraryHome`), con le stringhe del mockup:
- **intestazione:** h1 «I miei giochi» e il link «+ Aggiungi un gioco» a `/library?action=add`;
- **ricerca:** `type="search"`, `aria-label` e placeholder «Cerca un gioco»;
- **filtri:** pulsanti con `aria-pressed`, «Tutti», «Regole pronte» (col pallino) e «Giocati di recente», uno alla volta; lo stato è locale;
- **caricamento:** sei `MeepleCardSkeleton variant="grid"`, senza testo;
- **errore:** «Non riesco a caricare la tua libreria», «Controlla la connessione e riprova.» e il pulsante «Riprova» (`refetch`);
- **libreria vuota:** h2 «La tua libreria è vuota», «Aggiungi i giochi che hai: potrai fare domande sulle regole e avviare una partita con un tocco.», «+ Aggiungi un gioco» (`/library?action=add`) e «Sfoglia il catalogo» (`/games`), senza ricerca né filtri;
- **nessun risultato:** «Nessun gioco trovato», `Nella tua libreria non c'è un gioco che si chiama «${query}».` e «Cercalo nel catalogo» (`/games`: il catalogo non legge un parametro di ricerca).

- [ ] **Step 1: Scrivi i test dei filtri e della data, rossi**
  - `filterLibraryHome`, ricerca (Review Focus 5): «CATAN» trova «Catan», «citta» trova «Città», « azul » trova «Azul».
  - `filterLibraryHome`, ordine e filtri:
    - con `all`, «Azul» viene prima di «Brass: Birmingham» e prima di «carcassonne»;
    - `rules-ready` tiene solo i pronti;
    - con `recent`: in corso, poi 3 dicembre, poi 2 dicembre, poi a pari data per titolo; esclusi quelli mai giocati.
  - `formatPlayedOn(new Date(2026, 11, 2, 12), new Date(2026, 11, 20, 12))` → «mercoledì 2 dicembre»; `formatPlayedOn(new Date(2025, 9, 15, 12), new Date(2026, 11, 20, 12))` → «mercoledì 15 ottobre 2025». Le date in ora locale, a mezzogiorno: con una stringa ISO il giorno dipende dal fuso.
  - I test di `LastPlayedSection` passano invariati.
- [ ] **Step 2: Scrivi i test della pagina, rossi**
  - Le card portano a `/library/g1` e a `/library/private/p1`.
  - Il pallino c'è solo sui giochi pronti, «privato» solo sul privato.
  - «Regole pronte» filtra.
  - «Giocati di recente» mostra «in corso» e la data.
  - Le stringhe di vuoto, errore e nessun risultato.
  - «Riprova» chiama `refetch`.
  - Una tinta sconosciuta nella risposta → `Terracotta`.
- [ ] **Step 3: Lancia i test, rossi** — `pnpm exec vitest run src/components/features/library-home src/lib/games src/lib/api/clients/__tests__/libraryClient.home.test.ts src/components/features/game-page` → FAIL.
- [ ] **Step 4: Implementa**, poi sostituisci `LibraryHub` in `_content.tsx` e aggiorna stories e tabella.
- [ ] **Step 5: Cancella l'hub e gli orfani**, uno per uno, con il `git grep` di sopra.
- [ ] **Step 6: Verifica**
  - i test dello step 3 → PASS;
  - `pnpm exec vitest run src/__tests__/card-decision-table.test.ts src/__tests__/architecture` → PASS;
  - `pnpm typecheck && pnpm lint` → 0 errori;
  - `git grep -n "LibraryHub\b" -- apps/web/src` → 0 righe.
- [ ] **Step 7: Commit** — `feat(library): la libreria come home, con i giochi privati (#5464)`

### Task 11: Via `/dashboard`

**Files:**
- Modify: `apps/web/next.config.js`: in `redirects()` entra `{ source: '/dashboard', destination: '/library', permanent: false }`. Scelta mia: 307, perché un 308 resta nella cache del browser e non si annulla.
- Modify:
  - `components/layout/AdminSideDrawer/AdminSideDrawer.tsx` (href → `/library`);
  - `config/contextual-tabs.ts` e `config/navigation-emoji.ts` (via la voce);
  - `lib/constants/notification-routes.ts` (`dashboard` → `/library`, o via se nessuno la legge);
  - `lib/routing/protected-routes.ts` (via `/dashboard`).
- Delete: `apps/web/src/app/(authenticated)/dashboard/**`. Di `components/dashboard` vanno i moduli che importava solo `DashboardClient`. Restano `DashboardEngineProvider`, che usano `AdminShell` e `UserShellClient`, e ciò che importa `SessionBanner`.
- Test: `apps/web/src/__tests__/architecture/dashboard-retired.test.ts`

- [ ] **Step 1: Scrivi il test, rosso**
  - `(await nextConfig.redirects())` contiene `{ source: '/dashboard', destination: '/library', permanent: false }`.
  - `globSync('src/app/(authenticated)/dashboard/**')` è vuoto.
  - Nessun file di `src/**/*.{ts,tsx}`, fuori dai `__tests__`, ha un letterale `/dashboard` chiuso, cioè seguito da apice, `?`, `#`, `/` o fine stringa. La regex non ha quantificatori annidati.
- [ ] **Step 2: Lancia il test, rosso** — `pnpm exec vitest run src/__tests__/architecture/dashboard-retired.test.ts` → FAIL.
- [ ] **Step 3: Implementa**: redirect, riferimenti, cancellazioni.
- [ ] **Step 4: Verifica**
  - il test → PASS;
  - `pnpm typecheck` → 0 errori;
  - `pnpm exec vitest run src/components/layout src/config` → PASS.
- [ ] **Step 5: Commit** — `refactor(nav): via /dashboard, la home è la libreria (#5464)`

---

## Fase C — Chiusura

### Task 12: e2e, axe, mockup e documenti

**Files:**
- Modify: `apps/web/e2e/_helpers/fakeGameChatBackend.ts`. Serve `GET /api/v1/library/home`, ricavata dai giochi che tiene già, privati compresi, e `GET /api/v1/live-sessions/in-progress`: 204, oppure la partita che il finto backend ha avviato e non chiuso.
- Create: `apps/web/e2e/flows/library-home-and-nav.spec.ts` (viewport 390×844)
- Create: `apps/web/e2e/a11y/library-home-and-nav.spec.ts` (`AxeBuilder`, come `e2e/a11y/game-chat.spec.ts`)
- Modify: `apps/web/e2e/flows/library-to-live-game.spec.ts` (il caso privato parte da `/library`, dove ora c'è il gioco privato)
- Modify o Delete: gli spec trovati da `git grep -l "nav-dashboard\|side-drawer\|live-session-pill\|back-to-session\|contextual-hand\|/dashboard\|BOTTOM_TAB" -- apps/web/e2e`. Fra questi `bottom-nav.spec.ts` e `audit/wave-ui-flussi.spec.ts` si aggiornano; `asse-b-drawer-stack-flow.spec.ts` si cancella se prova il drawer tolto.
- Modify: `admin-mockups/design_files/primitive-nav-topbar.fidelity.json` e `primitive-nav-bottom-mobile.fidelity.json`: `"design_intent": "forward-refactor-obsolete"` e `"obsolete_tracking_issue": "#5464"`.
- Modify: `CLAUDE.md`, § «Nav rule (#1977 + #2158)»:
  - «5-id `TOP_BAR_NAV_IDS` … + Altro overflow» → «le tre sezioni `PRIMARY_SECTIONS` (Giochi · Serate · Tu) in `apps/web/src/config/navigation.ts`, più «Altro» e il menu dell'avatar»;
  - la frase sul `MainSidebar` nel `SideDrawer` → «il drawer ☰ del telefono è stato tolto in #5464».

- [ ] **Step 1: Scrivi gli spec, rossi**

`library-home-and-nav.spec.ts`, sul telefono:
1. In basso tre schede, «Giochi», «Serate» e «Tu», e nessun pulsante «Menu navigazione». Con «Regole pronte» resta il gioco col pallino. Un tocco su una card apre la pagina del gioco (h1 col titolo).
2. Con una partita avviata nel finto backend:
   - la barra «Partita in corso» c'è su `/library` e su `/me`, e c'è ancora dopo `page.reload()`;
   - non c'è sulla pagina del gioco di quella partita;
   - «Riprendi» apre `/sessions/<id>/live`.
3. `/dashboard` → l'URL finale è `/library`.

`a11y/library-home-and-nav.spec.ts`: zero violazioni axe AA su `/library`, con e senza la barra, e su `/me`, in chiaro e in scuro.
- [ ] **Step 2: Lancia gli spec, rossi, poi aggiorna il finto backend e gli spec vecchi**

Run: `cd apps/web && pnpm exec playwright test e2e/flows/library-home-and-nav.spec.ts e2e/a11y/library-home-and-nav.spec.ts e2e/flows/library-to-rules-question.spec.ts e2e/flows/library-to-live-game.spec.ts`
Expected: prima del finto backend, FAIL; dopo, PASS.
- [ ] **Step 3: Aggiorna fedeltà dei mockup e `CLAUDE.md`, poi verifica i gate**
  - `node apps/web/scripts/mockup-annotations/validate-fidelity.mjs` → PASS;
  - `pnpm lint:fidelity`, `pnpm mockup-annotations:audit`, `pnpm lint:tokens`, `pnpm lint:bgg` → verdi;
  - ripristina i report che i linter rigenerano (`git status`, poi `git checkout --` su di essi).
- [ ] **Step 4: Lancia la spazzata Storybook** sulle stories toccate o cancellate. È lo stesso controllo della CI, `pnpm test:storybook:snapshots`: gli spec in `e2e/storybook/`, con il verdetto letto da `storyFinished`. Expected: nessuna story in errore.
- [ ] **Step 5: Commit** — `test(e2e): home, tre sezioni e barra della partita (#5464)` (e `docs:` per mockup e `CLAUDE.md`, se separati)

### Task 13: Prove, revisione, PR e merge

- [ ] **Step 1: Suite locali complete**
  - **backend:** `dotnet build` (Release); `dotnet test --filter "Category=Unit"`; le classi d'integrazione toccate (`GamePlaySummaryQueryTests`, `InProgressLiveSessionQueryTests`, `LibraryHomeEndpointTests`).
  - **frontend:** `pnpm typecheck && pnpm lint && pnpm test`; gli spec e2e di Task 12.

  Expected: verde. Un rosso si legge per nome contro `main-dev`, non si salta.
- [ ] **Step 2: Mutanti**, solo dopo un commit verificato. Ogni perturbazione deve far fallire almeno un test; poi si ripristina con `git checkout` e un `touch`. Da perturbare:
  - le tre clausole di Task 1 (accesso, `ErrorCode`, indice) e il caso admin;
  - `HasUnfinished` e `LastCompletedAt` di Task 2;
  - `Started` → `Unfinished` e la rimozione di `CreatedBy` in Task 4;
  - il ripiego sul nome di Task 4;
  - il nascondere sulla pagina del gioco e un'invalidazione di Task 9;
  - la normalizzazione degli accenti e l'ordine di `recent` in Task 10.
- [ ] **Step 3: Prova nel browser del PC**, sullo stack locale ricostruito dal ramo, a 390×844 e a 1280×800, in chiaro e in scuro. Una schermata per caso, da mettere nella PR:
  - la libreria con e senza partita in corso;
  - i tre filtri e la ricerca senza risultati;
  - «Tu»;
  - «Altro» e il menu dell'avatar;
  - libreria vuota ed errore;
  - la barra in pausa.
- [ ] **Step 4: Revisione indipendente** dell'intero ramo, con un revisore nuovo; si correggono i rilievi veri.
- [ ] **Step 5: PR verso `main-dev`.** Il corpo, passato con `--body-file`, contiene:
  - cosa cambia;
  - l'elenco dei pezzi tolti, con i `git grep` → 0 dei task 7, 9, 10 e 11;
  - le schermate;
  - `Closes #5464` e `Closes #5440`;
  - «🤖 Generated with [Claude Code](https://claude.com/claude-code)».

  Merge: `gh pr merge --squash --match-head-commit <sha>` senza aspettare la CI, mai `--admin`.
- [ ] **Step 6: Dopo il merge**
  - DoD di #5464 spuntate, e la checklist di #5297 aggiornata;
  - ramo locale cancellato, worktree riportato su `origin/main-dev`;
  - memoria del progetto aggiornata;
  - resoconto all'utente prima della tappa 5.
