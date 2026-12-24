# MeepleAI Operations Manual

> **Generated**: 2026-03-16 | **Stack**: .NET 9 + Next.js 16 + Python AI Services
> **Target**: Single VPS (Hetzner) with Docker Compose
> **Audience**: Project owner / sole operator

---

## Table of Contents

1. [System Overview](#1-system-overview)
2. [Docker Environment](#2-docker-environment)
3. [Secret Management](#3-secret-management)
4. [PostgreSQL](#4-postgresql)
5. [Qdrant Vector Database](#5-qdrant-vector-database)
6. [Redis Cache](#6-redis-cache)
7. [API Service (.NET 9)](#7-api-service-net-9)
8. [Web Service (Next.js 16)](#8-web-service-nextjs-16)
9. [Ollama LLM Runtime](#9-ollama-llm-runtime)
10. [Embedding Service](#10-embedding-service)
11. [Document Processing Services](#11-document-processing-services)
12. [Reranker Service](#12-reranker-service)
13. [Orchestration Service](#13-orchestration-service)
14. [Monitoring Stack](#14-monitoring-stack)
15. [Automation Services](#15-automation-services)
16. [Storage Services](#16-storage-services)
17. [Incident Response](#17-incident-response)
18. [Maintenance & Disaster Recovery](#18-maintenance--disaster-recovery)
19. [Catalog Seed Pipeline (#1903)](#19-catalog-seed-pipeline-1903)
20. [Catalog Covers — BGG ToS Compliance (#2123)](#20-catalog-covers--bgg-tos-compliance-2123)
21. [Self-Hosted Runner Recovery](#21-self-hosted-runner-recovery)
22. [Live-RAG Observability — SLO, Alerts & Grafana (SP5-b #2582)](#22-live-rag-observability--slo-alerts--grafana-sp5-b-2582)

---

## 1. System Overview

### Architecture Diagram (Logical)

```
                        ┌─────────────────────────────────────────────┐
                        │              VPS (Hetzner)                  │
                        │                                             │
  Users ───► :3000 ─────┤  web (Next.js 16)                          │
                        │    │                                        │
                        │    ▼                                        │
             :8080 ─────┤  api (.NET 9)                               │
                        │    │  ├──► postgres (pgvector)  :5432       │
                        │    │  ├──► qdrant              :PostgreSQL :5432/:6334  │
                        │    │  ├──► redis               :6379        │
                        │    │  └──► orchestration-svc   :8004        │
                        │    │          ├──► embedding    :8000        │
                        │    │          ├──► reranker     :8003        │
                        │    │          ├──► unstructured :8001        │
                        │    │          └──► smoldocling  :8002        │
                        │    │                                        │
                        │    ├──► ollama                  :11434       │
                        │    └──► minio (S3)             :9000/:9001  │
                        │                                             │
                        │  monitoring: prometheus :9090                │
                        │              grafana    :3001                │
                        │              alertmanager :9093              │
                        │              node-exporter :9100             │
                        │              cadvisor :8080                  │
                        │                                             │
                        │  automation: n8n :5678 | mailpit :8025/:1025│
                        └─────────────────────────────────────────────┘
```

### Service Inventory

| Service | Image | Container | Profile | Port(s) | CPU | RAM |
|---------|-------|-----------|---------|---------|-----|-----|
| postgres | pgvector/pgvector:pg16 | meepleai-postgres | core | 5432 | 2.0 | 2G |
| qdrant | qdrant/qdrant:v1.12.4 | meepleai-qdrant | core | PostgreSQL :5432, 6334 | 2.0 | 4G |
| redis | redis:7.4.1-alpine3.20 | meepleai-redis | core | 6379 | 1.0 | 1G |
| api | custom build | meepleai-api | core | 8080 | 2.0 | 4G |
| web | custom build | meepleai-web | core | 3000 | 1.0 | 1G |
| ollama | ollama/ollama:0.5.4 | meepleai-ollama | ai | 11434 | 4.0 | 8G |
| ollama-pull | curlimages/curl:8.12.1 | ollama-pull | ai | - | 1.0 | 512M |
| embedding-service | custom build | meepleai-embedding | ai | 8000 | 2.0 | 4G |
| unstructured-service | custom build | meepleai-unstructured | ai | 8001 | 2.0 | 2G |
| smoldocling-service | custom build | meepleai-smoldocling | ai | 8002 | 2.0 | 4G |
| reranker-service | custom build | meepleai-reranker | ai | 8003 | 2.0 | 2G |
| orchestration-service | custom build | meepleai-orchestrator | ai | 8004 | 2.0 | 4G |
| prometheus | prom/prometheus:v3.7.0 | meepleai-prometheus | monitoring | 9090 | 1.0 | 2G |
| grafana | grafana/grafana:11.4.0 | meepleai-grafana | monitoring | 3001 | 1.0 | 1G |
| alertmanager | prom/alertmanager:v0.27.0 | meepleai-alertmanager | monitoring | 9093 | 0.5 | 512M |
| node-exporter | prom/node-exporter:v1.8.2 | meepleai-node-exporter | monitoring | 9100 | 0.5 | 256M |
| cadvisor | gcr.io/cadvisor/cadvisor:v0.49.1 | meepleai-cadvisor | monitoring | 8080 | 0.5 | 512M |
| n8n | n8nio/n8n:1.114.4 | meepleai-n8n | automation | 5678 | 1.0 | 1G |
| mailpit | axllent/mailpit:v1.22 | mailpit | automation | 8025, 1025 | 0.5 | 128M |
| minio | ghcr.io/meepleai-app/meepleai-monorepo/mirror/minio:RELEASE.2025-10-15 | meepleai-minio | storage | 9000, 9001 | 0.5 | 512M |
| minio-init | ghcr.io/meepleai-app/meepleai-monorepo/mirror/minio-client:2025.7.21 | meepleai-minio-init | storage | - | - | - |

### Named Volumes (13)

| Category | Volume Names |
|----------|-------------|
| Database & Cache | `postgres_data`, `qdrant_data` |
| ML Model Caches | `ollama_data`, `smoldocling_models`, `reranker_models` |
| Temp Processing | `unstructured_temp`, `smoldocling_temp` |
| Application Data | `pdf_uploads`, `minio_data` |
| Observability | `prometheus_data`, `grafana_data`, `alertmanager_data`, `mailpit_data` |

**Additional in overrides**: `postgres_dev_data` (dev), `traefik_certs` (traefik), 5 prod volumes, 5 staging volumes.

### Dependency Graph (Startup Order)

```
postgres (healthy) ──┬──► api (healthy) ──► web
redis (healthy) ─────┘        │
qdrant (started) ─────────────┘
                              ├──► n8n
ollama (healthy) ──► ollama-pull
embedding-service (started) ──┬──► orchestration-service
reranker-service (started) ───┘
prometheus ──► grafana
minio (healthy) ──► minio-init
```

### Resource Budget Summary

| Profile | Services | Total RAM | Total CPU | Use Case |
|---------|----------|-----------|-----------|----------|
| minimal (core) | 6 | ~7 GB | ~4 | Backend development |
| dev | 12 | ~15 GB | ~8 | Full dev + monitoring |
| ai | 11 | ~25 GB | ~12 | AI/ML feature development |
| automation | 8 | ~10 GB | ~8 | n8n workflow dev |
| monitoring | 13 | ~18 GB | ~8 | Monitoring stack |
| full | 21 | ~41 GB | ~27 | Production (all services) |

### Scaling Tiers (Hetzner Cloud)

| Plan | vCPU | RAM | Price/mo | Suitable For |
|------|------|-----|----------|-------------|
| CPX31 | 4 | 8 GB | EUR 15.59 | Beta / core only |
| CPX41 | 8 | 16 GB | EUR 29.52 | Small production |
| CPX51 | 16 | 32 GB | EUR 65.18 | Medium production (AI enabled) |

---

## 2. Docker Environment

### Compose File Structure

```
infra/
├── docker-compose.yml          # Base (no ports, no env_file — just images, volumes, networks)
├── compose.dev.yml             # Dev overrides (ports, env_file, labels)
├── compose.staging.yml         # Staging overrides
├── compose.prod.yml            # Production overrides
├── compose.traefik.yml         # Traefik reverse proxy overlay
├── compose.integration.yml     # CI integration tests
├── compose.override.yml.example # Local developer overrides template
```

The base `docker-compose.yml` is **environment-neutral**: ports, `env_file`, and `environment` blocks live in per-environment overrides.

### Starting Services

```bash
# Core services only (development)
cd infra
docker compose -f docker-compose.yml -f compose.dev.yml up -d

# Core + AI services
docker compose -f docker-compose.yml -f compose.dev.yml --profile ai up -d

# Core + Monitoring
docker compose -f docker-compose.yml -f compose.dev.yml --profile monitoring up -d

# Core + Automation
docker compose -f docker-compose.yml -f compose.dev.yml --profile automation up -d

# Core + Storage (MinIO)
docker compose -f docker-compose.yml -f compose.dev.yml --profile storage up -d

# Everything
docker compose -f docker-compose.yml -f compose.dev.yml \
  --profile ai --profile monitoring --profile automation --profile storage up -d

# Helper scripts (simpler)
pwsh infra/start-minimal.ps1    # Core only
pwsh infra/start-dev.ps1        # Core + monitoring
bash infra/start-ai.sh          # Core + AI
bash infra/start-automation.sh  # Core + automation
```

### Stopping Services

```bash
# Stop all running services
cd infra && docker compose down

# Stop and remove volumes (DATA LOSS)
docker compose down -v

# Stop specific profile
docker compose --profile ai stop

# PowerShell helper
pwsh infra/stop.ps1
```

### Checking Status

```bash
# Service status
docker compose ps

# Real-time resource usage
docker stats --no-stream

# Disk usage by Docker
docker system df

# Detailed disk usage
docker system df -v
```

### Network Configuration

All services share a single bridge network: `meepleai`. Services communicate by container name (e.g., `postgres`, `redis`, `qdrant`).

```bash
# Inspect network
docker network inspect meepleai

# Test connectivity between containers
docker exec meepleai-api ping -c 2 meepleai-postgres
```

### Docker Maintenance

```bash
# Remove stopped containers, unused networks, dangling images
docker system prune -f

# Aggressive cleanup (removes ALL unused images)
docker system prune -a -f

# Remove specific volume
docker volume rm meepleai_postgres_data

# Rebuild a specific service
docker compose build --no-cache api

# Pull latest images (for non-custom-built services)
docker compose pull postgres qdrant redis
```

### Environment Override for Local Development

Copy the example override and customize:

```bash
cd infra
cp compose.override.yml.example compose.override.yml
# Edit compose.override.yml to add local ports, environment variables, etc.
```

Docker Compose automatically picks up `compose.override.yml` when present.

---

## 3. Secret Management

### Overview

MeepleAI uses **file-based secrets** (`.secret` files in `infra/secrets/`). Each file contains environment variables in `KEY=VALUE` format. Secrets are loaded via `load-secrets-env.sh` at container startup.

### Secret Tiers

| Tier | Files | Behavior on Missing |
|------|-------|-------------------|
| **CRITICAL** (6) | `admin.secret`, `database.secret`, `embedding-service.secret`, `jwt.secret`, `qdrant.secret`, `redis.secret` | Blocks startup |
| **IMPORTANT** (3) | `bgg.secret`, `openrouter.secret`, `unstructured-service.secret` | Logs warning |
| **OPTIONAL** (7) | `email.secret`, `monitoring.secret`, `oauth.secret`, `reranker-service.secret`, `smoldocling-service.secret`, `storage.secret`, `traefik.secret` | Silent fallback |

### Log pseudonym key (`gdpr.secret`, #5476)

`Gdpr__LogPseudonymization__Salt` is the HMAC key of the user-id pseudonyms in the LLM logs: the one written over `llm_request_logs.user_id` after seven days, and the `user_id` of the OpenRouter JSONL file.

- **Everywhere**, the API first removes the whitespace at the ends of the key (the CR of a file saved with CRLF included).
- **Development, Testing and CI** need no value: an empty one means the development key, which is in the code.
- **Anywhere else, Integration included**, the API refuses to start when the key is empty, shorter than 32 characters, or one of the two keys written in the code (the development key and the one the source carried until #5476). The error names the variable, never the value. A key copied from a test or an example passes the check but is no secret: generate it.
- **Staging** reads it from `infra/secrets/gdpr.secret`, which `make secrets-sync` decrypts from `infra/secrets/sops/gdpr.secret.enc`. **Production** reads `infra/secrets/prod/gdpr.secret`, outside SOPS. **Integration** reads `infra/secrets/gdpr.secret` too, in both modes: `integration-start.sh` exports every `.secret` file, and `compose.integration.yml` lists it in the api `env_file`.
- **Generate it on the server**, not in an AI session: `openssl rand -hex 32`, written without quotes.
- **Rotate it only if it leaks.** A new key changes every pseudonym written after it, so the old and new rows of the same user no longer match.
- **A bare `docker run` of the image** runs in Production (the Dockerfile sets no environment), so it needs the key, or `ASPNETCORE_ENVIRONMENT=Development`. `infra/scripts/start-dev.ps1` starts the api from `docker-compose.yml` alone, which sets no environment either.

### Initial Setup

```bash
cd infra/secrets
pwsh setup-secrets.ps1 -SaveGenerated
```

This script:
1. Checks for existing `.secret` files
2. Generates secure random values for missing files
3. Saves generated files with `-SaveGenerated` flag
4. Validates all critical secrets are present

### Secret File Format

Each `.secret` file is a flat `KEY=VALUE` file:

```bash
# infra/secrets/database.secret
POSTGRES_USER=meepleai
POSTGRES_PASSWORD=<generated-secure-value>
POSTGRES_DB=meepleai
```

### Rotation Procedure

```bash
# 1. Generate new secret value
pwsh -c "[System.Convert]::ToBase64String((1..32 | % { Get-Random -Max 256 }) -as [byte[]])"

# 2. Update the .secret file
nano infra/secrets/jwt.secret

# 3. Restart affected services
docker compose restart api

# 4. Verify service health
docker compose ps
```

### Rotation Schedule

| Secret | Rotation Period | Notes |
|--------|----------------|-------|
| JWT signing key | 90 days | Invalidates all active sessions |
| Database password | 180 days | Requires DB ALTER ROLE |
| Admin password | 90 days | Update in `admin.secret` |
| API keys (BGG, OpenRouter) | On compromise | Third-party service keys |
| Log pseudonym key (`gdpr.secret`) | On compromise only | A new key breaks the match between old and new pseudonyms of the same user |
| Redis password | 180 days | Restart Redis + all clients |
| pgvector API key | 180 days | Restart Qdrant + API |
| All others | 365 days | Low-risk secrets |

### Security Rules

- **NEVER** commit `.secret` files to git (`.gitignore` enforced)
- **NEVER** use development secrets in production
- **ALWAYS** run `setup-secrets.ps1 -SaveGenerated` on fresh deployment
- **ALWAYS** use the `load-secrets-env.sh` entrypoint pattern (not Docker `environment:` blocks)
- Back up secrets separately from database backups
- Store a copy of production secrets in an encrypted vault (e.g., Bitwarden)

---

## 4. PostgreSQL

### Overview

| Property | Value |
|----------|-------|
| Image | `pgvector/pgvector:pg16` |
| Container | `meepleai-postgres` |
| Port | 5432 |
| Volume | `postgres_data` → `/var/lib/postgresql/data` |
| Init Script | `infra/init/postgres-init.sql` (mounted at startup) |
| CPU / RAM Limit | 2.0 / 2G |
| CPU / RAM Reserved | 1.0 / 1G |
| Shared Memory | `shm_size: 1g` |
| Health Check | `pg_isready -U $POSTGRES_USER -d $POSTGRES_DB` (5s interval, 3s timeout, 10 retries) |
| Extensions | pgvector (vector similarity search) |

### Daily Operations

```bash
# Check if PostgreSQL is running and accepting connections
docker exec meepleai-postgres pg_isready -U meepleai

# Check active connections
docker exec meepleai-postgres psql -U meepleai -c \
  "SELECT count(*) FROM pg_stat_activity;"

# Check database size
docker exec meepleai-postgres psql -U meepleai -c \
  "SELECT pg_size_pretty(pg_database_size('meepleai'));"

# List largest tables
docker exec meepleai-postgres psql -U meepleai -c \
  "SELECT relname, pg_size_pretty(pg_total_relation_size(relid))
   FROM pg_catalog.pg_statio_user_tables
   ORDER BY pg_total_relation_size(relid) DESC
   LIMIT 10;"

# Check for long-running queries (>30 seconds)
docker exec meepleai-postgres psql -U meepleai -c \
  "SELECT pid, now()-query_start AS duration, state, query
   FROM pg_stat_activity
   WHERE state='active' AND now()-query_start > interval '30 seconds';"

# Kill long-running queries
docker exec meepleai-postgres psql -U meepleai -c \
  "SELECT pg_cancel_backend(pid)
   FROM pg_stat_activity
   WHERE state='active' AND now()-query_start > interval '30 seconds';"

# View replication and WAL status
docker exec meepleai-postgres psql -U meepleai -c \
  "SELECT pg_current_wal_lsn(), pg_wal_lsn_diff(pg_current_wal_lsn(), '0/0') AS wal_bytes;"

# Check dead tuples (bloat indicator)
docker exec meepleai-postgres psql -U meepleai -c \
  "SELECT relname, n_dead_tup, n_live_tup, last_vacuum, last_autovacuum
   FROM pg_stat_user_tables
   WHERE n_dead_tup > 1000
   ORDER BY n_dead_tup DESC;"

# View container logs
docker logs meepleai-postgres --tail=50
```

### Backup & Restore

#### Backup (Full Dump)

```bash
# Full cluster backup (all databases)
docker exec meepleai-postgres pg_dumpall -U meepleai | gzip > "backup_$(date +%Y%m%d_%H%M%S).sql.gz"

# Single database backup
docker exec meepleai-postgres pg_dump -U meepleai meepleai | gzip > "meepleai_$(date +%Y%m%d_%H%M%S).sql.gz"

# Custom format (supports parallel restore)
docker exec meepleai-postgres pg_dump -U meepleai -Fc meepleai > "meepleai_$(date +%Y%m%d_%H%M%S).dump"
```

**Automated daily backup** (add to crontab or Task Scheduler):

```bash
# crontab -e
0 3 * * * docker exec meepleai-postgres pg_dumpall -U meepleai | gzip > /backups/postgres/daily_$(date +\%Y\%m\%d).sql.gz && find /backups/postgres/ -name "daily_*.sql.gz" -mtime +7 -delete
```

**Backup policy**: Daily at 03:00, 7-day retention.

#### Restore

```bash
# Stop the API to prevent writes during restore
docker compose stop api web

# Restore from full dump
gunzip -c backup_20260316.sql.gz | docker exec -i meepleai-postgres psql -U meepleai

# Restore from custom format
docker exec -i meepleai-postgres pg_restore -U meepleai -d meepleai < meepleai_20260316.dump

# Restart services
docker compose start api web
```

#### Point-in-Time Verification

```bash
# After restore, verify row counts on key tables
docker exec meepleai-postgres psql -U meepleai -c \
  "SELECT 'users' AS tbl, count(*) FROM \"Administration\".\"Users\"
   UNION ALL
   SELECT 'games', count(*) FROM \"GameManagement\".\"Games\";"
```

### Scaling & Performance Tuning

#### Tuning Tiers

| Tier | Users | shared_buffers | work_mem | effective_cache_size | Peak RAM |
|------|-------|---------------|----------|---------------------|----------|
| Small | ~100 | 512 MB | 16 MB | 1.5 GB | ~2 GB |
| Medium | ~1,000 | 768 MB | 16 MB | 2 GB | ~3 GB |
| Large | ~10,000 | 1,280 MB | 16 MB | 3 GB | ~5 GB |

Apply tuning by adding a `postgresql.conf` override:

```bash
# Create custom config
cat > infra/postgres/custom.conf << 'EOF'
# Connection Management
max_connections = 100
idle_in_transaction_session_timeout = '30s'

# Memory (adjust per tier above)
shared_buffers = 512MB
work_mem = 16MB
maintenance_work_mem = 128MB
effective_cache_size = 1536MB

# WAL
wal_buffers = 16MB
checkpoint_completion_target = 0.9

# Autovacuum (keep aggressive for MVCC health)
autovacuum_max_workers = 3
autovacuum_naptime = 30s
autovacuum_vacuum_threshold = 50
autovacuum_analyze_threshold = 50

# Logging
log_min_duration_statement = 1000
log_checkpoints = on
log_lock_waits = on
EOF

# Mount in docker-compose override
# volumes:
#   - ./postgres/custom.conf:/etc/postgresql/custom.conf:ro
# command: postgres -c config_file=/etc/postgresql/custom.conf
```

#### Connection Pool Monitoring

```bash
# Check connection usage vs max
docker exec meepleai-postgres psql -U meepleai -c \
  "SELECT count(*) AS active, max_conn
   FROM pg_stat_activity, (SELECT setting::int AS max_conn FROM pg_settings WHERE name='max_connections') mc
   GROUP BY max_conn;"
```

### Upgrade & Migration

#### Minor Version Upgrade (16.x → 16.y)

```bash
# 1. Backup
docker exec meepleai-postgres pg_dumpall -U meepleai | gzip > pre_upgrade.sql.gz

# 2. Pull new image
docker compose pull postgres

# 3. Recreate container
docker compose up -d postgres

# 4. Verify
docker exec meepleai-postgres psql -U meepleai -c "SELECT version();"
```

#### Major Version Upgrade (16 → 17)

```bash
# 1. Full backup
docker exec meepleai-postgres pg_dumpall -U meepleai | gzip > pre_major_upgrade.sql.gz

# 2. Stop all services
docker compose down

# 3. Remove old volume
docker volume rm meepleai_postgres_data

# 4. Update image in docker-compose.yml
# image: pgvector/pgvector:pg17

# 5. Start fresh PostgreSQL
docker compose up -d postgres

# 6. Restore
gunzip -c pre_major_upgrade.sql.gz | docker exec -i meepleai-postgres psql -U meepleai

# 7. Run EF Core migrations
cd apps/api/src/Api && dotnet ef database update

# 8. Restart all services
cd infra && docker compose up -d
```

#### EF Core Migrations

```bash
cd apps/api/src/Api

# Create new migration
dotnet ef migrations add DescriptiveName

# Apply pending migrations
dotnet ef database update

# List migrations
dotnet ef migrations list

# Rollback to specific migration
dotnet ef database update PreviousMigrationName

# Generate SQL script (for review)
dotnet ef migrations script PreviousMigration NewMigration
```

### Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| Connection refused | `docker compose ps postgres` | Restart: `docker compose restart postgres` |
| Too many connections | Check `pg_stat_activity` count | Kill idle sessions, increase `max_connections` |
| Slow queries | `log_min_duration_statement = 500` | Add indexes, run `ANALYZE` |
| Table bloat / dead tuples | Check `n_dead_tup` | Run `VACUUM FULL ANALYZE;` |
| Disk full | `docker system df` | Prune old backups, run VACUUM |
| WAL accumulation | Check `pg_wal_lsn_diff` | Checkpoint: `SELECT pg_switch_wal();` |
| "FATAL: role does not exist" | Secret mismatch | Verify `database.secret` matches init script |
| pgvector extension missing | `\dx` shows no vector | `CREATE EXTENSION IF NOT EXISTS vector;` |

```bash
# Emergency: force immediate VACUUM on all tables
docker exec meepleai-postgres psql -U meepleai -c "VACUUM FULL ANALYZE;"

# Emergency: terminate all connections except own
docker exec meepleai-postgres psql -U meepleai -c \
  "SELECT pg_terminate_backend(pid) FROM pg_stat_activity
   WHERE pid <> pg_backend_pid() AND datname='meepleai';"
```

### Disaster Recovery

- **RTO**: 30-60 minutes (restore from dump)
- **RPO**: 24 hours (daily backup schedule)
- **Procedure**: See [Section 18 - Disaster Recovery](#disaster-recovery-procedures)

### Cost Notes

- PostgreSQL is open source, zero license cost
- Storage: ~1 GB per 100K rows (varies by schema)
- pgvector adds ~4 KB per vector (1024 dimensions)
- Backup storage: ~30% of DB size compressed

---

## 5. Qdrant Vector Database

### Overview

| Property | Value |
|----------|-------|
| Image | `qdrant/qdrant:v1.12.4` |
| Container | `meepleai-qdrant` |
| Ports | PostgreSQL :5432 (HTTP API), 6334 (gRPC) |
| Volume | `qdrant_data` → `/qdrant/storage` |
| CPU / RAM Limit | 2.0 / 4G |
| CPU / RAM Reserved | 1.0 / 2G |
| Health Check | TCP check on `/readyz` (10s interval, 5s timeout, 10 retries, 10s start period) |
| Collection | `meepleai_documents` |
| Vector Dimension | 1024 |
| HNSW Config | M=16 (default) |

### Daily Operations

```bash
# Health check
curl http://localhost:PostgreSQL :5432/healthz

# Check cluster status
curl http://localhost:PostgreSQL :5432/cluster -H "api-key: $QDRANT_API_KEY"

# List collections
curl http://localhost:PostgreSQL :5432/collections -H "api-key: $QDRANT_API_KEY"

# Collection details (point count, config)
curl http://localhost:PostgreSQL :5432/collections/meepleai_documents \
  -H "api-key: $QDRANT_API_KEY"

# Collection size and segment info
curl http://localhost:PostgreSQL :5432/collections/meepleai_documents/cluster \
  -H "api-key: $QDRANT_API_KEY"

# Count points in collection
curl -X POST http://localhost:PostgreSQL :5432/collections/meepleai_documents/points/count \
  -H "api-key: $QDRANT_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{"exact": true}'

# View container logs
docker logs meepleai-qdrant --tail=50
```

### Backup & Restore

#### Backup (Snapshots)

```bash
# Create snapshot of a collection
curl -X POST "http://localhost:PostgreSQL :5432/collections/meepleai_documents/snapshots" \
  -H "api-key: $QDRANT_API_KEY"

# List snapshots
curl "http://localhost:PostgreSQL :5432/collections/meepleai_documents/snapshots" \
  -H "api-key: $QDRANT_API_KEY"

# Download snapshot
curl "http://localhost:PostgreSQL :5432/collections/meepleai_documents/snapshots/<snapshot_name>" \
  -H "api-key: $QDRANT_API_KEY" \
  --output qdrant_backup.snapshot

# Full storage snapshot (all collections)
curl -X POST "http://localhost:PostgreSQL :5432/snapshots" \
  -H "api-key: $QDRANT_API_KEY"
```

#### Restore

```bash
# Stop Qdrant
docker compose stop qdrant

# Upload snapshot to restore
curl -X POST "http://localhost:PostgreSQL :5432/collections/meepleai_documents/snapshots/upload" \
  -H "api-key: $QDRANT_API_KEY" \
  -H "Content-Type: multipart/form-data" \
  -F "snapshot=@qdrant_backup.snapshot"

# Alternatively: restore from full snapshot
curl -X POST "http://localhost:PostgreSQL :5432/snapshots/upload" \
  -H "api-key: $QDRANT_API_KEY" \
  -F "snapshot=@full_backup.snapshot"

# Start Qdrant
docker compose start qdrant
```

**Backup policy**: Weekly snapshots, retained for 30 days. Vectors can be regenerated from source documents via the embedding pipeline.

### Scaling & Performance Tuning

#### RAM Requirements Per User

| User Count | Vectors (est.) | RAM Required | Strategy |
|-----------|----------------|-------------|----------|
| < 1,000 | ~156K | ~400 MB | In-memory (default) |
| 1,000 - 10,000 | ~1.56M | ~4 GB | In-memory, 4G limit sufficient |
| 10,000 - 50,000 | ~7.8M | ~6 GB+ | Enable mmap or quantization |
| > 50,000 | > 7.8M | > 6 GB | Sharding required |

**Calculation**: ~156 vectors per user x ~2.5 KB per vector (1024-dim float32) = ~390 KB/user.

#### Enable Memory-Mapped Storage (for large datasets)

```bash
curl -X PATCH "http://localhost:PostgreSQL :5432/collections/meepleai_documents" \
  -H "api-key: $QDRANT_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{
    "optimizers_config": {
      "memmap_threshold": 20000
    }
  }'
```

#### Enable Scalar Quantization (reduce RAM ~4x)

```bash
curl -X PATCH "http://localhost:PostgreSQL :5432/collections/meepleai_documents" \
  -H "api-key: $QDRANT_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{
    "quantization_config": {
      "scalar": {
        "type": "int8",
        "always_ram": true
      }
    }
  }'
```

### Upgrade & Migration

```bash
# 1. Create snapshot before upgrade
curl -X POST "http://localhost:PostgreSQL :5432/snapshots" -H "api-key: $QDRANT_API_KEY"

# 2. Update image tag in docker-compose.yml
# image: qdrant/qdrant:v1.13.0

# 3. Pull and recreate
docker compose pull qdrant
docker compose up -d qdrant

# 4. Verify
curl http://localhost:PostgreSQL :5432/healthz
curl http://localhost:PostgreSQL :5432/collections/meepleai_documents -H "api-key: $QDRANT_API_KEY"
```

### Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| Health check fails | `curl http://localhost:PostgreSQL :5432/healthz` | Check logs: `docker logs meepleai-qdrant` |
| High memory usage | Collection growing beyond limit | Enable mmap or quantization |
| Slow search | Large collection, no optimization | Rebuild HNSW index, enable quantization |
| Collection not found | Wrong collection name | `curl localhost:PostgreSQL :5432/collections` to list |
| API key rejected | Secret mismatch | Verify `qdrant.secret` |
| gRPC connection refused | Port 6334 not exposed | Check compose override exposes 6334 |

### Disaster Recovery

- **RTO**: 15-30 minutes (restore from snapshot)
- **RPO**: 7 days (weekly snapshots) — vectors are re-generatable from source docs
- **Nuclear option**: Delete collection and re-embed all documents through the pipeline

### Cost Notes

- Qdrant is open source, zero license cost
- RAM-dominant cost: ~2.5 KB per 1024-dim vector
- Quantization reduces storage 4x at minor quality loss
- Snapshots: ~60-80% of live storage size

---

## 6. Redis Cache

### Overview

| Property | Value |
|----------|-------|
| Image | `redis:7.4.1-alpine3.20` |
| Container | `meepleai-redis` |
| Port | 6379 |
| Volume | Bind mount: `./redis/redis.conf` → `/etc/redis/redis.conf:ro` |
| CPU / RAM Limit | 1.0 / 1G |
| CPU / RAM Reserved | 0.5 / 512M |
| Health Check | `redis-cli ping` (10s interval, 3s timeout, 5 retries) |
| Auth | Password from `redis.secret` via `REDIS_PASSWORD` env var |

### Redis Configuration

The `redis.conf` at `infra/redis/redis.conf` sets:

```
appendonly yes
maxmemory 768mb
maxmemory-policy allkeys-lru
```

- **appendonly yes**: AOF persistence — every write is logged for durability
- **maxmemory 768mb**: Hard cap within the 1G container limit (leaves room for overhead)
- **maxmemory-policy allkeys-lru**: When full, evicts least-recently-used keys across all keyspaces

### Daily Operations

```bash
# Ping (authentication required)
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" ping

# Server info summary
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" INFO stats

# Memory usage
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" INFO memory

# Connected clients
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" INFO clients

# Find large keys
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" --bigkeys

# Key count per database
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" INFO keyspace

# Monitor live commands (use briefly — high overhead)
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" MONITOR

# Check eviction stats
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" INFO stats | grep evicted

# View container logs
docker logs meepleai-redis --tail=50
```

### Backup & Restore

#### Backup

```bash
# Trigger background save
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" BGSAVE

# Wait for save to complete
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" LASTSAVE

# Copy dump file out
docker cp meepleai-redis:/data/dump.rdb "redis_backup_$(date +%Y%m%d).rdb"

# Copy AOF file (if needed)
docker cp meepleai-redis:/data/appendonly.aof "redis_aof_$(date +%Y%m%d).aof"
```

#### Restore

```bash
# Stop Redis
docker compose stop redis

# Copy backup into container volume
docker cp redis_backup_20260316.rdb meepleai-redis:/data/dump.rdb

# Start Redis
docker compose start redis

# Verify
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" DBSIZE
```

**Backup policy**: Redis is used as a cache. Full restore from backup is rarely needed — the API repopulates the cache on startup. Back up weekly for convenience.

### Scaling & Performance Tuning

| Scenario | maxmemory | Notes |
|----------|-----------|-------|
| Development | 256 MB | Minimal cache |
| Small prod (~100 users) | 512 MB | Default sufficient |
| Medium prod (~1K users) | 768 MB | Current config |
| Large prod (~10K users) | 1.5 GB | Increase container limit to 2G |

```bash
# Check current maxmemory at runtime
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" CONFIG GET maxmemory

# Change maxmemory at runtime (does not survive restart)
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" CONFIG SET maxmemory 1073741824

# Persist change: edit infra/redis/redis.conf and restart
```

### Upgrade & Migration

```bash
# 1. Backup
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" BGSAVE
docker cp meepleai-redis:/data/dump.rdb redis_pre_upgrade.rdb

# 2. Update image in docker-compose.yml
# image: redis:7.6-alpine

# 3. Pull and recreate
docker compose pull redis
docker compose up -d redis

# 4. Verify
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" INFO server | grep redis_version
```

### Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| PONG not returned | Wrong password | Verify `redis.secret` |
| High eviction rate | `INFO stats` → `evicted_keys` | Increase `maxmemory` or review key TTLs |
| OOM kill | Container exceeds memory limit | Increase container limit + `maxmemory` |
| Connection refused | Redis not started | `docker compose restart redis` |
| Slow commands | `SLOWLOG GET 10` | Optimize key patterns, avoid `KEYS *` |
| AOF rewrite stuck | Disk I/O or memory pressure | Check disk space, restart Redis |

```bash
# Flush all keys (DANGER — clears entire cache)
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" FLUSHALL

# View slow log
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" SLOWLOG GET 10
```

### Disaster Recovery

- **RTO**: < 5 minutes (restart, cache warms from API)
- **RPO**: N/A (cache is ephemeral; data lives in PostgreSQL)
- **Recovery**: Simply restart Redis; API repopulates cache automatically

### Cost Notes

- Redis is open source, zero license cost
- RAM only: ~768 MB allocation
- No persistent storage cost (AOF is small for cache workloads)

---

## 7. API Service (.NET 9)

### Overview

| Property | Value |
|----------|-------|
| Image | Custom build from `apps/api/src/Api/Dockerfile` |
| Container | `meepleai-api` |
| Port | 8080 |
| Volumes | `pdf_uploads` → `/app/pdf_uploads`, `infra/secrets` → `/app/infra/secrets:ro` |
| CPU / RAM Limit | 2.0 / 4G |
| CPU / RAM Reserved | 1.0 / 2G |
| Health Check | `curl --fail http://localhost:8080/` (10s interval, 5s timeout, 12 retries, 20s start period) |
| Depends On | postgres (healthy), qdrant (started), redis (healthy) |
| Entrypoint | `/scripts/load-secrets-env.sh` → `dotnet Api.dll` |

### Daily Operations

```bash
# Check health
curl http://localhost:8080/

# API documentation (browser)
# http://localhost:8080/scalar/v1

# View recent logs
docker logs meepleai-api --tail=100

# Follow logs in real-time
docker logs meepleai-api -f

# Check resource usage
docker stats meepleai-api --no-stream

# Restart without downtime (depends on orchestrator)
docker compose restart api

# Run database migrations (from host)
cd apps/api/src/Api && dotnet ef database update
```

### Backup & Restore

The API is stateless except for:
1. **pdf_uploads volume**: Uploaded PDF files stored on disk
2. **Database state**: Managed by PostgreSQL (see Section 4)

```bash
# Backup pdf_uploads volume
docker run --rm -v meepleai_pdf_uploads:/data -v $(pwd):/backup alpine \
  tar czf /backup/pdf_uploads_$(date +%Y%m%d).tar.gz -C /data .

# Restore pdf_uploads volume
docker run --rm -v meepleai_pdf_uploads:/data -v $(pwd):/backup alpine \
  sh -c "cd /data && tar xzf /backup/pdf_uploads_20260316.tar.gz"
```

### Scaling & Performance Tuning

```bash
# Monitor request latency and error rates via Prometheus
# PromQL: histogram_quantile(0.95, rate(http_request_duration_seconds_bucket[5m]))
# PromQL: rate(http_requests_total{status=~"5.."}[5m]) / rate(http_requests_total[5m]) * 100

# Check GC pressure (.NET specific)
docker exec meepleai-api dotnet-counters monitor --process-id 1 System.Runtime

# Increase worker threads if needed (via environment variable)
# DOTNET_ThreadPool_MinThreads=50
```

| Load | CPU Limit | RAM Limit | Notes |
|------|-----------|-----------|-------|
| Dev / < 100 users | 1.0 | 2G | Default sufficient |
| Small prod (~500) | 2.0 | 4G | Current config |
| Medium prod (~2K) | 4.0 | 8G | Consider horizontal scaling |

### Upgrade & Migration

```bash
# 1. Build new image
cd apps/api && docker build -f src/Api/Dockerfile -t meepleai-api:new .

# 2. Apply database migrations first
cd src/Api && dotnet ef database update

# 3. Recreate container with new image
cd infra && docker compose up -d --build api

# 4. Verify health
curl http://localhost:8080/
docker logs meepleai-api --tail=20
```

### Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| 503 during startup | Dependencies not ready | Check postgres, qdrant, redis health |
| High memory (> 3G) | Memory leak or GC pressure | Check `dotnet-counters`, restart |
| 500 errors | `docker logs meepleai-api` | Check stack traces, DB connectivity |
| Slow responses | P95 > 1s | Check DB queries, Redis hit rate |
| Can't reach DB | Connection string wrong | Verify `database.secret` |
| Secret load fails | Missing `.secret` files | Run `setup-secrets.ps1 -SaveGenerated` |
| PDF upload fails | Volume permission issue | Check `pdf_uploads` mount |

```bash
# Force restart
docker compose restart api

# Rebuild from scratch
docker compose up -d --build --force-recreate api

# Check EF Core migration status
cd apps/api/src/Api && dotnet ef migrations list
```

### Disaster Recovery

- **RTO**: 5-10 minutes (rebuild container, apply migrations)
- **RPO**: N/A (stateless; state is in PostgreSQL + pdf_uploads volume)
- **Recovery**: Rebuild image → start container → verify health

### Cost Notes

- .NET 9 runtime is free and open source
- Primary cost is CPU/RAM allocation (2.0/4G)
- Build time: ~2-3 minutes for Docker image

---

## 8. Web Service (Next.js 16)

### Overview

| Property | Value |
|----------|-------|
| Image | Custom build from `apps/web/Dockerfile` |
| Container | `meepleai-web` |
| Port | 3000 |
| Volume | None |
| CPU / RAM Limit | 1.0 / 1G |
| CPU / RAM Reserved | 0.5 / 512M |
| Health Check | `curl -f http://localhost:3000/` (15s interval, 5s timeout, 12 retries, 60s start period) |
| Depends On | api (healthy) |

### Daily Operations

```bash
# Check health
curl http://localhost:3000/

# View logs
docker logs meepleai-web --tail=50

# Check resource usage
docker stats meepleai-web --no-stream

# Restart
docker compose restart web
```

### Backup & Restore

The web service is fully stateless — no backup needed. All state is in the API/database.

### Scaling & Performance Tuning

| Load | CPU | RAM | Notes |
|------|-----|-----|-------|
| Dev | 0.5 | 512M | SSR minimal load |
| Small prod | 1.0 | 1G | Current config |
| Medium prod | 2.0 | 2G | Higher SSR concurrency |

Next.js performance considerations:
- Enable ISR (Incremental Static Regeneration) for heavy pages
- Monitor SSR memory via `docker stats`
- Use `NEXT_PUBLIC_*` environment variables for client-side config

### Upgrade & Migration

```bash
# 1. Install dependencies and build
cd apps/web && pnpm install && pnpm build

# 2. Rebuild Docker image and restart
cd infra && docker compose up -d --build web

# 3. Verify
curl http://localhost:3000/
```

### Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| White screen | JS bundle error | Check browser console, rebuild: `rm -rf .next && pnpm build` |
| 503 on load | API not healthy | Check API health first |
| Slow first load | SSR compilation | Pre-warm after deploy |
| OOM kill | SSR memory spike | Increase RAM limit to 2G |
| Hydration error | Server/client mismatch | Check for `Math.random()` or `Date.now()` in components |
| Build fails | Dependency issue | `rm -rf node_modules .next && pnpm install && pnpm build` |

### Disaster Recovery

- **RTO**: 2-5 minutes (rebuild and restart)
- **RPO**: N/A (stateless)

### Cost Notes

- Zero license cost (Next.js is open source)
- Lightweight resource usage (1.0 CPU / 1G RAM)
- Build time: ~1-2 minutes

---

## 9. Ollama LLM Runtime

### Overview

| Property | Value |
|----------|-------|
| Image | `ollama/ollama:0.5.4` |
| Container | `meepleai-ollama` |
| Port | 11434 |
| Profile | `ai` |
| Volume | `ollama_data` → `/root/.ollama` |
| CPU / RAM Limit | 4.0 / 8G |
| CPU / RAM Reserved | 2.0 / 4G |
| Health Check | `ollama list` (10s interval, 5s timeout, 5 retries, 20s start period) |

**Init container**: `ollama-pull` (curlimages/curl:8.12.1) runs once after Ollama is healthy to pull the `nomic-embed-text` model. CPU 1.0 / RAM 512M, `restart: "no"`.

### First-Time Model Setup

The compose stack auto-pulls a baseline embedding model, but the LLM models needed by the RAG pipeline must be pulled separately. Use the idempotent helper script:

```bash
# Pulls qwen2.5:1.5b + mxbai-embed-large by default (idempotent — skips models already pulled)
docker exec meepleai-ollama bash /scripts/ollama-init.sh

# Pull additional / different models
docker exec -e OLLAMA_MODELS="qwen2.5:1.5b mxbai-embed-large llama3:8b" \
  meepleai-ollama bash /scripts/ollama-init.sh
```

**Verify**:

```bash
docker exec meepleai-ollama ollama list
# Expected output: rows for each model in OLLAMA_MODELS
```

**Troubleshooting** — if the RAG chat endpoint returns a `503` / "LLM model '...' is not available" error, the model is missing on the Ollama server. Run the script above with the model name from the error message.

> **Note** (post-PR #267 fix): `OllamaLlmClient` now detects HTTP 404 with "model" in the body and surfaces a distinctive error pointing operators to the exact `ollama pull` command. The previous behaviour returned an empty RAG response silently.

### Daily Operations

```bash
# Check running models
docker exec meepleai-ollama ollama list

# Test model inference
docker exec meepleai-ollama ollama run nomic-embed-text "test"

# Check model storage
docker exec meepleai-ollama du -sh /root/.ollama/models/

# Pull a new model
docker exec meepleai-ollama ollama pull nomic-embed-text

# View logs
docker logs meepleai-ollama --tail=50

# Check GPU availability (if applicable)
docker exec meepleai-ollama ollama ps
```

### Backup & Restore

```bash
# Backup model data (large — several GB)
docker run --rm -v meepleai_ollama_data:/data -v $(pwd):/backup alpine \
  tar czf /backup/ollama_models_$(date +%Y%m%d).tar.gz -C /data .

# Restore
docker run --rm -v meepleai_ollama_data:/data -v $(pwd):/backup alpine \
  sh -c "cd /data && tar xzf /backup/ollama_models_20260316.tar.gz"
```

**Alternative**: Skip backup entirely — models can be re-pulled. The `ollama-pull` init container handles this automatically.

### Scaling & Performance Tuning

| Configuration | CPU | RAM | Use Case |
|--------------|-----|-----|----------|
| CPU-only (default) | 4.0 | 8G | Development, small models |
| GPU passthrough | 4.0 | 8G + GPU | Production inference |

To enable GPU passthrough (NVIDIA):
```yaml
# In compose override
ollama:
  deploy:
    resources:
      reservations:
        devices:
          - driver: nvidia
            count: 1
            capabilities: [gpu]
```

### Upgrade & Migration

```bash
# 1. Note current models
docker exec meepleai-ollama ollama list

# 2. Update image tag
# image: ollama/ollama:0.6.0

# 3. Pull and recreate (models persist in volume)
docker compose pull ollama
docker compose --profile ai up -d ollama

# 4. Verify models still available
docker exec meepleai-ollama ollama list
```

### Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| Model not found | `ollama list` empty | `ollama pull nomic-embed-text` |
| OOM kill | Model too large for RAM | Use smaller model or increase RAM |
| Slow inference | CPU-only, large model | Enable GPU or use quantized models |
| Pull timeout | Network issue | Retry: `docker exec meepleai-ollama ollama pull nomic-embed-text` |
| ollama-pull fails | Ollama not healthy yet | Check Ollama health, increase start_period |

### Disaster Recovery

- **RTO**: 5-15 minutes (restart + model pull)
- **RPO**: N/A (models are re-downloadable)

### Cost Notes

- Ollama is free and open source
- RAM-heavy: 8G reserved for model inference
- Model storage: 1-5 GB per model in volume
- GPU recommended for production inference workloads

---

## 10. Embedding Service

### Overview

| Property | Value |
|----------|-------|
| Image | Custom build from `apps/embedding-service/Dockerfile` |
| Container | `meepleai-embedding` |
| Port | 8000 |
| Profile | `ai` |
| Volume | None (model cached in image or downloaded at startup) |
| CPU / RAM Limit | 2.0 / 4G |
| CPU / RAM Reserved | 1.0 / 2G |
| Health Check | `curl -f http://localhost:8000/health` (30s interval, 10s timeout, 3 retries, 60s start period) |

The embedding service runs `sentence-transformers` models to generate 1024-dimensional vectors from text. It is a dependency of the orchestration service.

### Daily Operations

```bash
# Health check
curl http://localhost:8000/health

# Test embedding generation
curl -X POST http://localhost:8000/embed \
  -H "Content-Type: application/json" \
  -d '{"text": "test sentence"}'

# View logs
docker logs meepleai-embedding --tail=50

# Resource usage
docker stats meepleai-embedding --no-stream
```

### Backup & Restore

No persistent state. Models are baked into the Docker image or downloaded at startup. Rebuild the image to restore.

### Scaling & Performance Tuning

| Load | CPU | RAM | Notes |
|------|-----|-----|-------|
| Dev | 1.0 | 2G | Single model loaded |
| Prod (< 100 req/min) | 2.0 | 4G | Current config |
| Prod (> 100 req/min) | 4.0 | 8G | Consider batching |

Performance tips:
- Batch embedding requests where possible
- Model loads into RAM once at startup (~1-2 GB)
- Inference is CPU-bound; GPU dramatically improves throughput

### Upgrade & Migration

```bash
# Rebuild with updated model or code
cd infra && docker compose --profile ai up -d --build embedding-service

# Verify
curl http://localhost:8000/health
```

### Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| Slow startup (>60s) | Model downloading | Pre-bake model in Dockerfile |
| OOM kill | Model + batches exceed RAM | Reduce batch size or increase RAM |
| 500 on /embed | Model load failure | Check logs, rebuild image |
| Connection refused | Service not started | `docker compose --profile ai up -d embedding-service` |

### Disaster Recovery

- **RTO**: 2-5 minutes (rebuild + restart)
- **RPO**: N/A (stateless)

### Cost Notes

- sentence-transformers is open source
- RAM: ~2 GB for model, ~2 GB for inference headroom
- CPU-bound inference; GPU optional but beneficial

---

## 11. Document Processing Services

This section covers two document processing services that extract text and structure from PDFs.

### 11a. Unstructured Service

#### Overview

| Property | Value |
|----------|-------|
| Image | Custom build from `apps/unstructured-service/Dockerfile` |
| Container | `meepleai-unstructured` |
| Port | 8001 |
| Profile | `ai` |
| Volume | `unstructured_temp` → `/tmp/pdf-extraction` |
| CPU / RAM Limit | 2.0 / 2G |
| CPU / RAM Reserved | 1.0 / 1G |
| Health Check | `curl -f http://localhost:8001/health` (30s interval, 10s timeout, 3 retries, 20s start period) |

The Unstructured service handles PDF parsing, text extraction, and document chunking using the Unstructured Python library.

#### Daily Operations

```bash
# Health check
curl http://localhost:8001/health

# View logs
docker logs meepleai-unstructured --tail=50

# Check temp directory size
docker exec meepleai-unstructured du -sh /tmp/pdf-extraction/

# Clean temp files (safe — these are intermediate processing files)
docker exec meepleai-unstructured rm -rf /tmp/pdf-extraction/*
```

#### Backup & Restore

No persistent state. The `unstructured_temp` volume holds temporary processing files that can be safely deleted. Source PDFs are in the API's `pdf_uploads` volume.

#### Scaling & Performance Tuning

| Load | CPU | RAM | Notes |
|------|-----|-----|-------|
| Dev | 1.0 | 1G | Light PDF processing |
| Prod (< 50 PDFs/day) | 2.0 | 2G | Current config |
| Prod (> 50 PDFs/day) | 4.0 | 4G | PDF processing is CPU-heavy |

#### Upgrade & Migration

```bash
cd infra && docker compose --profile ai up -d --build unstructured-service
curl http://localhost:8001/health
```

#### Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| PDF extraction fails | Check logs for parsing errors | `docker logs meepleai-unstructured` |
| Temp disk full | Large PDFs accumulate | Clean temp: `rm -rf /tmp/pdf-extraction/*` |
| OOM on large PDF | PDF exceeds RAM limit | Process smaller chunks or increase RAM |
| Slow extraction | CPU-bound OCR | Increase CPU limit |

#### Disaster Recovery

- **RTO**: 2-5 minutes (rebuild)
- **RPO**: N/A (stateless; source PDFs in API volume)

#### Cost Notes

- Open source (Unstructured library)
- CPU-intensive during PDF processing; idle otherwise
- Temp storage: negligible (cleaned after processing)

---

### 11b. SmolDocling Service

#### Overview

| Property | Value |
|----------|-------|
| Image | Custom build from `apps/smoldocling-service/Dockerfile` |
| Container | `meepleai-smoldocling` |
| Port | 8002 |
| Profile | `ai` |
| Volumes | `smoldocling_temp` → `/tmp/pdf-processing`, `smoldocling_models` → `/root/.cache/huggingface` |
| CPU / RAM Limit | 2.0 / 4G |
| CPU / RAM Reserved | 1.0 / 2G |
| Health Check | `curl -f http://localhost:8002/health` (60s interval, 15s timeout, 3 retries, 120s start period) |

SmolDocling provides advanced PDF processing with OCR capabilities using Hugging Face models. It has a longer startup time (up to 120s) due to model loading.

#### Daily Operations

```bash
# Health check
curl http://localhost:8002/health

# View logs
docker logs meepleai-smoldocling --tail=50

# Check model cache size
docker exec meepleai-smoldocling du -sh /root/.cache/huggingface/

# Check temp directory
docker exec meepleai-smoldocling du -sh /tmp/pdf-processing/
```

#### Backup & Restore

```bash
# Backup model cache (avoids re-download on rebuild)
docker run --rm -v meepleai_smoldocling_models:/data -v $(pwd):/backup alpine \
  tar czf /backup/smoldocling_models_$(date +%Y%m%d).tar.gz -C /data .
```

Models can be re-downloaded from Hugging Face if the cache is lost — backup is optional.

#### Scaling & Performance Tuning

| Load | CPU | RAM | Notes |
|------|-----|-----|-------|
| Dev | 1.0 | 2G | Slow but functional |
| Prod | 2.0 | 4G | Current config |
| Heavy OCR | 4.0 | 8G | GPU recommended |

#### Upgrade & Migration

```bash
cd infra && docker compose --profile ai up -d --build smoldocling-service
# Allow 120s for model loading
sleep 30 && curl http://localhost:8002/health
```

#### Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| Very slow startup | Model downloading from HF | Check `smoldocling_models` volume exists |
| OOM kill | Model + inference exceeds 4G | Increase RAM limit to 6G |
| Health check timeout | 120s start_period too short | Increase start_period to 180s |
| Model download fails | Network/HF outage | Retry; check HF status page |

#### Disaster Recovery

- **RTO**: 5-15 minutes (rebuild + model download)
- **RPO**: N/A (stateless)

#### Cost Notes

- Open source (SmolDocling / Hugging Face)
- Model cache: 1-3 GB in `smoldocling_models` volume
- RAM-heavy: 4G minimum for model + inference

---

## 12. Reranker Service

### Overview

| Property | Value |
|----------|-------|
| Image | Custom build from `apps/reranker-service/Dockerfile` |
| Container | `meepleai-reranker` |
| Port | 8003 |
| Profile | `ai` |
| Volume | `reranker_models` → `/home/reranker/.cache/huggingface` |
| CPU / RAM Limit | 2.0 / 2G |
| CPU / RAM Reserved | 1.0 / 1G |
| Health Check | `curl -f http://localhost:8003/health` (30s interval, 10s timeout, 3 retries, 120s start period) |

The reranker service uses a cross-encoder model to re-rank search results for improved RAG quality. It is a dependency of the orchestration service.

### Daily Operations

```bash
# Health check
curl http://localhost:8003/health

# View logs
docker logs meepleai-reranker --tail=50

# Check model cache
docker exec meepleai-reranker du -sh /home/reranker/.cache/huggingface/

# Resource usage
docker stats meepleai-reranker --no-stream
```

### Backup & Restore

```bash
# Backup model cache
docker run --rm -v meepleai_reranker_models:/data -v $(pwd):/backup alpine \
  tar czf /backup/reranker_models_$(date +%Y%m%d).tar.gz -C /data .
```

Models re-downloadable from Hugging Face — backup is convenience only.

### Scaling & Performance Tuning

| Load | CPU | RAM | Notes |
|------|-----|-----|-------|
| Dev | 1.0 | 1G | Single-query reranking |
| Prod (< 50 req/min) | 2.0 | 2G | Current config |
| Prod (> 50 req/min) | 4.0 | 4G | Batch reranking, increase concurrency |

Cross-encoder models are more compute-intensive than bi-encoders. Reranking is typically the bottleneck in the RAG pipeline.

### Upgrade & Migration

```bash
cd infra && docker compose --profile ai up -d --build reranker-service
sleep 30 && curl http://localhost:8003/health
```

### Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| Slow startup | Model download | Ensure `reranker_models` volume persists |
| OOM kill | Model exceeds 2G | Increase RAM to 4G |
| Low reranking quality | Model version issue | Rebuild with updated model |
| Connection timeout | Start period too short | Increase from 120s to 180s |

### Disaster Recovery

- **RTO**: 5-15 minutes (rebuild + model download)
- **RPO**: N/A (stateless)

### Cost Notes

- Open source (cross-encoder from Hugging Face)
- Model cache: 500 MB - 1 GB
- Inference is CPU-bound; GPU dramatically speeds up reranking

---

## 13. Orchestration Service

### Overview

| Property | Value |
|----------|-------|
| Image | Custom build from `apps/orchestration-service/Dockerfile` |
| Container | `meepleai-orchestrator` |
| Port | 8004 |
| Profile | `ai` |
| Volume | None |
| CPU / RAM Limit | 2.0 / 4G |
| CPU / RAM Reserved | 1.0 / 2G |
| Health Check | `curl -f http://localhost:8004/health` (30s interval, 10s timeout, 3 retries, 60s start period) |
| Depends On | embedding-service (started), reranker-service (started), postgres (healthy), redis (healthy) |

The orchestration service coordinates the AI pipeline: it receives queries from the API, calls the embedding service for vector search, calls the reranker for result quality, and manages multi-agent AI workflows.

### Daily Operations

```bash
# Health check
curl http://localhost:8004/health

# View logs
docker logs meepleai-orchestrator --tail=50

# Resource usage
docker stats meepleai-orchestrator --no-stream
```

### Backup & Restore

No persistent state. The orchestration service is a pure coordinator.

### Scaling & Performance Tuning

| Load | CPU | RAM | Notes |
|------|-----|-----|-------|
| Dev | 1.0 | 2G | Low concurrency |
| Prod (< 100 req/min) | 2.0 | 4G | Current config |
| Prod (> 100 req/min) | 4.0 | 8G | Increase for concurrent pipelines |

The orchestrator's performance is bounded by its downstream services (embedding, reranker, Qdrant). Optimize those first.

### Upgrade & Migration

```bash
cd infra && docker compose --profile ai up -d --build orchestration-service
curl http://localhost:8004/health
```

### Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| 503 at startup | Dependencies not ready | Check embedding + reranker + postgres + redis health |
| Timeout on queries | Downstream service slow | Check embedding/reranker latency |
| Pipeline errors | `docker logs meepleai-orchestrator` | Check full pipeline: embed → search → rerank |
| Memory growth | Accumulating context | Restart: `docker compose restart orchestration-service` |

### Disaster Recovery

- **RTO**: 2-5 minutes (rebuild + restart)
- **RPO**: N/A (stateless coordinator)

### Cost Notes

- Custom Python service, no license cost
- RAM: 4G allocation covers concurrent pipeline management
- Depends on all other AI services being available

---

## 14. Monitoring Stack

### Overview

The monitoring stack runs under the `monitoring` profile and consists of five services.

| Service | Role | Port | CPU/RAM |
|---------|------|------|---------|
| Prometheus | Metrics collection & alerting | 9090 | 1.0 / 2G |
| Grafana | Dashboards & visualization | 3001 | 1.0 / 1G |
| Alertmanager | Alert routing & notification | 9093 | 0.5 / 512M |
| Node Exporter | Host-level metrics | 9100 | 0.5 / 256M |
| cAdvisor | Container-level metrics | 8080 | 0.5 / 512M |

### Starting the Monitoring Stack

```bash
cd infra
docker compose -f docker-compose.yml -f compose.dev.yml --profile monitoring up -d
```

### Health checks of opt-in services (#3339, #3617)

**Regola: un servizio opt-in va monitorato quando è attivo, e solo allora.**

Alcuni health check sono registrati condizionalmente, in base alla presenza della URL del servizio
in configurazione (`HealthCheckServiceExtensions`): `orchestrator` su `ORCHESTRATION_SERVICE_URL`,
`ollama` su `OLLAMA_URL`. Il motivo è che le due condizioni sbagliate falliscono entrambe, in
direzioni opposte:

- registrare il check per un servizio **non deployato** produce un Degraded permanente — rumore che
  insegna a ignorare il report (era #3339);
- non registrarlo per un servizio **che gira** lascia un servizio non monitorato che sembra
  monitorato: se degrada durante una sessione, `/health` non lo dice (era #3617).

La condizione corretta non è «quale ambiente» ma «il servizio è attivo». Poiché le env var di
compose non sono condizionabili per profilo, l'attivazione passa da un file di override applicato
solo dal target che avvia il profilo.

| Comando | orchestration gira | `ORCHESTRATION_SERVICE_URL` | check `orchestrator` |
|---|---|---|---|
| `make staging-minimal` | no | non settata | non registrato |
| `make staging-with-tutor` | sì | `compose.staging.tutor.yml` | registrato |
| `make staging-tutor-down` | no (rimosso) | rimossa ricreando `api` | non registrato |
| dev / prod | sì | `compose.dev.yml` / `compose.prod.yml` | registrato |

> ⚠️ `staging-tutor-down` deve ricreare il container `api`, non solo fermare orchestration: un
> container avviato con l'override conserva la variabile finché vive, e il check resterebbe
> registrato su un servizio ormai assente — di nuovo #3339, per giunta in una forma transitoria che
> non si spiega leggendo `compose.staging.yml`.

### Prometheus

#### Configuration

| Setting | Value |
|---------|-------|
| Image | `prom/prometheus:v3.7.0` |
| Container | `meepleai-prometheus` |
| Config | `infra/prometheus.yml` (mounted read-only) |
| Rules | `infra/prometheus-rules.yml` (mounted read-only) |
| Volume | `prometheus_data` → `/prometheus` |
| Retention | 30 days |
| Max Storage | 5 GB |
| Scrape Interval | 15 seconds |
| Health Check | `wget --spider -q http://localhost:9090/-/healthy` |

#### Alert Rule Categories

Un file in `infra/prometheus/alerts/` e' attivo solo se e' **anche** montato nel compose **e**
elencato in `rule_files` di `infra/prometheus.yml`. La colonna «attivo» dice se lo e' davvero.

| Category | Examples | attivo |
|----------|---------|--------|
| infrastructure | Disk < 20% su `/` | si (#3798) |
| provider-quota | Quota provider < 20% / < 5% | si (#3798) |
| api-performance, quality-metrics | error rate, p95, RAG quality | si, ma da `prometheus-rules.yml` |
| cache-performance, database-health | Redis / Postgres down | si (#3813) — `postgres-exporter` e `redis-exporter` deployati, `pg_up`/`redis_up` esistono |
| pdf-processing | Estrazione per stage, qualita', durata, upload | si (#3814) — le metriche `meepleai_pdf_*` **sono** dichiarate: erano i nomi nelle regole a non essere quelli esposti |
| ~~prompt-management~~ | — | **rimosso** (#3814): la feature esiste ma nessuna metrica `meepleai_prompt_*` e' dichiarata, e nessuno agirebbe su quegli alert |
| ~~e2e-tests~~ | — | **rimosso** (#3814): presupponeva un Pushgateway e un push da CI mai realizzati. Con esso `prometheus/prometheus.e2e.yml`, config orfana che non era usata da alcun compose |
| http-retry, domain-event-outbox | retry, outbox | non sono regole Prometheus: sono file **Grafana**, spostati in `infra/monitoring/grafana/alerting/` (#3821) |

#### Key Alert Thresholds

| Metric | Threshold | Duration | Severity |
|--------|-----------|----------|----------|
| CPU usage | > 80% | 10 min | Warning |
| Memory usage | > 85% | 10 min | Warning |
| Disk free | < 20% | 30 min | Critical |
| Error rate | > 5% | 5 min | Critical |
| Latency P95 | > 1s | 10 min | Warning |
| Cache hit rate | < 70% | 15 min | Warning |

#### Key PromQL Queries

```promql
# Error rate (5xx / total)
rate(http_requests_total{status=~"5.."}[5m]) / rate(http_requests_total[5m]) * 100

# Latency P95
histogram_quantile(0.95, rate(http_request_duration_seconds_bucket[5m]))

# Latency P99
histogram_quantile(0.99, rate(http_request_duration_seconds_bucket[5m]))

# Cache hit rate
rate(redis_keyspace_hits_total[5m]) / (rate(redis_keyspace_hits_total[5m]) + rate(redis_keyspace_misses_total[5m])) * 100

# Request throughput
sum(rate(http_requests_total[5m]))

# CPU usage by container
rate(container_cpu_usage_seconds_total[5m]) * 100

# Memory usage by container
container_memory_usage_bytes / container_spec_memory_limit_bytes * 100

# PostgreSQL active connections
pg_stat_activity_count{state="active"}

# pgvector table size
qdrant_collection_vectors_count{collection="meepleai_documents"}
```

#### Daily Operations

```bash
# Check Prometheus health
curl http://localhost:9090/-/healthy

# Reload config without restart
curl -X POST http://localhost:9090/-/reload

# Check active alerts
curl http://localhost:9090/api/v1/alerts

# Check targets (scrape status)
curl http://localhost:9090/api/v1/targets

# View logs
docker logs meepleai-prometheus --tail=50

# Check storage usage
docker exec meepleai-prometheus df -h /prometheus
```

### Grafana

#### Configuration

| Setting | Value |
|---------|-------|
| Image | `grafana/grafana:11.4.0` |
| Container | `meepleai-grafana` |
| Port | 3001 (mapped from container 3000) |
| Volume | `grafana_data` → `/var/lib/grafana` |
| Provisioning | `infra/grafana-datasources.yml`, `infra/grafana-dashboards.yml` |
| Dashboards | `infra/dashboards/` (mounted read-only) |
| Health Check | `wget --spider -q http://localhost:3000/api/health` |

#### Daily Operations

```bash
# Access Grafana UI
# http://localhost:3001 (default admin/admin on first login)

# Check health
curl http://localhost:3001/api/health

# API: list dashboards
curl -H "Authorization: Bearer $GRAFANA_API_KEY" http://localhost:3001/api/search

# View logs
docker logs meepleai-grafana --tail=50
```

#### Backup Grafana Data

```bash
# Backup dashboards and settings
docker run --rm -v meepleai_grafana_data:/data -v $(pwd):/backup alpine \
  tar czf /backup/grafana_data_$(date +%Y%m%d).tar.gz -C /data .
```

### Alertmanager

| Setting | Value |
|---------|-------|
| Image | `prom/alertmanager:v0.27.0` |
| Container | `meepleai-alertmanager` |
| Port | 9093 |
| Config | `infra/alertmanager.yml` |
| Volume | `alertmanager_data` |
| Health Check | `wget --spider -q http://localhost:9093/-/healthy` |

```bash
# Check health
curl http://localhost:9093/-/healthy

# View active alerts
curl http://localhost:9093/api/v2/alerts

# Silence an alert (example)
curl -X POST http://localhost:9093/api/v2/silences -H "Content-Type: application/json" \
  -d '{
    "matchers": [{"name": "alertname", "value": "HighCPU", "isRegex": false}],
    "startsAt": "2026-03-16T00:00:00Z",
    "endsAt": "2026-03-17T00:00:00Z",
    "createdBy": "operator",
    "comment": "Planned maintenance"
  }'

# View logs
docker logs meepleai-alertmanager --tail=50
```

### Node Exporter

| Setting | Value |
|---------|-------|
| Image | `prom/node-exporter:v1.8.2` |
| Container | `meepleai-node-exporter` |
| Port | 9100 |
| Volumes | `/` → `/host:ro` |
| CPU / RAM | 0.5 / 256M |

Exposes host-level metrics: CPU, memory, disk, network. Scraped by Prometheus.

```bash
# Check metrics endpoint
curl http://localhost:9100/metrics | head -20
```

### cAdvisor

| Setting | Value |
|---------|-------|
| Image | `gcr.io/cadvisor/cadvisor:v0.49.1` |
| Container | `meepleai-cadvisor` |
| Port | 8080 |
| Volumes | Docker socket, /sys, /var/lib/docker (all read-only) |
| CPU / RAM | 0.5 / 512M |
| Security | `no-new-privileges=true` |

Exposes per-container CPU, memory, network, and I/O metrics. Scraped by Prometheus.

```bash
# Check cAdvisor UI
# http://localhost:8080/containers/

# Check metrics
curl http://localhost:8080/metrics | head -20
```

### Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| No metrics in Grafana | Prometheus target down | Check `http://localhost:9090/targets` |
| Alert not firing | Rule syntax error | `curl -X POST http://localhost:9090/-/reload` |
| Grafana 502 | Prometheus unreachable | Check Prometheus health |
| Disk full (Prometheus) | Exceeded 5GB retention | Reduce retention or clean old data |
| cAdvisor crash | Docker socket access | Verify Docker socket mount |

### Disaster Recovery

- **RTO**: 5-10 minutes (restart stack)
- **RPO**: 30 days of metrics in Prometheus volume; Grafana dashboards auto-provisioned from files

### Cost Notes

- All components open source
- Total monitoring RAM: ~4.3 GB
- Prometheus storage: up to 5 GB (30-day retention)
- Grafana storage: < 100 MB

---

## 15. Automation Services

### Overview

The automation stack runs under the `automation` profile.

| Service | Role | Port(s) | CPU/RAM |
|---------|------|---------|---------|
| n8n | Workflow automation | 5678 | 1.0 / 1G |
| Mailpit | Email testing (SMTP trap) | 8025 (UI), 1025 (SMTP) | 0.5 / 128M |

### n8n Workflow Engine

#### Configuration

| Property | Value |
|----------|-------|
| Image | `n8nio/n8n:1.114.4` |
| Container | `meepleai-n8n` |
| Port | 5678 |
| Profile | `automation` |
| Depends On | postgres (healthy) |
| CPU / RAM Limit | 1.0 / 1G |
| Entrypoint | `/scripts/load-secrets-env.sh` → `n8n` |

#### Daily Operations

```bash
# Access n8n UI
# http://localhost:5678

# View logs
docker logs meepleai-n8n --tail=50

# Restart
docker compose --profile automation restart n8n
```

#### Backup & Restore

n8n stores workflows in PostgreSQL (shared database). Workflow data is backed up with the PostgreSQL dump (Section 4).

```bash
# Export specific workflows via API
curl http://localhost:5678/api/v1/workflows \
  -H "X-N8N-API-KEY: $N8N_API_KEY" > n8n_workflows_backup.json
```

#### Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| Can't access UI | Port not exposed | Check compose override |
| Workflow fails | Check execution logs in n8n UI | Fix workflow nodes |
| DB connection error | PostgreSQL not healthy | Check postgres health |
| Authentication issues | Secret not loaded | Verify secrets mount |

### Mailpit (Email Testing)

#### Configuration

| Property | Value |
|----------|-------|
| Image | `axllent/mailpit:v1.22` |
| Container | `mailpit` |
| Ports | 8025 (Web UI), 1025 (SMTP) |
| Profile | `automation` |
| Volume | `mailpit_data` → `/data` |
| CPU / RAM Limit | 0.5 / 128M |
| Health Check | `wget` on API + `nc` on SMTP (10s interval) |

Mailpit is a local SMTP server that catches all outgoing email. Configure the API to use `mailpit:1025` as the SMTP server in development.

#### Daily Operations

```bash
# Access Mailpit UI (view caught emails)
# http://localhost:8025

# Check SMTP is accepting connections
nc -z localhost 1025

# View logs
docker logs mailpit --tail=20

# API: list messages
curl http://localhost:8025/api/v1/messages
```

#### Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| No emails appearing | API not configured to use mailpit SMTP | Set SMTP host to `mailpit:1025` |
| SMTP connection refused | Mailpit not running | `docker compose --profile automation up -d mailpit` |
| UI not loading | Port 8025 not exposed | Check compose override |

### Disaster Recovery

- **RTO**: < 5 minutes
- **RPO**: n8n workflows backed up with PostgreSQL; Mailpit data is ephemeral

### Cost Notes

- Both services open source
- Very lightweight: 1.5 CPU / 1.1 GB RAM total
- Mailpit is development-only; not used in production

---

## 16. Storage Services

### Overview

The storage stack runs under the `storage` profile.

| Service | Role | Port(s) | CPU/RAM |
|---------|------|---------|---------|
| MinIO | S3-compatible object storage | 9000 (API), 9001 (Console) | 0.5 / 512M |
| minio-init | Bucket initialization (runs once) | - | - |

### MinIO S3 Storage

#### Configuration

| Property | Value |
|----------|-------|
| Image | `ghcr.io/meepleai-app/meepleai-monorepo/mirror/minio:RELEASE.2025-10-15` |
| Container | `meepleai-minio` |
| Ports | 9000 (S3 API), 9001 (Web Console) |
| Profile | `storage` |
| Volume | `minio_data` → `/data` |
| Command | `server /data --console-address ":9001"` |
| User | `root` — **obbligatorio**, vedi sotto |
| CPU / RAM Limit | 0.5 / 512M |
| Health Check | `wget -q --spider http://localhost:9000/minio/health/ready` |

**Perché un mirror GHCR e non `minio/minio`** (#3978): nel 2026-09 le immagini MinIO sono scomparse da Docker Hub a livello di *repository*, non di tag — `minio/minio` e `minio/mc` rispondono `denied` su qualunque tag, e lo stesso vale su quay.io, ghcr.io/minio e mirror.gcr.io. Le immagini sono ora copiate nel GHCR del progetto da `.github/workflows/mirror-upstream-images.yml`, pinnate per digest, e sono leggibili senza `docker login`.

**Perché `user: root`** (#3978): la ripubblicazione `alpine/minio` gira come utente `minio`, mentre la vecchia `minio/minio` girava come root. Un volume Docker nasce `root:root` 755, quindi il processo non-root non può scrivere in `/data` e il server muore con `FATAL Unable to initialize backend`. Succede **anche su un volume vuoto**, quindi non è un problema della sola migrazione: senza quella riga lo stack non parte nemmeno da zero.

**Perché la health check non usa più `mc ready local`** (#3978): quel `mc` veniva dal binario bundlato nell'immagine *server* di MinIO, e `alpine/minio` non lo contiene (`command -v mc` → assente). La probe passa all'endpoint HTTP di readiness, che è anche quello che i due workflow E2E interrogano dall'esterno. `wget` e non `curl`: nell'immagine c'è il wget di busybox, curl no.

**Init container** (`minio-init`): Uses `ghcr.io/meepleai-app/meepleai-monorepo/mirror/minio-client:2025.7.21` to create the `meepleai-uploads` bucket on first startup. Runs once and exits. Il suo entrypoint **verifica** il bucket con `mc ls` dopo `mc mb`: `mc mb --ignore-existing` stampa «Bucket created successfully» e ritorna 0 anche con l'alias non autenticato, quindi il suo codice di uscita non è evidenza che il bucket esista. L'immagine del client è **solo amd64** (il server è multi-arch): basta per il `minio-init` di sviluppo locale, non basterebbe su un host arm64.

#### Daily Operations

```bash
# Access MinIO Console
# http://localhost:9001 (login with MINIO_ROOT_USER/MINIO_ROOT_PASSWORD)

# Check health
curl http://localhost:9000/minio/health/ready

# List buckets (using mc CLI)
docker exec meepleai-minio mc alias set local http://localhost:9000 minioadmin minioadmin123
docker exec meepleai-minio mc ls local/

# Check bucket size
docker exec meepleai-minio mc du local/meepleai-uploads

# View logs
docker logs meepleai-minio --tail=50
```

#### Backup & Restore

```bash
# Backup MinIO data
docker run --rm -v meepleai_minio_data:/data -v $(pwd):/backup alpine \
  tar czf /backup/minio_data_$(date +%Y%m%d).tar.gz -C /data .

# Restore
docker compose stop minio
docker run --rm -v meepleai_minio_data:/data -v $(pwd):/backup alpine \
  sh -c "cd /data && tar xzf /backup/minio_data_20260316.tar.gz"
docker compose start minio
```

#### S3 Integration with API

The API uses `IBlobStorageService` with a factory pattern. Configure in `infra/secrets/storage.secret`:

```bash
STORAGE_PROVIDER=s3
S3_ENDPOINT=http://minio:9000        # Internal Docker network
S3_ACCESS_KEY=minioadmin
S3_SECRET_KEY=minioadmin123
S3_BUCKET_NAME=meepleai-uploads
S3_REGION=auto
S3_PRESIGNED_URL_EXPIRY=3600
S3_FORCE_PATH_STYLE=true             # Required for MinIO
```

For production with Cloudflare R2:
```bash
STORAGE_PROVIDER=s3
S3_ENDPOINT=https://xxx.r2.cloudflarestorage.com
S3_ACCESS_KEY=your_r2_access_key
S3_SECRET_KEY=your_r2_secret_key
S3_BUCKET_NAME=meepleai-uploads
S3_REGION=auto
S3_PRESIGNED_URL_EXPIRY=3600
S3_FORCE_PATH_STYLE=false
```

#### Primo deploy su R2 con AWSSDK.S3 4.x (sotto condizione, #5213)

> **Vale solo al primo deploy che scrive su un bucket Cloudflare R2 dopo il passaggio ad AWSSDK.S3 4.x** (#5214). Dal 2026-10-15 nessun ambiente usa R2 (#4428): finché non ne torna uno, questo passo non è un arretrato.

Perché serve: con la 4.x l'unica scrittura provata è l'upload PDF (`StoreAsync`), e solo contro MinIO (gate `e2e-pdf-s3-upload`); MinIO non dice come si comporta R2. Il gate `e2e-cover-r2-strict` prova con l'SDK l'HEAD e il presign, ma la cover la mette nel bucket con `mc cp`: nessun `PutObject` delle cover passa da un gate. I test d'integrazione S3 di upload e presign, comprese le due pipeline cover, saltano per #4016, quindi nessun gate CI sostituisce questo controllo. I default dei checksum (`ClientConfig.RequestChecksumCalculation` e `ResponseChecksumValidation`, entrambi `WHEN_SUPPORTED`) sono documentati uguali in AWSSDK.Core 3.7.401.5 e 4.1.1.1, ma è la documentazione XML dei pacchetti, non un comportamento misurato.

Solo `S3BlobStorageService.StoreAsync` è allineato alla validazione stretta di R2 (#2271): è l'unico `PutObject` che imposta `DisableDefaultChecksumValidation = true` e `Headers.ContentLength`. Gli altri non li impostano, per scelta: nessun cambio preventivo senza un fallimento osservato su R2 (#5213). Per questo il controllo passa da **ogni** percorso di scrittura, non dal solo upload PDF:

| Percorso `PutObject` | Come esercitarlo | Come si vede un fallimento |
|---|---|---|
| `S3BlobStorageService.StoreAsync` | upload PDF, `POST /api/v1/ingest/pdf`; la chiave è in `pdf_documents."FilePath"` | errore all'utente e `S3 error storing file in …` nel log |
| `S3BlobStorageService.StoreRawKeyAsync` | cover della libreria (`POST /api/v1/library/{gameId}/cover`) o cover manuale (`POST /api/v1/admin/shared-games/{id}/manual-cover`); la chiave è nella riga `Stored file in S3 (raw key): …` | warning `S3 error storing raw key …` e `false`: la cover della libreria e quella manuale lo trasformano in errore, l'assegnazione di una cover (`AssignCoverCommandHandler`) no |
| `PdfCoverUploadPipeline` | la cover generata dal PDF del primo passo, o `POST /api/v1/admin/shared-games/{id}/pdf-cover` | nella pipeline del PDF: warning `[PdfPipeline] Cover extraction threw …`, l'elaborazione va avanti senza cover e `pdf_documents.cover_generation_status` torna `Pending` (`Failed` dopo l'ultimo tentativo). Da `pdf-cover` nessuno la cattura: l'`AmazonS3Exception` fa fallire la richiesta |
| `BggCoverUploadPipeline` | `POST /api/v1/admin/shared-games/{id}/bgg-cover` | warning `R2 BGG cover upload failed …` con `ErrorCode`, poi l'eccezione |
| `CoverR2UploadPipeline` | `POST /api/v1/admin/catalog/covers/enrich-batch` con un gioco che ha `WikidataQid` | warning `R2 cover upload failed …` con `ErrorCode`, poi l'eccezione |
| `RagBackupStorageService` | `POST /api/v1/admin/rag-backup/export`, con `S3_BACKUP_BUCKET_NAME` impostato (senza, il backup resta solo locale e il passo non prova niente); scrive in **quel** bucket, sotto `rag-exports/<snapshotId>/` (per esempio `manifest.json`) | warning `S3 write failed for RAG backup … (local copy preserved)` o `Unexpected S3 write error for RAG backup …`: l'export riesce lo stesso |

Dopo ogni passo:

```bash
# l'oggetto esiste alla chiave scritta (HEAD)
mc alias set r2 "$S3_ENDPOINT" "$S3_ACCESS_KEY" "$S3_SECRET_KEY"
mc stat "r2/$S3_BUCKET_NAME/<chiave>"            # backup RAG: "r2/$S3_BACKUP_BUCKET_NAME/<chiave>"

# nessun errore S3 nel log dell'API, in particolare su checksum e streaming
docker logs meepleai-api 2>&1 | grep -E 'AmazonS3Exception|AmazonClientException|S3 error|Unexpected error storing|upload failed|S3 write|Cover extraction threw'
```

Se un percorso diverso da `StoreAsync` fallisce sui checksum o sulla lunghezza del contenuto, allinealo a `StoreAsync` (`DisableDefaultChecksumValidation = true` e `Headers.ContentLength` esplicito) con un test, e cita nella PR il log del fallimento.

#### Troubleshooting

| Symptom | Diagnosis | Fix |
|---------|-----------|-----|
| Bucket not found | minio-init didn't run | `docker compose --profile storage up -d minio-init` |
| Access denied | Wrong credentials | Check `storage.secret` |
| Upload fails | S3_FORCE_PATH_STYLE wrong | Set to `true` for MinIO |
| Console not loading | Port 9001 not exposed | Check compose override |
| `Could not determine content length` on R2 PUT | Non-seekable stream + R2 strict checksum validation | Fixed in #2271 (PR #2280) — `S3BlobStorageService.StoreAsync` pre-buffers non-seekable streams + sets `Headers.ContentLength` + `DisableDefaultChecksumValidation`. Health-check (`HEAD` bucket only) does not exercise PUT; rely on `make seed-index` smoke run. |

#### Disaster Recovery

- **RTO**: 5-10 minutes
- **RPO**: Depends on backup frequency; files also in `pdf_uploads` volume as fallback

#### Cost Notes

- MinIO is open source
- For production, consider Cloudflare R2 ($0.015/GB/month, free egress)
- Local MinIO uses 512M RAM + storage for objects

---

## 17. Incident Response

### Severity Levels

| Level | Name | Definition | Response Time | Examples |
|-------|------|-----------|---------------|---------|
| **P1** | Critical | Service down or > 5% error rate | < 15 min | API unreachable, database corruption, all users affected |
| **P2** | High | Core feature degraded | < 1 hour | Search broken, PDF upload failing, slow API |
| **P3** | Medium | Secondary feature broken | < 4 hours | Monitoring gap, n8n workflow failing, email not working |
| **P4** | Low | Minor issue, no user impact | < 24 hours | Log noise, cosmetic UI bug, stale metrics |

### P1 Critical Incident Procedure

```
1. DETECT
   ├── Alertmanager notification
   ├── Health check failure
   └── User report

2. ASSESS (< 5 min)
   ├── docker compose ps                    # Which services are down?
   ├── docker stats --no-stream             # Resource exhaustion?
   ├── docker logs <container> --tail=50    # Error messages?
   └── Determine blast radius

3. CONTAIN (< 10 min)
   ├── If API down:     docker compose restart api
   ├── If DB down:      docker compose restart postgres
   ├── If Redis down:   docker compose restart redis
   ├── If OOM:          docker compose restart <service>
   └── If disk full:    docker system prune -f

4. RESOLVE
   ├── Apply fix (config change, restart, rollback*)
   ├── Verify health:  docker compose ps
   ├── Check logs:     docker logs <container> --tail=20
   └── Run smoke test: curl http://localhost:8080/
   * For image-tag rollback procedure see rollback-runbook.md

5. POST-MORTEM
   ├── Document: use post-mortem-template.md (9 sections, < 30 min fill)
   ├── Storage: post-mortems/YYYY-MM-DD-<slug>.md
   ├── Identify: prevention measures (5-whys root cause)
   └── Implement: monitoring improvements (each as action item with owner+date+priority)
```

> See [`post-mortem-template.md`](./post-mortem-template.md) for the canonical template and [`post-mortems/2026-05-03-wave-b2-agents-backend-missing.md`](./post-mortems/2026-05-03-wave-b2-agents-backend-missing.md) for a worked example.

### Quick Response Commands

```bash
# == DIAGNOSTIC ==

# What's running and what's not?
docker compose ps

# Which containers are using the most resources?
docker stats --no-stream --format "table {{.Name}}\t{{.CPUPerc}}\t{{.MemUsage}}"

# Check all health statuses
docker inspect --format='{{.Name}}: {{.State.Health.Status}}' $(docker ps -q) 2>/dev/null

# Check disk space
df -h /var/lib/docker
docker system df

# == RECOVERY ==

# Restart everything (graceful)
docker compose down && docker compose up -d

# Restart specific service
docker compose restart <service-name>

# Force recreate (clears container state)
docker compose up -d --force-recreate <service-name>

# Emergency: kill and restart
docker kill <container-name> && docker compose up -d <service-name>

# == INVESTIGATION ==

# Check recent logs for errors
docker compose logs --tail=100 --since=5m 2>&1 | grep -i error

# Check container exit codes
docker ps -a --format "table {{.Names}}\t{{.Status}}" | grep -v "Up "

# Check OOM kills
dmesg | grep -i "oom\|killed" | tail -20
```

### Escalation Matrix

| Situation | Action |
|-----------|--------|
| Simple restart fixes it | Monitor for recurrence |
| Same issue 3x in 24h | Root cause analysis required |
| Data loss suspected | Stop writes, investigate, restore from backup |
| Security breach suspected | Isolate affected service, rotate all secrets |
| Infrastructure failure | Consider VPS migration (see DR section) |

### LLM Provider Outage Recovery — Reset Circuit Breakers

**When to use**: All LLM circuits stuck in `Open` after upstream provider outage is resolved. Default cooldown is 30s: the LLM provider registry takes it from `AI:CircuitBreaker:OpenDurationSeconds` in appsettings, the Polly breakers of the HTTP clients have it fixed in code. The admin page no longer edits it (#4169): the saved value never reached the runtime. If you can't wait — or if the cooldown was misconfigured to a high value — manually reset.

> 🟡 **Note (2026-06-03 per #1834 spec-panel review)**: There is NO admin UI button for "Reset all circuit breakers". The Polly circuit breaker state is in-memory per API process — restarting the `api` container is the simplest reset. Direct in-process reset via admin endpoint is tracked separately if/when on-call composition justifies it.

#### Option A — Restart API container (fastest, zero state loss)

```bash
# Production / staging via SSH
ssh meepleai-staging
cd /opt/meepleai
docker compose restart api

# Verify circuits closed
curl -s -H "Cookie: <admin-session>" http://localhost:8080/api/v1/admin/circuit-breakers \
  | jq '.[] | {service: .serviceName, state: .state}'
```

Trade-off: brief (~5s) API unavailability while container restarts. No data loss (state is in-memory and disposable).

#### Option B — Force-trip a single circuit manually

Not currently supported. ⚠️ The procedure documented here until #4169 — editing `fallbackChainJson` in `/admin/ai` — **never worked**: the runtime does not read that field. The real fallback order comes from the active models of the model catalog (`AiModelConfiguration`, by `Priority`), then `AI:FallbackChain` in appsettings, then any other registered client that does not need an explicit choice. Deactivating a provider's models moves it behind the remaining active catalog rows, to its place in `AI:FallbackChain` if the chain names it (with the seed and the default chain `["OpenRouter"]`, deactivating OpenRouter's rows leaves it first among the fallbacks): it does not eject it. DeepSeek is the exception since #5476: it needs an explicit choice (`ILlmClient.RequiresExplicitChoice`), so with no active catalog row and no `AI:FallbackChain` entry it is out of the order. A chain entry also needs its own `AI:Providers` section, or validation fails at startup. With a circuit open the catalog does not count: the selector tries `AI:FallbackChain`, or, with no chain, the other registered clients that do not need an explicit choice. To eject a provider whose key may be compromised, **revoke the key in the provider's console**: its calls fail, the circuit opens, and the fallback moves on.

#### Verify recovery

Visit `/admin/providers` (admin role required). The `CircuitBreakerGrid` section should show all chips `closed` (green) and the cooldown bar should disappear. The KPI `Circuit health` in the hero should read `N/N` (all healthy).

### LLM — «servizio AI in pausa» (tetto di spesa)

**Quando**: gli utenti ricevono «Il servizio AI è in pausa…», oppure sale `meepleai_llm_budget_rejected_calls_total`. Dalla fetta 3 di ADR-095 (#4166) il gateway rifiuta prima di spendere le chiamate oltre il tetto giornaliero o mensile, oltre la quota di background e valutazioni, o verso un modello fuori catalogo. Il motivo è nell'etichetta `reason` e nel warning dell'API.

**Prima del tetto** (fetta 3b): oltre la soglia di degrado, l'80% del tetto giornaliero, le risposte passano al modello di riserva del profilo agente e il background e le valutazioni si fermano con `reason=BackgroundPaused`. Le risposte continuano. Nel log dell'API compare «Budget degrade: …».

**Cosa fare**: se il tetto è giusto, la pausa è il comportamento voluto. Per alzarlo: `/admin/ai` → tab **Budget**, tetti giornaliero e mensile; vale entro un minuto. La stessa pagina mostra il consumo per classe e se il degrado è attivo. Dettagli, quote e codici d'errore: [`llm-budget-cap.md`](./llm-budget-cap.md).

### LLM — override d'emergenza `force-ollama-only`

**Quando**: un provider esterno non va più usato da subito (chiave forse compromessa, incidente sui dati, fornitore che cambia condizioni), e revocare la chiave non basta o richiede tempo. Si attiva dalla tab **Emergency** di `/admin/monitor/operations?tab=emergency`, oppure con `POST /api/v1/admin/llm/emergency/activate` e `action: force-ollama-only`. Scade da solo dopo la durata scelta: 30 minuti di default, al massimo 24 ore.

**Cosa blocca** (#5470): finché è attivo, il gateway (`HybridLlmService`) non fa partire nessuna chiamata verso un client che non è locale (`ILlmClient.IsLocal`), cioè oggi verso OpenRouter e DeepSeek. Vale su ogni percorso:

| percorso | con l'override |
|---|---|
| instradato (`GenerateCompletionAsync`, stream, JSON) | risponde il modello di default di Ollama (il modello Ollama attivo del catalogo, il primario o il primo per priorità, altrimenti `OLLAMA_CHAT_MODEL`); la riserva esterna del degrado non si usa |
| catena con modello preferito (`GenerateCompletionWithModelFallbackAsync`, meccaniche) | il preferito esterno si salta, risponde Ollama |
| modello esplicito (traduzione dei chunk, playground, test A/B) | rifiuto `AI_LOCAL_ONLY`, senza chiamata |
| risposte dei profili agente e chat con strumenti (chat del gioco, KB, assistente) | ogni modello esterno si salta; se principale e riserva lo sono entrambi, la risposta finisce con `AI_PROVIDER_UNAVAILABLE` senza chiamate |

Un salto per l'override non è un guasto: non apre il circuito, non passa dal tetto di spesa e non scrive righe nel registro dei costi.

**Senza Ollama l'AI si ferma.** Se Ollama non è disponibile (circuito aperto, salute, `AI:Providers:Ollama:Enabled=false`), il selettore non sceglie nessun client: niente ripiego verso un provider esterno, nemmeno per le richieste `AutomatedTest`. Se Ollama è spento in configurazione, l'attivazione lo dice nell'avviso del toast. Con profili agente che puntano a modelli esterni, chat del gioco e assistente restano fermi finché l'override è attivo.

**Cosa non copre**:

- l'orchestration-service (Python) chiama OpenRouter da sé (`apps/orchestration-service/src/application/`) e non legge l'override;
- gli embedding non passano dal gateway, ma dal #5469 non escono dalla rete: i provider rimasti sono `External` (l'embedding-service, quello dei file compose), `OllamaNomic` e `OllamaMxbai`. Il provider lo sceglie `Embedding:Provider` (`Embedding__Provider`), non `EMBEDDING_PROVIDER`, che serve solo al log d'avvio e al pannello;
- un modello cloud di Ollama (tag che finisce in `-cloud`, come `gpt-oss:120b-cloud`, o il tag nudo `:cloud`) passa, perché il client Ollama è locale ma Ollama inoltra quel testo al suo servizio cloud. Con l'override attivo, il modello di default di Ollama e le riserve dei profili devono essere modelli scaricati in locale.

- le chiamate di servizio che non portano contenuti continuano a usare le chiavi: le sonde di salute (`ProviderHealthCheckService`), le quote e il saldo (`OpenRouterUsageService`, i provider di quota di OpenRouter e DeepSeek) e il controllo dei modelli disponibili (`ModelAvailabilityCheckJob`). Con una chiave forse compromessa l'override ferma i prompt, ma la chiave va comunque revocata.

**Tempi e Redis**: l'override sta in Redis (`llm:emergency:force-ollama-only`), e ogni processo dell'API lo rilegge con una cache di 5 secondi. Con Redis giù conta come spento: anche quell'esito resta in cache 5 secondi, con un warning nel log a ogni nuovo tentativo su Redis, e l'attivazione fallisce.

### Communication Template

```
INCIDENT: [P1/P2/P3/P4] [Service Name] - [Brief Description]
TIME: [Detection time]
STATUS: [Investigating / Identified / Resolved]
IMPACT: [What users are experiencing]
ACTIONS: [What is being done]
ETA: [When resolution expected]
```

---

## 18. Maintenance & Disaster Recovery

### Scheduled Maintenance

#### Daily Checklist

| Task | Command | Automated? |
|------|---------|------------|
| Health checks | `docker compose ps` | Yes (health checks) |
| Log review | `docker compose logs --tail=50 --since=24h` | No |
| Backup verification | Check backup file exists and size > 0 | Yes (cron) |
| Alert review | Check Alertmanager / Grafana | No |

#### Weekly Checklist

| Task | Command | Notes |
|------|---------|-------|
| Disk usage | `docker system df` + `df -h` | Alert if > 80% |
| Backup integrity | Restore test to temp DB | Verify row counts |
| SSL certificate expiry | `openssl s_client` or Traefik logs | Must be > 14 days |
| Volume growth | Compare `docker system df` week-over-week | Trend analysis |

#### Monthly Checklist

| Task | Command | Notes |
|------|---------|-------|
| Docker image updates | `docker compose pull` | Review changelogs first |
| OS patches | `apt update && apt upgrade` | Schedule maintenance window |
| VACUUM FULL | `docker exec meepleai-postgres psql -U meepleai -c "VACUUM FULL ANALYZE;"` | During low traffic |
| Performance review | Check Grafana dashboards | Compare month-over-month |
| Clean Docker resources | `docker system prune -a -f` | Reclaim disk space |

#### Quarterly Checklist

| Task | Notes |
|------|-------|
| Secret rotation | Follow schedule in Section 3 |
| DR test | Full restore to test environment |
| Capacity review | Check scaling tier adequacy |
| Security review | Dependency audit, vulnerability scan |
| Documentation review | Update this manual if needed |

### Backup Summary

| Data | Method | Schedule | Retention | Recovery Time |
|------|--------|----------|-----------|---------------|
| PostgreSQL | `pg_dumpall` | Daily 3 AM | 7 days | 30-60 min |
| Redis | BGSAVE + copy | Weekly | 4 weeks | < 5 min (or skip) |
| pgvector | Snapshot API | Weekly | 30 days | 15-30 min |
| pdf_uploads | Volume tar.gz | Weekly | 30 days | 10-20 min |
| Grafana data | Volume tar.gz | Monthly | 90 days | 5 min |
| Secrets | Encrypted vault | On change | Permanent | 5 min |
| MinIO data | Volume tar.gz | Weekly | 30 days | 10-20 min |
| ML models | Re-download | N/A | N/A | 5-15 min |

### Automated Backup Script

```bash
#!/bin/bash
# /opt/meepleai/backup.sh
# Run via cron: 0 3 * * * /opt/meepleai/backup.sh >> /var/log/meepleai-backup.log 2>&1

set -euo pipefail
BACKUP_DIR="/backups/meepleai/$(date +%Y%m%d)"
mkdir -p "$BACKUP_DIR"

echo "=== MeepleAI Backup $(date) ==="

# PostgreSQL
echo "Backing up PostgreSQL..."
docker exec meepleai-postgres pg_dumpall -U meepleai | gzip > "$BACKUP_DIR/postgres.sql.gz"
echo "PostgreSQL: $(du -sh "$BACKUP_DIR/postgres.sql.gz" | cut -f1)"

# Redis
echo "Backing up Redis..."
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" BGSAVE
sleep 5
docker cp meepleai-redis:/data/dump.rdb "$BACKUP_DIR/redis.rdb"
echo "Redis: $(du -sh "$BACKUP_DIR/redis.rdb" | cut -f1)"

# Qdrant
echo "Backing up Qdrant..."
curl -s -X POST "http://localhost:PostgreSQL :5432/collections/meepleai_documents/snapshots" \
  -H "api-key: $QDRANT_API_KEY" > "$BACKUP_DIR/qdrant_snapshot_response.json"
echo "Qdrant snapshot created."

# PDF uploads
echo "Backing up PDF uploads..."
docker run --rm -v meepleai_pdf_uploads:/data -v "$BACKUP_DIR":/backup alpine \
  tar czf /backup/pdf_uploads.tar.gz -C /data .
echo "PDF uploads: $(du -sh "$BACKUP_DIR/pdf_uploads.tar.gz" | cut -f1)"

# Cleanup old backups (7-day retention for daily, 30-day for weekly)
find /backups/meepleai/ -maxdepth 1 -type d -mtime +7 -exec rm -rf {} \;

echo "=== Backup complete ==="
```

### Disaster Recovery Procedures

> **Rollback (image-tag revert)** for a single bad deploy lives in a dedicated runbook:
> [**rollback-runbook.md**](./rollback-runbook.md) — covers bad image, bad migration, and slow-leak scenarios with RTO ≤ 10 min.
> Use this section for **infrastructure-level** disasters (VPS loss, DB corruption, ransomware) where rollback alone is insufficient.

#### Recovery Targets

| Metric | Target | Notes |
|--------|--------|-------|
| **RTO** (Recovery Time Objective) — DR scenarios | < 2 hours | This section |
| **RTO** — single-deploy rollback | < 10 minutes | See [rollback-runbook.md §10](./rollback-runbook.md#10-raci--sla) |
| **RPO** (Recovery Point Objective) | < 24 hours | Daily `backup.sh` cron |

#### Scenario 1: VPS Failure (Total Loss)

**RTO**: 1-2 hours | **RPO**: Last backup (< 24h)

```bash
# 1. Provision new VPS (Hetzner Cloud)
# - Same or larger tier
# - Ubuntu 22.04+, Docker installed

# 2. Clone repository
git clone <repo-url> /opt/meepleai
cd /opt/meepleai

# 3. Restore secrets from encrypted vault
# Copy all .secret files to infra/secrets/
# OR regenerate with: pwsh infra/secrets/setup-secrets.ps1 -SaveGenerated

# 4. Start infrastructure (DB + cache)
cd infra && docker compose up -d postgres redis qdrant

# 5. Wait for health
sleep 30
docker compose ps

# 6. Restore PostgreSQL from backup
gunzip -c /backups/postgres.sql.gz | docker exec -i meepleai-postgres psql -U meepleai

# 7. Restore PDF uploads
docker run --rm -v meepleai_pdf_uploads:/data -v /backups:/backup alpine \
  sh -c "cd /data && tar xzf /backup/pdf_uploads.tar.gz"

# 8. Start application services
docker compose up -d api web

# 9. Start AI services (if needed)
docker compose --profile ai up -d

# 10. Verify
curl http://localhost:8080/
curl http://localhost:3000/

# 11. Restore Qdrant (or re-embed)
# Option A: Restore snapshot
# Option B: Re-run embedding pipeline (preferred — ensures fresh vectors)

# 12. Restore monitoring
docker compose --profile monitoring up -d
```

#### Scenario 2: Database Corruption

**RTO**: 30-60 minutes | **RPO**: Last backup (< 24h)

```bash
# 1. Stop all services that write to DB
docker compose stop api web n8n orchestration-service

# 2. Drop and recreate database
docker exec meepleai-postgres psql -U meepleai -c "DROP DATABASE IF EXISTS meepleai;"
docker exec meepleai-postgres psql -U meepleai -c "CREATE DATABASE meepleai;"

# 3. Restore from backup
gunzip -c /backups/meepleai/latest/postgres.sql.gz | \
  docker exec -i meepleai-postgres psql -U meepleai

# 4. Run pending EF Core migrations
cd apps/api/src/Api && dotnet ef database update

# 5. Restart services
cd infra && docker compose up -d api web

# 6. Verify data integrity
docker exec meepleai-postgres psql -U meepleai -c \
  "SELECT 'users' AS tbl, count(*) FROM \"Administration\".\"Users\"
   UNION ALL SELECT 'games', count(*) FROM \"GameManagement\".\"Games\";"
```

#### Scenario 3: Ransomware / Compromised System

**RTO**: 2-4 hours | **RPO**: Last clean backup

```bash
# 1. ISOLATE immediately
# - Disconnect from network / firewall all ports
# - DO NOT restart services

# 2. Provision fresh VPS (do NOT reuse compromised server)

# 3. Rotate ALL secrets
cd infra/secrets && pwsh setup-secrets.ps1 -SaveGenerated
# Also rotate: OAuth tokens, API keys, admin password

# 4. Restore from last known-clean backup
# Follow Scenario 1 procedure

# 5. Audit
# - Review access logs
# - Check for unauthorized DB changes
# - Scan for persistence mechanisms

# 6. Harden
# - Update all packages
# - Enable firewall (ufw)
# - Review SSH keys
# - Enable 2FA on hosting provider
```

#### Scenario 4: Accidental Deletion

**RTO**: 30-60 minutes | **RPO**: Depends on what was deleted

```bash
# Deleted Docker volumes
# → Restore from backup (see Scenario 2)

# Deleted containers (but volumes intact)
docker compose up -d  # Recreates containers with existing volumes

# Deleted specific data (e.g., a user, a game)
# → Restore DB from backup to temp container, extract needed records
docker run -d --name temp-postgres -e POSTGRES_PASSWORD=temp pgvector/pgvector:pg16
gunzip -c backup.sql.gz | docker exec -i temp-postgres psql -U postgres
# Query temp DB, manually insert missing records into production
docker rm -f temp-postgres

# Deleted code / git
git reflog  # Find lost commits
git reset --hard <commit-hash>  # Restore to known state
```

### Infrastructure Hardening Checklist

| Area | Action | Frequency |
|------|--------|-----------|
| Firewall | Only expose 80, 443 (via Traefik) | On deploy |
| SSH | Key-only auth, disable root login | On deploy |
| Docker | No `--privileged`, use `no-new-privileges` | On deploy |
| Secrets | File-based, never in environment blocks | Always |
| Updates | `apt update && apt upgrade` | Monthly |
| Monitoring | All services have health checks | Always |
| Backups | Automated daily, tested monthly | Always |
| TLS | Traefik with Let's Encrypt auto-renewal | On deploy |

### Resource Monitoring Thresholds

| Metric | Warning | Critical | Action |
|--------|---------|----------|--------|
| CPU | > 70% sustained | > 85% sustained | Scale up VPS tier |
| Memory | > 75% used | > 90% used | Increase RAM or reduce services |
| Disk | < 30% free | < 15% free | Prune Docker, archive old backups |
| Swap | > 50% used | > 80% used | Add RAM, reduce service count |
| Network | > 80% bandwidth | > 95% bandwidth | Check for abuse, scale up |

### Cost Summary

| Component | Monthly Cost | Notes |
|-----------|-------------|-------|
| Hetzner VPS (CPX41) | EUR 29.52 | 8 vCPU, 16 GB RAM |
| Domain | ~EUR 1 | Annual / 12 |
| Backups (Hetzner) | EUR 5.90 | 20% of VPS cost |
| S3 storage (R2) | ~EUR 0-5 | $0.015/GB, free egress |
| **Total** | **~EUR 36-41/mo** | |

For beta (CPX31): ~EUR 22/mo. For full production (CPX51): ~EUR 72/mo.

---

## 19. Catalog Seed Pipeline (#1903)

The catalog seed pipeline lets admins pre-seed the `SharedGameEntity` catalog
from Wikidata (primary, CC0) and BoardGameGeek (whitelisted fallback, ToS-constrained).
Full design reference: [`docs/superpowers/specs/2026-06-04-admin-catalog-seed-design.md`](../../superpowers/specs/2026-06-04-admin-catalog-seed-design.md).
Legal posture: [ADR-059](../../for-claude/architecture/adr/adr-059-catalog-seed-legal-posture.md).

### Enabling the seed pipeline

The pipeline ships with the runtime feature flag `admin.catalog-seed.enabled` set
to `false`. **Do NOT enable it in production until the pre-rollout legal checklist
is complete.**

1. **Pre-rollout checklist** (§8.5.6 of spec, mirrored in ADR-059):
   - [ ] 1 hour legal consultation completed
   - [ ] MeepleAI ToS updated with "publicly available data sources" clause
   - [ ] `abuse@meepleai.app` mailbox active and monitored
   - [ ] `BggTosWatcherJob` running in staging with alert routing
   - [ ] `/admin/catalog/seeds/export` audit log export functioning
2. **Toggle the flag**: navigate to `/admin/config` → General → set
   `admin.catalog-seed.enabled = true`. Persists via `RuntimeConfigEntity`,
   same pattern as `RegistrationMode`.
3. **Verify the fetch job runs**: tail logs for `CatalogSeedFetchJob` (Quartz,
   every 1 min). The first run after enabling consumes one `Pending` draft
   if any exists.
4. **Verify the ToS watcher**: `SELECT * FROM bgg_tos_hashes ORDER BY observed_at DESC LIMIT 5;`
   should show at least one row. If the most recent `change_kind = 'changed'`,
   trigger immediate legal review and consider disabling the flag.

### Disabling (kill-switch)

Setting `admin.catalog-seed.enabled = false`:

- `CatalogSeedFetchJob` early-returns without making provider calls.
- HTTP endpoints under `/api/v1/admin/catalog/seeds` return `503 Service
  Unavailable` (endpoint filter); the admin UI surfaces this in the
  `CatalogSeedApiError` 503 path.
- `BggTosWatcherJob` continues running (compliance audit trail must not lapse).
- In-flight drafts are NOT cleaned up; they resume on re-enable.

Use this when:
- BGG sends a takedown notice or `BggTosWatcherJob` flags a change.
- Wikidata or BGG API rate-limits MeepleAI.
- Legal posture changes mid-rollout.

### Auditing

Filter `domain_event_logs` by event type:

```sql
SELECT occurred_at, payload
FROM domain_event_logs
WHERE event_type IN (
  'CatalogSeedFetched',
  'CatalogSeedApproved',
  'CatalogSeedRejected',
  'BggFetchInvoked'
)
ORDER BY occurred_at DESC
LIMIT 200;
```

Each `CatalogSeedFetched` payload includes the provider used and the source URL
of every captured field (`FieldProvenance`). This supports GDPR Article 17
erasure requests (designer name → `DELETE WHERE designer_name = 'X'`).

### Troubleshooting

- **All drafts stay `Pending` indefinitely**: feature flag is OFF, or the
  Quartz scheduler isn't running. Check `CatalogSeedFetchJob` job state via
  `/admin/jobs` and `admin.catalog-seed.enabled` value.
- **All drafts transition to `FetchFailed`**: Wikidata/BGG endpoint
  unreachable, or User-Agent header missing/invalid. BGG requires a
  `From:` field with a valid email — verify `Bgg:UserAgent` config.
- **`BggTosWatcherJob` flags `change_kind = 'changed'`**: STOP. Disable the
  flag, route the diff to legal review. The watcher snapshots the BGG ToS
  page; even a benign cosmetic change triggers the alert (false positives
  are acceptable, false negatives would be a compliance failure).
- **Bulk enqueue rejects with HTTP 400 "Too many IDs"**: hard cap is 100 IDs
  per request (`BulkEnqueueCatalogSeedsCommandValidator`). Split the paste.
- **`CatalogSeedApiError` with status 503 in the FE**: kill-switch is active.
  See "Disabling" above.

---

## 20. Catalog Covers — BGG ToS Compliance (#2123)

Issue [#2123](https://github.com/meepleAi-app/meepleai-monorepo/issues/2123) and
ADR-059 §5 ban all browser-side asset traffic to BoardGameGeek hosts
(`cf.geekdo-images.com`, `*.boardgamegeek.com`, `images.geekdo.com`,
`geekdo-images.com`). Covers are served from R2 (PDF-derived, BGG re-uploaded
server-side, or Wikidata/Wikimedia Commons), with a deterministic placeholder
as the terminal fallback.

### Alert: `meepleai_bgg_url_attempted_render_total > 0`

**Severity**: P1 (legal exposure — possible ToS violation in flight).

**Trigger**: any browser attempted to render an image whose hostname matches
the BGG block list. The custom Next.js Image loader caught the attempt and
redirected to the placeholder, but the attempt itself **must** be
investigated: it means a code path is passing a BGG URL into `<Image>` instead
of the runtime-resolved `SharedGameDto.CoverUrl`.

**Investigation steps**:

```bash
# 1. Identify offending route
# In Grafana:
sum by (path) (rate(meepleai_bgg_url_attempted_render_total[5m]))

# 2. Check whether DB rows regressed (seed manifests should be clean)
psql "$PROD_DB_URL" -c "
  SELECT COUNT(*) FROM shared_games
  WHERE image_url ILIKE '%geekdo%' OR image_url ILIKE '%boardgamegeek%'
     OR thumbnail_url ILIKE '%geekdo%' OR thumbnail_url ILIKE '%boardgamegeek%';"
# Expected: 0. Nonzero ⇒ a seed import or admin tool rewrote a row;
# run the nullify UPDATE from migration 20260610152201 manually.

# 3. Check FE source for new raw <Image> consumer that bypassed <Cover>
cd apps/web && pnpm lint:bgg
```

**Resolution**:

- DB row pollution: `UPDATE shared_games SET image_url = NULL WHERE image_url ILIKE '%geekdo%' OR image_url ILIKE '%boardgamegeek%';` (same for `thumbnail_url`).
- FE regression: revert raw `<Image>` consumer to `<Cover>` wrapper.
- Manifest regression: `python scripts/scrub_bgg_manifest.py` + redeploy seeder.

### Cover resolution health

Metric: `meepleai_cover_resolution_total{source}` — label is one of
`r2_user`, `r2_pdf`, `r2_bgg`, `r2_wikidata`, `placeholder`. Healthy
distribution depends on the catalog enrichment progress; if `source="placeholder"`
exceeds **80%** for more than 15 minutes, the QID bootstrap + M8 batch run
needs to be performed (or the upstream Wikimedia is degraded).

### Periodic Wikidata QID + M8 re-enrichment

Wave 3 M9 BackgroundService scheduler (tracked separately under epic #1823)
will automate quarterly re-verification. Until then, the manual procedure for
newly added games is:

```bash
# 1. Bootstrap QIDs for games with a BggId but no WikidataQid yet
python scripts/bootstrap_wikidata_qid.py --connection-string "$STAGING_DB_URL"

# 2. Get the ids of QID-populated games still missing a Wikidata cover
GAME_IDS=$(psql "$STAGING_DB_URL" -At -c "
  SELECT id FROM shared_games
  WHERE wikidata_qid IS NOT NULL
    AND (wikidata_cover_r2_key IS NULL OR wikidata_qid_last_verified_at < NOW() - INTERVAL '90 days')")

# 3. Trigger the M8 batch via admin endpoint (sequential 1 req/sec Wikimedia limit)
curl -X POST "https://staging.meepleai.app/api/v1/admin/catalog/covers/enrich-batch" \
  -H "Authorization: Bearer $ADMIN_TOKEN" \
  -H "Content-Type: application/json" \
  -d "{\"gameIds\":[$(echo $GAME_IDS | tr ' ' ',')]}"
```

Expected success rate ≥80% of QID-populated games; the rest will Skip with
machine-readable reasons (license not whitelisted, image not available on
Wikidata, etc.) and fall back to the placeholder.

### CI gating

- `Frontend - BGG Lint` runs `pnpm lint:bgg` per PR.
- `Backend - BGG ToS IT` runs `BggToSComplianceIntegrationTests` (Testcontainers
  Postgres) per PR.

Either failure blocks merge. Bypassing requires an explicit lift comment from
@DegrassiAaron AND a follow-up issue tracking the regression.

---

## 21. Self-Hosted Runner Recovery

> **⚠️ OBSOLETE (2026-07-28, #3331)** — the self-hosted runner was **retired** (Option E):
> the `RUNNER` repo variable was removed, all workflows now run on GitHub-hosted, and the
> runner was deregistered + decommissioned on the VPS. The scripts referenced below
> (`apply-memory-overrides.sh`, `10-memory-limits.conf`, `maintenance.sh`, `monitor.sh`)
> and the babysitting workflows (`runner-health-check`, `runner-maintenance`,
> `monitor-runner-queue`) were deleted in #3348. This section is kept as historical
> reference and as the operational guide **if** a dedicated runner is ever re-introduced
> (Option D fallback, provisioned from `infra/runner/cloud-init.yml` + `setup-*.sh`). See
> the [migration plan](../../superpowers/plans/2026-07-28-issue-3331-eliminate-self-hosted-runner.md).

### Background

A GitHub Actions self-hosted runner (`meepleai-staging`, ARM64, Hetzner CX31)
runs deploy + nightly workflows. Going offline → workflow runs queue
indefinitely with no surface alert from GitHub. Issue #2019 (2026-06-08)
exposed this: the runner was OOM-killed during `pnpm install`, sat down
for 4h25min before a maintainer noticed.

### Failure mode: OOM kill

The CX31 has 8GB RAM + 4GB swap. Concurrent Docker workload (postgres,
embedding, reranker, n8n) reserves ~3GB. A `pnpm install` spike pushes
the runner past the available memory budget; the kernel OOM-killer
picks the runner over the (much larger) Docker containers because the
runner unit has no `MemoryMax` cap and no negative `OOMScoreAdjust`.

journal signature:

```
actions.runner.<owner>-<repo>.<runner>.service: A process of this unit has been killed by the OOM killer.
actions.runner.*.service: Failed with result 'oom-kill'.
```

### Mitigation: systemd override

The override at `infra/runner/systemd-overrides/10-memory-limits.conf`
caps the runner at 3G via cgroup `memory.max` and deprioritizes it as
an OOM target. When the cap is approached, systemd kills the runner
cleanly and `Restart=on-failure RestartSec=30s` brings it back online
automatically within 30 seconds.

```ini
[Service]
MemoryMax=3G
OOMScoreAdjust=-500
Restart=on-failure
RestartSec=30s
```

### Install procedure

Run on the staging host as root (this is reproducible from the repo,
no manual transcription):

```bash
ssh meepleai-staging
sudo bash /opt/meepleai/repo/infra/runner/apply-memory-overrides.sh
```

The script:

1. Auto-discovers the `actions.runner.*.service` unit name.
2. Installs the drop-in at
   `/etc/systemd/system/<unit>.d/10-memory-limits.conf`.
3. Runs `systemctl daemon-reload + restart <unit>`.
4. Verifies `MemoryMax=3221225472` (= 3G), `OOMScoreAdjust=-500`,
   `Restart=on-failure`. Exits non-zero if any property differs.

Idempotent — safe to re-run after a runner reinstall.

### Verify

```bash
systemctl show <runner-service> -p MemoryMax,OOMScoreAdjust,Restart,RestartSec
```

Expected:

```
MemoryMax=3221225472
OOMScoreAdjust=-500
Restart=on-failure
RestartSec=30s
```

### Recovery from an offline runner

If the alert `RunnerOffline` (Prometheus, 10m threshold) or
`RunnerOfflineCritical` (30m) fires:

```bash
# 1. Inspect
ssh meepleai-staging
sudo systemctl status actions.runner.*

# 2. Check OOM history (the failure signature that triggered #2019)
sudo journalctl -u actions.runner.* --since '1 hour ago' | grep -i oom

# 3. Restart (auto-restart should have engaged; this is a manual fallback)
sudo systemctl restart actions.runner.*

# 4. If repeated kills despite override: check Docker workload
docker stats --no-stream
# Consider capping memory on heaviest containers in compose.staging.yml
```

### Monitoring

| Alert | Severity | Threshold | Source |
|---|---|---|---|
| `RunnerOffline` | warning | offline > 10m | `up{job="github_runner_local"} == 0` |
| `RunnerOfflineCritical` | critical | offline > 30m | same expr, longer `for:` |
| `RunnerMemoryNearLimit` | warning | mem.current / MemoryMax > 0.8 for 5m | cgroup memory |

Rules: `infra/prometheus/alerts/runner-availability.yml`
Companion script: `infra/runner/monitor.sh` (textfile collector emits the
`up{}` gauge from `systemctl is-active <unit>`).

### Refs

- Issue: [#2019](https://github.com/meepleAi-app/meepleai-monorepo/issues/2019)
- Companion infra: [#1990](https://github.com/meepleAi-app/meepleai-monorepo/issues/1990) (Phase B soak — incident context)
- Setup script: `infra/runner/setup-runner.sh`
- Health monitor: `infra/runner/monitor.sh`

---

## 22. Wikidata SSE Subscriber Starvation

### Alert: `WikidataSseSubscriberStarvation`

| Property | Value |
|---|---|
| Severity | warning |
| Subsystem | wikidata-sse |
| Threshold | `meepleai_wikidata_sse_subscribers == 0 AND meepleai_wikidata_sse_admin_clients_connected > 0` |
| Sustained for | 15m |
| Defined in | `infra/prometheus/alerts/wikidata-sse.yml` |

### What it means

An admin has the wikidata dead-letter visibility page open (it is
heartbeating every 30s, so the `admin_clients_connected` gauge is
above zero), but the local broadcaster reports **zero SSE subscribers**.
Live row updates are silently not flowing — the admin sees a stale page
until they hard-reload.

Background metric contract:

- `meepleai_wikidata_sse_subscribers` — gauge fed by
  `IWikidataEnrichmentEventBroadcaster.SubscriberCount`.
- `meepleai_wikidata_sse_admin_clients_connected` — gauge fed by
  `WikidataAdminClientHeartbeatTracker.GetConnectedCount(now)`. TTL is
  90 seconds (3 missed FE pings); entries older are GC'd on read.

### Investigation steps

1. **Confirm the alert is real**. In Grafana → dashboard
   "Wikidata Cover Enrichment — Pipeline Health" → Panels 9 + 12.
   Panel 9 should read 0; Panel 12 should be ≥ 1 (one or more admins
   actively watching). If Panel 12 is also 0, the alert is misfiring
   — file a sub-issue.

2. **Check publisher activity**. Panel 10 (`SSE publish rate`) — if it
   is also flat at 0, the alert is benign (nothing to deliver). If it
   is non-zero, every published event is being dropped on this pod.

3. **Search api logs for failure patterns**. SSH to the running pod
   and grep:

   ```bash
   docker logs meepleai-api --since 30m 2>&1 | grep -E \
     "RedisWikidataEnrichmentEventBroadcaster.*(SUBSCRIBE failed|dropped malformed|UNSUBSCRIBE failed)|InMemoryWikidataEnrichmentEventBroadcaster.*dropped event"
   ```

   - `failed to open SUBSCRIBE` → Redis backplane handshake broken.
     Verify Redis health (`docker exec meepleai-redis redis-cli PING`).
   - `dropped malformed message` → schema-version mismatch between pods
     after a partial deploy.
   - Nothing in logs → likely a client-side EventSource drop (step 4).

4. **Ask the admin to hard-reload the page**. If the gauge climbs back
   to ≥ 1 within 30 seconds, the issue was a stale FE EventSource and
   the alert clears within ~15 min. If the gauge stays at 0, the SSE
   endpoint is genuinely starving — investigate reverse-proxy /
   ingress idle-timeout (Traefik, nginx) on `/api/v1/admin/wikidata/enrichment/events`.

### Resolution paths

| Symptom | Fix |
|---|---|
| FE EventSource dropped | Admin hard-reload; consider a future client-side auto-reconnect with exponential backoff |
| Redis SUBSCRIBE failed | `docker restart meepleai-api` (re-runs `EnsureRedisSubscriptionAsync` lazily on next subscriber) |
| Proxy idle-timeout | Bump the ingress `proxy_read_timeout` / Traefik `transport.respondingTimeouts.readTimeout` above the 30s heartbeat |
| Malformed-message rate spike | Roll forward to a single deploy version — partial rollout broke the wire schema |

### Refs

- Issue: [#2470](https://github.com/meepleAi-app/meepleai-monorepo/issues/2470)
- Companion: [#2256](https://github.com/meepleAi-app/meepleai-monorepo/issues/2256) (Redis backplane shipped in PR #2469)
- Originating SSE endpoint: `apps/api/src/Api/Routing/Admin/AdminWikidataCoverEnrichmentEndpoints.cs` → `HandleEventsStream`
- Broadcaster: `apps/api/src/Api/BoundedContexts/SharedGameCatalog/Application/Services/*WikidataEnrichmentEventBroadcaster.cs`
- Heartbeat tracker: `apps/api/src/Api/BoundedContexts/SharedGameCatalog/Application/Services/WikidataAdminClientHeartbeatTracker.cs`

---

## Wikidata Enrichment Alerts

Defined in `infra/prometheus/alerts/wikidata-enrichment.yml` (#3117). Distinct from the
SSE-transport alert above (§22, `wikidata-sse.yml`): this covers the enrichment **pipeline**
health. The gauges are emitted by `MeepleAiMetrics.WikidataEnrichment.cs` and routed via
`severity: warning` → the `warning-alerts` receiver in `alertmanager.yml` (throttled email).
Gauges report `0` when idle, so the expressions never fire on an idle queue.

| Alert | Trigger | Sustained | Meaning / first action |
|---|---|---|---|
| `WikidataDeadLetterHigh` | `max(meepleai_wikidata_dead_letter_count) > 100` | 1h | Operator triage backlog building. Investigate via the M13 admin dead-letter page — likely a license-whitelist or SPARQL schema drift. |
| `WikidataDeadLetterSpike` | `delta(max(meepleai_wikidata_dead_letter_count)[5m:]) > 50` | — | A sudden burst of dead-letters: systemic upstream failure or license-whitelist drift. Cross-check `WikidataSparqlLatency` p95 and Wikidata/Commons endpoint health. |
| `WikidataQueueBacklogHigh` | `meepleai_wikidata_queue_depth > 5000` | 1h | Enrichment backlog building; scheduler under-provisioned relative to enrichment rate. Consider tuning batch size or the DEC-3e rate-limiter. |
| `MultipleApiInstances` | `count(up{job="meepleai-api"}) > 1` | 5m | Il contratto single-pod (ADR-087 D4) è violato: due istanze raddoppiano il rate verso Wikidata/Commons (ToS). Riportare il servizio a una replica. Definito in `api-single-instance.yml` — **non caricato in alcun ambiente fino a #3383**. |

> #3383: le due regole dead-letter aggregano con `max()`. Il gauge è DB-derivato (ogni istanza
> riporta lo stesso `COUNT`), quindi `max()` è esatto e collassa le N serie in un solo alert; senza
> aggregazione lo stesso backlog notificherebbe N volte. `delta()` richiede un range vector, da cui
> la subquery `[5m:]`.

### Investigation steps

1. **Dead-letter accumulation** (`WikidataDeadLetterHigh` / `WikidataDeadLetterSpike`): open the M13 admin dead-letter page. A steady climb usually means a license-whitelist entry went stale or the SPARQL query drifted; a sharp spike points at a Wikidata/Commons outage. Cross-check the enrichment attempt outcomes (`meepleai_wikidata_enrichment_attempts_total{outcome="dead_letter"}`).
2. **Queue not draining** (`WikidataQueueBacklogHigh`): the M9 scheduler is enqueuing faster than the enrichment runner drains. Check the Quartz job health and the DEC-3e rate-limiter; consider raising the batch size if the SPARQL endpoint has headroom.

### Enrichment Wikidata fermo senza errori applicativi

Sintomo: `meepleai_wikidata_queue_depth` non cala, nessun nuovo attempt registrato, nessuna eccezione
applicativa nei log dell'handler.

**Causa da escludere per prima: Redis irraggiungibile.** Dal #3383 il batch di enrichment gira sotto
un lease Redis **fail-closed** (`wikidata-cover-enrichment-batch`, TTL 10 min): se Redis non risponde
il tick fallisce di proposito, perché due istanze che processano lo stesso batch raddoppierebbero il
rate verso Wikidata/Commons (violazione ToS, DEC-3e). L'enrichment fermo è quindi un **sintomo
atteso** di un'indisponibilità Redis, non un guasto della pipeline cover.

Verifica: stato del container redis, poi cerca nei log dell'API
`WikidataCoverEnrichmentJob: lease ... già detenuto`. Se il messaggio ricorre con una sola istanza
attiva, il lease è orfano (istanza morta a metà batch) e scade da solo entro 10 minuti.

Alert unit tests live in `infra/prometheus/alerts/wikidata-enrichment.test.yml` (run `promtool test rules` per the header comment; there is no CI promtool gate, so run on demand).

---

## Appendix A: Complete Command Reference

### Service Management

```bash
# Start/stop
docker compose up -d                                    # Start core
docker compose --profile ai up -d                       # Start AI services
docker compose --profile monitoring up -d               # Start monitoring
docker compose --profile automation up -d               # Start automation
docker compose --profile storage up -d                  # Start MinIO
docker compose down                                     # Stop all
docker compose down -v                                  # Stop + delete volumes (DANGER)

# Status
docker compose ps                                       # Service status
docker stats --no-stream                                # Resource usage
docker system df                                        # Disk usage

# Logs
docker logs <container> --tail=50                       # Recent logs
docker logs <container> -f                              # Follow logs
docker compose logs --tail=100 --since=5m               # All services, last 5 min

# Maintenance
docker compose restart <service>                        # Restart one
docker compose up -d --build <service>                  # Rebuild + restart
docker compose pull                                     # Pull latest images
docker system prune -a -f                               # Clean everything unused
```

### PostgreSQL

```bash
docker exec meepleai-postgres pg_isready -U meepleai
docker exec meepleai-postgres psql -U meepleai -c "<SQL>"
docker exec meepleai-postgres pg_dumpall -U meepleai | gzip > backup.sql.gz
gunzip -c backup.sql.gz | docker exec -i meepleai-postgres psql -U meepleai
```

### Redis

```bash
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" ping
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" INFO stats
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" --bigkeys
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" BGSAVE
docker exec meepleai-redis redis-cli -a "$REDIS_PASSWORD" FLUSHALL    # DANGER
```

### Qdrant

```bash
curl http://localhost:PostgreSQL :5432/healthz
curl http://localhost:PostgreSQL :5432/collections -H "api-key: $QDRANT_API_KEY"
curl http://localhost:PostgreSQL :5432/collections/meepleai_documents -H "api-key: $QDRANT_API_KEY"
curl -X POST "http://localhost:PostgreSQL :5432/snapshots" -H "api-key: $QDRANT_API_KEY"
```

### EF Core Migrations

```bash
cd apps/api/src/Api
dotnet ef migrations add <Name>
dotnet ef database update
dotnet ef migrations list
dotnet ef migrations script <From> <To>
```

### Secrets

```bash
cd infra/secrets
pwsh setup-secrets.ps1 -SaveGenerated      # Initial setup
pwsh setup-secrets.ps1 -Validate            # Validate all present
```

---

## Appendix B: Environment-Specific Notes

### Development (compose.dev.yml)

- All ports exposed to host
- Volume: `postgres_dev_data` (separate from prod)
- Hot reload enabled for web service
- Mailpit as SMTP trap
- MinIO for local S3 testing

### Staging (compose.staging.yml)

- Traefik reverse proxy (compose.traefik.yml)
- Let's Encrypt staging certificates
- Separate volumes (5 staging-specific)
- Reduced resource limits

### Production (compose.prod.yml)

- Traefik with production Let's Encrypt
- Separate volumes (5 prod-specific)
- Full resource limits
- `traefik_certs` volume for certificate persistence
- No development tools (Mailpit, etc.)

### Integration Tests (compose.integration.yml)

- Ephemeral containers for CI
- Test database (separate from dev/prod)
- Minimal resource allocation

### Feature Flags

Frontend feature flags surface as `NEXT_PUBLIC_*` environment variables. Because Next.js inlines `NEXT_PUBLIC_*` at build time, every flag must be passed **both** as a build arg under `services.web.build.args` and as a runtime env under `services.web.environment` in the relevant compose file. Forgetting either one yields a stale value (build arg only) or an inconsistent SSR/CSR behavior (env only).

| Flag | Default | Purpose | Owner |
|------|---------|---------|-------|
| `NEXT_PUBLIC_MECHANIC_VALIDATION_ENABLED` | `false` (dev: `true`) | ADR-051 M2.1 admin-only Mechanic Extractor AI validation surfaces (`/admin/knowledge-base/mechanic-extractor/{dashboard,golden,review}`). Strict equality on the literal `'true'` — no truthy coercion. When off the routes return 404 and embedded gates render nothing. | Knowledge Base |

To enable a flag in staging without touching `compose.staging.yml`, export it on the host shell before running `make staging`:

```bash
export NEXT_PUBLIC_MECHANIC_VALIDATION_ENABLED=true
make staging
```

Compose substitutes `${NEXT_PUBLIC_MECHANIC_VALIDATION_ENABLED:-false}` with the host value at build time. Reverting is a `git`-clean operation: unset the var and rebuild.

---

## Appendix C: Runbook Cross-Reference

Existing runbooks in `docs/for-developers/operations/runbooks/`:

| Runbook | When to Use |
|---------|-------------|
| `ai-quality-low.md` | RAG quality below acceptable thresholds |
| `dependency-down.md` | External dependency (BGG, OpenRouter) unavailable |
| `error-spike.md` | Sudden increase in error rate |
| `high-error-rate.md` | Sustained high error rate (> 5%) |
| `infrastructure-monitoring.md` | Monitoring infrastructure issues |
| `session-autosave-stale.md` | `AutoSaveSessionJob` has not run in over 120s (2 missed ticks) |
| `slow-performance.md` | API latency exceeding thresholds |

---

## Appendix D: Key File Paths

| File | Purpose |
|------|---------|
| `docs/for-developers/operations/ci-cd-pipeline.md` | 3-stage CI/CD pipeline reference (Spec R1+R2) |
| `infra/docker-compose.yml` | Base compose (environment-neutral) |
| `infra/compose.dev.yml` | Development overrides |
| `infra/compose.prod.yml` | Production overrides |
| `infra/compose.staging.yml` | Staging overrides |
| `infra/compose.traefik.yml` | Traefik reverse proxy overlay |
| `infra/compose.integration.yml` | CI test overrides |
| `infra/prometheus.yml` | Prometheus scrape config |
| `infra/prometheus-rules.yml` | Alert rules |
| `infra/alertmanager.yml` | Alert routing config |
| `infra/grafana-datasources.yml` | Grafana data source provisioning |
| `infra/grafana-dashboards.yml` | Grafana dashboard provisioning |
| `infra/dashboards/` | Grafana dashboard JSON files |
| `infra/redis/redis.conf` | Redis configuration |
| `infra/init/postgres-init.sql` | PostgreSQL initialization SQL |
| `infra/secrets/` | Secret files directory |
| `infra/secrets/setup-secrets.ps1` | Secret setup script |
| `infra/scripts/load-secrets-env.sh` | Secret loading entrypoint |
| `infra/Makefile` | Make targets for common operations |
| `infra/start-*.sh` / `infra/start-*.ps1` | Start helper scripts |
| `infra/stop.ps1` | Stop helper script |

---

## 22. Live-RAG Observability — SLO, Alerts & Grafana (SP5-b #2582)

> **Reference**: Epic #2501 SP5-b | Issue #2582 | ADR-043 (LLM subsystem NFR) | ADR-083 (live-session aggregate convergence).
> **Added**: 2026-06-29.

### 22.1 Background — the buffering caveat

The live-session RAG handler (`ChatWithSessionAgentCommandHandler.HandleCore`) is a streaming `IAsyncEnumerable`.  
**Current implementation buffers all LLM chunks before yielding** (SP5-b state, pending SP5-c streaming refactor).  
As a consequence:

- `meepleai.rag.first_token_latency` measures **start → first-VISIBLE-token (post-buffer)**, which is equivalent to **total-response latency** on this path.
- The SLO target is therefore **≤ 3 000ms (total-response scale)**, mirroring `meepleai:slo:rag_total`, **NOT** the chat-path TTFT target of 800ms.
- Once buffering is removed (SP5-c or later), the threshold should be revised down towards 800ms.

**Mark all live-RAG SLO thresholds PROVISIONAL** until ≥1 week of real data is available.

### 22.2 Metrics added by SP5-b

| Metric (OTel dotted) | Prometheus name | Type | Cardinality rule |
|---|---|---|---|
| `meepleai.rag.first_token_latency` | `meepleai_rag_first_token_latency_{bucket,count,sum}` | Histogram (ms) | NO session/game/user tags |
| `meepleai.rag.retrieval_empty` | `meepleai_rag_retrieval_empty_total` | Counter | NO tags |
| `meepleai.rag.citations_per_answer` | `meepleai_rag_citations_per_answer_{bucket,count,sum}` | Histogram (count) | NO tags |

**Cardinality rule (CRITICAL)**: never add `gameSessionId`, `agentSessionId`, or `userId` as a label — these are unbounded and will cause Prometheus series explosion.

### 22.3 SLO recording rule

**Rule name**: `meepleai:slo:live_rag_ttft:p95:5m`  
**File**: `infra/prometheus-rules.yml` (group `meepleai_slo_live_rag_recording_rules`)  
**PromQL**:
```promql
histogram_quantile(
  0.95,
  rate(meepleai_rag_first_token_latency_bucket[5m])
)
```
**Labels**: `service=meepleai-api`, `slo=live_rag_ttft`, `target="3000"`, `provisional="true"`  
**Target**: p95 ≤ 3 000ms (provisional — see §22.1 buffering caveat).

Mirrors the structure of `meepleai:slo:rag_ttft:p95:5m` (prometheus-rules.yml:132-138).

### 22.4 Retrieval-empty alert

**Alert name**: `LiveRagRetrievalEmptyHigh`  
**File**: `infra/prometheus-rules.yml` (group `meepleai_live_rag_warning_alerts`)  
**Severity**: `warning` (NOT critical/paging — signals degraded answer quality, not an outage)  
**Expression**:
```promql
(
  rate(meepleai_rag_retrieval_empty_total[15m])
  /
  (rate(meepleai_rag_first_token_latency_count[15m]) > 0)
) > 0.05
```
**`for`**: 15m  
**Threshold**: >5% of answers have zero retrieved chunks — **PROVISIONAL**, tune after baseline data.

**Denominator choice**: `meepleai_rag_first_token_latency_count` counts answers served on the live-session RAG path. Both numerator and denominator share identical cardinality (no session tags), ensuring a clean ratio.

**Response steps**:
1. Check pgvector index health: `docker compose exec postgres psql -U postgres -c "SELECT count(*) FROM text_chunks WHERE search_vector IS NOT NULL;"`
2. Run the RAG smoke test: `cd infra && make rag-smoke`
3. Inspect `RagPromptAssemblyService` logs for `filteredChunks.Count == 0` warnings.
4. If embedding model was recently changed, a re-index (`make seed-index`) may be required.

### 22.5 Grafana panels

**Dashboard**: `infra/monitoring/grafana/dashboards/llm-operational-maturity.json` (uid `llm-operational-maturity`)  
**Two panels added** (y=22, row 3):

| Panel | Type | PromQL | Purpose |
|---|---|---|---|
| Live-RAG Citations per Answer | timeseries | `histogram_quantile(0.95/0.50, rate(meepleai_rag_citations_per_answer_bucket[5m]))` | P50/P95 citations returned per answer; zero = grounded-but-uncited signal |
| Live-RAG Retrieval-Empty Rate | timeseries | `rate(meepleai_rag_retrieval_empty_total[5m]) / rate(meepleai_rag_first_token_latency_count[5m])` | Fraction of answers with no retrieved chunks; thresholds at 3%/5% |

Both panels are tagged `PROVISIONAL` in their descriptions.

### 22.6 Tuning guidance (post-baseline)

After ≥1 week of production data:
1. Review `meepleai:slo:live_rag_ttft:p95:5m` distribution. If p95 is reliably < 800ms, lower `target` label to `"800"` and add error-ratio burn-rate rules mirroring `SloRagTtftFastBurn`/`SloRagTtftSlowBurn`.
2. Review `LiveRagRetrievalEmptyHigh` baseline fraction. Adjust threshold from 5% to an appropriate level; remove `provisional` comment.
3. Remove `provisional: "true"` label from the recording rule once thresholds are validated.

---

## Slack Delivery Alerts (OPS-02)

Defined in `infra/prometheus/alerts/slack-delivery.yml` (#3112). Metrics are emitted by
`apps/api/src/Api/Observability/Metrics/MeepleAiMetrics.Slack.cs` and routed via
`severity: warning` → the `warning-alerts` receiver in `alertmanager.yml` (email to
`ALERT_EMAIL_TO`, throttled). All expressions are idle-safe: with no Slack traffic the
metric series are absent, so the alerts do not fire on absence.

| Alert | Trigger | Sustained | Meaning / first action |
|---|---|---|---|
| `SlackDeliveryFailureRateHigh` | `failed / (sent + failed) > 20%` over 5m | 10m | A large share of Slack notifications are failing; users miss notifications. Check the Slack app token, per-workspace rate limits, and `SlackNotificationProcessorJob` logs. |
| `SlackTokenRevoked` | `increase(meepleai_slack_token_revocations_total[1h]) > 0` | — | A workspace token was deactivated (`invalid_auth`/`token_revoked`/`account_inactive`); affected users stop receiving Slack notifications until they reconnect. Confirm whether the disconnect is expected. |
| `SlackRateLimitedSustained` | `rate(meepleai_slack_rate_limited_total[5m]) > 0` | 15m | Sustained Slack 429s delaying delivery. Check send volume and per-workspace throttling; consider backoff/queue tuning. |

### Investigation steps

1. **Scope the failure** in Grafana (or via `/metrics`):
   ```promql
   sum by (error_type) (rate(meepleai_slack_messages_failed_total[15m]))
   ```
   `error_type` is one of `rate_limit | token_revoked | http_error | unknown` — this tells you which path to follow.
2. **Token revocations** (`SlackTokenRevoked`): the affected workspace must re-authorise the Slack app. Until then delivery to that team fails by design; silence the alert only after confirming the disconnect is intended.
3. **Rate limiting** (`SlackRateLimitedSustained`): sustained 429s mean send volume exceeds Slack's per-workspace limits. Verify the notification processor honours `Retry-After` backoff and is not hot-looping.
4. **Broad failure with no token/limit cause** (`http_error`/`unknown`): check Slack API status and the processor logs for transport errors.

Alert unit tests live in `infra/prometheus/alerts/slack-delivery.test.yml` (run `promtool test rules` per the header comment; there is no CI promtool gate, so run on demand).

## Audit Outbox Alerts

Defined in `infra/prometheus/alerts/audit-outbox.yml` (#3116). The three health gauges are
emitted by `apps/api/src/Api/Observability/Metrics/MeepleAiMetrics.AuditOutbox.cs` (registered
via `RegisterAuditOutboxGauges` in `Program.cs`) and routed via `severity: warning` → the
`warning-alerts` receiver in `alertmanager.yml` (throttled email). The gauges report `0` when
the queue is idle, so the expressions never fire on an empty queue.

| Alert | Trigger | Sustained | Meaning / first action |
|---|---|---|---|
| `AuditOutboxBacklogHigh` | `meepleai_audit_outbox_pending_count > 500` | 10m | The audit outbox processor is not draining Pending rows fast enough (or is stalled); audit events accumulate undelivered. Check the processor job logs and DB health. |
| `AuditOutboxDrainStalled` | `meepleai_audit_outbox_pending_oldest_age_seconds > 60` | 5m | The oldest Pending row is aging past 60s (threshold from the metric source): drain is falling behind ingestion. Check processor cadence and DB latency. |
| `AuditOutboxFailedMessages` | `meepleai_audit_outbox_failed_count > 0` | — | One or more rows are in Failed status (poison messages) needing operator intervention. Inspect the failed rows and their error payloads via the admin dashboard. |

### Investigation steps

1. **Backlog / drain lag** (`AuditOutboxBacklogHigh` / `AuditOutboxDrainStalled`): confirm the audit outbox processor is running and not throwing. A steadily-rising `pending_count` with a growing `oldest_age_seconds` indicates a stalled or under-provisioned drain — check DB connectivity and the processor job schedule.
2. **Poison messages** (`AuditOutboxFailedMessages`): inspect the Failed rows via the admin dashboard; a Failed row is a message the processor could not deliver after its retry budget. Resolve the underlying cause, then requeue or discard per the audit-retention policy.

Alert unit tests live in `infra/prometheus/alerts/audit-outbox.test.yml` (run `promtool test rules` per the header comment; there is no CI promtool gate, so run on demand).

## Domain Event Outbox Alerts

Defined in `infra/prometheus/alerts/domain-event-outbox-duplicate-publish.yml` (#1965). This is the
**companion trigger observability** for the dormant multi-instance work-stealing follow-up
(`FOR UPDATE SKIP LOCKED`) — NOT its implementation. It makes issue #1965's reactivation condition
self-detecting instead of relying on a manual dashboard check. The counters are emitted by
`apps/api/src/Api/Observability/Metrics/MeepleAiMetrics.DomainEventOutbox.cs` (#1535 T6) and routed
via `severity: warning` → the `warning-alerts` receiver in `alertmanager.yml` (throttled email).

> **Dormant by design.** With a single API instance (the current staging + prod topology — no
> `deploy.replicas` in `infra/compose.{staging,prod}.yml`) the `dispatched/enqueued` ratio is
> structurally ~1.0, so this alert cannot fire. It self-fires only once **(a)** the API scales to
> **≥2 replicas** AND **(b)** the duplicate rate breaches **>1.05** — exactly the #1965 refined
> reactivation condition. The `enqueued rate > 0` guard suppresses the `0/0=NaN` idle case.

| Rule | Type | Trigger | Sustained | Meaning / first action |
|---|---|---|---|---|
| `meepleai_domain_event_outbox:dispatch_enqueue_ratio1h` | recording | — | — | Materialised dispatched/enqueued ratio (1h window) for dashboards + manual gate inspection. |
| `DomainEventOutboxDuplicatePublish` | alert | `ratio > 1.05 and enqueued rate > 0` | 2h | Domain events are being published more than once. Dominant cause: ≥2 API instances SELECT-ing the same Pending rows concurrently (#1965 premise). |

### Investigation steps

1. **Confirm the topology.** Check whether the API is now running ≥2 replicas. If yes, this is the gate to implement `FOR UPDATE SKIP LOCKED` per issue #1965 (move the Pending `SELECT` inside the batch transaction — see the #1965 audit comment for the spec corrections). If the API is still single-instance, the alert should not have fired: investigate an abnormal crash-recovery re-publish loop instead.
2. **Duplicate publishing is safe but not free.** Dispatch is at-least-once and consumer idempotency (audited in `docs/for-developers/architecture/domain-events-post-commit-contract.md`) keeps duplicates correct; the concern is wasted downstream I/O (Redis/SSE/email), not data corruption. Do NOT weaken the consumer idempotency contract in response to this alert.
3. The `2h` window absorbs transient duplicates from crash-recovery re-publish and rolling-deploy windows (old pods do not honour new pods' row-locks); a sustained breach past 2h is the real signal.

Alert unit tests live in `infra/prometheus/alerts/domain-event-outbox-duplicate-publish.test.yml` (run `promtool test rules` per the header comment; there is no CI promtool gate, so run on demand).

### Batches failing as a whole (#5030)

Defined in `infra/prometheus/alerts/domain-event-outbox-batch.yml`, routed via `severity: critical`.

| Rule | Type | Trigger | Sustained | Meaning / first action |
|---|---|---|---|---|
| `DomainEventOutboxBatchFailing` | alert | `sum(increase(meepleai_domain_event_outbox_batch_failed_total_batches_total[10m])) >= 3` | 5m | The outbox is stuck: each failed batch rolls back, none of its rows advances, and the next poll takes the same rows again. Domain events are not being delivered. |

`DomainEventOutboxProcessor` saves each row on its own, together with what its handlers left in the
change tracker. A handler's residue that cannot be written therefore fails **its row**: the residue
is dropped and the row goes to retry, with the attempt counted. What can still fail a whole batch is
the database itself, a commit, the processor, or a handler that swallowed a failed SQL statement
(`ExecuteUpdate`, raw SQL) and so left the transaction aborted (`25P02` on every later command).

1. **Read the `exception_type` label** of `meepleai_domain_event_outbox_batch_failed_total_batches_total`,
   then the `DomainEventOutboxProcessor batch failed; will retry on next poll` log lines, which carry the
   stack trace.
2. **Database down or unreachable** (`NpgsqlException`, timeouts): `DatabaseDown` (in
   `infra/prometheus-rules.yml`) should be firing too. Fix the database; the outbox drains
   by itself, since no attempt was counted against the rows.
3. **`25P02` (current transaction is aborted)** in the log: a handler swallowed a failed statement.
   The stack trace of the first error in the batch names it.
4. **Anything else** is a processor defect: open an issue with the stack trace. The rows are intact,
   and stay `Pending` with their attempt count unchanged until the batch can commit.

`meepleai_domain_event_outbox_pending_oldest_age_seconds` keeps ageing while batches fail. Until #5030
the health snapshot was refreshed only after a successful batch, so the gauge froze. Alert unit tests:
`infra/prometheus/alerts/domain-event-outbox-batch.test.yml`, run by `prometheus-rules-gate.yml`.
