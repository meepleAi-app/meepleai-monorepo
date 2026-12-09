# ADR-101 — Un PDF risponde a chi lo può leggere: i pubblici e i propri

**Date**: 2026-12-09
**Status**: Accepted. Sono le decisioni di #5281, prese il 2026-12-09 dopo un panel di specifica, più le due dello stesso pomeriggio (chi rende pubblico un PDF, chi guarda nella chat della partita).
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
- Limiti noti, che non portano testo di un PDF privato a chi non lo può leggere:
  - la lingua della ricerca lessicale di un gioco si sceglie contando i chunk di tutti i suoi PDF, anche privati: un PDF privato grande in un'altra lingua cambia la configurazione full-text per tutti (non il testo che ricevono);
  - le relazioni del grafo (`game_entity_relations`) sono per gioco, senza il PDF da cui vengono, quindi non si possono filtrare: le leggono solo il debug dello streaming e le valutazioni;
  - una risposta già in corso quando un PDF cambia visibilità può riscrivere la cache appena svuotata: la finestra è una chiamata al modello.
- Restano fuori, tracciati a parte: `IsActiveForRag` mai letto dalla ricerca (#5289), il PDF «privato» di una voce di libreria che sta sul gioco del catalogo (#5290).
