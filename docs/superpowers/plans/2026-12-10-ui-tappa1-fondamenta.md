# UI tappa 1 — fondamenta: tinte del gioco, Nunito, fascia e pulsanti grandi · Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** ogni gioco ha una delle otto tinte, calcolata sul server dalla copertina e modificabile da un admin; l'app usa solo Nunito; esistono la fascia del gioco e i pulsanti grandi come componenti.

**Architecture:** una sola PR per la tappa (decisione dell'utente del 2026-12-10), verso `main-dev`, con un commit per task in quest'ordine: (1) mockup ADR-077, approvato dall'utente il 2026-12-10; (2) backend delle tinte: enum, scelta pura RGB → tinta, estrazione del colore dominante con Magick.NET, colonne sul gioco del catalogo, job che calcola e ricalcola, endpoint admin, campi nei DTO; (3) Nunito come unico carattere; (4) frontend delle tinte: token CSS con scope `data-tint`, test dei contrasti, varianti del pulsante, fascia, card admin. La tinta effettiva è `override ?? auto ?? Terracotta`; il client riceve solo il nome.

**Tech Stack:** .NET 10, EF Core + Postgres, Magick.NET 15.1.1, Quartz; Next.js 16, Tailwind 4 (`@theme inline`), Vitest, Storybook.

**Spec:** `docs/for-developers/specs/2026-12-09-ui-si-parte-dal-gioco-design.md` (§ «Stile», § «Le tappe»), issue #5305. Ricognizione: workflow `tappa1-understand` del 2026-12-10 (lettori indipendenti + scettici sulle affermazioni critiche).

## Global Constraints

- Tinte (nome · fondo · testo · pulsante primario fondo/testo), copiate dalla spec: Bosco `#2f5a3f` `#ffffff` `#ffd23f`/`#2b2b2b` · Notte `#1f3a5f` · Petrolio `#0f5e63` · Bordeaux `#6b1f2f` · Viola `#4b2a6b` · Terracotta `#9a3f1c` (tinta della casa) · Grafite `#33363b` · Sabbia `#ecdfc6` `#2b211b` `#2b211b`/`#ffffff`. Le sei scure e Grafite hanno testo `#ffffff` e primario `#ffd23f`/`#2b2b2b`.
- Pulsante secondario: fondo `#ffffff`, testo nel colore della tinta; su Sabbia testo `#2b211b`.
- Soglia: contrasto WCAG ≥ 4,5 per testo e pulsanti. Il testo della fascia è senza opacità.
- La tinta si calcola solo dalla copertina salvata nel nostro storage (chiavi), mai da `ImageUrl`/`ThumbnailUrl` (possono essere URL CDN di BGG) né dalla copertina dell'utente (ADR-059 §5).
- Il client non calcola colori: riceve il nome (`"Bosco"`), serializzato da `JsonStringEnumConverter` (`Program.cs:498-500`).
- Endpoint solo via `IMediator.Send`; eccezioni `NotFoundException`/`ConflictException`; validazione dell'enum come enum, mai `IsInEnum` su una stringa (#5037).
- Solo token semantici; niente alberi `v2/`; immagini con `src` variabile via `SafeImg`.
- Commit `tipo(scope): descrizione` ≤ 72 caratteri; mai `--no-verify`; mutanti dopo un commit verificato.

## Decisioni del builder (lasciate dal design)

1. **Scelta della tinta** (`GameTintPicker`, funzione pura su RGB, in LCh): nessuna copertina → Terracotta; `L ≥ 85` → Sabbia; giallo saturo (tono LCh 75–115° e `C ≥ 50`) → Sabbia; `C < 10` → Grafite; altrimenti la più vicina per tono LCh fra Bosco, Notte, Petrolio, Bordeaux, Viola, Terracotta. Casi fissati dai test: `#6fa35b` → Bosco, `#f4e400` → Sabbia, `#ff2d95` → Bordeaux, `#9cc9e8` (L=79) → Notte, `#3c3c3c` → Grafite, `#ffffff` → Sabbia, nessuna → Terracotta. La distanza Lab (ΔE) è scartata: manda `#9cc9e8` su Sabbia, contro il mockup `tinte.html`.
2. **Colore dominante:** guard condiviso con `WebpVariantGenerator` (formato e limite di pixel), `Resize(64,64)`, `Quantize` a 8 colori, il colore più frequente dell'istogramma.
3. **Dove sta la tinta (catalogo):** colonne `tint_auto`, `tint_source_key` (fuori dall'aggregato, come `HasKnowledgeBase`) e `tint_override` (dentro, come `IsRagPublic`) su `SharedGameEntity`; `smallint` con check constraint.
4. **Giochi privati:** nessuna colonna; `PrivateGameDto.Tint` vale sempre Terracotta. Oggi nessun codice scrive la copertina di un gioco privato (`PrivateGame.cs:191,243`), e la spec vuole Terracotta senza copertina.
5. **DTO:** `SharedGameDetailDto` (`Tint`, mai null, e `TintIsOverridden`) e `PrivateGameDto` (`Tint`). Le card in lista la ricevono nelle tappe 2 e 4.
6. **Calcolo:** un job Quartz `GameTintSweepJob` confronta `tint_source_key` con la chiave della copertina effettiva (stessa precedenza del `CoverUrlResolver`, estratta in una funzione condivisa) e ricalcola. Copre i giochi esistenti, le scritture SQL e la procedura di uscita ADR-059 §7.4. Registra il tentativo anche quando la copertina non si legge (null), non quando lo storage lancia.
7. **Modifica admin:** `PUT /api/v1/admin/shared-games/{id}/tint` con corpo `{ "tint": "Bosco" | null }` (null = torna automatica), policy `AdminOrEditorPolicy` come le copertine; card «Tinta» nella pagina admin del gioco.
8. **Sorgente unica dei valori:** il CSS (`design-tokens-canonical.css`); i test (Vitest e un test architetturale C#) lo rileggono.
9. **Token:** scope `[data-tint="<Nome>"]` con variabili `--tint-bg`, `--tint-fg`, `--tint-cta-bg`, `--tint-cta-fg`, `--tint-alt-bg`, `--tint-alt-fg`, `--tint-alt-border`, esposte in `@theme inline` come utility fisse (`bg-tint`, `text-tint-fg`, …). Fuori dai blocchi scuri: la fascia resta nella sua tinta anche in tema scuro.
10. **Pulsanti:** varianti additive `tint` e `tint-secondary` e misura `xl` di `Button`. Sul secondario di Sabbia un bordo `#2b211b` (contrasto ≥ 3 con la fascia).

## Review Focus

- Una copertina che Magick non sa leggere, o troppo grande: il job registra il tentativo e il gioco resta Terracotta; nessuna eccezione non gestita, nessun ciclo di ritentativi. → parte 2, test dell'estrattore e del job.
- Un admin sceglie una tinta, poi la copertina cambia: la scelta dell'admin resta. → parte 2, test del job con override.
- Salvataggio del gioco da altri percorsi (PUT completo, import): `tint_auto`/`tint_source_key` non vengono azzerati dal grafo staccato. → parte 2, test del repository.
- Tema scuro: la fascia resta nella sua tinta, e il resto della pagina usa i token scuri. → parte 4, test che nessuna variabile `--tint-*` sia ridichiarata nei blocchi scuri.
- Un nome di tinta nuovo o rinominato in un solo posto (CSS, zod, C#). → parte 4, test dei nomi.

---

## Parte 1 · Mockup (ADR-077)

### Task 1.1: mockup della fascia, dei pulsanti e della card admin

**Files:**
- Modify: `admin-mockups/design_files/tokens.css` (`--f-display` → Nunito; variabili delle tinte, senza prefisso `--e-`)
- Create: `admin-mockups/design_files/primitive-game-band.html`
- Create: `admin-mockups/design_files/primitive-game-band.fidelity.json` (`mockup.states` = `acceptance.states_covered` = `["default","empty"]`, `design_intent: "current"`, `designer_approved_by`/`_on` dopo l'approvazione)
- Modify: `admin-mockups/MOCKUPS_INDEX.md` (riga `component-mock`)

- [ ] Fascia nelle 8 tinte su pagina chiara e scura; una con copertina, una senza (Terracotta); i due pulsanti grandi; il secondario di Sabbia col bordo; la card admin «Tinta» con «Automatica» più gli 8 campioni. Solo variabili di `tokens.css`; la parola «BGG» non compare.
- [ ] Gate a mano in `apps/web`, con un run di controllo su `main-dev` per i conteggi già fuori baseline: `pnpm lint:fidelity`, `pnpm lint:mockup-state-naming`, `pnpm lint:tokens:mockups --strict --max-baseline 1500`, `pnpm lint:bgg-mockups --strict --max-baseline 313`.
- [ ] Approvazione dell'utente; poi `designer_approved_by`/`_on`; commit `docs(mockups): fascia del gioco e pulsanti grandi (#5305)`.

## Parte 2 · Tinte backend

### Task 2.1: `GameTint` e `GameTintPicker`

**Files:**
- Create: `apps/api/src/Api/SharedKernel/Domain/Covers/GameTint.cs` — `enum GameTint { Terracotta = 0, Bosco, Notte, Petrolio, Bordeaux, Viola, Grafite, Sabbia }`
- Create: `apps/api/src/Api/BoundedContexts/SharedGameCatalog/Domain/Services/GameTintPicker.cs` — `static GameTint Pick(Rgb? dominant)`; `readonly record struct Rgb(byte R, byte G, byte B)`
- Test: `apps/api/tests/Api.Tests/BoundedContexts/SharedGameCatalog/Domain/GameTintPickerTests.cs`

- [ ] Test `[Theory]` con i sette casi della decisione 1 (`null` → Terracotta) più i confini: `L` appena sotto e sopra 85, `C` appena sotto e sopra 10, un arancio (`#ff8c00`) → Terracotta.
- [ ] Rosso; implementazione (sRGB → lineare → XYZ D65 → Lab → LCh, regole in ordine); verde; commit `feat(catalog): scelta della tinta del gioco dal colore (#5305)`.

### Task 2.2: colore dominante con Magick.NET

**Files:**
- Create: `apps/api/src/Api/BoundedContexts/SharedGameCatalog/Infrastructure/Services/CoverImageGuard.cs` (estratto da `WebpVariantGenerator.cs:97-137,226-272`; `WebpVariantGenerator` lo usa)
- Create: `.../Infrastructure/Services/CoverDominantColorExtractor.cs` — `ICoverDominantColorExtractor.Extract(ReadOnlySpan<byte> image) : Rgb?` (null se il guard rifiuta)
- Test: `.../Infrastructure/CoverDominantColorExtractorTests.cs`

- [ ] Test con immagini sintetiche generate in Magick: tinta unita verde → `Rgb` vicino a `#6fa35b`; 80% nero + 20% giallo → nero; formato non immagine → null; immagine oltre il limite di pixel → null. I test esistenti di `WebpVariantGenerator` restano verdi.
- [ ] Rosso; implementazione; verde; commit `feat(catalog): colore dominante della copertina (#5305)`.

### Task 2.3: colonne, migration e mapping

**Files:**
- Modify: `apps/api/src/Api/Infrastructure/Entities/SharedGameCatalog/SharedGameEntity.cs`, `.../EntityConfigurations/SharedGameCatalog/SharedGameEntityConfiguration.cs` (`tint_auto`, `tint_source_key`, `tint_override`, `smallint` + check come `GameCoverAssignmentEntityConfiguration.cs:16-17`)
- Modify: `.../Domain/Aggregates/SharedGame.cs` (`TintOverride`, `SetTintOverride(GameTint?)`, costruttore di ricostituzione), `.../Infrastructure/Repositories/SharedGameRepository.cs` (mapping; `TintAuto`, `TintSourceKey` in `ColumnsNotOwnedByTheAggregate`)
- Create: migration `AddGameTint` (`dotnet ef migrations add AddGameTint`), colonne nullable, nessun dato
- Test: test di integrazione del repository: un `UpdateAsync` del gioco non azzera `tint_auto`/`tint_source_key`; `SetTintOverride` sopravvive a un giro di salvataggio.

- [ ] Rosso; implementazione; SQL della migration letto; verde; commit `feat(catalog): colonne della tinta sul gioco (#5305)`.

### Task 2.4: `GameTintSweepJob`

**Files:**
- Modify: `.../Application/Services/CoverUrlResolver.cs` — `CardCoverCandidateKeys`: le chiavi candidate della copertina **della card** (non della Hero), in ordine: ritaglio della card assegnato, base della sorgente fissata, poi PDF → BGG ri-ospitata → Wikidata, senza doppioni. Il job legge la prima che esiste.
- Create: `.../Application/Services/GameTintSweep.cs` (la firma = le candidate in fila, hash se supera 1024 caratteri; `ExecuteUpdate` di `tint_auto` e `tint_source_key`; invalidazione di dettaglio e lista) e `.../Application/Jobs/GameTintSweepJob.cs` (`[DisallowConcurrentExecution]`, lotti), registrati in `SharedGameCatalogServiceExtensions.cs` accanto al job Wikidata
- Test: integrazione su MinIO (in local storage `RetrieveRawKeyAsync` dà null)

- [ ] Test: gioco con copertina verde → `tint_auto = Bosco`, `tint_source_key` = firma; secondo giro senza cambi → nessuna lettura dallo storage; copertina cambiata → ricalcolo; copertina illeggibile o assente → `tint_source_key` scritta e `tint_auto = Terracotta`, nessun nuovo tentativo; storage che lancia → nessuna scrittura, si ritenta al giro dopo; override presente → la tinta effettiva resta l'override.
- [ ] Rosso; implementazione; verde; commit `feat(catalog): job che calcola la tinta dei giochi (#5305)`.

### Task 2.5: endpoint admin e DTO

**Files:**
- Create: `.../Application/Commands/SetGameTint/{SetGameTintCommand,SetGameTintCommandValidator,SetGameTintCommandHandler}.cs`
- Modify: `apps/api/src/Api/Routing/SharedGameCatalog/SharedGameCatalogAdminEndpoints.cs` (`MapPut("/admin/shared-games/{id:guid}/tint")`, `AdminOrEditorPolicy`)
- Modify: `.../Application/SharedGameDto.cs` (`SharedGameDetailDto.Tint`, `TintIsOverridden`), `.../Queries/GetSharedGameByIdQueryHandler.cs`; `BoundedContexts/UserLibrary/Application/DTOs/PrivateGameDto.cs` (`Tint`), `GetPrivateGameQueryHandler.cs`, `AddPrivateGameCommandHandler.cs`
- Test: endpoint (204 con tinta, 204 con null, 403 per un utente, 404 per un id assente, 400 per un nome sconosciuto); query (`Tint` = override, poi auto, poi Terracotta); cache svuotata dopo il PUT.

- [ ] Rosso; implementazione; verde; mutanti dei test della PR; revisione indipendente; commit `feat(catalog): tinta nei DTO e modifica admin (#5305)`.

## Parte 3 · Solo Nunito

### Task 3.1: via Quicksand, Chakra Petch e Inter

**Files:** `apps/web/src/styles/fonts.css`, `apps/web/src/app/layout.tsx` (preload), `apps/web/src/styles/globals.css` (regola h1–h6, `--font-heading`, `--font-display`), `apps/web/src/styles/design-tokens-canonical.css` (`--f-display`), `apps/web/src/styles/design-tokens.css`, `apps/web/tailwind.config.js`, `apps/web/src/components/rag-dashboard/rag-dashboard.css`, `apps/web/src/styles/agent-typography.css`, `apps/web/src/components/agent/agent-theme-styles.ts`, i letterali `font-[Quicksand]` e simili, le classi morte `font-quicksand`/`font-nunito`/`font-display`, `apps/web/src/proxy.ts` (voce Google Fonts della CSP, se resta senza usi).

- [ ] Test: un test Vitest legge i CSS di `src/styles` e asserisce che non compaiono `Quicksand`, `Chakra Petch`, `Inter` (come famiglia) né `fonts.googleapis.com`; una regola ESLint vieta `font-quicksand` e `font-[Quicksand…]`.
- [ ] Rosso; sostituzioni; `git grep -nE "Quicksand|Chakra Petch|font-quicksand" -- apps/web/src` → 0 dichiarato nella PR; storie e snapshot di Storybook rigenerati; selettori dei test che usavano le classi morte riscritti sul ruolo o sul testo.
- [ ] Prova in locale nel browser del PC: titoli in Nunito a 390×844 e a desktop, chiaro e scuro. Commit `refactor(web): Nunito come unico carattere (#5305)`.

## Parte 4 · Tinte frontend

### Task 4.1: token e test dei contrasti

**Files:**
- Modify: `apps/web/src/styles/design-tokens-canonical.css` (otto blocchi `[data-tint="…"]`), `apps/web/src/styles/globals.css` (`@theme inline`: `--color-tint`, `--color-tint-fg`, `--color-tint-cta`, `--color-tint-cta-fg`, `--color-tint-alt`, `--color-tint-alt-fg`, `--color-tint-alt-border`)
- Create: `apps/web/src/__tests__/styles/game-tints-contrast.test.ts` (legge il CSS; `src/test-utils/wcag.ts`), `apps/web/src/__tests__/styles/game-tint-names.test.ts`
- Create (C#): `apps/api/tests/Api.Tests/Architecture/GameTintCssMirrorTests.cs` (gli hex dei fondi in C# coincidono con il CSS, sul modello di `FrontendModelRoutingMirrorTests.cs`)

- [ ] Asserzioni: esattamente le otto tinte della spec; testo/fondo e primario ≥ 4,5; bordo del secondario contro la fascia ≥ 3; nessuna `--tint-*` nei blocchi scuri; nomi uguali fra CSS, enum zod, enum C#.
- [ ] Rosso; token; verde; commit `feat(web): le otto tinte del gioco come token (#5305)`.

### Task 4.2: pulsanti, scope e fascia

**Files:**
- Modify: `apps/web/src/components/ui/primitives/button.tsx` (varianti `tint`, `tint-secondary`, misura `xl`), `apps/web/src/components/ui/__tests__/Button.test.tsx`, storia del pulsante
- Create: `apps/web/src/components/ui/game-tint/{GameTintScope.tsx,game-tint.ts,index.ts}` (enum zod `GameTint`; `GameTintScope` imposta `data-tint`; cartella nella lista `local/no-hardcoded-hex` di `eslint.config.mjs`)
- Create: `apps/web/src/components/features/game-page/GameBand.tsx` + storia con le 8 tinte in chiaro e scuro + test (titolo, meta, copertina via `SafeImg`, senza copertina, i due pulsanti)
- Modify: `apps/web/src/lib/api/schemas/shared-games.schemas.ts`, `private-games.schemas.ts` (campo `tint`, con default Terracotta per le risposte vecchie in cache)

- [ ] Rosso; implementazione; verde; commit `feat(web): fascia del gioco e pulsanti grandi (#5305)`.

### Task 4.3: card admin «Tinta»

**Files:** `apps/web/src/app/admin/(dashboard)/shared-games/[id]/client.tsx` (card nella colonna destra, `ui/primitives/radio-group.tsx`), `apps/web/src/lib/api/clients/sharedGamesClient.ts` (`setTint(id, tint | null)`), test della card.

- [ ] Test: «Automatica» selezionata quando `tintIsOverridden` è falso; scegliere Bosco chiama `setTint(id, 'Bosco')`; «Automatica» chiama `setTint(id, null)`; errore mostrato senza cambiare la selezione.
- [ ] Rosso; implementazione; verde; mutanti; prova in locale nel browser del PC (pagina admin e storia della fascia, 390×844 e desktop, chiaro e scuro); revisione indipendente; commit `feat(admin): scelta della tinta del gioco (#5305)`.
