# Happy Path — U4 · Chat RAG & Agenti

> Catalogo scenari **happy-path** per l'area U4. Solo percorso di successo. Osservabili **strutturali** (presenza risposta, ≥1 riferimento al manuale, streaming avvenuto), **mai** testo letterale generato da LLM. Formato e legenda: [`_TEMPLATE.md`](./_TEMPLATE.md). Mappa route globale: [`_coverage-map.md`](./_coverage-map.md) § U4.

## Intestazione

- **Area**: U4 — Chat RAG & Agenti (chat del gioco, elenco `/chat`, editor RuleSpec/proposte; il catalogo agenti lato utente è storia, #4138).
- **Prerequisiti dati (seed `make seed-sp4`)**:
  - Giochi con **PDF regole indicizzato** (`kbDocs[]._targetState = "indexed"`): Azul (`azul-regole-ita.pdf` + `azul-rules-en.pdf`), Catan, Wingspan, Brass, Ark Nova, Spirit Island, 7 Wonders Duel, Codenames, Carcassonne, Ticket to Ride, Pandemic, Terraforming Mars (`data.json:kbDocs[]`).
  - **marco** possiede in libreria (`Owned`) Azul + 11 altri giochi indicizzati → chat-in-game abilitabile su tutti.
  - **13 agenti RAG** seed (`data.json:agents[]`): es. `Azul Rules Expert` (owner marco, game azul, kb azul-ita+eng), `Brass Helper` (marco), `7 Wonders Duel Coach` (marco), `Catan Coach` (luca), `Wingspan Rules` (sara), `Game Night Host` (sara, standalone senza gioco).
  - **5 chat** seed (`data.json:chats[]`, `95-chats.sh`): `Come si gioca ad Azul?`, `Come calcolo i bonus di riga?` (marco/azul), `Strategia inizio partita` (luca/catan), `Link industry obbligatorio?` (marco/brass), `Azione Guadagna cibo?` (sara/wingspan). Sono **vuote** e nascono da `POST /chat/sessions`, non sono thread: «Le tue conversazioni» non le mostra (un thread senza messaggi non compare). Le conversazioni per gli scenari U4-01 e U4-08 nascono dalla prima domanda (U4-03).
- **Utenti**:
  - **marco** (`marco@meepleai.test`, premium, verificato, ruolo `User`) → tutti gli scenari chat/agenti lato utente.
  - **admin** (da `infra/secrets/admin.secret`, ruolo `Admin`) → **obbligatorio** per `/editor` e `/editor/agent-proposals` (protetti da `RequireRole={['Admin','Editor']}` — un `User` vede "Access Denied").
- **🔴 Ambiente**: l'area U4 richiede lo **stack AI completo** (`cd infra && make dev`, **non** `make dev-core`). Senza embedding/reranker/LLM la QA-stream non produce risposta né citazioni → gli scenari Flow di chat vanno marcati **⚠️ blocked-env** (spec §10).
- **🔴 Non-determinismo LLM**: il testo della risposta cambia a ogni run. Gli osservabili sono **strutturali** (risposta non-vuota, ≥1 riferimento «Nel manuale» presente, «Cerco nel manuale…» e «Ferma la risposta» comparsi durante lo streaming), **mai** una stringa attesa.

### Note architetturali rilevate durante l'esplorazione (impattano gli scenari)

1. **`/library/[gameId]/agent` e `/library/private/[id]/agent` sono la chat del gioco** (#5315, #5367): una chat per gioco, uguale su telefono e desktop, col gioco già scelto (nessun selettore di gioco né di agente). La pagina a schede non c'è più, e il vecchio `/library/{gameId}?tab=aiChat` delle notifiche porta qui. La chat si apre quando le regole sono pronte: altrimenti al suo posto sta un cancello (`data-testid="game-chat-rules-gate"`: in preparazione, da caricare, possesso da dichiarare, lista dei desideri). Ogni risposta finita porta sotto «Nel manuale» i riferimenti «<nome del PDF> · p. N»; un tocco apre la pagina del PDF, resa in un canvas (accanto alla chat da 1024 px, a tutto schermo sotto), **mai** il testo del manuale. L'esempio spec §5 U4-03 resta valido come *flusso*; l'osservabile finale (riferimento → PDF) è il pannello «Pagina del manuale».
2. **`/hub/agents` non c'è più**: era un redirect a `/agents` (#2153), e #4138 li ha ritirati tutti e due con la sezione agenti lato utente (`app/(authenticated)/hub/agents` non esiste). Lo smoke del redirect, U4-12, resta come storia (Nota 6).
3. **`/editor/agent-proposals/create` e `/editor/agent-proposals/[id]/edit` sono pagine "Feature Removed"**: le typology proposals sono state sostituite dalle Agent Definitions gestite dagli admin. Non c'è più un flusso reale di creazione/modifica proposta → coperte come smoke della pagina statica, **non** come Flow.
4. **`/editor/agent-proposals/[id]/test`** (Test Sandbox) è ancora funzionale ma richiede una **proposta Draft esistente**; il seed SP4 non crea typology proposals → la lista è verosimilmente vuota e il test non è raggiungibile con dati seed → **⚠️ blocked-env / skip** (nessun `[id]` valido).
5. **Una sola UI di chat, sul backend SSE `POST /agents/qa/stream`** (eventi TOKEN=7, CITATIONS, COMPLETE=4). Domanda, risposta e riferimenti li **salva il server** quando la risposta è completa: non su un errore, sulla quota o dopo «Ferma». Riaprendo la conversazione ci sono; la valutazione premuta («utile»/«non utile») e le domande «Puoi anche chiedere» no, vivono solo nella sessione. `/chat` è «Le tue conversazioni», l'elenco dei thread di tutti i giochi; `/chat/new` e `/chat/[threadId]` sono rimandi alla chat del gioco (`/chat/new?game=<id>` → la chat di quel gioco, senza → `/library`; `/chat/<threadId>` → la chat del gioco del thread, con `?thread=`). La chat inline di prima, la vista thread a due colonne e la modale delle citazioni con lo snippet del manuale non ci sono più.
6. **Gli scenari della chat sono riscritti per #5367** (U4-01…U4-04, U4-06…U4-08). Gli scenari della sezione agenti lato utente (U4-05, U4-09…U4-12) descrivono route che #4138 ha ritirato (`/chat/agents/create`, `/agents`, `/agents/[id]`, `/hub/agents`): restano come storia, e non vanno eseguiti. Gli esiti di [`RESULTS.md`](./RESULTS.md) sono quelli del giro di luglio, sulle chat di allora.

---

## Matrice di copertura

| Route | Liv. atteso | Scenario/i | Note |
|-------|------|-----------|------|
| `(authenticated)/chat` | Flow | U4-01 | «Le tue conversazioni»: elenco dei thread di tutti i giochi, divisi per data; un tocco riapre la conversazione nella chat del suo gioco |
| `(authenticated)/chat/new` | Smoke | U4-02 | Rimando: con `?game=` alla chat di quel gioco, senza a `/library` |
| `(authenticated)/chat/[threadId]` | Smoke | U4-02 | Rimando alla chat del gioco del thread, con `?thread=` |
| `/chat/agents/create` | skip: rimossa (#4138) | U4-05 (storia) | Il wizard 4-step è stato ritirato con la sezione agenti lato utente: la route non esiste più |
| `(authenticated)/library/[gameId]/agent` | Flow | U4-03 (domanda + riferimenti), U4-04 (riferimento → pagina del manuale), U4-06 (redirect), U4-08 (riapertura) | La chat del gioco del catalogo (`?tab=aiChat` porta qui) |
| `(authenticated)/library/private/[id]/agent` | Flow | U4-07 | La stessa chat per un gioco privato: riferimento senza pagina o con la pagina del PDF caricato |
| `(authenticated)/agents` | skip: rimossa (#4138) | U4-09 (storia) | Catalogo agenti (hero + filtri + grid) |
| `(authenticated)/agents/[id]` | skip: rimossa (#4138) | U4-10, U4-11 (storia) | Dettaglio agente (hero + tabs); CTA "Gioca" → `/chat/new?agentId=` |
| `(authenticated)/hub/agents` | skip: rimossa (#4138) | U4-12 (storia) | Redirect → `/agents` |
| `(authenticated)/pipeline-builder` | Smoke | U4-13 | Canvas builder RAG carica |
| `(authenticated)/editor` | Smoke | U4-14, U4-15 | Landing editor (guard ruolo) + editor RuleSpec con `?gameId=` |
| `(authenticated)/editor/agent-proposals` | Smoke | U4-16 | Lista proposte (empty-state legittimo) |
| `(authenticated)/editor/agent-proposals/create` | Smoke | U4-17 | Pagina "Feature Removed" (flusso rimosso) |
| `(authenticated)/editor/agent-proposals/[id]/edit` | smoke-aggregato (U4-17) | — | Stessa pagina statica "Feature Removed"; nessun `[id]` seed → coperta con create |
| `(authenticated)/editor/agent-proposals/[id]/test` | skip: `blocked-env` | — | Test Sandbox richiede una proposta Draft; il seed SP4 non ne crea → nessun `[id]` valido (vedi Nota 4) |

Copertura: ogni route ha uno scenario, uno smoke-aggregato o un `skip` con motivo: `[id]/test` è `blocked-env`; `/chat/agents/create`, `/agents`, `/agents/[id]` e `/hub/agents` sono rimosse (#4138). Nessun buco silenzioso.

---

## Scenari

```gherkin
Scenario U4-01 [Flow]: «Le tue conversazioni»: l'elenco e la riapertura di una conversazione
  Given sono loggato come marco@meepleai.test
    And ho già fatto almeno una domanda su Azul (U4-03): una conversazione senza messaggi non compare, e le chat seed (95-chats.sh) sono vuote
  When apro /chat
  Then la pagina carica (scheletro → contenuto) con il titolo «Le tue conversazioni»
    And le conversazioni sono divise in Oggi / Ultimi 7 giorni / Prima, dalla più recente
    And ogni riga mostra il titolo (la prima domanda, o quello dato con «Rinomina») e «Azul · quando»
    And tocco la riga della conversazione fatta in U4-03
  Then vengo portato alla chat di Azul con quella conversazione aperta, e vedo domanda, risposta e riferimenti salvati
  Osservabile ✅: h1 «Le tue conversazioni» · ≥1 riga sotto un gruppo (h2 del gruppo) con «Azul» nel sottotitolo · click riga → URL /library/{azulId}/agent?thread={id} · h1 della pagina «Azul» · ≥1 elemento «Domanda» e ≥1 «Risposta» (article) nella conversazione — MAI testo letterale
  Route: (authenticated)/chat, (authenticated)/library/[gameId]/agent
  Utente: marco
```

```gherkin
Scenario U4-02 [Smoke]: I rimandi di /chat/new e /chat/{threadId} portano alla chat del gioco
  Given sono loggato come marco@meepleai.test
    And conosco l'id di Azul (azulId) e l'id di una sua conversazione con messaggi (threadId, da U4-03)
  When navigo a /chat/new?game={azulId}
  Then vengo portato alla chat di Azul, /library/{azulId}/agent
  When navigo a /chat/new senza parametri
  Then vengo portato a /library, dove si sceglie il gioco
  When navigo a /chat/{threadId}
  Then vengo portato a /library/{azulId}/agent con la conversazione aperta
  Osservabile ✅: URL finale /library/{azulId}/agent (primo e terzo passo) · URL finale /library (secondo) — nessun selettore di gioco né di agente, nessuna schermata di avvio
  Route: (authenticated)/chat/new, (authenticated)/chat/[threadId]
  Utente: marco
```

```gherkin
Scenario U4-03 [Flow]: Domanda sul gioco, risposta in streaming con i riferimenti al manuale
  Given sono loggato come marco@meepleai.test (premium, verificato)
    And lo stack AI è attivo (make dev, non dev-core)
    And apro la chat di Azul (/library/{azulId}/agent, da «Chiedi alle regole» nella pagina del gioco) — Azul ha il PDF regole pronto, quindi la chat si apre
  When scrivo nel campo «La tua domanda» "Quanti punti vale completare una riga orizzontale?" e invio
  Then compare la domanda e parte la risposta in streaming (SSE POST /agents/qa/stream): prima «Cerco nel manuale…», poi il testo
    And finché la risposta scrive, al posto di «Invia la domanda» c'è «Ferma la risposta»
    And a risposta finita il campo torna pronto e la risposta ha sotto «Nel manuale» ≥1 riferimento «<nome del PDF> · p. N»
    And sotto la risposta ci sono «Risposta utile» e «Risposta non utile»
  Osservabile ✅: «Domanda» presente (article) · «Cerco nel manuale…» comparso · «Risposta» (article) con testo non-vuoto · «Ferma la risposta» comparso e poi sparito · ≥1 pulsante di riferimento sotto «Nel manuale» · la risposta e i riferimenti li ha già salvati il server (si rivedono in U4-08) — MAI testo letterale, e nessun testo del manuale nella pagina
  Route: (authenticated)/library/[gameId]/agent
  Utente: marco
  ⚠️ Richiede stack AI completo. Se AI giù → blocked-env. Una risposta che dice di non aver trovato niente nel manuale (NO_RESULTS) è un esito legittimo, ma non ha riferimenti: ripeti con una domanda sulle regole.
```

```gherkin
Scenario U4-04 [Flow]: Un riferimento apre la pagina del manuale
  Given ho completato U4-03 e la risposta ha ≥1 riferimento con pagina («<nome del PDF> · p. N»)
  When tocco il riferimento
  Then si apre la pagina del PDF citata: accanto alla chat da 1024 px di larghezza, a tutto schermo sotto
    And la pagina è disegnata dal PDF (un canvas), non è un testo copiato dal manuale
    And «Chiudi» (o Esc) la chiude e riporta alla chat
  Osservabile ✅: pannello «Pagina del manuale» aperto (regione con quel nome) · titolo col nome del PDF · immagine «Pagina N di «<nome del PDF>», resa dal PDF» · il riferimento toccato risulta premuto (`aria-pressed`) · «Chiudi la pagina» la chiude · nessun frammento di testo del manuale nel DOM della chat
  Route: (authenticated)/library/[gameId]/agent
  Utente: marco
  ⚠️ Dipende da U4-03 (richiede stack AI completo). Se il PDF non si può più aprire (403/404) il pannello lo dice e offre il solo «Chiudi»: è l'esito legittimo di un riferimento salvato su un PDF tolto.
```

```gherkin
Scenario U4-05 [Flow]: Wizard creazione agente utente (4 step) — STORIA, non eseguibile: la route è stata ritirata in #4138
  Given sono loggato come marco@meepleai.test
    And ho in libreria ≥1 gioco con PDF indicizzato (es. Azul)
  When apro /chat/agents/create
    And Step 1: seleziono il gioco "Azul" dalla libreria
    And Step 2: scelgo un tipo agente (es. Tutor)
    And Step 3: assegno il nome "HP-TEST-2026-07-10 Azul Tutor" e seleziono il/i PDF KB
    And Step 4: rivedo il riepilogo e confermo la creazione
  Then l'agente viene creato (POST /api/v1/agents/user) e vengo reindirizzato a /chat/new
  Osservabile ✅: wizard a 4 step naviga avanti (step indicator avanza) · alla conferma navigazione verso /chat/new · nessun errore Console/Network · (verifica additiva) il nuovo agente compare in /agents
  Route: /chat/agents/create (rimossa)
  Utente: marco
```

```gherkin
Scenario U4-06 [Flow]: Il link vecchio delle notifiche → la chat del gioco (#5315)
  Given sono loggato come marco@meepleai.test
    And conosco l'id del gioco Azul in libreria (gameId)
  When navigo direttamente a /library/{azulId}?tab=aiChat
  Then la pagina mi porta (router.replace) a /library/{azulId}/agent
    And si apre la chat di Azul, con la testata «Torna a Azul»
  Osservabile ✅: URL finale /library/{azulId}/agent · h1 «Azul» · link «Torna a Azul» · `data-testid="game-chat"` visibile (o, a regole non pronte, `data-testid="game-chat-rules-gate"`)
  Route: (authenticated)/library/[gameId]/agent
  Utente: marco
```

```gherkin
Scenario U4-07 [Flow]: La chat di un gioco privato, con riferimenti al PDF caricato
  Given sono loggato come marco@meepleai.test
    And ho un gioco privato con il PDF delle regole già letto (creato in U3)
    And lo stack AI è attivo
  When apro la chat del gioco privato (/library/private/{id}/agent, da «Chiedi alle regole» nella sua pagina)
  Then si apre la stessa chat del catalogo, con la testata nella tinta del gioco e il suo titolo come h1
    And la chat nuova chiede «Cosa vuoi sapere su <titolo>?» e propone le domande suggerite
    And tocco una domanda suggerita
  Then la risposta scrive in streaming come in U4-03
    And a risposta finita ha sotto «Nel manuale» ≥1 riferimento: «<nome del file> · p. N», o il solo nome del file se il documento non garantisce la pagina
  Osservabile ✅: URL /library/private/{id}/agent · h1 = titolo del gioco privato · domande suggerite visibili prima della prima domanda · «Domanda» e «Risposta» (article) non vuoti dopo · ≥1 pulsante di riferimento sotto «Nel manuale» — MAI testo letterale
  Route: (authenticated)/library/private/[id]/agent
  Utente: marco
  ⚠️ Richiede stack AI completo. Se AI giù → blocked-env. Un id che non è un gioco privato di marco dà «non trovato» con «Torna ai giochi privati»: non è un esito di questo scenario.
```

```gherkin
Scenario U4-08 [Flow]: Riaprendo la conversazione, domanda, risposta e riferimenti ci sono
  Given ho completato U4-03 (la risposta ha ≥1 riferimento)
  When ricarico la pagina /library/{azulId}/agent, oppure apro la conversazione da /chat (U4-01)
  Then la chat riapre l'ultima conversazione, con la domanda, la risposta e gli stessi riferimenti sotto «Nel manuale»
    And «Risposta utile» e «Risposta non utile» ci sono sotto ogni risposta, e nessuno è premuto
    And le domande «Puoi anche chiedere» non ci sono
    And dal menu «Menu della conversazione» scelgo «Nuova conversazione»: la chat torna a «Cosa vuoi sapere su Azul?» senza creare nulla finché non faccio una domanda
  Osservabile ✅: «Domanda» e «Risposta» (article) presenti dopo il ricaricamento · stesso numero di pulsanti di riferimento di U4-03 · nessun pulsante di valutazione premuto (`aria-pressed` falso) · nessun «Puoi anche chiedere» · dopo «Nuova conversazione» la chat è vuota e il thread di prima resta in /chat
  Route: (authenticated)/library/[gameId]/agent
  Utente: marco
  ⚠️ Dipende da U4-03 (richiede stack AI completo). Un thread salvato prima di #5367 non ha riferimenti: riaprendolo le risposte non ne mostrano.
```

```gherkin
Scenario U4-09 [Smoke]: Catalogo agenti carica con dati — STORIA, non eseguibile: la route è stata ritirata in #4138
  Given sono loggato come marco@meepleai.test
    And il seed ha creato agenti RAG (incl. quelli di marco: Azul Rules Expert, Brass Helper, 7 Wonders Duel Coach)
  When apro /agents
  Then la pagina carica (skeleton → contenuto) mostrando l'hero con le statistiche e i filtri
    And la griglia risultati mostra ≥1 card agente
    And digito "Azul" nel filtro di ricerca
  Then la griglia si restringe agli agenti che matchano (effetto visibile a schermo)
  Osservabile ✅: hero agenti + barra filtri visibili · ≥1 card agente in griglia (data-slot="agents-library-view") · filtro ricerca modifica il conteggio/righe · nessun errore 4xx/5xx/Console
  Route: (authenticated)/agents (rimossa)
  Utente: marco
```

```gherkin
Scenario U4-10 [Smoke]: Dettaglio agente con tabs — STORIA, non eseguibile: la route è stata ritirata in #4138
  Given sono loggato come marco@meepleai.test
    And apro /agents e conosco l'id di un agente di marco (es. "Azul Rules Expert")
  When apro /agents/{agentId}
  Then il dettaglio carica con l'hero (nome agente, avatar 🤖, meta tipo/modello/invocazioni)
    And vedo la barra tab (Identità / Conoscenza / Performance / Storico / Impostazioni)
    And clicco il tab "Conoscenza"
  Then il pannello Conoscenza si apre mostrando i documenti KB dell'agente (o empty-state legittimo)
  Osservabile ✅: hero agente con nome visibile (data-slot="agent-detail-view") · role="tablist" con le 5 tab · click tab "Conoscenza" → pannello knowledge visibile (lista doc o stato vuoto)
  Route: (authenticated)/agents/[id] (rimossa)
  Utente: marco
```

```gherkin
Scenario U4-11 [Flow]: CTA "Gioca" dal dettaglio agente pre-seleziona l'agente in nuova chat — STORIA, non eseguibile: /agents/[id] è stata ritirata in #4138, e /chat/new è ora un rimando (U4-02)
  Given sono loggato come marco@meepleai.test
    And apro il dettaglio di un agente attivo di marco (/agents/{agentId})
  When clicco la CTA "Gioca" nell'hero dell'agente
  Then vengo portato a /chat/new con l'agente pre-selezionato (?agentId={agentId})
  Osservabile ✅: URL destinazione = /chat/new?agentId={agentId} · la schermata nuova chat si apre con l'agente pre-selezionato
  Route: /agents/[id] (rimossa), /chat/new (rimando)
  Utente: marco
```

```gherkin
Scenario U4-12 [Smoke]: Redirect /hub/agents → /agents — STORIA, non eseguibile: la route è stata ritirata in #4138
  Given sono loggato come marco@meepleai.test
  When navigo a /hub/agents
  Then vengo reindirizzato al catalogo canonico /agents
    And il catalogo agenti si apre
  Osservabile ✅: URL finale = /agents · hero + griglia agenti renderizzati · nessun errore Console/Network
  Route: (authenticated)/hub/agents (rimossa)
  Utente: marco
```

```gherkin
Scenario U4-13 [Smoke]: Pipeline Builder — il canvas carica
  Given sono loggato come marco@meepleai.test
  When apro /pipeline-builder
  Then la pagina carica (skeleton a 3 pannelli → contenuto) mostrando il builder visuale della pipeline RAG
    And vedo il pannello sinistro (nodi), il canvas centrale e il pannello destro (proprietà)
  Osservabile ✅: layout builder a 3 colonne renderizzato (non resta sullo skeleton) · nessun errore 4xx/5xx/Console
  Route: (authenticated)/pipeline-builder
  Utente: marco
```

```gherkin
Scenario U4-14 [Smoke]: Editor RuleSpec — landing con guard ruolo (senza gameId)
  Given sono loggato come admin (ruolo Admin, da admin.secret)
  When apro /editor
  Then supero il guard RequireRole (Admin/Editor) e la pagina editor si carica
    And senza query string vedo il messaggio che richiede un gameId ("Specifica un gameId nella query string")
  Osservabile ✅: nessun "Access Denied" (admin autorizzato) · intestazione "Editor RuleSpec" · messaggio/hint di gameId mancante visibile
  Route: (authenticated)/editor
  Utente: admin
```

```gherkin
Scenario U4-15 [Flow]: Editor RuleSpec carica lo spec di un gioco
  Given sono loggato come admin
    And conosco un gameId con RuleSpec disponibile (es. il gioco Azul / demo)
  When apro /editor?gameId={gameId}
  Then l'editor carica il RuleSpec: pannello editor (rich/JSON) + pannello Preview
    And il badge di validazione mostra "Contenuto valido"
    And il Preview elenca le informazioni gioco e le regole (atoms)
  Osservabile ✅: intestazione "Editor RuleSpec" con "Game: {gameId}" · editor + preview affiancati · "✓ Contenuto valido" · Preview con tabella info gioco / lista regole
  Route: (authenticated)/editor
  Utente: admin
```

```gherkin
Scenario U4-16 [Smoke]: Lista proposte agente (editor)
  Given sono loggato come admin (autorizzato all'editor)
  When apro /editor/agent-proposals
  Then supero il guard e vedo la pagina "My Typology Proposals" con il pulsante "Create Proposal"
    And la lista carica (skeleton → contenuto): con il seed SP4 non ci sono proposte → empty-state "No proposals yet"
  Osservabile ✅: intestazione "My Typology Proposals" · pulsante "Create Proposal" presente · empty-state "No proposals yet" (o tabella proposte se presenti) · nessun errore Console/Network
  Route: (authenticated)/editor/agent-proposals
  Utente: admin
```

```gherkin
Scenario U4-17 [Smoke]: Pagina creazione proposta = "Feature Removed"
  Given sono loggato come admin
  When apro /editor/agent-proposals/create
  Then la pagina statica "Feature Removed" spiega che le typology proposals sono sostituite dalle Agent Definitions
    And è presente il pulsante "Back to Proposals" che riporta a /editor/agent-proposals
  Osservabile ✅: titolo "Feature Removed" visibile · testo che rimanda alle Agent Definitions · click "Back to Proposals" → /editor/agent-proposals · (stessa pagina statica vale per .../[id]/edit — smoke-aggregato)
  Route: (authenticated)/editor/agent-proposals/create (+ [id]/edit smoke-aggregato)
  Utente: admin
```

---

## Auto-verifica

- **Copertura route**: le route U4 di `_coverage-map.md` (inventario del 2026-07-10, dove le route di `/chat` portano ancora il prefisso del loro vecchio gruppo) sono tutte in matrice, più `library/private/[id]/agent`, nata con la chat del gioco (#5367). Ognuna ha uno scenario, uno smoke-aggregato o un `skip` con motivo documentato: `editor/agent-proposals/[id]/test` è `blocked-env` (Nota 4: nessuna proposta Draft nel seed); le route della sezione agenti lato utente sono rimosse (Nota 6).
- **Ogni scenario ha ≥1 osservabile** concreto (`Osservabile ✅`) e dichiara `Route` + `Utente`.
- **Solo happy path**: nessuno scenario negativo/errore/edge. Gli stati "Feature Removed" e gli empty-state seed sono trattati come *esiti legittimi* di smoke (pagina carica correttamente), non come fallimenti.
- **Osservabili strutturali per l'LLM**: U4-03/04/07/08 non asseriscono mai testo letterale; usano la presenza di «Domanda» e «Risposta», «Cerco nel manuale…», «Ferma la risposta», i pulsanti di riferimento sotto «Nel manuale» e il pannello «Pagina del manuale» con la pagina disegnata dal PDF.
- **Dipendenze AI segnalate**: gli scenari che invocano `qaStream` (U4-03, U4-04, U4-07, U4-08; U4-01 e U4-02 ne dipendono per avere una conversazione) sono marcati "richiede stack AI completo → blocked-env se AI giù" (spec §10; `make dev`, non `dev-core`).
- **Ruoli**: gli scenari editor (U4-14…U4-17) usano **admin** perché `RequireRole={['Admin','Editor']}` / `EditorAuthGuard` bloccano un `User` — coerente con il codice.
- **Dati marcati**: i Flow che *creano* dati sono U4-03 e U4-07 (una conversazione con la sua prima domanda; al primo invio nasce il thread): da «Rinomina» si dà loro il marcatore `HP-TEST-2026-07-10` (spec §7.1) e a fine giro si tolgono da `/chat` con «Cancella». Gli altri Flow riusano giochi e PDF seed (additivo, non distruttivo). U4-05, che creava un agente, è storia.
- **Redirect verificati nel codice**: U4-06 (`library/[gameId]?tab=aiChat` → `/agent`, #5315) confermato leggendo il `page.tsx`. Il redirect `hub/agents` → `/agents` di U4-12 è storia, come la route.
