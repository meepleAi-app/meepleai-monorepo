# Specifica — Copertine BGG dal pacchetto locale durante il seed

**Data**: 2026-12-20 · **Stato**: approvata dall'owner il 2026-12-20, in implementazione.
**Origine**: revisione a pannello sulla richiesta «i giochi presenti in lista nel seed devono avere img di BGG, scaricate in precedenza: durante il seed si prende la copia locale. Non possiamo usare il link che si trova sul loro sito?».
**Correlati**: [ADR-059 §7](../../for-claude/architecture/adr/adr-059-catalog-seed-legal-posture.md#7-amendment-2026-11-05--one-time-local-re-host-of-bgg-covers-owner-decision) (ri-ospitatura locale una tantum) · #2123 (divieto degli asset BGG lato utente) · #3590 (`ReuploadBggCoverCommand`) · epic #3470 (assegnazioni per contesto).
**Convenzione**: nessun totale volatile. Dove serve un conteggio c'è il comando che lo produce.

---

## 1. Il problema

Il 2026-11-05 l'owner ha ri-ospitato su uno stack locale le copertine BGG dei giochi del catalogo (ADR-059 §7) e ha messo le immagini in un **pacchetto fuori dal repository**: una cartella `bgg-covers/`, un `manifest.csv` con lo sha256 di ogni file, un `restore.sql` e un `LEGGIMI.txt`.

Lo stack che le ha ricevute le mostra. Un DB nuovo, un volume MinIO cancellato o `make dev-from-snapshot`, invece, le perdono: tornano la copertina del PDF o il segnaposto. Niente le rimette a posto da solo, e `restore.sql` non è mai stato provato (ADR-059 §7.5).

Conta anche l'ordine del resolver: utente (L3), poi PDF (L4), poi BGG (L2.5), poi Wikidata (L2). Su un gioco con un PDF la copertina BGG vince solo se un'**assegnazione** di contesto la sceglie.

## 2. Perché non il link di BGG

| Modo | Esito |
|---|---|
| `<img src>` verso il CDN di BGG, dal browser | Vietato dal blocco a tre livelli di #2123 (ADR-059 §5, §5.6): ESLint `local/no-bgg-host`, l'allowlist di `next.config.js`, `SafeImg` con l'SLO `meepleai_bgg_url_attempted_render_total` = 0. Il browser di ogni utente manderebbe il proprio IP a BGG senza consenso, e dipenderemmo da disponibilità e stabilità dei loro URL. |
| Salvare l'URL in `image_url` | Vietato: `BggToSComplianceIntegrationTests` vuole zero host BGG in quelle colonne. |
| Scaricare da BGG a ogni seed | Il percorso server-to-server è ammesso (ADR-059 §2), ma qui è sbagliato: serve `BGG_API_TOKEN`, servono rete e qualche secondo a gioco; la CI non ha il token; il risultato non è riproducibile; e un'estrazione ripetuta a ogni reseed è proprio ciò che limita l'art. 7(5) della direttiva banche dati. |

Quindi: si scarica una volta, con il comando admin che esiste già, e il seed legge solo il pacchetto.

## 3. Decisioni dell'owner (2026-12-20)

1. **Solo cartella locale.** Il pacchetto non va nel bucket di seed R2: resterebbe fuori dal perimetro di ADR-059 §7.3.
2. **Contesti Card e Hero.** Social no: è l'anteprima condivisa fuori dall'app.
3. **Il seed non sovrascrive** un'assegnazione già presente per un contesto.

## 4. Requisiti

- **R1 Ambito.** Il livello gira solo con profilo di seed `Dev`, con `ASPNETCORE_ENVIRONMENT=Development`, e solo se `SEED_BGG_COVERS_DIR` punta a un pacchetto con `manifest.csv`. Mai in Staging o Prod.
- **R2 Fonte.** Il seed non contatta BGG. Legge solo `manifest.csv` e i file del pacchetto.
- **R3 Integrità.** Prima di caricare un file, ne verifica dimensione e sha256 contro il manifest. Un file diverso non si carica.
- **R4 Esito.** Per ogni gioco del catalogo (non cancellato) il cui `bggId` è nel pacchetto:
  - l'oggetto `bgg-covers/{bggId}/cover{ext}` è nel bucket;
  - `bgg_cover_r2_key` vale quella chiave se prima era vuota. Se aveva già un valore diverso, si lascia: l'ha scritto un admin;
  - Card e Hero sono assegnati a `Bgg` **solo se quel contesto non ha già un'assegnazione**;
  - Social non si tocca.
- **R5 Idempotenza.** Al secondo avvio: zero caricamenti, zero scritture in DB, zero svuotamenti di cache. Se la chiave è in DB ma l'oggetto manca (volume cancellato), l'oggetto si ricarica.
- **R6 Copertura visibile.** A fine livello una riga di log con: caricati, assegnazioni create, chiavi impostate, già a posto, scartati (con i `bggId`). Una seconda riga elenca i `bggId` dei giochi del catalogo che il pacchetto non copre.
- **R7 Percorsi.** Funziona con `make dev`, `make dev-core`, `make dev-from-snapshot` e dopo aver cancellato il volume di MinIO.
- **R8 Aggiornamento del pacchetto.** Il download da BGG resta il comando admin esistente (`POST /api/v1/admin/shared-games/{id}/bgg-cover`), l'unico punto che contatta BGG. `make bgg-covers-export` copia nel pacchetto le copertine BGG già ri-ospitate nello stack locale che il manifest non ha ancora, e aggiunge la riga con dimensione e sha256.

## 5. Progetto

### 5.1 Il livello `BggCoverPackageSeedLayer`

`apps/api/src/Api/Infrastructure/Seeders/Catalog/BggCoverPackage/`, registrato dopo `LivedInSeedLayer`, `MinimumProfile = Dev`.

- È un livello **a parte**, non un passo di `CatalogSeedLayer`: `make dev-from-snapshot` avvia l'API con `SKIP_CATALOG_SEED=true`, e le copertine mancherebbero proprio dopo un ripristino.
- `SeedOrchestrator.FilterLayers` tiene i livelli con `MinimumProfile <= profilo` e Dev è il profilo più alto, quindi in Staging e Prod non gira per costruzione. Il controllo sull'ambiente `Development` è un secondo lucchetto, per un `SEED_PROFILE=Dev` impostato per errore.
- L'orchestratore non isola i livelli: un'eccezione fermerebbe quelli dopo. Il livello cattura tutto tranne la cancellazione.

| Condizione | Esito |
|---|---|
| `SEED_BGG_COVERS_DIR` vuota | Un log informativo, poi salta. |
| Ambiente diverso da `Development` | Un avviso, poi salta. |
| Cartella o `manifest.csv` assenti | Un avviso, poi salta: la variabile è impostata, quindi è un errore di configurazione. |
| `STORAGE_PROVIDER=local` | `IBggCoverUploadPipeline` non è registrata (#3886): un log informativo, poi salta. |
| Riga del manifest non valida | Un avviso con il numero di riga; le altre righe proseguono. |
| Dimensione o sha256 diversi | Il gioco si salta con un avviso che nomina il `bggId`. |
| Lo storage non risponde | Lettura stretta (`RetrieveRawKeyStrictAsync`, #5305): il gioco si salta senza scrivere niente, perché «non so» non è «assente». |
| `SystemUserId` vuoto | Gli oggetti si caricano, le scritture in DB si saltano con un avviso. |

### 5.2 Lettura del pacchetto

`manifest.csv` ha l'intestazione `bgg_id,shared_game_id,title,key,bytes,sha256`. Il titolo non serve e può contenere virgole, quindi i campi si leggono dai due estremi: i primi due dall'inizio, gli ultimi tre dalla fine.

Una riga è valida solo se `key` coincide con `CoverKeyBuilder.ForBgg(bggId, ext).DbKey`. È la stessa chiave che il resolver legge, e impedisce a una riga di indicare un file fuori dalla cartella del pacchetto. `shared_game_id` si ignora: il gioco si trova per `bggId`.

### 5.3 Scrittura

- **Oggetto**: `IBggCoverUploadPipeline.UploadAsync`, la stessa pipeline del comando admin. Chiave deterministica, Cache-Control immutabile, firma del payload secondo l'endpoint.
- **DB**: `ApplyBggPackageCoverCommand` via `IMediator`, in `SharedGameCatalog/Application/Commands/ApplyBggPackageCover/`. Il gestore carica l'aggregato con `GetByIdAsync`, che include le assegnazioni. `GetByBggIdAsync` non le include, e `ReconcileCoverAssignmentsAsync` le cancellerebbe tutte. Poi usa `SetBggCover` e `AssignCover`, persiste con `Update` e `ReconcileCoverAssignmentsAsync`, e svuota la cache di lista e dettaglio con `EvictDetailAndListAsync`. Se non c'è niente da fare, non scrive e non svuota.
- Il livello manda il comando solo ai giochi che ne hanno bisogno, letti con una proiezione; il gestore ricontrolla comunque.

### 5.4 Il pacchetto nel container

`infra/compose.bgg-covers.yml` monta il pacchetto **in sola lettura** nell'API e imposta `SEED_BGG_COVERS_DIR`. È un montaggio a runtime, non fa parte di un contesto di build: le immagini su GHCR non lo contengono (ADR-059 §7.3).

Il Makefile aggiunge quel file a `dev`, `dev-core` e `dev-from-snapshot` solo se `$(BGG_COVERS_DIR)/manifest.csv` esiste. Il default di `BGG_COVERS_DIR` è `../../meepleai-bgg-covers-package`, cioè una cartella accanto al checkout. Senza quella condizione, compose creerebbe sull'host una cartella vuota al posto del pacchetto mancante. `seed-index` (il bake dello snapshot) non lo aggiunge.

## 6. Esempi

- *Dato* un DB nuovo e il pacchetto montato, *quando* l'API parte, *allora* Catan ha `bgg-covers/13/cover.png` in MinIO e in `bgg_cover_r2_key`, e Card e Hero sono assegnati a `Bgg`.
- *Dato* che un admin ha assegnato il PDF all'Hero di Catan, *quando* l'API riparte, *allora* l'Hero resta sul PDF e la Card, se libera, diventa `Bgg`.
- *Dato* un file del pacchetto con lo sha256 sbagliato, *allora* quel gioco non riceve niente, l'avviso nomina il suo `bggId` e gli altri giochi vanno avanti.
- *Dato* il volume di MinIO cancellato e il DB intatto, *quando* l'API riparte, *allora* gli oggetti tornano e il DB non cambia.
- *Dato* `make dev-from-snapshot`, *allora* le copertine BGG ci sono.
- *Dato* `SEED_PROFILE=Staging` con il pacchetto montato, *allora* il livello non gira.
- *Dato* un gioco del catalogo con `bggId` che manca nel pacchetto, *allora* mostra PDF o segnaposto e compare nell'elenco dei non coperti.

## 7. Test

- **Unitari**: lettura del manifest (riga valida, campi mancanti, chiave non canonica, `bggId` doppio, titolo con virgole), verifica di dimensione e sha256, e i percorsi di salto del livello (variabile vuota, ambiente, cartella assente, pipeline non registrata).
- **Gestore**: chiave impostata solo se vuota, assegnazioni solo sui contesti liberi, Social mai, nessuna scrittura e nessuno svuotamento se non c'è niente da fare.
- **Integrazione** (Postgres reale): il livello su un DB con giochi seminati e una pipeline finta, per idempotenza, riparazione e precedenza dell'admin.
- **Perturbazione**: togliendo il controllo «solo se il contesto è libero», il test della precedenza deve diventare rosso.
- `pnpm lint:bgg` scansiona `apps/api/src/Api/Infrastructure/Seeders/**.cs`: nei nuovi file non deve comparire un host BGG, nemmeno in un commento.

## 8. Uscita

La procedura di ADR-059 §7.4 si allunga di un passo, da fare **per primo**: togliere il pacchetto (o `BGG_COVERS_DIR`). Altrimenti il livello rimette tutto al riavvio dopo.

## 9. Limiti noti

- Un'assegnazione che un admin **toglie** (per tornare alla scelta automatica) torna `Bgg` al riavvio dopo, perché il contesto risulta libero. Per tenere il PDF, va assegnato in modo esplicito.
- Le immagini arrivano alla scheda nel formato originale, PNG compresi e sopra il megabyte: si può valutare a parte.
- La checklist legale della Decisione 5 di ADR-059 resta aperta, e i termini di BGG non sono stati riletti dal 2026-06-02.
