# Prova locale prima della serata: piano operativo

> **Per chi esegue:** è un piano di operazioni e di prova, non di codice. Le correzioni che servono passano dai terminali che hanno il binario della issue, con il loro metodo (test rossi, PR verso `main-dev`). Le caselle (`- [ ]`) servono a segnare l'avanzamento.

**Obiettivo:** provare l'app in locale sul web desktop, poi sul telefono, prima della serata vera, sapendo quali difetti sono noti e come si aggirano.

**Architettura:**
- **Lo stack.** È lo stack Docker locale (`infra/`), ricostruito sull'HEAD di `main-dev`, con Mailpit.
- **I dispositivi.** Il desktop usa due profili del browser: il proprietario e un amico con account. Il telefono del proprietario raggiunge lo stack con `adb reverse`.
- **Le correzioni.** Le fanno i terminali dei binari di #5504.

**Strumenti:** Docker Compose (`docker-compose.yml` + `compose.dev.yml`), `pg_dump`, Mailpit, `adb` (platform-tools in `%LOCALAPPDATA%\Android\platform-tools`), `gh`.

**Design:** `docs/for-developers/specs/2026-12-24-prova-locale-desktop-telefono-design.md` · **Scaletta:** `docs/for-developers/qa/2026-12-24-prova-locale-scaletta.md`

## Vincoli globali

- `docker compose` sempre con **entrambi** i file, `-f docker-compose.yml -f compose.dev.yml`, più `-f compose.bgg-covers.yml` quando si tocca l'`api`: lo stack di oggi lo monta. Mai `make build`: usa solo il file base, e la web esce senza i build arg.
- **Al massimo due operazioni pesanti alla volta sulla macchina.** Le build passano da `heavy.sh`, il semaforo condiviso in `C:\Users\Utente\AppData\Local\Temp\claude\s\401267373219\scratchpad\locks\heavy.sh`. Se lo scratchpad è stato pulito: memoria libera ≥ 12 GB, e nessuna suite degli altri terminali sul punto di partire.
- **I container di Testcontainers degli altri terminali non si toccano:** niente `docker rm`, niente `prune`.
- **Il backup del database prima di avviare un'API nuova:** le migrazioni dal 21/12 su `meepleai_staging` non sono mai state provate.
- **Nessun segreto stampato,** né nei log, né nei file, né nelle issue.
- **Sul telefono solo `http://localhost:3000`,** mai l'IP del PC.
- **I dati verso i provider IA non sono un vincolo della prova** (utente, 2026-12-24).

## Cosa può andare storto

Nessun task lo prova di proposito, ma ognuno ha un controllo nel task che lo incontra.

1. **Le migrazioni falliscono su `meepleai_staging`.** Si torna al dump e alle immagini di prima (Task 1, passo 7).
2. **Il bundle vecchio resta servito,** perché il service worker conserva la build precedente. Si cancellano i dati del sito (scaletta, P4).
3. **Il tetto dell'IA finisce a metà prova:** 1 USD al giorno (UTC), più il limite della chiave OpenRouter. Le risposte cadono, e non è un difetto dell'app (Task 3, passo 2).
4. **Il limite di login di 10 al minuto per IP,** condiviso da PC e telefono, risponde 429 (Task 5, passo 3).
5. **Il limite delle tre partite attive** del piano gratuito risponde 400 alla quarta (scaletta, 4.12).

---

### Task 0: documenti nel repository e #5504

**File:**
- Creare `docs/for-developers/specs/2026-12-24-prova-locale-desktop-telefono-design.md`.
- Creare `docs/superpowers/plans/2026-12-24-prova-locale-desktop-telefono.md` (questo piano).
- Creare `docs/for-developers/qa/2026-12-24-prova-locale-scaletta.md`.

- [ ] **Passo 1:** ramo `feature/issue-5504-prova-locale` da `main-dev` aggiornato (`git pull --ff-only`), con `git config branch.feature/issue-5504-prova-locale.parent main-dev`.
- [ ] **Passo 2:** commit dei tre file, `docs(qa): prova locale prima della serata, desktop e telefono (#5504)`. Prima, `git diff --cached --name-only` deve elencare solo quei tre.
- [ ] **Passo 3:** push in background, attraverso `heavy.sh`, perché l'hook di pre-push compila web e API. Poi la PR verso `main-dev`, «Parte di #5504».
- [ ] **Passo 4:** squash con `--match-head-commit <sha>`, senza aspettare la CI. Se la PR è BLOCKED, si aspetta solo GitGuardian. Mai `--admin`.
- [ ] **Passo 5:** in #5504, sezione «Prova a una serata di gioco», riletta da GitHub subito prima:
  - la proposta «prima prova senza l'entità serata» diventa una decisione dell'utente del 2026-12-24;
  - l'ordine C;
  - #5436 nel binario B prima della fetta 3 di #4728;
  - i dati verso i provider non condizionano la prova;
  - il link ai tre documenti.
- [ ] **Passo 6:** ritorno su `main-dev`, cancellazione del ramo locale, `git remote prune origin`.

### Task 1: lo stack sull'HEAD di `main-dev`

**Consuma:** `main-dev` aggiornato (Task 0, passo 6).
**Produce:** `meepleai-api` e `meepleai-web` con tag `main-dev-<sha10>`, Mailpit su 8025, il dump `meepleai_staging-<data>.dump` nello scratchpad.

- [ ] **Passo 1: le immagini di oggi, per tornare indietro.**
  `docker inspect meepleai-api meepleai-web --format '{{.Name}} {{.Config.Image}}'` → oggi `meepleai-api:issue-5452` e `meepleai-web:main-dev-493e4aea16`. Si annotano.
- [ ] **Passo 2: le build, da `infra/` del checkout principale.**
  ```bash
  SHA=$(git rev-parse --short=10 HEAD)
  export API_IMAGE=meepleai-api:main-dev-$SHA WEB_IMAGE=meepleai-web:main-dev-$SHA
  bash <heavy.sh> stack-build docker compose -f docker-compose.yml -f compose.dev.yml build api web
  ```
  Atteso: le due immagini con il tag nuovo (`docker image ls | grep main-dev-$SHA`).
- [ ] **Passo 3: il backup del database.**
  ```bash
  docker exec meepleai-postgres sh -c 'pg_dump -U "$POSTGRES_USER" -Fc meepleai_staging' > <scratchpad>/meepleai_staging-<data>.dump
  ```
  Atteso: un file non vuoto, e `pg_restore -l` lo legge.
- [ ] **Passo 4: l'API, nella stessa shell del passo 2,** perché servono `API_IMAGE` e `WEB_IMAGE`.
  ```bash
  docker compose -f docker-compose.yml -f compose.dev.yml -f compose.bgg-covers.yml up -d --no-build --no-deps api
  ```
  Attendere `healthy`, al massimo circa 5 minuti per migrazioni e seed. Atteso: `docker logs meepleai-api` senza `Failed executing DbCommand`.
- [ ] **Passo 5: web e Mailpit.**
  ```bash
  docker compose -f docker-compose.yml -f compose.dev.yml --profile automation up -d --no-build --no-deps web mailpit
  ```
- [ ] **Passo 6: la verifica,** righe P1 e P2 della scaletta. Atteso:
  - il tag è `main-dev-$SHA`;
  - `grep -rl "al posto di {before}" /app/.next` trova un file;
  - `localhost:8080/health`, `localhost:3000` e `localhost:8025` rispondono 200.
- [ ] **Passo 7, solo se il passo 4 fallisce: si torna indietro.**
  - Si rimette il database: `docker exec -i meepleai-postgres sh -c 'pg_restore -U "$POSTGRES_USER" --clean --if-exists -d meepleai_staging' < <scratchpad>/meepleai_staging-<data>.dump`.
  - Si riavvia con le immagini del passo 1, esportando `API_IMAGE` e `WEB_IMAGE` ai valori annotati.
  - Si apre una issue con l'errore della migrazione.

### Task 2: #5436 nel terminale UI

**Consuma:** niente. **Produce:** #5436 unita su `main-dev`.

- [ ] **Passo 1:** il terminale UI (`meepleai-ui`, binario B) prende #5436 prima della fetta 3 di #4728. La decisione aperta della issue: «Salta PDF» deve (a) creare il gioco e chiudere, o (b) sparire dal primo passo? Si chiede all'utente quando si arriva lì.
- [ ] **Passo 2:** dopo il merge si rifà la sola web: Task 1, passi 2, 5 e 6, con `build web` e `up … web`. Poi riga 2.4 della scaletta con «Salta PDF».

### Task 3: prova sul desktop

**Consuma:** Task 1. Task 2 non blocca: #5436 si aggira. **Produce:** `docs/for-developers/qa/2026-12-<gg>-prova-locale-desktop.md`, compilato.

- [ ] **Passo 1:** copiare la scaletta nel file dell'esito, e preparare il profilo B del browser.
- [ ] **Passo 2:** prima del passo 3 della scaletta, leggere quanto resta del tetto dell'IA: il costo del giorno e il limite della chiave OpenRouter, da `/admin/agents/usage` (OpenRouter Usage & Costs). Se resta meno di metà, la prova si sposta a dopo la mezzanotte UTC.
- [ ] **Passo 3:** eseguire la scaletta, colonna D, dall'inizio alla fine. Ogni `FAIL` porta una issue, già nota o nuova.
- [ ] **Passo 4:** compilare la tabella «Casi per #4482».
- [ ] **Passo 5:** commit del file dell'esito, con PR verso `main-dev` come nel Task 0.

### Task 4: correzioni e decisione su #4482

**Consuma:** l'esito del Task 3. **Produce:** l'elenco di cosa si corregge prima del telefono, e chi lo fa, in #5504.

- [ ] **Passo 1:** ordinare i `FAIL` in tre gruppi:
  - BLOCCA: un passo non si completa;
  - DEGRADA;
  - estetica.
- [ ] **Passo 2:** una decisione dell'utente, con la tabella dei casi davanti: #4482 resta dietro #5515, nel binario E, o la prende un'altra sessione? Lo stesso per #4722 e per #5489. Per #5489 c'è anche la decisione aperta nella issue: riparare o ritirare.
- [ ] **Passo 3:** i BLOCCA nuovi vanno al terminale del loro binario, prima della prova sul telefono.
- [ ] **Passo 4:** #5504 aggiornata con l'ordine nuovo, rileggendola prima.

### Task 5: prova sul telefono

**Consuma:** i BLOCCA del Task 4 corretti, e lo stack rifatto (Task 1, passi 2-6) se nel frattempo è cambiato codice. **Produce:** `docs/for-developers/qa/2026-12-<gg>-prova-locale-telefono.md`.

- [ ] **Passo 1:** riga P3 della scaletta.
  ```powershell
  $adb = "$env:LOCALAPPDATA\Android\platform-tools\adb.exe"
  & $adb connect 192.168.1.248:<porta>   # la porta la mostra il telefono, nel debug wireless
  foreach ($p in 3000,8080,9000,8025) { & $adb reverse "tcp:$p" "tcp:$p" }
  & $adb reverse --list
  ```
- [ ] **Passo 2:** Chrome del telefono su `http://localhost:3000`, poi P4: cancellare i dati del sito.
- [ ] **Passo 3:** la scaletta, colonna T, con il profilo B sempre sul PC. Se un login risponde 429, aspettare un minuto: il limite è unico per PC e telefono.
- [ ] **Passo 4:** le righe «Solo telefono» (T1-T3).
- [ ] **Passo 5:** commit del file dell'esito e PR, come nel Task 0. I `FAIL` nuovi diventano issue, e #5504 si aggiorna.

### Task 6: la serata vera, poi le issue della serata

- [ ] **Passo 1:** alla serata, stesso stack e stesso telefono. Si annotano i difetti come nella scaletta.
- [ ] **Passo 2:** dopo la serata si riprendono l'entità serata e l'ingresso degli altri giocatori:
  - #5497 e la tappa 5 di #5297, con #5356 e #5353;
  - #5520 e #5492;
  - il blocco `kb_not_ready` di #4729;
  - una issue nuova per il 403 su `/sessions/{id}` di chi entra con il codice di una partita live, dopo averla cercata fra le aperte.
