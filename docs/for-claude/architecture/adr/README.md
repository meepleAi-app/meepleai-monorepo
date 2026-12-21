# Architecture Decision Records (ADR)

Architecture Decision Records for MeepleAI. Each ADR captures significant architectural decisions with context, rationale, and consequences.

## ADR Index

> **Nota sui gap numerici**: i numeri ADR non sono sequenziali per design. Gli ADR obsoleti o sostituiti vengono rimossi dalla cartella ma il numero non viene riassegnato (vedi git history per i numeri 001-019 mancanti). I range sono preassegnati per categoria.

### Core Architecture (001–009)

| ADR | Title | Date | Status |
|-----|-------|------|--------|
| [002](adr-002-multilingual-embedding.md) | Multilingual Embedding Strategy | 2025-01-15 | Implemented |
| [003b](adr-003b-unstructured-pdf.md) | Unstructured PDF Extraction | 2025-01-16 | Implemented |
| [004](adr-004-ai-agents.md) | AI Agents Architecture | 2025-01-15 | Implemented |
| [006](adr-006-multi-layer-validation.md) | Multi-Layer Validation Framework | 2025-01-16 | Implemented |
| [007](adr-007-hybrid-llm.md) | Hybrid LLM Strategy | 2025-01-17 | Implemented |
| [009](adr-009-centralized-error-handling.md) | Centralized Error Handling | 2025-01-18 | Implemented |

### Security & Validation (010–019)

| ADR | Title | Date | Status |
|-----|-------|------|--------|
| [011](adr-011-cors-whitelist-headers.md) | CORS Header Whitelist Strategy | 2025-01-19 | Implemented |
| [012](adr-012-fluentvalidation-cqrs.md) | FluentValidation Integration with CQRS | 2025-01-19 | Implemented |
| [017](adr-017-usage-aggregation-gdpr.md) | Usage Aggregation GDPR | 2026-01-20 | Implemented |
| [018](adr-018-postgresql-fts-for-shared-catalog.md) | PostgreSQL FTS for Shared Catalog | 2025-12-15 | Implemented |

### Frontend/Backend Integration (020–029)

| ADR | Title | Date | Status |
|-----|-------|------|--------|
| [020](adr-020-valueobject-record-evaluation.md) | ValueObject Record Syntax | 2026-01-14 | Rejected |
| [021](adr-021-auto-configuration-system.md) | Auto-Configuration System | 2026-01-17 | Implemented |
| [022](adr-022-ssr-auth-protection.md) | SSR Authentication Protection | 2025-11-22 | Implemented |
| [023](adr-023-share-request-workflow.md) | Share Request Workflow | 2026-01-20 | Implemented |
| [024](adr-024-advanced-pdf-embedding-pipeline.md) | Advanced PDF Embedding Pipeline | 2025-12-03 | Implemented |
| [025](adr-025-shared-catalog-bounded-context.md) | SharedGameCatalog Bounded Context | 2026-01-14 | Implemented |
| [026](adr-026-document-collections.md) | Document Collections | 2025-12-12 | Implemented |

### Observability & Performance (040–049)

| ADR | Title | Date | Status |
|-----|-------|------|--------|
| [042](adr-042-dashboard-performance.md) | Dashboard Performance | 2026-02-01 | Implemented |
| [043](adr-043-llm-subsystem-nfr.md) | LLM Subsystem NFR Documentation | 2026-02-10 | Implemented |
| [044](adr-044-self-hosted-arm64-runner.md) | Self-Hosted ARM64 Runner Migration | 2026-03-01 | Implemented |
| [045](adr-045-multi-region-strategy.md) | Multi-Region Scaling Strategy | 2026-03-10 | Accepted |
| [046](adr-046-game-sharedgame-data-ownership.md) | Game vs SharedGame Data Ownership | 2026-03-30 | Accepted |
| [047](adr-047-crossbc-fk-policy.md) | Cross-BC Foreign Key Policy | 2026-03-30 | Accepted |
| [048](adr-048-sharedgame-soft-delete.md) | SharedGame Soft Delete Behavior | 2026-03-30 | Accepted |

### Infrastructure (050–059)

| ADR | Title | Date | Status |
|-----|-------|------|--------|
| [050](adr-050-pgvector-migration.md) | Migrazione Qdrant → pgvector | 2026-03-29 | Implemented |
| [054](adr-054-devops-multi-branch-strategy.md) | DevOps Multi-Branch Strategy | 2026-05-08 | Accepted |
| [058](adr-058-canonical-log-sanitizers.md) | Canonical Log Sanitizers (PII masking + log-forging) | 2026-05-15 | Proposed |
| [099](adr-099-secrets-sops-age-in-repo.md) | I `.secret` cifrati nel repository con SOPS + age: la sorgente di verità non è più il server staging (numerato fuori fascia: 050–059 è piena) | 2026-10-16 | Accepted |

### Knowledge Base & RAG (080–090)

> Nota: 060–087 esistono su disco ma le loro righe README non sono state aggiunte nei rispettivi PR (drift pre-esistente, vedi nota in fondo). Questa sezione elenca solo l'ADR aggiunto dal suo PR.

| ADR | Title | Date | Status |
|-----|-------|------|--------|
| [088](adr-088-mechanic-cards-as-rag-retrieval-source.md) | Mechanic Cards as RAG Retrieval Source | 2026-07-30 | Proposed |
| [090](adr-090-in-session-grounded-answer-ownership.md) | In-Session Grounded Answer Ownership (KnowledgeBase owner, SessionTracking consumer) | 2026-08-02 | Accepted |
| [092](adr-092-arbiter-ownership-python-validator.md) | Un solo Arbitro: Python validatore puro, C# proprietario della risposta (numerazione sequenziale, tema KB/AI) | 2026-10-08 | Accepted |
| [093](adr-093-external-parser-ip-boundary.md) | Confine IP per i parser esterni: file intero solo verso fornitori allowlistati | 2026-10-08 | Accepted |
| [095](adr-095-single-answer-pipeline-and-versioned-agent-profile.md) | Una sola pipeline di risposta, profilo dell'agente con versioni, gateway LLM con tetto unico (numerato fuori fascia: 080–090 è piena) | 2026-10-10 | Accepted |
| [097](adr-097-meai-facade-over-the-llm-gateway.md) | Microsoft.Extensions.AI come facciata del gateway per il tool calling (numerato fuori fascia: 080–090 è piena) | 2026-10-12 | Accepted |
| [098](adr-098-arbiter-is-a-task-not-an-agent.md) | L'arbitro è un compito dell'agente unico, non un agente: disputa solo in partita, validatore come suo strumento, selettore della chat a intenti (emenda ADR-092; numerato fuori fascia: 080–090 è piena) | 2026-10-15 | Accepted |
| [100](adr-100-processing-queue-owns-admin-uploads.md) | La coda è l'unica proprietaria dell'elaborazione degli upload admin: presa in carico atomica per ogni percorso, priorità reale, coda piena = 429 (numerato fuori fascia: 080–099 è piena) | 2026-10-18 | Accepted |
| [101](adr-101-pdf-visibility-in-answers.md) | Un PDF risponde a chi lo può leggere: i pubblici e i propri. Una regola per ricerca, viste KB, libreria e flag; chi nasce pubblico; chi cambia la visibilità (numerato fuori fascia: 080–099 è piena) | 2026-12-09 | Accepted |

### Frontend Routing & Information Architecture (091–099)

> Nuovo range: i precedenti si fermavano a 090 e nessuno copriva le decisioni di routing/IA del frontend. Vale la stessa nota di drift della sezione sopra — questa elenca solo l'ADR aggiunto dal suo PR.

| ADR | Title | Date | Status |
|-----|-------|------|--------|
| [091](adr-091-canonical-game-detail-tree.md) | Albero canonico del dettaglio gioco (`/games/[id]`) | 2026-09-07 | Accepted, superato in parte da #5297 (2026-12-14) |

## ADR Lifecycle

| Status | Description |
|--------|-------------|
| **Proposed** | Under review |
| **Accepted** | Approved, being implemented |
| **Implemented** | Deployed and operational |
| **Rejected** | Considered but not adopted |

## Creating New ADRs

**Template Structure**: Context → Decision → Consequences → Alternatives

**Numbering Ranges**:
- 001-009: Core architecture
- 010-019: Security & validation
- 020-029: Frontend/backend integration
- 030-039: Performance (reserved)
- 040-049: Observability & scaling
- 050-059: Infrastructure

## Related Docs

- **System Architecture** _(planned)_
- **DDD Quick Reference** _(planned)_
- [Bounded Contexts Diagram](../diagrams/bounded-contexts-interactions.md)

---

**Last Updated**: 2026-05-12
**Total ADRs**: 25 (23 Accepted/Implemented, 1 Rejected, 1 Deprecated)
**Archived**: 12 obsolete ADRs removed (see git history)

> Note: the count reflects ADRs **listed in the tables above**. The on-disk directory currently contains a handful of additional ADRs (051, 052, 053) whose README rows were not added in their respective PRs — that pre-existing drift is tracked outside this file and not adjusted by ADR-054's PR to keep its scope surgical.
