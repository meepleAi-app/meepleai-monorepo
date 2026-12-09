# ADR-101 — Un PDF risponde a chi lo può leggere: i pubblici e i propri

**Date**: 2026-12-09
**Status**: Accepted. Sono le decisioni di #5281, prese il 2026-12-09 dopo un panel di specifica, più le tre dello stesso giorno (chi rende pubblico un PDF, chi guarda nella chat della partita, chi scarica il file).
**Related**: #5281 · ADR-096 (cancello per gioco: chi può interrogare un gioco) · ADR-059 (postura legale del catalogo) · #5267, #5280 (il criterio «ha una KB») · #5289 (`IsActiveForRag`) · #5290 (PDF «privato» di una voce di libreria)

> Numerato fuori fascia: 080–099 è piena.

## Decisione

1. **Un PDF entra nelle risposte di un utente se è pubblico (`IsPublic`) oppure se l'ha caricato lui.** La regola è una sola, scritta in `PdfVisibility` (`Infrastructure/Persistence`), e la usano la ricerca delle risposte (tutti e due i bracci, ogni chiamante), le viste della KB, il criterio «ha una KB» della libreria e il flag del catalogo (che conta solo i pubblici).
2. **Nessun utente = solo i pubblici.** Un job, una valutazione, uno strumento admin che misura ciò che vede un utente cercano con `PdfViewer.PublicOnly`. Un insieme di PDF visibili vuoto dà zero risultati, non «nessun filtro».
3. **Ogni ricerca riceve chi guarda (`PdfViewer`) come parametro obbligatorio, senza default**, e lo applica nella SQL **prima del LIMIT**. Un filtro applicato dopo il LIMIT perde i passaggi pubblici che i chunk privati degli altri hanno spinto fuori.
4. **Chi nasce pubblico.** Su un gioco del catalogo un PDF nasce pubblico se lo carica un editor o superiore (editor, admin, superadmin; non un creator), o se arriva nel catalogo da una share request approvata. Il PDF che un utente carica resta suo. Un PDF di un gioco privato resta del proprietario. I PDF già caricati dallo staff sono resi pubblici da una migrazione di soli dati, esclusi i PDF privati di una voce di libreria.
5. **Chi cambia la visibilità.** Su un gioco del catalogo rendere pubblico un PDF è solo di editor e admin: un utente contribuisce passando dalla share request, che un admin approva. Il proprietario può rendere privato il suo PDF, salvo una contribuzione approvata, che è del catalogo.
6. **La deduplica dell'upload riusa solo un PDF che chi carica può leggere.** Il PDF privato di un altro utente non si consegna più. Un editor o un admin non riusa nemmeno una propria copia privata: carica contenuto del catalogo.
7. **Le cache per gioco non mescolano chi vede cose diverse.** Una risposta, o un suggerimento di toolkit, costruiti sui PDF propri non pubblici di un utente non finiscono nella cache condivisa del gioco, e per lui quella cache non si legge. Cambiare la visibilità di un PDF svuota le cache del suo gioco.
8. **La deroga per l'admin vale solo nelle viste della KB** (moderazione), non nelle risposte: un admin che chiede riceve ciò che riceve un utente, più i suoi PDF.
9. **Nella chat della partita**, dove la risposta va a tutto il tavolo, chi guarda è l'**host**: i PDF pubblici più quelli dell'host, chiunque chieda. È coerente con l'assistente in partita, dove parla solo l'host. Host qui vuol dire chi ha creato la sessione (`Session.UserId`): un'altra persona promossa al ruolo di host non cambia i PDF che il tavolo legge.
10. **Scaricare il file.** Scaricare un PDF o leggerne il contenuto (il testo intero, quello di una pagina, le regioni delle immagini, l'immagine di una pagina) è un permesso a sé, più largo delle risposte. Un PDF pubblico lo scarica ogni utente, di qualunque gioco: le viste della KB ne mostrano già i chunk a tutti. Uno non pubblico lo scaricano chi l'ha caricato, un admin e, su un gioco del catalogo, chi ha dichiarato di possedere quel gioco (`OwnershipDeclaredAt`, ADR-096). Il PDF non pubblico di un gioco privato resta di chi l'ha caricato e degli admin. La regola è `PdfVisibility.MayReadTheFile`; la usano gli endpoint del file, del testo e delle immagini, la proposta di una copertina da una pagina (`/games/{id}/cover/propose-from-pdf`, che disegna la pagina e la mostra a chi propone) e gli elenchi da cui si apre o si scarica un PDF (`/games/{id}/pdfs`, `/library/games/{id}/pdfs`), che mostrano esattamente ciò che chi chiede può scaricare. Le risposte e le viste della KB non cambiano: dichiarare di possedere un gioco non porta il PDF privato di un altro nelle risposte né nelle viste della KB, e gli elenchi che alimentano la chat (i giochi con una KB, i conteggi dei gamebook) seguono la regola delle risposte.

## Contesto

Fino a #5281 la ricerca delle risposte filtrava solo per gioco. Un PDF caricato su un gioco del catalogo viene indicizzato sotto l'id del gioco del catalogo, e `/ingest/pdf` richiede solo una sessione: il PDF privato di U rispondeva a V, che nelle viste della KB riceveva 403 su quello stesso PDF. Il testo letterale arrivava al client solo con il tier `Full` (ADR-096), ma passaggi parafrasati e citazioni (id del PDF, pagina) arrivavano a tutti. La cache semantica di `AskQuestionQueryHandler` aveva una chiave per gioco, quindi serviva anche dopo.

Nello stesso tempo tutti gli upload nascevano privati, anche quelli degli admin dal pannello: la regola non si poteva applicare senza togliere agli utenti il corpus dello staff. Per questo la creazione e i dati vengono prima della ricerca.

`IsPublic` esisteva già con questo significato nel resto del dominio: `MakePrivate` («only visible to uploader and admins»), i percorsi di contributo al catalogo (copia approvata, seeder, upload di un PDF del gioco condiviso) che lo mettono a `true`, e le quattro viste della KB che lo applicano. La ricerca era l'unico lettore che lo ignorava.

## Alternative scartate

- **Un PDF su un gioco del catalogo è per definizione di tutti** (`IsPublic = true` ovunque, più una migrazione). Avrebbe reso leggibile a tutti, nelle viste della KB che non hanno tier di copyright, il testo letterale degli upload degli utenti, e smentito la promessa dell'endpoint del PDF privato.
- **Passare alla ricerca l'insieme dei PDF visibili come il filtro per documento già esistente.** Il braccio lessicale filtra per documento in memoria dopo il LIMIT; la lista vuota vuol dire «nessun filtro» (#4243) in più punti, e un punto dimenticato riaprirebbe la fuga; il percorso della risposta in sessione non ha un filtro per documento.

## Conseguenze

- L'upload di un utente su un gioco del catalogo risponde solo a lui, finché non lo contribuisce con una share request. Gli altri giocatori di una sua serata non lo vedono, salvo nella chat di una partita che ha creato lui: lì risponde a tutto il tavolo.
- Un parametro in più su ogni interfaccia di ricerca, e un test architetturale che impedisce di aggiungerne una senza.
- I PDF dello staff diventano leggibili da tutti nelle viste della KB, come lo erano già quelli del seeder.
- Al tavolo (§9) le risposte possono citare un PDF non pubblico dell'host, ma gli altri giocatori non ne aprono il file se non hanno dichiarato di possedere quel gioco del catalogo (§10): ricevono la risposta parafrasata e il riferimento alla pagina, non il file. È voluto.
- La copertina di un gioco del catalogo la vedono tutti, sopra quella di BGG: una pagina di un PDF la diventa, in automatico (l'elaborazione, il job di backfill) o per scelta di un editor, solo se il PDF è pubblico (`PdfVisibility.MayBecomeTheCatalogCover`). Prima diventava copertina anche una pagina dell'upload privato di un utente. Un PDF non pubblico tiene la sua copertina per sé; l'editor che vuole una sua pagina lo rende pubblico prima. La proposta di un utente resta possibile su un PDF che può leggere, e la decide l'admin che la approva. Un PDF reso pubblico dopo l'elaborazione non porta la sua copertina al gioco da sé, e uno reso privato non gliela toglie.
- Fino a questa decisione ogni PDF di un gioco del catalogo si scaricava, e se ne leggeva il testo, da chiunque avesse una sessione: `IsPublic` non contava. Ora l'upload privato di un utente lo scaricano lui, gli admin e chi ha dichiarato di possedere il gioco; quest'ultimo però non se lo ritrova nelle risposte. Due permessi diversi sullo stesso PDF, voluti: chi possiede il gioco ha il manuale in mano, ma le sue risposte restano quelle di tutti più le sue.
- La readiness della KB di un gioco (`/games/{id}/kb-readiness`, il 422 `kb_not_ready` alla creazione di una sessione, l'avviso dell'assistente in partita) conta i PDF che le risposte leggono per chi chiede, l'host quando si crea la sessione o si consulta l'assistente (§9). Il PDF privato di un altro, pronto o fallito, non rende pronto il gioco né aggiunge un avviso.
- Cambiare la visibilità di un PDF svuota anche le cache delle sue viste della KB (`kbDoc:{id}`, `kbChunks:{id}`), che tengono per un'ora il controllo d'accesso dentro il valore, e il feed «documenti recenti» di Discover (`recentDocs`).
- Il flag del catalogo `has_knowledge_base` (il badge «AI pronta» e il filtro del catalogo, uguali per tutti) vale vero solo se il gioco ha un PDF pubblico, non legato a un gioco privato, con un indice cercabile (#5280, `CatalogKbFlagProjection`). Si ricalcola in tutti e due i versi: quando un indice si completa, quando un PDF cambia visibilità, e nel job di riconciliazione. L'upload privato di un utente non rende più «AI pronto» il gioco per gli altri.
- Il feed «documenti recenti» di Discover è uguale per tutti, in una sola cache: elenca solo i PDF pubblici, come una ricerca in cui non chiede nessuno.
- Limiti noti, che non portano testo di un PDF privato a chi non lo può leggere:
  - la lingua della ricerca lessicale di un gioco si sceglie contando i chunk di tutti i suoi PDF, anche privati: un PDF privato grande in un'altra lingua cambia la configurazione full-text per tutti (non il testo che ricevono);
  - le relazioni del grafo (`game_entity_relations`) sono per gioco, senza il PDF da cui vengono, quindi non si possono filtrare: le leggono solo il debug dello streaming e le valutazioni;
  - una risposta già in corso quando un PDF cambia visibilità può riscrivere la cache appena svuotata: la finestra è una chiamata al modello;
  - l'indice dei gamebook di un utente sta in cache per utente cinque minuti: dopo un cambio di visibilità i suoi conteggi possono restare vecchi per quel tempo.
- Restano fuori, tracciati a parte: `IsActiveForRag` mai letto dalla ricerca (#5289), il PDF «privato» di una voce di libreria che sta sul gioco del catalogo (#5290).
