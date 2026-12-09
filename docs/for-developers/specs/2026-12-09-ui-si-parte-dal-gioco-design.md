# Semplificare l'interfaccia: si parte dal gioco

**Data**: 2026-12-09
**Stato**: approvato dall'utente il 2026-12-09 · epic #5297
**Origine**: brainstorming del 2026-12-09 con l'utente, con mockup nel browser (direzioni, percorso, stile, tinte)
**Correlati**: [modello di dominio serata/partita](./2026-06-04-gamenight-session-domain-model.md) · ADR-089 (SSOT sessione e punteggio) · ADR-059 §5 (divieto delle immagini BGG) · #1977/#2158 (regola della navigazione)

## Perché

L'interfaccia è troppo complessa. Le due cose che si fanno più spesso nell'app sono:

1. **fare una domanda all'agente su un gioco** che ha il PDF delle regole indicizzato;
2. **avviare una serata o una partita**.

Oggi entrambe hanno troppe strade, e strade diverse portano a schermate diverse. L'obiettivo è renderle semplici e dare all'app uno stile riconoscibile, prendendo spunto da app di successo che hanno gesti equivalenti su un soggetto diverso (Steam, Spotify, NotebookLM, Partiful, Duolingo).

## Com'è oggi

Mappa ricavata dal codice il 2026-12-09. Dopo il login si atterra su `/library` (`proxy.ts`).

**Fare una domanda.** Ci sono quattro interfacce di chat per la stessa domanda:

- `/chat` (`ChatEntryOrchestrator`, `ChatThreadView`, `ChatMobile`);
- la scheda «Agente» della pagina del gioco (`GameAiChatTab` → `GameChatTab`);
- il pannello laterale (`ChatSlideOverPanel`);
- l'assistente in partita (`SessionAssistantPanel`).

Due client diversi fanno streaming verso lo stesso endpoint (`qaStream`, e `useAgentChatStream`, montato ma mai usato per inviare). Ecco come si comportano oggi:

- la strada più corta è la scheda del gioco, con 2 clic; da `/chat` ne servono 6, e su desktop «Chat» sta sotto «Altro»;
- su mobile, la lista chat non ha un pulsante per iniziarne una;
- lo stato «KB pronta» si vede solo nel pannello laterale;
- la pagina del PDF citato si apre solo su desktop;
- in un thread non si cambia gioco.

**Avviare una partita.** Ci sono più percorsi paralleli:

- `SessionCreationWizard` su desktop e `SessionWizardMobile` su mobile, entrambi da `/sessions/new`;
- `GameNightWizard`, cioè «Serata di Gioco», che non crea una serata;
- `StartSessionSheet`, che esiste solo sulla pagina del gioco su mobile ed è il percorso più breve;
- `PlayerSetupDialog` nell'hub del gioco privato;
- la pagina del toolkit;
- il wizard della serata, `/game-nights/new`, con quattro passi, almeno un'ora di anticipo e solo giochi con KB pronta.

Altre cose che non funzionano:

- su desktop, la pagina del gioco manda a `/sessions/new?gameId=`, ma quella pagina ignora `gameId`;
- la serata va pubblicata prima di poterci giocare, e gli ospiti senza account si fanno sedere solo dalla pagina live della serata.

## Obiettivi

- Le due azioni frequenti partono dal gioco e costano pochi tocchi su telefono: dalla libreria, **un tocco per aprire il gioco e uno per chiedere o per giocare**.
- **Una sola chat per gioco**, con la stessa resa su telefono e desktop, che mostra da quale pagina del manuale viene ogni risposta.
- **Un solo modo di avviare una partita**: il foglio «Chi gioca?».
- **Serate leggere**: un invito con data, luogo e persone, senza vincoli che bloccano.
- **Uno stile riconoscibile**: ogni gioco ha il suo colore, sempre leggibile.

## Non obiettivi

- La pagina della partita in corso (`/sessions/[id]/live`): oggi ha due intestazioni sovrapposte e un'etichetta «Score» in inglese, ma resta fuori da questo lavoro. Ci si torna dopo.
- Il rilascio. Non esiste un ambiente deployato: dove rilasciare (server, Azure o altro) lo decide l'utente in seguito.
- Il catalogo pubblico (`/games`), l'amministrazione, il librogame e le pagine di profilo, salvo dove toccano la navigazione.

## Anti-obiettivi: cosa lo renderebbe un fallimento anche se funziona

- Pagine illeggibili perché il colore di una copertina finisce sullo schermo così com'è.
- Un'interfaccia nuova costruita accanto alla vecchia: le regole del repo vietano di reintrodurre alberi paralleli (`components/v2/**`, `ui/v2/**`), e due copie divergono.
- Perdere funzioni che hanno valore: inviti e conferme delle serate, citazioni con pagina, ospiti senza account, punteggio della partita.
- Di nuovo comportamenti diversi fra telefono e desktop per la stessa azione.

## Decisioni prese con l'utente

1. **Direzione «la libreria con il pulsante grande»** (come Steam e Spotify). Si parte sempre dal gioco. Scartate: «la domanda al centro» (NotebookLM, Perplexity), dove giocare passa in secondo piano, e «un pulsante sempre lì» (Strava), che chiede un tocco in più prima di ogni azione. Dalla seconda si prendono le domande suggerite e la pagina del manuale accanto alla risposta; dalla terza la barra della partita in corso.
2. **Serate leggere** (come Partiful). Una serata è quando, dove e chi, con inviti e conferme; i giochi sono facoltativi. Scartate: la serata come «partita programmata», che va contro il modello di dominio (una serata contiene più partite) e non permette di invitare prima di scegliere il gioco; e la serata come diario senza pianificazione, che perde inviti e conferme. Il raggruppamento automatico nello storico resta un'aggiunta possibile per dopo.
3. **Stile «i colori del gioco»** (come Spotify e Duolingo), reso prevedibile con **otto tinte fisse**. Scartati: «scatola di gioco», più vicino all'oggi ma con il rischio di sembrare artigianale, e «pulito e silenzioso», che toglie personalità.
4. **Verifica locale**: una tappa è finita quando è mergiata in `main-dev` e provata sul telefono vero dell'utente, con lo stack locale.

Proposte mie, approvate dall'utente quando gliele ho rilette: le tre schede, la chat unica, il foglio unico, il carattere unico, la resa su desktop, il tema scuro, la pagina live fuori dal perimetro, e la correzione subito dei guasti.

## Approcci considerati

| approccio | cosa compra | cosa costa | esito |
|---|---|---|---|
| **A tappe**: ogni tappa sostituisce i pezzi vecchi e li cancella | ogni tappa toglie complessità; niente copie parallele; si prova pezzo per pezzo | per qualche settimana alcune pagine hanno lo stile nuovo e altre il vecchio | **scelto** |
| Tutto dietro un feature flag, acceso alla fine | l'utente non vede mai un'app mista | due interfacce da mantenere; un passaggio finale grosso e difficile da provare; contro la regola dei `v2/` | scartato |
| Prima tutti i componenti, poi le pagine | componenti coerenti dall'inizio | per molto tempo non cambia niente di visibile; componenti disegnati senza la pagina che li usa | scartato |

## Il disegno

### Navigazione

- **Telefono**: barra in basso a tre schede, **Giochi · Serate · Tu**. Sparisce il menu «Altro» come via d'accesso alle azioni frequenti.
- **Desktop**: le stesse tre sezioni in `AppTopBar`, che resta l'unica fonte della navigazione primaria (#1977/#2158: niente barra laterale persistente). `TOP_BAR_NAV_IDS` cambia di conseguenza; il resto resta raggiungibile dal menu del profilo o da «Altro», per chi lo usa di rado.
- **Partita in corso**: una barra in alto su ogni schermata (come la canzone su Spotify), con gioco, durata e «Riprendi». Va riletta dal server, non dallo store del client: oggi `LiveSessionPill` dipende da `useLiveSessionStore.sessionId`, che la pagina live non imposta.

### Libreria (la home)

- Griglia di copertine dei giochi dell'utente, con ricerca e filtri rapidi («Tutti», «Regole pronte», «Giocati di recente»).
- Un segno visibile sulle copertine dei giochi con le regole pronte (il pallino verde dei mockup). Il criterio «regole pronte» è quello di #5267/#5280, con i PDF visibili all'utente di ADR-101.
- Un tocco sulla copertina apre la pagina del gioco. Le azioni rapide sulle card, se restano, portano alle stesse destinazioni della pagina del gioco e non a pagine diverse.

### Pagina del gioco

- **Quale pagina** (scelta mia): è `/library/[gameId]`, dove portano le copertine della libreria. La variante «posseduto» di `/games/[id]` reindirizza lì. Il gioco privato (`/library/private/[id]`, oggi `PrivateGameHub`) prende la stessa impaginazione, sulla sua route. Un gioco del catalogo che non è nella libreria resta sulla pagina del catalogo, fuori perimetro: per chiedere o giocare lo si aggiunge alla libreria, e quella pagina lo dice con un pulsante «Aggiungi alla libreria» al posto della sua scheda chat di oggi.
- In alto una **fascia nella tinta del gioco** (vedi Stile), con copertina, titolo, numero di giocatori, durata e stato delle regole.
- Due pulsanti grandi: **«▶ Gioca adesso»** (primario) e **«💬 Chiedi alle regole»**.
- Sotto: l'ultima partita giocata, le domande fatte su quel gioco, e il resto che la pagina offre oggi (documenti, toolkit…) in sezioni più in basso.
- Se il gioco non ha regole pronte, «Chiedi alle regole» lo dice e porta a caricare o indicizzare il PDF; non apre una chat che poi rifiuta.
- Su desktop la stessa pagina, impaginata su più colonne.

### Chiedi alle regole: una chat per gioco

- **Una sola chat per gioco**, che sostituisce `/chat` come punto d'ingresso, la scheda «Agente», il pannello laterale e la chat di `GameChatTab`. L'assistente in partita resta dov'è, perché la pagina live è fuori dal perimetro.
- Si apre già sul gioco: niente selettore di gioco né di agente. Il gioco si cambia tornando alla libreria.
- All'inizio, alcune **domande suggerite**. Ogni risposta porta la **pagina del manuale** da cui viene; un tocco la apre (su telefono a tutto schermo, su desktop accanto alla risposta, come in NotebookLM). Su telefono e su desktop si comporta allo stesso modo.
- **Un thread per utente e gioco** (scelta mia): «Chiedi alle regole» riapre l'ultimo, come fa oggi la scheda del gioco (`useGameChat`). Un'azione «Nuova conversazione» ne apre uno pulito, perché il server ricostruisce il contesto dal thread e uno solo crescerebbe senza fine. La pagina del gioco mostra le ultime domande fatte; l'elenco di tutte le conversazioni resta raggiungibile da «Tu».
- **La pagina del manuale resta anche riaprendo una risposta vecchia** (scelta mia). Oggi la risposta del percorso `qaStream` viene salvata con il solo testo (`persistAssistantAnswer.ts`), e `ChatMessage.CitationsJson` lo scrive solo l'assistente in partita. Si salvano con la risposta **solo i riferimenti** (PDF e pagina), mai frammenti del testo del manuale: nessuna esposizione di copyright in più.
- **Lo stile della risposta resta** (Auto / Tutor / Risposta secca, ADR-094 e ADR-098 §5), scelto per thread come oggi, in un controllo piccolo dentro la chat (scelta mia). «Niente selettore di agente» vuol dire niente scelta di *quale* agente, non togliere questa.
- Restano i comportamenti di oggi che hanno valore: la quota, i rifiuti con il loro messaggio (`qaStreamErrors`), i limiti di copyright.
- Un solo client di streaming: quello che oggi usa il percorso reale (`qaStream`). La parte montata e mai usata (`useAgentChatStream` in `ChatThreadView`, la scheda Debug vuota) se ne va.

### Gioca adesso: il foglio «Chi gioca?»

- **Un solo foglio**, sulla pagina del gioco e ovunque si avvii una partita, uguale su telefono e desktop. Sostituisce i percorsi elencati in «Com'è oggi».
- **Vale anche per i giochi privati** (decisione dell'utente). Oggi, a quanto si legge nel codice, non funziona: `CreateLiveSessionCommandHandler` crea sempre il companion di tracciamento, e `CompanionSessionService.CreateCompanionAsync` risponde 404 per un id che non è in `shared_games` (`game_id` è una chiave esterna verso quella tabella); `CreateSessionCommandHandler` cerca il titolo solo fra i giochi del catalogo. La tappa 2 comprende quindi il lavoro sul backend per legare la sessione al gioco privato, con un test sul percorso che oggi non ne ha.
- L'utente è già dentro come host. I compagni recenti si aggiungono con un tocco, gli ospiti senza account per nome.
- **«Inizia la partita»** porta alla pagina live.
- **Il punteggio** (scelta mia): una voce facoltativa e chiusa nel foglio, «Punteggio: Punti ›», che si apre solo se serve. Il default è quello del modello di punteggio del toolkit del gioco, se c'è, altrimenti «Punti» (`SessionScoringConfig.CreateDefault()`). Non si cambia dopo, dalla pagina live: oggi non c'è un comando per farlo, e la pagina live è fuori perimetro.
- **«Programma per un altro giorno»** in fondo crea una serata con quel gioco (vedi Serate).
- Gli errori non lasciano partite a metà: oggi su desktop un giocatore che fallisce interrompe il setup e lascia una sessione non avviata.

### Serate

- La scheda **Serate** elenca le prossime serate e quelle passate.
- **Creare una serata** è un foglio solo, senza wizard a più passi: **quando** (anche adesso), **dove** (default: casa), **chi** (utenti o email), e i **giochi, facoltativi** («decidiamo lì»). Poi «Invia inviti».
- Spariscono i vincoli che bloccano: l'anticipo minimo di un'ora (`wizard-validators.ts`) e la scelta solo fra giochi con KB pronta. Un gioco senza regole pronte si può giocare: semplicemente non ha l'assistente.
- **Durante la serata**, «Gioca» apre il foglio «Chi gioca?» con i presenti già spuntati, ospiti compresi. Un solo pulsante per avviare la prossima partita, non due.
- Restano le regole del dominio: una serata contiene più partite, al massimo una in corso.
- **Cosa succede alle funzioni di oggi** (decisione dell'utente):

| funzione di oggi | nelle serate leggere |
|---|---|
| inviti, conferme (RSVP), ospiti senza account | restano |
| proposta dei giochi e voto (`GameNightVote`) | resta, facoltativa: si accompagna a «decidiamo lì» |
| playlist dei giochi | diventa la lista dei giochi facoltativi della serata |
| link pubblico di condivisione (`/game-nights/shared/[token]`) | resta: serve a invitare chi non ha l'app |
| foto, diario, riepilogo | restano, dopo la serata |
| controllo dei conflitti di data | resta come avviso, non come blocco |
| numero massimo di giocatori (`MaxPlayers`) | resta, facoltativo e nascosto fra le opzioni |
| pagina live della serata (`/game-nights/[id]/live`) | si fonde con la pagina della serata: durante la serata mostra «Gioca» e i presenti |

- La vista di gioco del toolkit (`/library/[gameId]/toolkit/[sessionId]`) resta raggiungibile dalla sezione degli strumenti della pagina del gioco (scelta mia): sparisce solo il suo percorso di avvio, sostituito dal foglio «Chi gioca?».

### Stile

**Carattere.** Un solo carattere, **Nunito** (già incluso in `styles/fonts.css`), al posto dei due sistemi di oggi (Quicksand e Nunito nell'app, Chakra Petch e Inter nell'area agenti). JetBrains Mono resta per il codice.

**Base.** Lo sfondo crema di oggi (`#f7f3ee`) e i token semantici esistenti restano per tutto ciò che non è la fascia del gioco. In tema scuro la fascia del gioco resta nella sua tinta; il resto usa i token scuri esistenti.

**Le otto tinte.** Ogni gioco ha una tinta, scelta fra un elenco chiuso:

| tinta | fondo | testo | pulsante primario (fondo / testo) | contrasto testo | contrasto pulsante |
|---|---|---|---|---|---|
| Bosco | `#2f5a3f` | `#ffffff` | `#ffd23f` / `#2b2b2b` | 7,9 | 9,8 |
| Notte | `#1f3a5f` | `#ffffff` | `#ffd23f` / `#2b2b2b` | 11,5 | 9,8 |
| Petrolio | `#0f5e63` | `#ffffff` | `#ffd23f` / `#2b2b2b` | 7,5 | 9,8 |
| Bordeaux | `#6b1f2f` | `#ffffff` | `#ffd23f` / `#2b2b2b` | 11,3 | 9,8 |
| Viola | `#4b2a6b` | `#ffffff` | `#ffd23f` / `#2b2b2b` | 11,4 | 9,8 |
| Terracotta (la tinta della casa) | `#9a3f1c` | `#ffffff` | `#ffd23f` / `#2b2b2b` | 6,8 | 9,8 |
| Grafite | `#33363b` | `#ffffff` | `#ffd23f` / `#2b2b2b` | 12,1 | 9,8 |
| Sabbia (l'unica chiara) | `#ecdfc6` | `#2b211b` | `#2b211b` / `#ffffff` | 11,9 | 15,7 |

I contrasti sono rapporti WCAG; la soglia AA per il testo normale è 4,5. Il pulsante secondario è bianco con il testo nel colore della tinta, salvo Sabbia, dove il testo è `#2b211b`.

**Come si sceglie la tinta.**

1. Quando la copertina di un gioco viene salvata, il server ne calcola il colore dominante (tono e luminosità) con **Magick.NET**, già fra le dipendenze di `Api.csproj`.
2. Sceglie la tinta più vicina. Un colore molto chiaro o molto saturo e caldo (un giallo limone) va su Sabbia; un colore quasi grigio va su Grafite; senza copertina, Terracotta.
3. Salva la tinta sul gioco. **Un admin può cambiarla.**
4. Il client riceve solo il nome della tinta e non calcola niente: nessun colore che cambia fra una visita e l'altra.

**Dove va il colore.** Solo nella fascia in alto della pagina del gioco e nel pulsante primario di quella pagina, più un accento piccolo dove il gioco compare altrove (per esempio la barra della partita in corso). Tutto il resto resta crema.

**Garanzie.** Un test verifica i contrasti di tutte le tinte dell'elenco: una tinta nuova non entra se non supera AA. Il controllo axe della CI resta bloccante.

**Divieto BGG (ADR-059 §5).** La tinta si calcola dalla copertina salvata nel nostro storage, mai da un host BGG, e nessuna immagine BGG arriva al browser per questo scopo.

## Le tappe

Ogni tappa è una issue con la sua PR verso `main-dev`. Sostituisce i pezzi vecchi e li **cancella** nella stessa PR, insieme ai test che li riguardavano.

| tappa | contenuto | dipende da |
|---|---|---|
| 0 · Guasti | i link della libreria a `/chats/{id}` (route inesistente, `hybrid-hub.mappers.ts`); i pulsanti senza effetto di `GameChatTab` («Cambia gioco», «Cerca un agente», «Resta qui»); `?gameId` ignorato da `/sessions/new` su desktop; i link a `/games/{id}/sessions/new` e `/library/{id}/sessions/new`, che non esistono | — |
| 1 · Fondamenta | tinte (calcolo al salvataggio della copertina, campo sul gioco, modifica admin, test dei contrasti); Nunito come unico carattere; i componenti base della fascia e dei pulsanti grandi | — |
| 2 · Pagina del gioco e «Chi gioca?» | la nuova pagina del gioco; il foglio unico; la rimozione dei percorsi di avvio sostituiti | 1 |
| 3 · Chat del gioco | la chat unica per gioco, con le pagine del manuale; la rimozione delle chat sostituite e del client di streaming inutilizzato | 1, 2 |
| 4 · Navigazione e home | tre schede (telefono) e tre sezioni (desktop); la libreria come home; la barra della partita in corso, letta dal server | 2, 3 |
| 5 · Serate | la scheda leggera; il foglio di creazione; via i vincoli; «Gioca» dalla serata con i presenti | 2 |

La tappa 0 può partire subito, in parallelo alle altre.

## Riferimenti visivi

I mockup del brainstorming sono in [`2026-12-09-ui-si-parte-dal-gioco/`](./2026-12-09-ui-si-parte-dal-gioco/): direzioni, percorso della direzione A, stile, tinte. Sono uno schizzo, non un disegno finito: le regole e i numeri di pagina nella chat sono d'esempio.

Ogni tappa che cambia una schermata parte dal suo riferimento visivo in `admin-mockups/`, con il file di fedeltà e l'approvazione dell'utente come vuole ADR-077 (scelta mia). I mockup della navigazione e del pannello chat che la tappa rende obsoleti si marcano come tali nella stessa PR.

## Come si verifica una tappa

Non esiste un ambiente deployato. Una tappa è **finita** quando:

1. è mergiata in `main-dev`, con la CI verde e il controllo axe compreso;
2. lo stack locale, ricostruito da `main-dev`, la mostra su un telefono Android vero, collegato in debug wireless, con `adb reverse` sulle porte 3000, 8080 e 9000 e il browser del telefono su `http://localhost:3000`. Non si usa l'IP di rete del PC, che rompe cookie `Secure`, `crypto.randomUUID`, hub e CORS;
3. la PR riporta le schermate prese dal telefono, una per ogni schermata cambiata, in tema chiaro e scuro;
4. i pezzi sostituiti sono stati cancellati, e l'elenco di quello che è stato tolto sta nella PR.

Un test end-to-end per tappa copre il percorso a viewport mobile: dalla libreria alla domanda, e dalla libreria alla partita avviata.

## Vincoli

- `MeepleCard` per mostrare le entità; token semantici, mai colori neutri scritti a mano (ESLint `local/no-hardcoded-color-utility`). Le tinte del gioco diventano token, non classi scritte a mano.
- `AppTopBar` resta la sola navigazione primaria su desktop; niente barra laterale persistente.
- Niente alberi `v2/`; le composizioni stanno in `components/features/<feature>/`, le primitive in `components/ui/<primitive>/`.
- Le immagini con `src` variabile passano da `SafeImg`; quelle in CSS da `cssImageUrl`.
- Il punteggio live resta su `LiveGameSession.RoundScores` (ADR-089).
- Endpoint solo via `IMediator.Send` (CQRS).

## Lasciato al builder

- La composizione dei componenti e la loro scomposizione in file.
- Lo spazio colore e la distanza usati per scegliere la tinta più vicina, purché i casi limite qui sopra diano le tinte indicate.
- Dove salvare la tinta per i giochi privati e per quelli del catalogo, e come esporla nei DTO.
- La forma della modifica admin della tinta.
- La resa della pagina del manuale aperta da una citazione, purché sia uguale su telefono e desktop.
- Quali azioni della pagina del gioco di oggi finiscono nelle sezioni in basso e quali si tolgono perché duplicano altro.
