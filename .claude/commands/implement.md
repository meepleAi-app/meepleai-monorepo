---
name: implement
description: "Implementazione feature completa: codice → test → PR → merge → chiusura issue"
category: workflow
complexity: advanced
mcp-servers: [serena, sequential, context7, magic, playwright, morphllm]
personas: [architect, frontend, backend, security, qa-specialist, refactoring-expert]
---

# /implement - Workflow Completo Feature

> **Orchestrazione end-to-end**: Dalla scrittura codice alla chiusura issue su GitHub con selezione automatica agenti ottimali.

## Pattern Utilizzo
```bash
/implement [descrizione] [--issue EDIT-XX] [--skip-tests] [--no-cleanup]
```

**Esempi:**
- `/implement enhanced comments system --issue EDIT-05`
- `/implement user authentication API --issue AUTH-03`

## Windows PowerShell Best Practices

**CRITICO**: Usa sempre `pwsh -c "comando"` su Windows per evitare problemi di output vuoto.

```bash
# ✅ CORRETTO
pwsh -c "git diff --name-only main-dev...HEAD"
pwsh -c "docker logs meepleai-api --tail=50"

# ❌ EVITA (output vuoto su Windows)
git diff --name-only main-dev...HEAD | grep pattern
docker logs meepleai-api | findstr error
```

**Regola**: Se un comando non produce output atteso, wrappa sempre in `pwsh -c`.

## Workflow Automatico

### Phase 1: Analisi Contesto (Auto)

**1.1 Estrazione Issue ID dal Branch Corrente**
```bash
# Estrai issue ID dal branch corrente (es. edit-05-feature → EDIT-05)
current_branch=$(pwsh -c "git branch --show-current")
issue_id=$(echo "$current_branch" | grep -oP '^\w+-\d+' | tr '[:lower:]' '[:upper:]')

# Aggiorna checkbox issue in LISTA_ISSUE.md
sed -i "/^#XXX $issue_id/,/^---$/s/\[ \] Started/[x] Started/" docs/LISTA_ISSUE.md
sed -i "/^#XXX $issue_id/,/^---$/s/Status: 🔵 TODO/Status: 🔄 IN PROGRESS/" docs/LISTA_ISSUE.md
git add docs/LISTA_ISSUE.md
git commit -m "docs: start work on $issue_id"
```

**1.2 Classifica Tipo Feature**
```bash
# File modificati rispetto al branch parent (main-dev o frontend-dev)
parent_branch=$(pwsh -c "git show-branch | grep '*' | grep -v \"$(git rev-parse --abbrev-ref HEAD)\" | head -1 | sed 's/.*\[\(.*\)\].*/\1/' | sed 's/\^.*//'")
modified_files=$(pwsh -c "git diff --name-only $parent_branch...HEAD")

# Classifica per estensioni
frontend_count=$(echo "$modified_files" | grep -c '\.(tsx|jsx|css)$' || true)
backend_count=$(echo "$modified_files" | grep -c '\.cs$' || true)
```

**1.3 Selezione Automatica Agenti**
| Tipo | Condizione | Agenti | MCP |
|------|-----------|--------|-----|
| **Frontend** | `frontend_count > backend_count` | frontend-architect, quality-engineer | Magic, Playwright |
| **Backend** | `backend_count > frontend_count` | backend-architect, security-engineer | Serena, Sequential |
| **Fullstack** | `frontend_count ≈ backend_count` | system-architect, frontend + backend | Tutti |
| **Security** | File `*Auth*.cs\|*Security*.cs` | security-engineer (CRITICAL) | Sequential |

**1.4 Aggiorna Progress - Analysis Complete**
```bash
sed -i "/^#XXX $issue_id/,/^---$/s/\[ \] Analysis/[x] Analysis/" docs/LISTA_ISSUE.md
git add docs/LISTA_ISSUE.md && git commit -m "docs: $issue_id analysis complete"
```

### Phase 2: Implementazione

**2.1 Esegui con /sc:implement**
```bash
/sc:implement --uc [descrizione]
# Passa agenti selezionati + attiva MCP servers rilevanti
# Applica CLAUDE.md project rules
```

**2.2 Aggiorna Progress - Implementation Complete**
```bash
sed -i "/^#XXX $issue_id/,/^---$/s/\[ \] Implementation/[x] Implementation/" docs/LISTA_ISSUE.md
git add docs/LISTA_ISSUE.md && git commit -m "docs: $issue_id implementation complete"
```

### Phase 3: Quality Assurance

**3.1 Testing Completo**
```bash
# Backend (target: 90%+)
cd apps/api && pwsh -c "dotnet test /p:CollectCoverage=true"

# Frontend Unit (target: 85%+)
cd apps/web && pwsh -c "pnpm test && pnpm test:coverage"

# E2E (critical paths)
pwsh -c "pnpm test:e2e [relevant-spec]"
```

**3.2 Quality Checks**
```bash
# Lint + Type Safety + Build
pwsh -c "pnpm lint && pnpm typecheck && pnpm build"  # Frontend
pwsh -c "cd apps/api && dotnet format && dotnet build"  # Backend
```

**3.3 Aggiorna Progress - Testing Complete**
```bash
sed -i "/^#XXX $issue_id/,/^---$/s/\[ \] Testing/[x] Testing/" docs/LISTA_ISSUE.md
git add docs/LISTA_ISSUE.md && git commit -m "docs: $issue_id tests passing"
```

### Phase 4: Code Review (Auto)

**4.1 Selezione Reviewer per Dominio**
- **Frontend** → `refactoring-expert` (React patterns)
- **Backend** → `security-engineer` (API/auth), `quality-engineer` (testability)
- **Fullstack** → `system-architect` (integration)

**4.2 Review Checklist**
- SOLID principles (PRINCIPLES.md)
- Security (SECURITY.md)
- Test coverage ≥90% backend, ≥85% frontend
- Documentation updated

**4.3 Aggiorna Progress - Review Complete**
```bash
sed -i "/^#XXX $issue_id/,/^---$/s/\[ \] Code Review/[x] Code Review/" docs/LISTA_ISSUE.md
git add docs/LISTA_ISSUE.md && git commit -m "docs: $issue_id review passed"
```

### Phase 5: Git Workflow

**5.1 Commit Strutturato**
```bash
git add .
git commit -m "$(cat <<'EOF'
feat(ISSUE-ID): [descrizione concisa]

- Implemented: [feature]
- Added: [test coverage]
- Updated: [docs]

Closes #[issue-number]

🤖 Co-Authored-By: Claude <noreply@anthropic.com>
EOF
)"
```

**5.2 Creazione PR dal Branch Corrente**
```bash
# CRITICO: PR parte sempre dal branch corrente verso parent (main-dev o frontend-dev)
current_branch=$(pwsh -c "git branch --show-current")
parent_branch=$(pwsh -c "git show-branch | grep '*' | grep -v \"$current_branch\" | head -1 | sed 's/.*\[\(.*\)\].*/\1/' | sed 's/\^.*//'")

gh pr create \
  --base "$parent_branch" \
  --title "[$issue_id]: [Feature Title]" \
  --body "$(cat <<'EOF'
## 📋 Summary
[Descrizione feature]

## 🔗 Related Issue
Closes #[issue-number]
Resolves $issue_id from LISTA_ISSUE.md

## 🧪 Test Coverage
- Backend: [XX%]
- Frontend: [XX%]
- E2E: [X scenarios]

## 🔍 Code Review
- Agent: [agent-name]
- Status: ✅ Approved

## 📚 Documentation
- [x] CLAUDE.md updated
- [x] API docs (if applicable)

🤖 Generated with [Claude Code](https://claude.com/claude-code)
EOF
)"
```

**5.3 Aggiorna Progress - PR Created**
```bash
pr_number=$(pwsh -c "gh pr list --head $current_branch --json number --jq '.[0].number'")
sed -i "/^#XXX $issue_id/,/^---$/s/\[ \] PR Created/[x] PR Created/" docs/LISTA_ISSUE.md
sed -i "/^#XXX $issue_id/,/^---$/s/PR: #TODO/PR: #$pr_number/" docs/LISTA_ISSUE.md
git add docs/LISTA_ISSUE.md && git commit -m "docs: $issue_id PR #$pr_number created"
git push
```

### Phase 6: Issue Tracking

**6.1 Aggiorna LISTA_ISSUE.md Locale**
```bash
# Dopo merge PR
sed -i "/^#XXX $issue_id/,/^---$/s/Status: 🔄 IN PROGRESS/Status: ✅ COMPLETED/" docs/LISTA_ISSUE.md
sed -i "/^#XXX $issue_id/,/^---$/s/\[ \] Merged/[x] Merged/" docs/LISTA_ISSUE.md
sed -i "/^#XXX $issue_id/,/^---$/s/Completed: TODO/Completed: $(date +%Y-%m-%d)/" docs/LISTA_ISSUE.md
git add docs/LISTA_ISSUE.md && git commit -m "docs: $issue_id completed"
```

**6.2 Chiusura Issue GitHub**
```bash
# Automatico tramite "Closes #X" nel commit dopo merge
# Oppure manuale:
gh issue close [issue-number] --comment "✅ Implemented in PR #$pr_number"
```

### Phase 7: Cleanup (se --no-cleanup non specificato)

**7.1 Branch Cleanup**
```bash
# Dopo merge
git checkout "$parent_branch"
git pull origin "$parent_branch"
git branch -d "$current_branch"
pwsh -c "git remote prune origin"
```

**7.2 Aggiorna Progress - Complete**
```bash
sed -i "/^#XXX $issue_id/,/^---$/s/\[ \] Cleanup/[x] Cleanup/" docs/LISTA_ISSUE.md
git add docs/LISTA_ISSUE.md && git commit -m "docs: $issue_id workflow complete"
git push
```

## Progress Tracking Checkbox System

**Issue Template Structure in LISTA_ISSUE.md:**
```markdown
#XXX ISSUE-ID
**Status**: 🔵 TODO
**Priority**: Medium
**Type**: Feature

**Progress:**
- [ ] Started
- [ ] Analysis
- [ ] Implementation
- [ ] Testing
- [ ] Code Review
- [ ] PR Created
- [ ] Merged
- [ ] Cleanup

**PR**: #TODO
**Completed**: TODO
---
```

**Aggiornamenti Automatici Durante Workflow:**
1. Phase 1.1 → `[x] Started` + Status → `🔄 IN PROGRESS`
2. Phase 1.4 → `[x] Analysis`
3. Phase 2.2 → `[x] Implementation`
4. Phase 3.3 → `[x] Testing`
5. Phase 4.3 → `[x] Code Review`
6. Phase 5.3 → `[x] PR Created` + `PR: #XXX`
7. Phase 6.1 → `[x] Merged` + Status → `✅ COMPLETED` + `Completed: YYYY-MM-DD`
8. Phase 7.2 → `[x] Cleanup`

## Detection Pattern Auto-Selezione

```yaml
frontend_detection:
  files: ["*.tsx", "*.jsx", "pages/*", "components/*"]
  keywords: ["react", "component", "ui", "form"]
  agents: [frontend-architect, quality-engineer]
  mcps: [magic, playwright]

backend_detection:
  files: ["*.cs", "Controllers/*", "Services/*", "Migrations/*"]
  keywords: ["api", "service", "database", "entity"]
  agents: [backend-architect, security-engineer]
  mcps: [serena, sequential]

security_detection:
  files: ["*Auth*.cs", "*Security*.cs", "*Crypto*.cs"]
  priority: CRITICAL
  agents: [security-engineer]
  skip_flags: false  # Non permette --skip-review

fullstack_detection:
  conditions: [frontend_files AND backend_files]
  agents: [system-architect, frontend + backend]
  mcps: [sequential, serena, magic]
```

## Flags Controllo

| Flag | Effetto | Raccomandazione |
|------|---------|-----------------|
| `--issue ISSUE-ID` | Override auto-detection issue | ✅ OK per specifica manuale |
| `--skip-tests` | Salta testing phase | ⚠️ Non raccomandato |
| `--skip-review` | Salta code review | ⚠️ Bloccato per security features |
| `--no-pr` | Solo commit, no PR | ✅ OK per WIP |
| `--no-cleanup` | Mantieni branch | ✅ OK per debug |
| `--dry-run` | Preview senza eseguire | ✅ OK per planning |

## Error Handling

| Error | Recovery |
|-------|----------|
| **Test Failure** | Mostra output, suggerisce fix, ri-esegue |
| **Review Rejection** | Auto-fix se possibile, altrimenti blocca |
| **PR Conflict** | Suggerisce rebase + guida merge |
| **Merge Failure** | Rollback automatico + notifica |

**Rollback Strategy:**
- Pre-Commit: `git reset --hard`
- Post-Commit, Pre-PR: `git reset HEAD~1`
- Post-PR: Chiudi PR + fix in nuovo branch

## Esempi Concreti

### Frontend Feature (EDIT-05)
```bash
/implement enhanced comments --issue EDIT-05

# Auto: 8 .tsx files → Frontend → Magic + Playwright
# Flow: Analysis → Implementation → Jest + E2E → Review → PR #531
# Result: EDIT-05 ✅ COMPLETED in LISTA_ISSUE.md
```

### Backend API (AUTH-03)
```bash
/implement session management API --issue AUTH-03

# Auto: 5 .cs files + Migration → Backend Security → Serena + Sequential
# Flow: backend-architect + security-engineer CRITICAL review
# Result: AUTH-03 chiusa con security checklist
```

## Integration MCP

| MCP | Trigger | Usage |
|-----|---------|-------|
| **Serena** | Symbol ops, memoria progetto | `list_memories()` → `write_memory()` |
| **Sequential** | >3 componenti interconnessi | Planning, decision making |
| **Magic** | File `.tsx/.jsx` + UI keywords | 21st.dev components |
| **Playwright** | User interaction features | E2E test generation |
| **Context7** | Import librerie | Best practices ufficiali |
| **Morphllm** | >5 file modificati | Bulk edits, pattern enforcement |

## Boundaries

**Will Do:**
✅ Analisi automatica + selezione agenti
✅ Workflow completo (code → test → review → PR → merge)
✅ Progress tracking continuo con checkbox
✅ Quality assurance (test, lint, coverage)
✅ Cleanup post-merge

**Won't Do:**
❌ No bypass test failures (<90% backend, <85% frontend)
❌ No merge senza approval (branch protetti)
❌ No skip security review (auth/crypto features)
❌ No force-push o rebase distruttivo
❌ No commit secrets (.env, credentials)

---

**Versione**: 2.0
**Ultimo Aggiornamento**: 2026-02-02
**Changelog**:
- Aggiunto progress tracking checkbox system
- Enfatizzato `pwsh -c` per Windows
- PR sempre dal branch corrente verso parent
- Ottimizzata struttura e ridotta verbosità
