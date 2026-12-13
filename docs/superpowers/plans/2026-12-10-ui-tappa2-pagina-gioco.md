# UI tappa 2 — pagina del gioco e foglio «Chi gioca?» · Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** dalla libreria, un tocco apre la pagina del gioco e un altro avvia una partita con il foglio «Chi gioca?», per i giochi del catalogo e per quelli privati; i sei percorsi di avvio di oggi spariscono.

**Architecture:** una sola PR (decisione dell'utente del 2026-12-10), verso `main-dev`, un commit per task. Ordine: (0) mockup ADR-077 con approvazione; (A) backend: partite sui giochi privati con quota e storico, avvio atomico via HTTP, due query nuove (riepilogo del gioco, compagni recenti); (B) dati del frontend; (C) pagina del gioco unica per catalogo e privato, con `GameBand`; (D) il foglio «Chi gioca?», la cancellazione dei percorsi vecchi, il test end-to-end.

**Tech Stack:** .NET 10, EF Core + Postgres, MediatR; Next.js 16, React 19, React Query, zod, Tailwind 4; Vitest, Playwright.

**Spec:** `docs/for-developers/specs/2026-12-09-ui-si-parte-dal-gioco-design.md` (§ «Pagina del gioco», § «Gioca adesso: il foglio "Chi gioca?"», § «Le tappe»), issue #5315. Ricognizione: workflow `tappa2-understand` del 2026-12-10 (sei lettori più un critico che ha verificato le affermazioni portanti nel codice).

## Global Constraints

- Le partite sui giochi privati **contano come le altre**: quota del piano gratuito (Free 3 / Normal 10 / Premium illimitate, `SessionQuotaService`) e storico partite (`"GameSessions"`). Decisione dell'utente del 2026-12-10.
- Un id di gioco privato **non va mai** in `game_id`: quella colonna e le sue FK puntano a `shared_games` in quattro tabelle, e `EnsureCompanionCommand` userebbe un id che non esiste. Il gioco privato ha la sua colonna `private_game_id`, in xor con `game_id`, come in `GameToolkit` (#4972).
- L'avvio dal foglio è **atomico**: o la partita è creata, con i giocatori e avviata, o non resta niente (nessuna `DELETE` delle sessioni live esiste per rimediare).
- La prontezza delle regole per un utente si legge da `GET /api/v1/knowledge-base/{id}/status` interpretato come `kbPanelStatus` (#5280, ADR-101). Non da `SharedGameDetail.hasKnowledgeBase` (#5288) né da `useEmbeddingStatus.isReady`.
- La pagina live (`/sessions/[id]/live`), il librogame (Nanolith, `LibroGameDetailView`) e la creazione delle serate restano fuori perimetro (spec, «Non obiettivi»; serate = tappa 5).
- Una sola pagina per ogni viewport: niente doppio montaggio mobile/desktop nascosto con il CSS.
- `GameBand` per la fascia; `MeepleCard` per le entità; solo token semantici; `SafeImg` per le immagini con `src` variabile; niente alberi `v2/`; le composizioni in `components/features/<feature>/`.
- Endpoint solo via `IMediator.Send`; `NotFoundException`/`ConflictException`/`AccessDeniedException` per i codici HTTP (#2568).
- Commit `tipo(scope): descrizione` ≤ 72 caratteri; mai `--no-verify`; mutanti dopo un commit verificato; test che nominano `Api.DevTools` solo in `tests/Api.Tests/DevTools/` (Release).

## Decisioni del builder

1. **Colonne.** `live_game_sessions.private_game_id uuid NULL` (FK → `private_games`, `ON DELETE SET NULL`, check `game_id IS NULL OR private_game_id IS NULL`, indice parziale `(private_game_id, status)`). `"GameSessions"."GameId"` diventa nullable e si aggiunge `"PrivateGameId" uuid NULL` (FK → `private_games`, `SET NULL`, check xor). Una migrazione sola, `AddPrivateGameToSessions`.
2. **Companion.** Una partita su un gioco privato non ha il companion di tracciamento (ADR-083), come le partite a nome libero di oggi: la pagina live funziona senza (`stream-not-linked`, posto senza partecipante). L'assistente in partita resta legato a `GameId` (`LiveSessionAssistantDirectory`): per i giochi privati non ha il contesto del gioco. La pagina live è fuori perimetro: issue a parte.
3. **Avvio atomico via HTTP.** `POST /api/v1/live-sessions` accetta `privateGameId`, `initialPlayers` e `startImmediately`; quando `startImmediately` è vero il gestore gira in `ExecuteInTransactionAsync` (come `StartGameNightSessionCommandHandler`), così un errore di quota o di avvio annulla anche la creazione. Il titolo di un gioco privato si legge sul server con `GetPrivateGameQuery` (404 se non è del chiamante).
4. **Quota e storico per i privati.** `StartLiveSessionCommandHandler` crea il `GameSession` correlato e controlla la quota quando la partita ha `GameId` **o** `PrivateGameId`; il completamento lo chiude allo stesso modo.
5. **«Ultima partita» e «Riprendi».** Una query nuova legge `live_game_sessions` per gioco (catalogo o privato), solo le partite **create dall'utente** (`CreatedByUserId`; decisione dell'utente del 2026-12-13, sul rilievo della revisione finale): la partita in corso (`Created`/`Setup`/`InProgress`/`Paused`, con il numero dei giocatori seduti) e l'ultima completata (data, durata, i giocatori in ordine di posto, ciascuno con il suo `userId`, null per un ospite, e `isWinner`, vero solo per il solo giocatore al primo posto). Senza chi guarda e senza chi è stato tolto dalla partita; la pagina dice «Tu» confrontando l'id, non il nome. Un giocatore con account porta il nome del **profilo** (`users."DisplayName"`), non l'etichetta del posto, letto come lo vedono gli altri giocatori (`PlayerDisplayNames.ForTheTable`, come le serate: mai l'indirizzo email dell'account né un nome con la forma di un indirizzo, al più 50 caratteri come un posto); se il profilo non ne ha uno usabile, l'etichetta. Le statistiche della libreria e le `PlayRecords` restano come sono. Prima della decisione contavano anche le partite in cui l'utente sedeva col suo account: i posti li scrive chi crea la partita, quindi chiunque conoscesse l'id dell'utente poteva, con una sola `POST /live-sessions` non avviata (niente quota), farlo sedere e prendersi il suo «Riprendi» (anche `Created` conta come in corso). Il costo, accettato: le partite ospitate da altri, per esempio quelle delle serate, non entrano finché la tappa 5 non porterà gli inviti. Un'eccezione alla regola «i posti li scrive chi crea la partita», trovata dalla revisione di F1 e non ancora decisa: la partita nata dal go-live di una bozza ha per creatore l'organizzatore della serata, ma i posti vengono dai partecipanti del tracciamento, che scrive chi ha pianificato la bozza (anche un altro utente) e chi vi entra col codice. Oggi l'app web non chiama il go-live.
6. **Compagni recenti.** Una query nuova sulle partite live degli ultimi 90 giorni **create dall'utente** (decisione del 2026-12-13, come la 5): gli altri giocatori, quelli con account raggruppati per `UserId` e col nome del **profilo** letto come nella 5 (l'etichetta del posto se il profilo non ne ha uno usabile; un nome oltre i 50 caratteri il foglio lo rifiuterebbe, e il compagno non si potrebbe far sedere con un tocco), gli ospiti per nome normalizzato (minuscolo, spazi compressi) col nome dell'ultima partita, in ordine dall'ultima partita, al massimo 8. Globali, non per gioco. Prima contavano anche le partite in cui l'utente sedeva col suo account, e il nome era l'etichetta del posto: chi lo faceva sedere poteva riempire i suoi compagni di nomi scelti da lui, anche con lo stile di un account; toccato quel nome, sedeva nella prossima partita dell'utente e ne apriva la pagina live. Gli ospiti restano per nome: un ospite non ha un profilo da cui leggerlo. Limite **accettato** (revisione di F1, 2026-12-13): `POST /live-sessions` accetta in `InitialPlayers` qualunque `userId` di un account esistente, quindi chi crea una partita non avviata con l'id di X legge poi da `recent-companions` il nome del profilo di X, passato per `PlayerDisplayNames.ForTheTable` (mai l'indirizzo). Non dice niente di nuovo: `GET /users/search` dà già id e nome di ogni utente a chiunque abbia una sessione, con il limite di frequenza `UsersSearch`. Si accetta e resta scritto qui. Il nome del profilo non è unico (decisione dell'utente del 2026-12-13, «distinguo nel foglio ora»): nel foglio, due o più compagni con lo stesso nome normalizzato (spazi attorno tolti, spazi interni compressi, forma Unicode NFC, minuscolo) portano ciascuno « · <giorno breve dell'ultima partita insieme>» (`formatShortDay`: «oggi», «ieri», «10 dic», «28 nov 2025»), visibile e nel nome accessibile; gli altri chip non cambiano. Lo stesso vale per due posti al tavolo con lo stesso nome (la riga e il suo «Togli … dal tavolo»); al server va il nome di sempre. Limite **accettato** (2026-12-13): due compagni con lo stesso nome e lo stesso giorno dell'ultima partita restano indistinguibili nel foglio, perché il foglio non legge altro che li separi.
7. **Il foglio.** L'host è l'utente, fisso. Un tocco su un compagno lo aggiunge (con `userId` se ha un account); un ospite si aggiunge per nome. L'ordine di turno è l'ordine di aggiunta; le fasi e il riordino non ci sono (la spec elenca giocatori, ospiti e punteggio). Massimo 10 giocatori (la tavolozza dei colori del dominio). Il punteggio è una voce chiusa «Punteggio: Punti ›»: il default è il `ScoringTemplate` del toolkit del gioco (`/game-toolkits/by-game/{id}` per il catalogo, il primo pubblicato; `/by-private-game/{id}` per i privati), altrimenti «Punti» (`pts`); aperta mostra le dimensioni come elenco modificabile (nome e unità). Il foglio manda sempre le dimensioni, così client e server non hanno due default.
8. **«Programma per un altro giorno».** Porta a `/game-nights/new?gameId=<id>`; il wizard delle serate legge il parametro e preseleziona il gioco se è fra quelli che offre. Il resto delle serate è della tappa 5.
9. **Stato delle regole.** `GameBand` passa da `rulesReady: boolean` a `rules: 'ready' | 'processing' | 'missing' | 'locked'`: `locked` è il 404 di `knowledge-base/{id}/status` (possesso non dichiarato, RAG regola 3), e solo quello: un guasto del server è un 500, che `useGameRulesStatus` dà come `isError`, non come `locked`. «Chiedi alle regole»: `ready` → la chat; `processing` → un avviso «Le regole sono in preparazione»; `missing` → il caricamento del PDF; `locked` → la dichiarazione di possesso (`OwnershipConfirmationDialog`).
10. **La chat fino alla tappa 3.** «Chiedi alle regole» apre `/library/[gameId]/agent`, che oggi reindirizza a `?tab=aiChat` e diventa la pagina della chat di oggi (`GameChatTab`) a tutta pagina. `/library/[gameId]?tab=aiChat` reindirizza lì: i link salvati nelle notifiche restano validi (`NotificationRoutes.cs:26`, `notification-routes.ts:19`).
11. **Pagine e reindirizzamenti.** `/library/[gameId]`: un gioco del catalogo non in libreria → `/games/[id]`; un id di gioco privato → `/library/private/[id]`. `/games/[id]`: se il gioco è in libreria (`libraryEntryId`) → `/library/[gameId]` (sostituzione nel router del client); al posto della scheda chat, per chi non ce l'ha, «Aggiungi alla libreria». `/sessions/new`: con `gameId` → `/library/[gameId]?play=1` (apre il foglio), senza → `/library`.
12. **Sezioni sotto la fascia.** Catalogo: «Partita in corso» (se c'è, con «Riprendi»), «Ultima partita», «Le tue domande» (le ultime 3 domande fatte dall'utente fra tutti i thread del gioco, dalla più recente: il testo e l'istante in cui è stata fatta), «Regole e documenti» (i PDF, con il link a `/library/[gameId]/kb`), «Regole della casa» (portate da `/games/[id]`: le stesse azioni, con lo stato in `useHouseRulesEditor` condiviso con `GameDetailHouseRulesList`, sulla stessa `useGameMemory`; dal 2026-12-13 disegnate come le altre sezioni e come il mockup, «Aggiungi ›» accanto al titolo e una scheda con una regola per riga, non con la scheda di `/games/[id]`), «Strumenti» (la vista toolkit della partita in corso), «Informazioni» (descrizione, giocatori, durata, età, anno; la modifica della copertina). La descrizione è testo: quella del catalogo arriva dall'import BGG con le entità HTML ancora scritte, e il modello della pagina la decodifica una volta (`decodeHtmlEntities`), per il catalogo e per il privato. «Ultima partita» scrive la durata da un minuto in su: il server la arrotonda al minuto, e «0 min» non diceva niente. Privato: le stesse, senza «Regole della casa»; «Regole e documenti» tiene il caricamento in linea di oggi; «Strumenti» porta alla configurazione del toolkit privato. Si tolgono: le schede (`GameTabsPanel`, `tabs/*`), la barra delle connessioni con i suoi pip (i pip pieni non fanno niente: nessuno disegna `deckStack`), il drawer mobile, le schede segnaposto (Toolkit e House Rules «in arrivo»), dal privato la checklist di attivazione (bloccava l'avvio senza PDF) e l'elenco delle partite in pausa (non poteva mai mostrare niente). Le FAQ, l'accordion delle regole e la classifica di `/games/[id]` restano sulla pagina del catalogo, raggiungibile da «Vedi nel catalogo» (`/games/[id]?vista=catalogo`, che salta il reindirizzamento). Dal 2026-12-13 (decisione dell'utente sul secondo rilievo della revisione finale, poi «tre valori in questa PR») l'elenco di «Regole e documenti» dice per ogni PDF se le risposte di chi guarda lo leggono, a tre valori: `viewerAnswers` di `GET /api/v1/games/{id}/pdfs` (enum `PdfViewerAnswers`, serializzata col nome come le altre enum dell'API), al posto del booleano `readByViewerAnswers`, il cui falso non distingueva «non ancora» da «mai». La regola è quella delle risposte, divisa secondo che l'elaborazione la possa cambiare o no. **`Never`**, qualunque sia lo stato di elaborazione: chi guarda non può fare domande sul gioco (`RagAccessService`: l'admin, un gioco del catalogo con le regole aperte a tutti, chi ha dichiarato il possesso, il proprietario del gioco privato; altrimenti le risposte rifiutano ogni domanda e la fascia dice «bloccate»), il PDF non è visibile a chi guarda (`PdfVisibility`, ADR-101: pubblico o caricato da lui, senza eccezione per l'admin), o è stato tolto dalle risposte (`IsActiveForRag`). **`Read`**: nessuna di queste, e l'indice è cercabile (`KbIndex`: completato, almeno un chunk), qualunque sia lo stato di elaborazione. **`NotYet`**: nessuna di queste, e l'indice cercabile manca ancora (in lavorazione, fallito, `Ready` senza indice o con l'indice vuoto, indice in scrittura). Le etichette: `Read` → «pronto», anche mentre una rielaborazione in coda lo rimette `Pending` o dopo una rielaborazione non riuscita, perché l'indice di prima resta cercabile; `NotYet` → l'etichetta dello stato di elaborazione e mai «pronto» («in lavorazione» per gli stati intermedi, `Pending` compreso; «non riuscito» per `Failed`; «in attesa» per un `Ready` senza indice cercabile, che `DocumentReadiness` non conta né fra quelli in lavorazione né fra i falliti, quindi non blocca le domande: aspetta il suo indice); `Never` → «non usato per le tue risposte» in ogni stato di elaborazione; senza il dato (le altre rotte, o il backend di prima) l'etichetta dello stato di elaborazione. Il calcolo è un controllo d'accesso per il gioco e una query per gli indici di tutto l'elenco, nessuna per PDF; per il proprietario del gioco privato l'accesso non si richiede (regola 4, appena controllata dal ramo). Un gioco del catalogo offre «Carica PDF» anche con l'elenco pieno quando la fascia dice «Regole da caricare». La fascia conta i PDF `Read` (`indexedDocumentCount`, lo verifica `GamePdfsViewerAnswersEndpointTests` accanto a ogni valore), salvo un caso legacy: un PDF che nomina sia il gioco del catalogo sia un gioco privato (nessun caricamento di oggi ne crea uno) lo leggono le risposte, quindi è `Read`, e la fascia del gioco del catalogo non lo conta (#5280). L'elenco si rilegge mentre la fascia dice «in preparazione»: un PDF `Never` in lavorazione non lo tiene in ascolto, e non ne ha bisogno, perché la sua etichetta non segue l'elaborazione.
13. **Pagina live del toolkit.** `/library/[gameId]/toolkit/[sessionId]` resta; la pagina di avvio `/library/[gameId]/toolkit` (il settimo percorso) si cancella. «Strumenti» porta alla vista toolkit della partita in corso del gioco, se c'è.
14. **Test end-to-end.** Uno spec Playwright `e2e/flows/library-to-live-game.spec.ts` a viewport `mobile-chrome` (390×844), con l'autenticazione finta e il backend simulato da `context.route` (come `game-night-journey`): libreria → pagina del gioco → «Gioca adesso» → «Inizia la partita» → `/sessions/{id}/live`. Su una PR verso `main-dev` Playwright non gira (solo i gate statici): lo spec si fa girare in locale e i suoi testid devono soddisfare `lint:orphan-testids` e `lint:blind-tests`. In più, la prova in locale contro lo stack del ramo (API e web) per il percorso vero, giochi privati compresi.
15. **Una bozza si aggancia a una serata solo da chi vi partecipa** (decisione dell'utente del 2026-12-13: «si corregge in questa PR, solo organizzatore o invitato»). `POST /api/v1/game-sessions` con `gameNightEventId` aggiunge il gioco all'elenco della serata e vi appende una bozza; controllava solo che la serata esistesse e accettasse partite, quindi chiunque ne conoscesse l'id poteva riempire di giochi e di bozze la serata di un altro (difetto preesistente). Ora aggancia solo chi siede al tavolo, con la regola di tutte le letture della serata, `GameNightParticipation.IsParticipantAsync` (#4759: l'organizzatore, un membro con una riga RSVP, chi ha accettato un invito email col proprio account; un id vuoto non è nessuno), chiesta a GameManagement con la query MediatR `IsGameNightParticipantQuery`: un repository non attraversa il confine fra contesti (ADR-047) e la regola non si copia. Chi non partecipa riceve 403 col messaggio generico delle letture, prima di ogni altro controllo e di ogni scrittura: la serata resta com'era (elenco dei giochi, `UpdatedAt`, nessuna sessione, nessun collegamento, niente diario). Una serata che non esiste resta un 404; il ramo ad-hoc (senza `gameNightEventId`) non cambia. Il documento OpenAPI della rotta dichiara 403, 404 e 409 (revisione di F4). Gli altri percorsi che agganciano giochi o partite a una serata erano già riservati all'organizzatore: l'avvio dalla serata, il librogame agganciato, il go-live, il completamento di una partita e della serata, la chiusura e l'annullamento della serata, la modifica dell'elenco dei giochi. Scrivono sulla serata anche pausa, ripresa e conclusione di una partita di tracciamento (`/game-sessions/{id}/pause`, `/resume`, `/finalize`: lo stato della riga di collegamento di quella partita e il diario della serata; la ripresa che si riprende il posto lasciato da una pausa mette in pausa la partita in corso della serata), ma si controllano sulla partita, non sulla serata: pausa e ripresa solo dal proprietario della partita, la conclusione dal proprietario o da un partecipante col proprio account. Fuori perimetro le rotte di seed dei test `POST /api/v1/admin/test/seed/session` e `/player`, che scrivono un collegamento o un giocatore su una serata esistente qualunque: solo per un admin, solo con `E2E_SEEDING_ENABLED`, mai in Production (l'API rifiuta di avviarsi con entrambi). La regola delle letture conta seduto un membro con una riga RSVP in **qualunque** stato, anche chi ha rifiutato, mentre un ospite email siede solo finché l'invito è accettato: un membro che ha rifiutato aggancia ancora bozze alla serata. Si è applicata la regola delle letture com'è, senza cambiarla per la scrittura; se un rifiuto debba togliere anche l'aggancio è una domanda per l'utente, da porre con il go-live qui sotto. Resta da decidere, in una issue prima della tappa 5: il go-live, riservato all'organizzatore, fa sedere nella partita live i partecipanti del tracciamento della bozza, che scrive chi l'ha pianificata (da oggi solo chi partecipa alla serata) e chi vi entra col codice (vedi la 5).

## Review Focus

- **Doppio tocco su «Inizia la partita»**: due partite create. Il pulsante si disabilita alla prima pressione e il foglio non invia una seconda richiesta finché la prima non risponde. → D1, test «un secondo tocco non invia una seconda richiesta».
- **Quota esaurita**: l'avvio atomico risponde con l'errore di quota e non resta nessuna partita; il foglio mostra il messaggio della quota, non un errore generico. → A2 (integrazione: nessuna riga dopo il rifiuto) e D1 (messaggio).
- **Il gioco privato di un altro utente**: 404, niente scritto, e lo stesso per la query di riepilogo. → A2, A4.
- **Nomi degli ospiti**: vuoti, solo spazi, uguali a un altro giocatore, oltre 50 caratteri; più di 10 giocatori. Il foglio li rifiuta prima dell'invio; il server li ripulisce comunque (dedup dei nomi in `SeedInitialPlayers`). → D1, A2.
- **Link vecchi**: `/library/[id]?tab=aiChat`, `/library/[id]/agent`, `/sessions/new?gameId=`, `/games/[id]` di un gioco posseduto continuano a portare in un posto sensato. → C3, C5, D3.

---

### Task 0: Mockup della pagina del gioco e del foglio (ADR-077)

**Files:**
- Create: `admin-mockups/design_files/page-game-and-who-plays.html` e `admin-mockups/design_files/page-game-and-who-plays.fidelity.json`
- Modify: `admin-mockups/MOCKUPS_INDEX.md` (riga nuova). Nessun mockup descrive la pagina in libreria di oggi né i percorsi di avvio; `sp4-game-detail-tab-chat.html` (la scheda chat di `/games/[id]`) si marca `forward-refactor-obsolete` nel task C5, quando diventa «Aggiungi alla libreria»

- [ ] Il mockup usa `tokens.css` della tappa 1 (tinte, Nunito, tema scuro). Mostra: pagina del gioco del catalogo su telefono e su desktop (più colonne), in chiaro e in scuro; la pagina di un gioco privato (Terracotta, senza copertina); i quattro stati delle regole sulla fascia; il foglio «Chi gioca?» su telefono (dal basso) e su desktop (finestra), con i compagni recenti, un ospite aggiunto, il punteggio chiuso e aperto, l'errore di quota.
- [ ] File di fedeltà con gli stati: `default`, `rules-missing`, `rules-locked`, `private`, `sheet`, `sheet-scoring-open`, `sheet-quota-error`.
- [ ] Schermate nel browser a 390×844 e 1280×860, chiaro e scuro; **approvazione dell'utente prima di qualunque codice**. Commit `docs(mockups): pagina del gioco e foglio «Chi gioca?» (#5315)`.

### Task A1: Colonne per i giochi privati sulle sessioni

**Files:**
- Modify: `apps/api/src/Api/BoundedContexts/GameManagement/Domain/Entities/LiveGameSession.cs` (`PrivateGameId`, `Create(..., Guid? privateGameId = null)` in coda ai parametri, xor con `gameId`; ricostituzione)
- Modify: `.../Domain/Entities/GameSession.cs` (`Guid? GameId`, `Guid? PrivateGameId`; costruttore `GameSession(Guid id, Guid? gameId, IEnumerable<SessionPlayer> players, Guid? createdByUserId = null, Guid? privateGameId = null)`, esattamente uno dei due)
- Modify: entità, mapper e configurazioni EF delle due tabelle (`LiveGameSessionEntityConfiguration.cs`, `GameSessionEntityConfiguration.cs`)
- Create: migrazione `AddPrivateGameToSessions`
- Test: `tests/.../GameManagement/Domain/LiveGameSessionPrivateGameTests.cs`, `GameSessionPrivateGameTests.cs`; integrazione `Integration/GameManagement/PrivateGameSessionPersistenceTests.cs`

**Interfaces:** Produces `LiveGameSession.PrivateGameId : Guid?`, `GameSession.PrivateGameId : Guid?`, `GameSession.GameId : Guid?`.

- [ ] Test di dominio: `Create` con `gameId` e `privateGameId` insieme → `ValidationException`; con solo `privateGameId` → `PrivateGameId` impostato, `GameId` null. `GameSession` con entrambi o con nessuno dei due → `ArgumentException`; con solo `privateGameId` → valido.
- [ ] Integrazione (Postgres): una partita live e un `GameSession` con `PrivateGameId` si salvano e si rileggono; un `PrivateGameId` che non esiste → `DbUpdateException` (FK); la check xor rifiuta una riga con entrambi (SQL diretto).
- [ ] Rosso; implementazione; SQL della migrazione letto (nessun `DROP`; `GameId` reso nullable senza perdere la FK verso `shared_games`); `dotnet ef migrations has-pending-model-changes` pulito; verde; commit `feat(sessions): colonne per le partite sui giochi privati (#5315)`.

### Task A2: Avvio atomico e giochi privati in `POST /live-sessions`

**Files:**
- Modify: `.../Commands/LiveSessions/CreateLiveSessionCommand.cs` (`Guid? PrivateGameId = null` in coda) e il suo validatore (xor `GameId`/`PrivateGameId`; `InitialPlayers` ≤ 10, nomi 1–50 caratteri)
- Modify: `.../Commands/LiveSessions/CreateLiveSessionCommandHandler.cs` (con `PrivateGameId`: `GetPrivateGameQuery(PrivateGameId, UserId)` via `IMediator`, titolo dal gioco privato, niente companion; con `StartImmediately` dalla rotta HTTP: tutto in `ExecuteInTransactionAsync`)
- Modify: `apps/api/src/Api/Routing/LiveSessionEndpoints.cs` (`CreateSessionRequest` + `Guid? PrivateGameId`, `List<InitialPlayerRequest>? InitialPlayers` con `InitialPlayerRequest(string DisplayName, Guid? UserId)`, `bool StartImmediately`)
- Test: integrazione `Integration/GameManagement/CreateLiveSessionAtomicStartTests.cs`; unit del validatore

**Interfaces:** Consumes A1. Produces il contratto HTTP: `POST /api/v1/live-sessions` `{ gameName, gameId?, privateGameId?, initialPlayers?: [{displayName, userId?}], startImmediately?, scoringDimensions?, dimensionUnits?, visibility?, agentMode? }` → `201` con l'id.

- [ ] Integrazione: (1) gioco privato del chiamante, due giocatori, `startImmediately` → `201`, partita `InProgress` con `PrivateGameId`, il chiamante host, il secondo giocatore seduto, un `GameSession` correlato con `PrivateGameId`; (2) gioco privato di un altro utente → `404`, nessuna riga in `live_game_sessions`; (3) quota esaurita (tre `GameSessions` attivi per un utente Free) con `startImmediately` → errore di quota e **nessuna** partita in più; (4) gioco del catalogo con `initialPlayers` e `startImmediately` → partita avviata con il roster, companion creato come oggi; (5) `gameId` e `privateGameId` insieme → `422` con l'errore su `PrivateGameId` e nessuna partita (in questo codice un rifiuto del validatore FluentValidation risponde 422, `ApiExceptionHandlerMiddleware`, #1449; `CreateLiveSessionAtomicStartTests`).
- [ ] Unit del validatore: 11 giocatori → errore; nome vuoto o di 51 caratteri → errore.
- [ ] Rosso; implementazione; verde; commit `feat(sessions): avvio atomico e giochi privati via HTTP (#5315)`.

### Task A3: Quota e storico anche per i privati

**Files:**
- Modify: `.../Commands/LiveSessions/LifecycleCommandHandlers.cs` (start: `GameSession` correlato e quota quando `GameId` o `PrivateGameId`; completamento: chiude il `GameSession` correlato in entrambi i casi)
- Test: `Integration/GameManagement/CorrelatedGameSessionOnStartTests.cs` (casi nuovi)

- [ ] Integrazione: avvio di una partita privata → un `GameSession` attivo con `PrivateGameId`, conteggiato da `SessionQuotaService`; il completamento lo chiude e libera la quota; una partita a nome libero (senza gioco) resta senza `GameSession`, come oggi.
- [ ] Rosso; implementazione; verde; commit `feat(sessions): quota e storico anche per i giochi privati (#5315)`.

### Task A4: Riepilogo del gioco e compagni recenti

**Files:**
- Create: `.../Queries/LiveSessions/GetGamePlaySummaryQuery.cs` + gestore; DTO `GamePlaySummaryDto(ActiveSessionDto? Active, CompletedSessionDto? LastCompleted)` con `ActiveSessionDto(Guid Id, string Status, DateTime? StartedAt, int PlayerCount)` e `CompletedSessionDto(Guid Id, DateTime CompletedAt, int? DurationMinutes, IReadOnlyList<CompletedSessionPlayerDto> Players)`, `CompletedSessionPlayerDto(Guid? UserId, string DisplayName, bool IsWinner)`
- Create: `.../Queries/LiveSessions/GetRecentCompanionsQuery.cs` + gestore; DTO `RecentCompanionDto(Guid? UserId, string DisplayName, DateTime LastPlayedAt)`
- Modify: `LiveSessionEndpoints.cs`: `GET /api/v1/live-sessions/game-summary?gameId=|privateGameId=` e `GET /api/v1/live-sessions/recent-companions`
- Test: integrazione `Integration/GameManagement/GamePlaySummaryQueryTests.cs`, `RecentCompanionsQueryTests.cs`

- [ ] Riepilogo: conta le partite create dall'utente (regola della decisione 5, del 2026-12-13; prima anche quelle in cui sedeva col suo account); ignora quelle degli altri, anche con l'utente seduto; per un gioco privato di un altro utente → `404`; senza `gameId` né `privateGameId`, o con entrambi → `422` (FluentValidation); la partita in corso più recente in `Active`, con il numero dei giocatori seduti; l'ultima completata in `LastCompleted` con i giocatori in ordine di posto, il loro `UserId` e il vincitore.
- [ ] Compagni: solo dalle partite create dall'utente (decisione 6, del 2026-12-13); esclude l'utente stesso; raggruppa per `UserId` (col nome del profilo; prima era il nome dell'ultima partita) e gli ospiti per nome normalizzato (`"Marco "` e `"marco"` sono uno); ordine per ultima partita; al massimo 8; niente oltre 90 giorni; niente dalle partite create da altri, anche con l'utente seduto.
- [ ] Rosso; implementazione; verde; commit `feat(sessions): riepilogo del gioco e compagni recenti (#5315)`.

### Task B1: Client, schemi e hook

**Files:**
- Modify: `apps/web/src/lib/api/clients/liveSessionsClient.ts` (`createSession` accetta `privateGameId`, `initialPlayers`, `startImmediately`; nuovi `getGamePlaySummary(params)`, `getRecentCompanions()`), `lib/api/schemas/live-sessions.schemas.ts` (schemi zod dei due DTO nuovi)
- Create: `apps/web/src/hooks/queries/useGamePlaySummary.ts`, `useRecentCompanions.ts`, `useGameRulesStatus.ts` (da `knowledge-base/{id}/status` a `'ready'|'processing'|'missing'|'locked'`, con la regola di `kbPanelStatus`), `useGameQuestions.ts` (da `getThreadsByGame`: le ultime 3 domande dell'utente fra tutti i thread del gioco, `{ threadId, question, askedAt }`)
- Modify: `hooks/queries/useLibrary.ts` (`LibraryGameDetail.tint` da `SharedGameDetail.tint`; `useAddGameToLibrary` invalida anche `['library','detail',id]`)
- Test: un file per hook e per client; `useLibrary` (tinta mappata, invalidazione)

- [ ] `useGameRulesStatus`: `indexedDocumentCount > 0` e `readinessErrorCode` null → `ready`; documenti in lavorazione → `processing`; nessun documento → `missing`; risposta `404` → `locked`.
- [ ] `useGameQuestions`: solo i messaggi dell'utente, non cancellati né vuoti; ordine per l'istante del messaggio, dalla più recente, anche fra domande dello stesso thread; al massimo 3.
- [ ] Rosso; implementazione; verde; commit `feat(web): dati della pagina del gioco (#5315)`.

### Task C1: `GameBand` con lo stato delle regole

**Files:** Modify `components/features/game-page/GameBand.tsx` e i suoi test e la storia: `rules: GameRulesStatus` al posto di `rulesReady`; testi della pastiglia «Regole pronte», «Regole in preparazione», «Regole da caricare», «Regole: dichiara di avere il gioco».

- [ ] Test per ognuno dei quattro stati (testo, pallino); rosso; implementazione; verde; commit `feat(web): la fascia dice lo stato delle regole (#5315)`.

### Task C2: La pagina del gioco

**Files:**
- Create: `components/features/game-page/GamePage.tsx` (impaginazione: fascia, poi una colonna su telefono, due da `lg`), `GamePageSections/*.tsx` (`ActiveGameSection`, `LastPlayedSection`, `QuestionsSection`, `RulesDocumentsSection`, `HouseRulesSection`, `ToolsSection`, `InfoSection`), `game-page-model.ts` (`GamePageModel`: `kind: 'catalog'|'private'`, `id`, `title`, `tint`, `coverUrl`, `meta`, `description`, `specs`, e i link che cambiano col tipo)
- Test: un test per sezione (con dati e vuota) e uno per `GamePage` (i due pulsanti, le azioni di «Chiedi alle regole» nei quattro stati)

- [ ] «Chiedi alle regole»: `ready` porta a `/library/[id]/agent` (catalogo) o apre la chat del gioco privato di oggi (`ChatSlideOverPanel`, fino alla tappa 3); `processing` mostra l'avviso; `missing` porta al caricamento (`/library/[id]/kb`, o la sezione documenti del privato); `locked` apre `OwnershipConfirmationDialog`.
- [ ] Rosso; implementazione; verde; commit `feat(web): la pagina del gioco con la fascia (#5315)`.

### Task C3: `/library/[gameId]` e la chat a tutta pagina

**Files:**
- Modify: `app/(authenticated)/library/[gameId]/page.tsx` (monta `GamePage`; reindirizza i non posseduti a `/games/[id]` e i privati a `/library/private/[id]`; `?tab=aiChat` → `/agent`; `?play=1` apre il foglio), `library/[gameId]/agent/page.tsx` (la chat di oggi, `GameChatTab`, a tutta pagina), `library/[gameId]/toolbox/page.tsx` (→ `/library/[gameId]`)
- Delete: `game-detail-mobile.tsx`; `components/game-detail/GameDetailDesktop.tsx`, `GameTabsPanel.tsx`, `tabs/*`, `mobile/FocusedGameCard.tsx`, `mobile/GameDetailsDrawer.tsx`, `GameHero.tsx`, `entity-create-href.ts` e quello che resta senza consumatori (verificato con `git grep`), con i loro test
- Modify: `e2e/library/game-detail.spec.ts` (riscritto sulla pagina nuova)

- [ ] Test della pagina: un gioco posseduto monta `GamePage`; un gioco solo del catalogo → `router.replace('/games/<id>')`; un privato → `/library/private/<id>`; `?tab=aiChat` → `/library/<id>/agent`; `?play=1` apre il foglio; il librogame resta su `LibroGameDetailView`.
- [ ] Rosso; implementazione e cancellazioni; `git grep` dei nomi cancellati → 0 fuori dai test cancellati; verde; commit `feat(web): /library/[gameId] diventa la pagina del gioco (#5315)`.

### Task C4: La pagina del gioco privato

**Files:**
- Modify: `app/(authenticated)/library/private/[id]/page.tsx` (monta `GamePage` con il modello privato)
- Delete: `components/library/private-game-detail/PrivateGameHub.tsx`, `ActivationChecklist.tsx`, `PlayerSetupDialog.tsx` e i loro test; il caricamento in linea passa in `RulesDocumentsSection` (variante privata)

- [ ] Test: la pagina privata ha la fascia Terracotta, «Gioca adesso» abilitato anche senza PDF, il caricamento del PDF nella sezione documenti; `?play=1` apre il foglio (`GamePage sheetOpenOnMount`), poi esce dall'indirizzo con `router.replace(…, { scroll: false })` e il foglio resta aperto, come in C3. `/library/[gameId]` passa `?play=1` a `/library/private/[id]` per un id privato (C3), e ci arriva `/sessions/new?gameId=<privato>` (D2): finché C4 non lo legge, il foglio lì non si apre (revisione di C3).
- [ ] Rosso; implementazione e cancellazioni; verde; commit `feat(web): il gioco privato ha la stessa pagina (#5315)`.

### Task C5: `/games/[id]`

**Files:** Modify `components/.../GameDetailView.tsx` (posseduto → `router.replace('/library/<id>')` salvo `?vista=catalogo`; la scheda chat diventa «Aggiungi alla libreria» per chi non ha il gioco) e i suoi test; gli spec e2e che caricano un gioco posseduto su `/games/{id}` (`cross-asse-journey-3`, `a11y/game-detail`) aggiornati.

- [ ] Test: posseduto → reindirizzamento; `?vista=catalogo` → resta; non posseduto → «Aggiungi alla libreria» al posto della chat; dopo l'aggiunta, la pagina del gioco legge il dettaglio nuovo (invalidazione di B1).
- [ ] Rosso; implementazione; verde; commit `feat(web): /games/[id] rimanda alla pagina del gioco (#5315)`.

### Task D1: Il foglio «Chi gioca?»

**Files:**
- Create: `components/features/play/WhoPlaysSheet.tsx` (su telefono dal basso, da `lg` una finestra; stesso contenuto), `WhoPlaysScoring.tsx`, `who-plays.ts` (logica pura: elenco dei giocatori, dedup dei nomi, limite 10, payload della richiesta), e i test

**Interfaces:** `WhoPlaysSheet({ open, onOpenChange, game: { kind, id, title }, })`; all'avvio `liveSessions.createSession({ gameName, gameId | privateGameId, initialPlayers, startImmediately: true, scoringDimensions, dimensionUnits })` e poi `router.push('/sessions/<id>/live')`.

- [ ] Test: l'host c'è ed è fisso; un tocco su un compagno lo aggiunge con il suo `userId`, un secondo lo toglie; un ospite per nome; nomi vuoti, duplicati (senza distinzione di maiuscole) o oltre 50 caratteri rifiutati; l'undicesimo giocatore non si aggiunge; il punteggio chiuso mostra il default del toolkit, o «Punti»; «Inizia la partita» manda una sola richiesta anche con due tocchi; errore di quota → il messaggio della quota; altro errore → messaggio e nessuna navigazione; «Programma per un altro giorno» → `/game-nights/new?gameId=<id>`.
- [ ] Rosso; implementazione; verde; commit `feat(web): il foglio «Chi gioca?» (#5315)`.

### Task D2: Via i percorsi di avvio vecchi

**Files:**
- Delete: `components/session/SessionCreationWizard.tsx`, `app/(authenticated)/sessions/new/session-wizard-mobile.tsx` (e i componenti `session-wizard-*` senza altri consumatori), `GameNightWizard` con `CreateSessionStep`/`UploadRulesStep`/`SearchGameStep`/`GameKbBadge` se restano senza consumatori (`components/game-night/PlayerSetup.tsx` resta: lo usa `CampaignSetupDrawer`), `components/session/StartSessionSheet.tsx`, `app/(authenticated)/library/[gameId]/toolkit/page.tsx`, e i loro test e storie
- Modify: `app/(authenticated)/sessions/new/page.tsx` (diventa il reindirizzamento della decisione 11), `__tests__/architecture/session-link-producers.test.ts` (i produttori cambiano), gli spec e2e `game-night-journey.spec.ts` (via il test L115-220), `game-toolkit-flow.spec.ts` (via l'avvio), le baseline dei ratchet se elencano file cancellati, `docs/for-developers/frontend/site-map.md` e gli altri documenti che nominano i componenti tolti
- Modify: `app/(authenticated)/game-nights/new` (legge `?gameId` e preseleziona il gioco)

- [ ] `git grep -nE "SessionCreationWizard|SessionWizardMobile|GameNightWizard|StartSessionSheet|PlayerSetupDialog" -- apps/web/src apps/web/e2e` → 0, dichiarato nella PR.
- [ ] Test: `/sessions/new?gameId=X` → `/library/X?play=1`; `/sessions/new` → `/library`; il wizard delle serate con `?gameId` preseleziona il gioco.
- [ ] `pnpm lint:orphan-testids`, `lint:blind-tests`, `lint:orphan-specs` verdi; verde; commit `refactor(web): un solo modo di avviare una partita (#5315)`.

### Task D3: Test end-to-end dalla libreria alla partita

**Files:** Create `apps/web/e2e/flows/library-to-live-game.spec.ts` (decisione 14); delete `e2e/flows/library-to-game-happy-path.spec.ts` (scaffold tutto saltato) se il nuovo lo copre.

- [ ] Lo spec a viewport 390×844: copertina in libreria → pagina del gioco → «Gioca adesso» → aggiunge un compagno e un ospite → «Inizia la partita» → `/sessions/<id>/live`; controlla che la richiesta di creazione abbia `startImmediately: true` e i due giocatori. Gira in locale (`pnpm exec playwright test e2e/flows/library-to-live-game.spec.ts --project=mobile-chrome`); commit `test(e2e): dalla libreria alla partita (#5315)`.

### Verifica finale

- [ ] Suite: backend `Category!=Integration…` in Release (filtro di Backend Fast) più le integrazioni toccate; frontend `vitest` intero, `typecheck`, `lint`, i gate (`lint:tokens`, `lint:fidelity`, `lint:orphan-*`, `lint:blind-tests`, `lint:storybook-states`).
- [ ] Mutanti sui test nuovi (backend e frontend), dopo un commit verificato.
- [ ] Prova in locale con API e web del ramo (la seconda metà della decisione 14: lo spec di D3 ha un finto backend, e non vede l'avvio atomico con `startImmediately`, la quota, il titolo del gioco privato letto da `GetPrivateGameQuery`; la `POST /live-sessions` va fatta sull'API del ramo, per un gioco del catalogo e per uno privato senza PDF): libreria → gioco del catalogo → «Chi gioca?» con un compagno e un ospite → live; lo stesso con un gioco privato (anche senza PDF); quota esaurita; i quattro stati delle regole; `/games/[id]` di un gioco posseduto; `?tab=aiChat`. A 390×844 e 1280×860, chiaro e scuro, con le schermate nella PR. Axe in locale sulle pagine nuove (`pnpm test:a11y:e2e` non gira su `main-dev`).
- [ ] Revisione indipendente del diff; correzioni; PR verso `main-dev` con l'elenco dei pezzi tolti e i `git grep` a zero.
