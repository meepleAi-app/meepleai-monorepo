# MeepleAI Monorepo - Developer Guide

**AI board game assistant: RAG, multi-agent, living docs**

> Operational guide (rules + current state). Resolved history and shipped-implementation
> diaries live in [`docs/for-claude/claude-md-history.md`](./docs/for-claude/claude-md-history.md).

## Quick Reference

| Task | Command | Dir |
|------|---------|-----|
| Start Dev (full) | `make dev` | `infra/` |
| Start Dev (core) | `make dev-core` | `infra/` |
| Dev from Snapshot | `make dev-from-snapshot` | `infra/` — [guide](./docs/for-developers/workflows/snapshot-seed-workflow.md) |
| Bake Snapshot | `make seed-index` | `infra/` — raro, indicizza tutti i PDF |
| Integration | `make tunnel && make integration` | `infra/` — **Git Bash only (Windows)** — ⏸ sospeso, vedi sotto |
| Deploy Staging | `make staging` | `infra/` (on server) — ⏸ sospeso, vedi sotto |
| Game Reset (#1320) | `make game-reset-help` | `infra/` — [spec](./docs/for-developers/specs/2026-05-19-game-entity-reset.md) |
| Setup Secrets | `make secrets-setup && make secrets-sync` | `infra/` — decifra i segreti del repo, serve la chiave age ([ADR-099](./docs/for-claude/architecture/adr/adr-099-secrets-sops-age-in-repo.md)) |
| Stop / Logs | `make dev-down` / `make logs s=api` | `infra/` |
| All commands | `make help` | `infra/` |
| Start API (no Docker) | `dotnet run` | `apps/api/src/Api/` |
| Start Web (no Docker) | `pnpm dev` | `apps/web/` |
| Migration | `dotnet ef migrations add Name` | `apps/api/src/Api/` |
| API Docs | http://localhost:8080/scalar/v1 | Browser |

> ⏸ **Nessun server staging dal 2026-10-15** ([#4428](https://github.com/meepleAi-app/meepleai-monorepo/issues/4428)). `make staging` e `make tunnel && make integration` hanno bisogno di quell'host e oggi non funzionano. I segreti non ne dipendono più: sono cifrati nel repository e `make secrets-sync` li decifra con la chiave age (ADR-099). I workflow `deploy-staging.yml` e `title-health-staging.yml` sono **disattivati**, non rimossi: al ritorno di un server, prima di `gh workflow enable <file>`, fissa la chiave host al posto di `StrictHostKeyChecking=no` (vedi #4428). Il server Hetzner è stato chiuso, e dal 2026-11-29 è **disattivato** anche `security-audit-staging.yml`, la scansione giornaliera delle porte di `204.168.135.69`: quell'indirizzo non è più nostro, e continuare a scansionarlo vorrebbe dire sondare un host altrui (#5071). Per riattivarlo su un server nuovo, cambia il bersaglio predefinito e fai fallire il controllo quando la porta ammessa non risponde: oggi un host spento dà `PASS`. Anche `test-performance.yml` (K6 e Lighthouse CI) è **disattivato** dal 2026-11-15, per decisione dell'utente: i test di performance aspettano il rilascio in staging. Si riattiva con `gh workflow enable test-performance.yml`; cosa misura e com'è stato provato è in #4978, #5023 e #5025. Un «verifica su staging» in una DoD va scritto sotto condizione, non come arretrato.

### Windows Notes

- **Docker commands**: always use `pwsh -c "docker logs meepleai-api --tail=50"` — piping in bash breaks
- **Integration scripts**: run in **Git Bash** (not PowerShell/CMD). Requires SSH key `~/.ssh/meepleai-staging`

### Invite-only Registration

Controlled at runtime via admin toggle (`/admin/config` → General → Registration Mode), backed by `RegistrationMode` config (DB-persisted). When `publicRegistrationEnabled=false`, `/register` shows the request-access popup (`RequestAccessForm`) instead of the standard form. No env var, no redeploy.

## Stack

**Backend** (.NET 10): ASP.NET Minimal APIs + MediatR | PostgreSQL 16 + EF Core (pgvector) + Redis | FluentValidation | xUnit + Testcontainers

**Frontend** (Next.js 16): App Router + React 19 | Tailwind 4 + shadcn/ui | Zustand + React Query | Vitest + Playwright

**AI** (Python): sentence-transformers | cross-encoder | Unstructured | SmolDocling

**Core Features**: RAG (hybrid retrieval) | Multi-agent AI | PDF processing (OCR) | Community game catalog | SSE streaming + SignalR live sessions | CQRS pattern

## Architecture

### 🔴 CQRS Pattern (CRITICAL)

**Rule**: Endpoints use ONLY `IMediator.Send()` — ZERO direct service injection

```csharp
// ✅ CORRECT
app.MapPost("/api/v1/auth/register", async (RegisterCommand cmd, IMediator m) =>
    Results.Ok(await m.Send(cmd)));

// ❌ FORBIDDEN
app.MapPost("/api/v1/auth/register", async (RegisterCommand cmd, IAuthService svc) => ...);
```

### DDD Bounded Contexts (20)

`apps/api/src/Api/BoundedContexts/` — **Layers**: Domain → Application (commands/queries) → Infrastructure

| Context | Responsibility |
|---------|---------------|
| Administration | Users, roles, analytics |
| AgentMemory | House rules, memory notes, play-group memory and stats |
| Authentication | Auth flows, sessions, OAuth, 2FA |
| BusinessSimulations | Ledger entries, cost scenarios, resource forecasts |
| DatabaseSync | DB migrations, tunnel management, sync ops |
| DocumentProcessing | PDF upload, extraction, chunking |
| EntityRelationships | Cross-entity links (EntityLink aggregates) |
| GameManagement | Catalog, sessions, FAQs, specs, game books (multi-role 1..N per game) |
| GameToolbox | Card decks, phases, session tool templates |
| GameToolkit | AI toolkit generation, KB-based suggestions |
| Gamification | Achievements, badges, leaderboards |
| KbQuality | RAG/KB evaluation, cost budgets, quality metrics |
| KnowledgeBase | RAG, AI agents, chat, vector search |
| SecurityAudit | Security audit logging (audit events, audit log) |
| SessionTracking | Session notes, scoring, activity tracking |
| SharedGameCatalog | Community DB w/ soft-delete |
| SystemConfiguration | Runtime config, flags |
| Testing | Test-support endpoints (seed/cleanup test entities) |
| UserLibrary | Collections, wishlist, history |
| UserNotifications | Alerts, email, push |

### Key Data Patterns

| Pattern | Implementation |
|---------|---------------|
| **Soft Delete** | `IsDeleted` + `DeletedAt` + `HasQueryFilter(e => !e.IsDeleted)` |
| **Audit** | `CreatedAt`, `UpdatedAt`, `CreatedBy`, `UpdatedBy` |
| **Concurrency** | Postgres `xmin` system column (EF-backed, no client RowVersion) — see ADR-060 |

### DDD Rules

- ✅ Entities: private setters + factory methods · Value Objects: immutable, validation in factory
- ✅ Repos: interfaces in Domain, implementation in Infrastructure
- ❌ Domain services directly in endpoints · Shared models between commands/queries · Direct service injection (use MediatR)

## Development

### Quick Start

```bash
cd apps/api/src/Api && dotnet restore
cd ../../../web && pnpm install
cd ../../infra && make secrets-setup && make secrets-sync
cd ../apps/web && cp .env.development.example .env.local
cd ../../infra && make dev        # All services (make dev-core = no AI/monitoring)
```

### Secret Management

`.secret` files in `infra/secrets/` — single flat directory, gitignored. **Source of truth: the encrypted copies in `infra/secrets/sops/<name>.secret.enc`** (SOPS + age, [ADR-099](./docs/for-claude/architecture/adr/adr-099-secrets-sops-age-in-repo.md)). Staging no longer is.

| Command | Purpose |
|---------|---------|
| `make secrets-setup` | Generate placeholders from `.example` templates |
| `make secrets-sync` | Decrypt `sops/*.secret.enc` into `*.secret`. Refuses to overwrite a local file that differs (`secrets-sops.sh decrypt --force <name>`); replaces placeholders |
| `make secrets-encrypt` | Encrypt the local `*.secret` that changed into `sops/` — then **commit** the `.secret.enc` |
| `make secrets-status` | Aligned / different / local-only / encrypted-only, per secret |

Needs `sops` and `age` (`winget install FiloSottile.age SecretsOPerationS.SOPS`) and the age private key at `%AppData%\sops\age\keys.txt` (Linux: `~/.config/sops/age/keys.txt`, or `SOPS_AGE_KEY_FILE`). The key is the one critical secret: two copies (password manager + offline), never in the repo. If it leaks, **rotate the secrets** — a new key alone does not protect values already in git history.

**Rule**: Never commit plaintext `.secret` files — the pre-commit hook and `dev-fast` reject them, and reject any non-encrypted value under `infra/secrets/sops/`. Only `.secret.example` templates and `.secret.enc` files are committed. CI keeps using placeholders: it has no key.

**S3 Storage**: Factory pattern via `STORAGE_PROVIDER` env var (`local` default, `s3` for R2/AWS/MinIO). Config in `infra/secrets/storage.secret` — see [Operations Manual](./docs/for-developers/operations/operations-manual.md).

### Git Workflow

> Full rationale in [ADR-054 — DevOps Multi-Branch Strategy](./docs/for-claude/architecture/adr/adr-054-devops-multi-branch-strategy.md). Tracking epic [#842](https://github.com/meepleAi-app/meepleai-monorepo/issues/842).

**Branches**: `main-dev` (dev) | `main-staging` (release) | `main` (prod) | `feature/issue-{n}-{desc}`

**🔴 PR Target Rule**: feature branches MUST merge to their parent branch (typically `main-dev`). Auto-delete on merge is enabled repo-wide.

```bash
git checkout main-dev && git pull
git checkout -b feature/issue-123-desc
git config branch.feature/issue-123-desc.parent main-dev
# work → commit → test → push → PR to main-dev
```

**🔴 Branch Hygiene Rule** (#806): ALWAYS switch to the parent branch BEFORE `git checkout -b`. Never branch while HEAD is on another in-progress `feature/*` — it absorbs that branch's commits into your ancestry (common in concurrent multi-terminal / AI sessions). Pre-creation check:

```bash
git branch --show-current  # MUST print main-dev or main (if feature/… → STOP, checkout main-dev first)
git status                 # MUST be clean
git pull --ff-only         # MUST succeed
```

See [CONTRIBUTING.md § Branch Hygiene](./CONTRIBUTING.md#-branch-hygiene--before-creating-a-feature-branch) for recovery via `git rebase --onto`.

**Release** (`main-dev → main-staging → main`): [release-promotion.md](./docs/for-developers/workflows/release-promotion.md) — `release/*` branches created via API, merge commit, CI read by **test names** against a `main-dev` control run, merge on `main` with the account that has the permissions. Contract migrations (`DROP TABLE`/`DROP COLUMN`) wait for the release that removed the code reading them.

**Commits**: `feat|fix|docs|refactor|test|chore(scope): description`

### Feature Development Flow

```
1. Domain:       Game.MarkAsPlayed() { PlayCount++; }
2. Application:  MarkGameAsPlayedCommand + Validator + Handler
3. Endpoint:     app.MapPut("/games/{id}/mark-played", async (Guid id, IMediator m) => ...)
4. Tests:        Unit (domain) + Integration (DB) + E2E (HTTP)
```

### Migrations

```bash
cd apps/api/src/Api
dotnet ef migrations add DescriptiveName && dotnet ef database update
```

Review SQL, test dev first, never delete old migrations.

## Code Standards

### C# Backend

**Naming**: PascalCase (public) | `_camelCase` (private) | `I` prefix (interfaces)

- **Entity**: private setters + factory method (`Game.Create()`)
- **Value Object**: immutable record + validation in factory (`Email.Create()`)
- **Exception**: domain-specific (`GameNotFoundException`)

### TypeScript Frontend

**Naming**: PascalCase (components/types) | camelCase (functions/vars) | UPPER_SNAKE_CASE (constants)

- **Component**: typed props + explicit `JSX.Element` return · **Store**: Zustand with TS interface

*Full examples: [docs/for-developers/workflows/README.md](./docs/for-developers/workflows/README.md)*

### Card Components

Use `MeepleCard` for all entity displays — **never** the deprecated `GameCard`/`PlayerCard`.

```tsx
import { MeepleCard } from '@/components/ui/data-display/meeple-card';
<MeepleCard entity="game" variant="grid" title={game.title} subtitle={game.publisher}
  imageUrl={game.imageUrl} rating={game.averageRating} ratingMax={10} />
```

Entity types (10, `MeepleEntityType`): `game` · `player` · `session` · `agent` · `kb` · `chat` · `event` · `toolkit` · `tool` · `gameNightEvent`. Variants (6): `grid` (default) · `list` · `compact` · `featured` · `hero` · `focus`. Docs: [meeple-card-design-tokens.md](./docs/for-developers/frontend/meeple-card-design-tokens.md).

> `MeepleCard` is one of **three parallel card families** — see also `ui/shared-games/meeple-card-game.tsx` (`MeepleCardGame`) and `ui/data-display/extra-meeple-card/` (detail/drawer). Consolidation debt tracked in the [MeepleCard/CSS drift audit](./docs/for-developers/audits/2026-07-12-meeplecard-css-drift-audit.md).

### Design System & Tokens

Canonical paths: feature compositions → `apps/web/src/components/features/<feature>/`; primitives → `apps/web/src/components/ui/<primitive>/`. The legacy `components/v2/**` and `ui/v2/**` trees are empty — **do not re-introduce them**.

Theming uses `[data-theme="light|dark"]` (next-themes applies both `class="dark"` AND `data-theme`). **Default is light** (cream `#f7f3ee`).

When writing components:
- ✅ Semantic tokens: `bg-background`, `bg-card`, `bg-muted`, `text-foreground`, `text-muted-foreground`, `border-border`, `border-border-strong`.
- ✅ Entity utilities: `bg-entity-game`, `text-entity-session`, `ring-entity-event/30`, etc.
- ❌ Forbidden by ESLint `local/no-hardcoded-color-utility` (**error**): `bg-white`, `bg-slate-*`, `text-gray-*`, `border-zinc-*`, full neutral palette.
- Exemption: `text-white`/`border-white`/`ring-white` allowed when the same className declares a colored bg (gradient, hue palette, arbitrary `bg-[hsl(…)]`, semantic `bg-primary/secondary/accent`) — the mockup `.e-bg` pattern.
- Not on an entity colour (`bg-entity-*`, `bg-[hsl(var(--c-<entity>))]`): there the ink is `text-on-entity`, white in light and the page background in dark, because white falls to 1.79–3.26:1 in the dark theme. The hover is a ring (`hover:ring-2 hover:ring-entity-x/40`), never `/90`, `opacity` or `brightness`. On `--c-danger` use `bg-destructive text-destructive-foreground` (#4562; ESLint `onEntity` plus `on-entity-ink-4562.test.ts`).

Active anti-drift gates (all blocking in CI): `pnpm lint:tokens` · `lint:tokens:mockups` · `lint:fidelity` · `mockup-annotations:audit` · `lint:bgg` / `lint:bgg-mockups`. Background + completed migrations (De-versioning, Token Canonicalization, Visual Gate removal, DS-17 pattern history): [claude-md-history.md](./docs/for-claude/claude-md-history.md).

## Testing

### Backend (Target: 90%+) — 930+ classes | 13,134+ tests

```bash
cd apps/api/src/Api
dotnet test                                           # All
dotnet test --filter "Category=Unit"                  # Unit only
dotnet test --filter "BoundedContext=GameManagement"  # By context
dotnet test /p:CollectCoverage=true                   # With coverage
```

Patterns: [backend-testing-patterns.md](./docs/for-developers/testing/backend/backend-testing-patterns.md). Suite layout: [tests/README.md](./tests/README.md).

### Frontend (Target: 85%+)

```bash
cd apps/web
pnpm test && pnpm test:coverage   # Unit (Vitest)
pnpm test:e2e                     # E2E (Playwright)
pnpm typecheck && pnpm lint       # Quality
```

## Project Structure

```
apps/
├── api/src/Api/          # .NET 10: BoundedContexts/, Routing/, Infrastructure/
├── web/                  # Next.js: src/app/, components/, lib/, __tests__/
├── embedding-service/    # Python: embeddings
├── reranker-service/     # Python: reranking
└── {smoldocling,unstructured}-service/  # Python: PDF/docs
docs/                     # for-users / for-developers / for-claude (adr/, history)
infra/                    # docker-compose, Makefile, secrets/, monitoring/, scripts/
tests/                    # Api.Tests, k6, api-smoke, llm-eval, fixtures — see tests/README.md
.github/workflows/        # CI/CD pipelines
```

## Troubleshooting

| Issue | Solution |
|-------|----------|
| Missing secrets | `cd infra && make secrets-setup && make secrets-sync` |
| DB connection | `docker compose logs postgres && dotnet ef database update` |
| Build fails (FE) | `rm -rf .next && pnpm build` |
| Build fails (BE) | `dotnet clean && dotnet build` |
| Testhost blocking | `powershell -File tools/cleanup/cleanup-test-processes.ps1 -TestHostOnly` (this checkout's testhost only), or `taskkill //PID <PID> //F` after reading its command line. **Never by image name**: it aborts other sessions' test runs (#4310) |
| Hooks not running in a worktree, or running another checkout's copy | `git config --get core.hooksPath` must print `.husky` (relative: each worktree runs its own hooks). `pnpm install` in `apps/web` sets it; by hand: `git config core.hooksPath .husky`. **Never `npx husky`**: it repoints git at `.husky/_`, which exists in one checkout only (#4316) — [CONTRIBUTING § Git hooks](./CONTRIBUTING.md#git-hooks) |
| Port conflict | `netstat -ano \| findstr :8080` → `taskkill /PID <PID> /F` |
| Snapshot drift | `make seed-index` (rigenera) or `make dev` (fallback) — [workflow](./docs/for-developers/workflows/snapshot-seed-workflow.md#compat-gate--exit-codes) |
| Full ops reference | [operations-manual.md](./docs/for-developers/operations/operations-manual.md) |

## Known Flaky Tests

**Baseline currently clean** (0 known failures on `main-dev`). Resolved-triage history (#1349 → #1422 → #1887 → #2270 → #2266): [claude-md-history.md](./docs/for-claude/claude-md-history.md#known-flaky-tests--resolved-history).

**Intermittenti noti**: nessuno. `AdvancedFilterPanel > Reset Button` è rimasto qui senza una causa finché il dettaglio dell'asserzione mancava: alla prima occorrenza (shard 3/4 di [#4129](https://github.com/meepleAi-app/meepleai-monorepo/pull/4129)) il rerun aveva **sovrascritto il log del job**. Alla seconda (#4318) il log salvato prima di rilanciare ha dato lo scarto, e la causa era nel test ([#4324](https://github.com/meepleAi-app/meepleai-monorepo/issues/4324)): aspettava che «Resetta» fosse *nel documento* e lo premeva mentre era ancora `disabled`, quindi il clic cadeva nel vuoto. Due regole che restano: **salva il log su file prima di rilanciare**; e prima di un clic aspetta lo stato che ti serve (`toBeEnabled`), non la presenza (`toBeInTheDocument`). (#3711 chiusa.)

⚠️ **Dal 2026-10-19 al 2026-11-19 i runner cambiano immagine un po' alla volta** ([#4465](https://github.com/meepleAi-app/meepleai-monorepo/issues/4465), [actions/runner-images#14748](https://github.com/actions/runner-images/issues/14748)): `ubuntu-latest` passa da Ubuntu 24.04 a 26.04, e in questa finestra lo stesso workflow può girare su un'immagine in un run e sull'altra nel successivo. Un job rosso che torna verde al rerun sullo stesso SHA può aver cambiato immagine: controllalo prima di classificarlo come flaky.

```bash
gh run view --job <job_id> --log | grep -A1 -m1 'Image: '   # Image: ubuntu-26.04 / Version: …
```

Non `grep -m2 -E 'Image: |Version: '`: la prima riga `Version:` del log è quella dell'agente di provisioning, non dell'immagine. La prova di #4465 (stesso `main-dev` sulle due immagini: `dev-fast`, `dev-async`, `security-scan`, `prometheus-rules-gate` ed E2E con Docker Compose e Chromium) non ha trovato differenze, né negli esiti né nei nomi dei test falliti. Un difetto che compare solo su 26.04 è quindi nuovo: aprilo come issue con il confronto delle due immagini. Per riportare un job su 24.04 mentre lo si corregge: `runs-on: ubuntu-24.04`, con un commento che nomina la issue. Dopo il 2026-11-19 questo paragrafo si toglie.

🔴 **Un `ReferenceError: window is not defined` in fondo a uno shard NON è per forza flakiness dell'harness, e per mesi l'abbiamo trattato come tale.** Il sintomo è sempre lo stesso — job rosso, **zero test falliti**, `Errors 1 error`, un blocco `Unhandled Rejection` — ma le cause sono almeno tre, e la terza stava nel codice di produzione:

| stack | causa | esito |
|---|---|---|
| `httpClient.ts` / `retryPolicy.ts` (`validateResponse` → `withRetry`) | promise con retry che rejecta dopo il teardown jsdom | flaky dell'harness, rerun |
| `EnvironmentTeardownError: Closing rpc while "onUserConsoleLog" was pending` | un `console.log` in volo mentre l'rpc del worker si chiude | flaky dell'harness, rerun |
| `resolveUpdatePriority` → `dispatchSetState` → `onClose` → `handleConfirm` | **difetto vero** ([#4132](https://github.com/meepleAi-app/meepleai-monorepo/issues/4132)): `AdminConfirmationDialog.handleConfirm` chiamava `onClose()` dopo `await onConfirm()` senza guardia di mount, e quel prop è il setter di stato dell'host | corretto |

Lo stack nominava file, riga e componente. La regola «0 assertion rosse ⇒ non è una regressione del tuo diff» resta valida come **classificazione**, ma non autorizza a non leggerlo.

⚠️ Le trappole che questo caso ha messo in chiaro, e che valgono per ogni fix di questa forma:

- **Il sintomo di shard non è riproducibile in isolamento.** Serve che lo smantellamento di jsdom cada nella finestra fra lo smontaggio dell'albero e la risoluzione della promise. Ciò che si dimostra in locale è il **contratto** — un test rosso prima del fix — non il sintomo. E riprodurre in locale il comando esatto della CI (`pnpm exec vitest run --shard 3/4`) **non** riproduce lo shard della CI: produce un suo falso positivo, perché condivide il processo fra i file (osservato: un test diverso da quello rosso in CI, entrambi verdi in isolamento).
- **Un doppio senza stato non esercita il difetto.** Il test di regressione di PR #2428 ricreava lo scenario corretto e non poteva vederlo: `onClose` era un `vi.fn()` nudo, quindi nessun update React partiva, e le asserzioni erano su `console.error` e `unhandledrejection` — nessuna delle due scatta mentre `window` esiste, perché React 19 non avvisa più su setState dopo unmount. Asserisci il **contratto osservabile sul doppio**, e in **entrambe** le direzioni: che il callback non parta dopo l'unmount, e che parta a componente montato. Senza la seconda, la guardia può rompere in silenzio gli host che contano su quel callback.
- **Contare le letture di `window.event` non è contare i `setState`.** Dove il setter è stato locale e non c'è un doppio su cui asserire (il login, [#4300](https://github.com/meepleAi-app/meepleai-monorepo/pull/4300)), il rilevatore possibile è un getter su `window.event` installato dopo lo smontaggio. Ma React lo legge anche per conto suo — nel compito dello scheduler che svuota gli effetti passivi di un commit avvenuto a pagina ancora **montata** — e la prima stesura, che asseriva «zero letture», è uscita rossa su un diff che il login non lo toccava (shard 1/4 di [#4304](https://github.com/meepleAi-app/meepleai-monorepo/pull/4304)). Vanno contate solo le letture con il codice dell'app nello stack, e il rilevatore si tiene onesto con due test suoi, uno per direzione: la forma è `watchReadsOfWindowEvent` in `login/__tests__/_content.test.tsx`. Il criterio ha un limite misurato: non vede un setter passato direttamente a qualcosa che nessuna funzione dell'app attende (`void promise.then(setX)`, `setTimeout(setX)`), e lì darebbe un verde per niente. Il commit a ridosso dello smontaggio lo produceva il test stesso, con un `fireEvent.submit` in aggiunta all'invio automatico del campo: un evento sintetico in più del necessario apre un flusso asincrono che nessuna asserzione aspetta.

La stessa forma — callback prop invocato entro poche righe dopo un `await`, senza guardia di mount — ricorre in parecchi altri componenti: censimento e criterio di intervento in [#4134](https://github.com/meepleAi-app/meepleai-monorepo/issues/4134). Non vanno cambiati preventivamente: si correggono su avvistamento.

**Skippati con tracciamento** ([#4016](https://github.com/meepleAi-app/meepleai-monorepo/issues/4016), dal 2026-10-02): `StoreAsync_ValidFile_ReturnsSuccessWithFileId` e `GetPresignedDownloadUrlAsync_AfterStore_ReturnsValidUrl` (`S3BlobStorageIntegrationTests`), `BggCover_Uploaded_ResolvesViaRawKeyNoSuffix_And200` e `PdfCover_Uploaded_ResolvesViaPreviewSuffix_And200` (`CoverR2ConventionIntegrationTests`). Non sono flaky: non passavano mai, e fino a #3978 **nessuno lo sapeva** perché `minio/minio:latest` era sparita da Docker Hub e il `catch` intorno a `StartAsync` faceva saltare l'intera suite. Riportata l'immagine al mirror GHCR, le due suite girano e il resto dei loro test passa: le tre cause residue (`DisablePayloadSigning` hardcoded nelle pipeline cover — #3846 incompleto · presign SigV2 contro SigV4 atteso · prefisso `pdfs/` contro `pdf_uploads/`) sono in #4016.

> ⚠️ Correzione del 2026-10-02 a una prima versione di questa riga, che diceva «il motivo lo scriveva una `Console.WriteLine` che xUnit non mostra», cioè che i test saltavano **in silenzio**. **Falso**: quelle suite usavano già `Assert.Skip("S3 storage tests require Docker or TEST_S3_ENDPOINT…")`, quindi comparivano come `Skipped` con un motivo. I difetti veri sono due, e sono più istruttivi. (1) Il motivo era **generico e fuorviante**: diceva «richiede Docker» mentre Docker c'era, e la causa vera — l'immagine irraggiungibile — finiva solo nella `Console.WriteLine` del `catch`, che xUnit davvero non mostra. Un motivo di salto generico spiega l'assenza con la causa sbagliata e chiude l'indagine prima che inizi. (2) Lo skip era **osservabile ma non osservato**: nel run `dev-async` 36997819474 i tre shard riportavano `Skipped` 45, 11 e 8, e sedici salti in più su quel fondo non spostano nulla che qualcuno conti. Lezione riusabile: rendere un salto visibile non basta se i salti non hanno una baseline come i fallimenti — vedi [la spec dei livelli di dipendenza](./docs/for-developers/specs/2026-10-02-test-dependency-tiers-and-observable-skips.md).

Prima di rilassare la soglia — o di allargare l'attesa — di un test di timing, stabilisci **perché** la misura scende: potrebbe segnalare un difetto vero. È andata così in [#3686](https://github.com/meepleAi-app/meepleai-monorepo/issues/3686): `DurationTracking_MultipleStageFallback_RecordsCumulativeTime` falliva 1 volta su 2 sullo stesso SHA perché `EnhancedPdfProcessingOrchestrator` fermava il cronometro **prima** dello stage 3 di fallback — il nominale era 100 ms contro una soglia `>= 100`, margine zero. Corretta la misura, la soglia è stata **alzata** a 200.

In [#3711](https://github.com/meepleAi-app/meepleai-monorepo/issues/3711) la stessa domanda ha avuto risposta opposta, e vale come precedente: `SubscribeAsync` è un `IAsyncEnumerable` **lazy**, quindi `pool.TryAdd` non gira all'invocazione ma alla prima `MoveNextAsync` del consumer — un istante deciso dal thread pool, che il `Task.Delay(50)` del test provava a indovinare. Il servizio era corretto (la consegna è garantita solo dopo la registrazione; il resto lo copre Last-Event-ID + replay), quindi il fix è stato **sincronizzare** sullo stato osservabile (`GetConnectionCount`) invece di attendere. Regola pratica: davanti a un'attesa fissa in un test, cerca prima l'osservabile su cui sincronizzarti — allargare il delay è la sconfitta, non il fix.

🔴 **Terzo precedente, e risponde alla domanda che gli altri due lasciano aperta: cosa fare quando il «perché» è già stabilito e il margine è già stato allargato una volta.** [#3601](https://github.com/meepleAi-app/meepleai-monorepo/issues/3601) (`T3-AC-2`, timeout per chunk dello streaming) era stata chiusa il 2026-08-07 portando il margine da 120 ms a 975 per chunk — 40× la deadline invece di 2,5× — e il commento nel test dichiarava onestamente il limite: «*does not make it impossible, the deadline is still real wall-clock*». È tornata rossa il 2026-10-04. **Il carico contro cui quel test gareggiava era la suite stessa**, cresciuta da 21.365 a 23.680 test nel frattempo: un margine assoluto compra tempo in proporzione inversa alla crescita della suite, quindi la ricomparsa non era sfortuna ma la scadenza della mitigazione, e ogni PR che aggiunge test unit l'avvicinava. Il fix è stato rendere la deadline **virtuale** (`TimeProvider` iniettato nell'handler, `CancellationTokenSource(delay, timeProvider)` + `CancelAfter`; contratto del framework fissato in `CancellationTokenSourceTimeProviderContractTests`, perché se cambiasse la deadline tornerebbe al wall-clock in silenzio). Da ~4 s di sonno reale a 234 ms per la classe. ⚠️ Un test con orologio finto può passare **per niente**: la prima stesura restava verde anche perturbando l'handler, perché non asseriva che il caso si verificasse — serve l'asserzione che il tempo virtuale accumulato ha davvero superato una deadline. Verifica sempre per perturbazione, non per «passa».

🔴 **Quarto precedente: la soglia misura una prestazione vera, e l'orologio finto non si applica.** [#4274](https://github.com/meepleAi-app/meepleai-monorepo/issues/4274): `PiiDetectorTests.Scan_LargeTextPerformance` asseriva `ScanDuration < 50 ms` su **una** scansione, la prima del test. Soglia già allargata da 5 a 50 ms in `cdb49d4f5`, di nuovo rossa su #4269. Qui non c'è una deadline del prodotto da rendere virtuale: la cosa sotto test *è* il tempo reale. Il difetto stava nel **campione**: la prima scansione del processo costa 12–21 ms, a regime 0,13 (Release, macchina di sviluppo), quindi il test misurava soprattutto l'avvio a freddo, in gara col resto della suite. Il fix è lo **stimatore**, non la soglia: una chiamata di riscaldamento fuori dalla misura, poi il **minimo** di più campioni (`TestHelpers/BestDuration`, contratto in `BestDurationTests`). Il minimo scarta lo stallo di un campione e l'avvio a freddo, e un codice diventato lento è lento su ogni campione: perturbando `Scan` con 60 ms fissi falliscono entrambi i test. La soglia è rimasta 50. ⚠️ Non spostare un test così in `Category=Performance` per toglierlo dal gate: nessun workflow la esegue (`grep -rn "Category=Performance" .github/workflows/` → 0), quindi sparirebbe in silenzio. ⚠️ Lo sforamento **non** si è riprodotto in locale saturando la CPU con processi esterni: la diagnosi poggia sulla distribuzione misurata, non su una riproduzione. E di quanto avesse sforato in CI non lo sa nessuno: il gate girava con il solo `--verbosity quiet`, che di un rosso lascia la riga `[FAIL]` — ora ha `--logger "console;verbosity=minimal"`.

> ⚠️ Correzione del 2026-12-24 ([#5551](https://github.com/meepleAi-app/meepleai-monorepo/issues/5551), PR [#5559](https://github.com/meepleAi-app/meepleai-monorepo/pull/5559)). Il paragrafo diceva «il minimo è una proprietà del codice», e **vale solo a processo quieto**. Il minimo scarta uno stallo, non un rallentamento che dura tutta la misura. Nella suite unitaria completa le altre classi dello stesso processo si contendono CPU e GC per minuti, e a codice invariato anche il campione più veloce ha sforato il budget: 1562,8 e 1872,2 ms contro 1500 per `PiiDetectorTests` con 200 000 corrispondenze, 202,7 contro 200 per `InlineCitationMatcherCostTests`. Lanciato da solo, `PiiDetectorTests` passava. Il rimedio dipende da cosa protegge il test:
> - **come cresce il tempo** (un algoritmo quadratico contro uno O(n log n)): misura due taglie **a turno** con `BestDuration.OfEachInTurn` e asserisci il rapporto. Un rallentamento del processo colpisce tutte e due le misure, e il rapporto non si sposta. I due campioni devono durare uguale (in #5559, quattro scansioni della taglia piccola contro una della grande): altrimenti il campione corto trova momenti quieti in cui quello lungo non entra;
> - **una durata assoluta**, compreso il `matchTimeout` di una regex: la classe va in `TimingBudgetCollection` (`DisableParallelization = true`), che xUnit esegue da sola dopo le collezioni parallele. Toglie la contesa dentro il processo, non quella della macchina: con un altro processo pesante in corso il matcher è arrivato a 185 ms contro 200.

🔴 **Quinto precedente: un «intermittente» che colpisce sempre lo stesso test non è casuale — guarda la posizione.** [#4298](https://github.com/meepleAi-app/meepleai-monorepo/issues/4298): `Probe_Provider401_Returns200WithUnauthorized` riceveva `timeout` al posto di `unauthorized` nella maggior parte dei run dello shard Games, ed era dichiarato in baseline come intermittente (#3887 era stata chiusa per un'altra causa). Nei `.trx` era **sempre il primo della sua classe** a partire e l'unico rosso: i fratelli che fanno la stessa chiamata passavano tutti. La causa non stava nel test né nel prodotto: alla **prima richiesta del processo** WireMock.Net carica ogni assembly della cartella dei binari per cercare i suoi plugin (150 assembly dentro quella sola richiesta; un Kestrel nudo nello stesso processo risponde in 33 ms), e sul runner quel caricamento supera i 5 secondi dopo i quali la sonda rinuncia. Il fix non allarga nulla: `TestHelpers/WarmWireMockServer` fa avvenire quello scambio **prima** che parta l'orologio del codice sotto esame, `WireMockWarmStartArchitectureTests` vieta l'avvio diretto, e la durata si rilegge nel log dello shard (`grep wiremock-first-exchange`). ⚠️ Prima di chiamare intermittente un rosso, ordina per `startTime` i risultati della sua classe nel `.trx`: se è sempre il primo, sta pagando un costo di processo che nessuna soglia del test descrive. ⚠️ In locale quel costo è variato da 1,3 s a oltre 15 s fra un run e l'altro senza cambiare codice: un run in cui il test passa non lo scagiona, e infatti in CI passava in una minoranza dei run.

**Policy**: PRs MUST NOT grow the unit-test fail count above baseline (zero). Future regressions: fix the root cause OR skip with `[Fact(Skip = "#<issue>")]` / `[Theory(Skip = "#<issue>")]` and add a row here in the same PR.

**🔴 Il motivo di ogni salto deve dichiarare chi deve agire** (#4021, gate `SkipReasonClassArchitectureTests`, `Category=Unit`, **blocca in dev-fast**). Quattro classi, e il motivo deve cominciare con una di esse:

| classe | quando | cosa deve contenere |
|---|---|---|
| `PREVISTO:` | servizio opzionale per progetto (L3/L4) | **come** abilitare il test: variabile, comando o chiave |
| `GUASTO:` | un servizio che *dovrebbe* esserci non è sano | l'**errore osservato**, non la condizione generica |
| `DIFETTO:` | il prodotto è rotto, il test è corretto | il **numero della issue** |
| `LIMITE:` | il test non è esprimibile sotto questo harness | la limitazione **e** dove andrebbe spostato |

L'elenco `Exempt` del gate è **vuoto**: non aggiungerci una voce senza la ragione per cui non puoi classificare quel sito *adesso* e la issue che la chiude. Due regole che il gate non può dedurre dal codice:

- **L'assenza di un servizio si ACCERTA con una sonda, non si deduce da una risposta.** Un `500` è anche — e soprattutto — ciò che produce un bug del prodotto: `E2ETestBase.AssertSuccessAsync` lo fa fallire, e il prerequisito si sonda prima con `E2EServiceProbe.SkipUnlessHealthyAsync(Client, Checks.<nome>, "<come abilitarlo>")`. Passare una stringa cruda invece di una costante di `Checks` è bloccato da un gate: un nome che quell'host non registra fa saltare test che funzionano (#4023 — tre test passati sono diventati salti, visibile solo incrociando due run).
- **Un servizio L1** (postgres, redis, minio, mailpit — `L1Services`) **non si salta: fallisce.** Usa `L1Services.FailBecauseUnavailable`. Verificato con un drill: immagine MinIO a un tag inesistente ⇒ le due suite di #3978 vanno da 12 superati / 0 non superati a **0 / 12**.

Spec: [`2026-10-02-test-dependency-tiers-and-observable-skips.md`](./docs/for-developers/specs/2026-10-02-test-dependency-tiers-and-observable-skips.md).

> 🔴 La policy diceva `[Trait("Skip", "<issue#>")]`, e **quel meccanismo è inerte**: un Trait non impedisce l'esecuzione del test, nessun filtro CI lo esclude (`grep -n 'Category!=' .github/workflows/*.yml` elenca Integration/E2E/Performance/Manual/Slow, non Skip), e `#3625` ne aveva rimosso uno proprio perché non faceva nulla — l'unica occorrenza rimasta nel repo è il commento storico in `DashboardEndpointPerformanceTests.cs`. `TestCategoryGateArchitectureTests` legge `FactAttribute`/`TheoryAttribute`.`Skip` via `CustomAttributeData`, non un Trait. Chi seguiva la policy alla lettera scriveva uno skip che non skippava, e il test restava rosso nel conteggio che la policy stessa dice di non far crescere.

## AI Assistant Rules

### 🔒 Active Freezes

**BGG user-side asset ban — 2026-06-10** ([#2123](https://github.com/meepleAi-app/meepleai-monorepo/issues/2123)) — Hard ban on browser requests to `cf.geekdo-images.com`, `*.boardgamegeek.com`, `images.geekdo.com`, `geekdo-images.com`. Three-layer enforcement: (1) data plane (seed manifests + `SeedManifestGame` stripped of image props + nullify migration `20260610152201`); (2) resolution plane (`SharedGameDto.CoverUrl` single FE source, placeholder fallback via `cover-utils.ts`); (3) network plane (`next.config.js` explicit allowlist, no `**` catch-all + ESLint `local/no-bgg-host` + `pnpm lint:bgg` gate). Prometheus `meepleai_bgg_url_attempted_render_total` SLO=0; any nonzero = P1. See [ADR-059 §5](./docs/for-claude/architecture/adr/adr-059-catalog-seed-legal-posture.md). Admin server-to-server BGG paths (`apps/web/src/app/admin/**`, `components/admin/**`) remain legitimate per ADR-059 §2.

The guard is central, since #5072 (ADR-059 §5.6):
- every `<img>`, and every `unoptimized` `next/image`, with a variable `src` goes through `SafeImg` (`components/ui/data-display/safe-img.tsx`);
- every image URL put into CSS goes through `cssImageUrl` (`lib/images/css-image-url.ts`);
- `local/no-unguarded-img` (error) enforces the `<img>` and `next/image` rules. It cannot see a CSS background: check `url(` by hand.

The only written exception is `<SafeImg allowBggHost>`: the BGG thumbnails in the admin BGG search panels. ESLint accepts it only under the two admin paths.

> A11y AA: any axe color-contrast/ARIA fail = real regression (gate is blocking) — investigate, never skip.

### Domain Model — GameNight / Session

**Reference (source of truth)**: [`2026-06-04-gamenight-session-domain-model.md`](./docs/for-developers/specs/2026-06-04-gamenight-session-domain-model.md) — 20 invariants, backend semantic mapping (demo term ↔ `GameNightEvent`/`Session` aggregates). Consult it when touching **`SessionTracking`** or **`GameManagement`** (GameNight sub-aggregate): GameNight 1→N Session; 3 Session timestamps (createdAt always, startedAt/completedAt nullable); state machine planned → in-progress → completed; player identity mix (User-linked + guest); max 1 live per GameNight; sidebar Library (personale) + Games (catalogo, Discover default tab).

**🔴 Nav rule (#1977 + #2158)**: `AppTopBar` is the **single source-of-truth for primary desktop navigation** (le tre sezioni `PRIMARY_SECTIONS` (Giochi · Serate · Tu) in `apps/web/src/config/navigation.ts`, più «Altro» e il menu dell'avatar). The persistent desktop `MainSidebar` was rolled back/deleted — il drawer ☰ del telefono è stato tolto in #5464. Do NOT re-introduce a persistent desktop sidebar.

**Live-session scoring** (#4156, [ADR-089](./docs/for-claude/architecture/adr/adr-089-session-scoring-ssot.md)): the live page scores on `LiveGameSession.RoundScores` — `ScoreTabContent` is an editor player × dimension × round, with the dimensions of the session's `ScoringConfig` and the round derived from the turn index (`(CurrentTurnIndex − 1) / n + 1`), which the host can change. Writes go through `useRecordRoundScore` (`POST /api/v1/live-sessions/{id}/scores`, `PUT` for a correction), one at a time; totals are the backend's `totalScore`. The polymorphic ScoreType (Points/BinaryWin/Objectives/Ranking) is **retired from the live path** and stays with historical play-records — do not re-wire it there. Never write the store directly (ESLint `local/no-store-scores-direct` = **error**). Shipped-implementation diaries (Asse A–D, Session-live G1/G5a): [claude-md-history.md](./docs/for-claude/claude-md-history.md#gamenight--session-asse-ad--shipped-implementation-diaries).

**🔴 SSOT sessione + scoring** ([ADR-089](./docs/for-claude/architecture/adr/adr-089-session-scoring-ssot.md), #3395): tre aggregati (`GameSession` = lifecycle/quota/history · `LiveGameSession` = runtime in-play + **scoring in-play SSOT** round-based · `SessionTracking.Session` = companion chat/note/media). I link `TrackingSessionId`/`CorrelatedGameSessionId` (Saga, ADR-083) portano **solo id** per lifecycle/quota/companion — **NON** sincronizzano lo scoring: `RoundScores` ↔ `ScoreData`/`ScoreEntry` non si parlano e non vanno ponticellati. Scegli l'SSOT per contesto, non riconciliare i modelli.

### Known Pitfalls (Issues)

| Issue | Rule |
|-------|------|
| #2567 | Endpoint flow: DTOs → Queries → Commands → Validators → Handlers → Routing |
| #2568 | Exceptions: `ConflictException` (409), `NotFoundException` (404) — never `InvalidOperationException` (500). A refused permission is `AccessDeniedException` (403, generic message), never `UnauthorizedAccessException`: since #5082 that one means the file system refused and maps to 500 |
| #2565 | DI: register both `IService` interface and implementation |
| #2593 | Before running tests, kill only **your own** stale testhost: `tools/cleanup/cleanup-test-processes.ps1 -TestHostOnly` is scoped to this checkout (#4310). Never `taskkill //IM testhost.exe` or `Get-Process testhost \| Stop-Process`: other checkouts on this machine have test runs in progress. Use culture-independent `$"{val*100:0}%"` |
| #2600 | OAuth: defensive validation + InMemory transaction + manual rollback |
| #2620 | FK constraints: seed dependent entities first; HybridCache needs `IHybridCacheService` for event handlers |
| [ADR-062](./docs/for-claude/architecture/adr/adr-062-config-environment-field-semantics.md) | Config `Environment` field: default to `"All"` for global keys; per-env per-row only when value diverges by design |
| [ADR-060](./docs/for-claude/architecture/adr/adr-060-live-session-persistence.md) | LiveSession is EF-backed. Command handlers calling `_sessionRepository.AddAsync`/`UpdateAsync` MUST also `await _unitOfWork.SaveChangesAsync(ct)`. Domain events dispatch post-SaveChanges. Optimistic concurrency via Postgres `xmin` (#2097 → #2305); same on `game_night_playlists`, `mechanic_drafts` (#2306) |
| [ADR-078](./docs/for-claude/architecture/adr/adr-078-auto-issue-noise-thresholds.md) | Every `.github/workflows/*-monitor.yml` (cron calling GH Issues Search API) MUST declare `concurrency: group: monitor-<type>-${{ github.ref }}` to stay under the 1k req/h rate limit (advisory) |
| [ADR-090](./docs/for-claude/architecture/adr/adr-090-in-session-grounded-answer-ownership.md) | In-session grounded answer: `KnowledgeBase` OWNS it; `SessionTracking` consumes via `IMediator` (never inject KB services), public DTO boundary. The copyright finalize is shared in `IGroundedAnswerService.FinalizeAsync`, used by `AskGroundedSessionQueryHandler` and the in-game assistant turn; the legacy `ChatWithSessionAgentCommandHandler`, which duplicated the #3390 pipeline, was retired by #4448 (A7) |
| #3737 | 🔴 **`FuseGlobally`: un segnale assente che vale `0` è LOAD-BEARING** — rende la fusione *congiuntiva* (serve evidenza da entrambi i bracci) e tiene giù i match lessicali generici, cioè il difetto di #3735. Non rimuoverlo. I pesi globali sono `0.85/0.15` da #4955: finché il genitore a documento intero stava nel braccio lessicale, era lui il massimo della normalizzazione e il `0.3` nominale valeva circa `0.04-0.15` sui chunk veri. Il braccio lessicale non restituisce più un chunk che ha figli, e a `0.3` le domande italiane su manuali inglesi perdono il manuale giusto (8/11). I pesi sono tarati sulla codifica e5 della query com'è: se cambia il prefisso, la taratura **non regge più** e le due cose vanno misurate insieme. Non tarare a mente — 3 ipotesi ragionate con test unit verdi, 3 bocciature del gate (10/11 → 8/11 → 5/11) a ~45 min l'una. Usa l'artifact `rag-fusion-tuning-<run_id>` del gate con `infra/scripts/rag-fusion-bench.py`: il dump porta anche `doc-names.json` e `game-titles.json` |
| #3740 | 🔴 **Una colonna assente dalla proiezione non si manifesta come `null` se l'entità ha un default non-null.** Le tre SELECT di lettura di `PgVectorStoreAdapter` omettevano `lang` mentre `Embedding.Language` porta l'inizializzatore `= "en"`: ogni candidato arrivava `"en"` qualunque fosse la lingua vera del chunk. Da lì l'inferenza sbagliata che il corpus del gate fosse monolingua (è **9840 en / 943 it / 107 de**), e il no-op byte-identico della correzione per lingua #3743. **Corretto**: le tre SELECT proiettano `lang`, e la lingua per candidato arriva fino al campo `l` del dump `[RAG-TUNE]`. Nessun consumatore la leggeva ancora sul percorso di ricerca, quindi il fix è abilitante, non un cambio di comportamento. Corpora comunque distinti per granularità: gate 10.890 chunk (Docnet) vs staging 56.367 (heading-aware). Storia: [audit](./docs/for-developers/audits/2026-08-17-e5-prefix-and-cross-lingual-retrieval-audit.md) |
| #4032 | 🔴 **`backend-e2e-tests.yml` non gira sulle PR verso `main-dev`**: il trigger è `pull_request` verso `main`/`main-staging`. Una PR che modifica le suite E2E può essere mergiata con tutti i check verdi **senza che un solo test E2E sia girato**. Per osservarle: `gh workflow run backend-e2e-tests.yml --ref <branch>` (~16 min) — **e un run di CONTROLLO su `main-dev` intatto**, perché il gate porta fallimenti preesistenti invisibili da oltre un mese (ultimo verde: una PR di release del 2026-08-26) e senza il controllo la tua PR sembra la causa di tutto. Confronta i **tre** conteggi, non solo `Failed`: un `Passed` che scende sono test che non girano più — è così che si è visto che tre test passati erano diventati salti in #4023. Gli insiemi di **nomi** falliti (`comm -13`/`comm -23`) sono una prova più forte dei conteggi |
| #4050 | 🔴 **Un test di integrazione che costruisce l'host nel proprio `InitializeAsync` lo paga per OGNI metodo**, perché xUnit istanzia la classe di test una volta per metodo: ~24s a test. Usa `SharedHostPerTestDatabaseFixture` (host per classe + database clonato per test, ~0,1s) o `IntegrationHostFixture` (host **e** database per classe) via `IClassFixture<T>`, con `ExtraConfiguration`/`ConfigureHost` se l'host va personalizzato. **Ma solo da 2 test in su**: la fixture costa ~25,7s per classe, quindi su una classe con un solo test è più lenta di ciò che sostituisce — `PerClassHostFixtureBreakEvenArchitectureTests` lo blocca. Tre trappole che il compilatore non vede: `BeginTestAsync()` DEVE precedere ogni uso di `_factory` (altrimenti il seed va nel database di avvio e le richieste leggono quello per test); un doppio **con stato** registrato in `ConfigureHost` vive quanto la classe, quindi accumula le chiamate di tutti i suoi test; e il prefisso del database sta entro il budget di `TestDatabaseName` (**≤25** caratteri per la fixture per-test), perché oltre i 63 byte Postgres tronca **in silenzio** e il nome tronco rompe solo le query che cercano quel database per nome — sintomo: `55006` a ogni clone |

---

**Last Updated**: 2026-07-31 | **License**: Proprietary
