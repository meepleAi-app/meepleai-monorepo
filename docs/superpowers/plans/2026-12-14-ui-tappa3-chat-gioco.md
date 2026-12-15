# UI tappa 3 — la chat del gioco · Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** dalla libreria, un tocco apre la pagina del gioco e un altro «Chiedi alle regole». Lì c'è una sola chat per gioco, del catalogo o privato, uguale su telefono e desktop. Ogni risposta porta la pagina del manuale da cui viene, e un tocco la apre. Domanda, risposta e riferimenti li salva il server, e restano riaprendo la conversazione. `/chat` diventa «Le tue conversazioni». Le chat di oggi, il pannello laterale, le liste su `chat_sessions` e `/api/chat-proxy` spariscono.

**Architecture:** una sola PR verso `main-dev` (D19), un commit per compito, in quattro fasi.
- **(A) Backend della chat:**
  - i riferimenti nel messaggio del thread;
  - il salvataggio nella pipeline dello stream, e «Continua» che prolunga la risposta salvata;
  - lo stream della chat senza il testo del manuale;
  - l'elenco per utente;
  - i follow-up, anche per i giochi privati;
  - l'ora in cui riparte la quota.
- **(B) Fuori dalla chat:** #5363 e #5362, ciascuno col suo commit.
- **(C) La chat nel frontend:**
  - indirizzi e finestre condivise;
  - il client dello stream e il turno;
  - il proxy che passa «Ferma»;
  - il visore della pagina e i componenti;
  - la pagina composta e le due rotte.
- **(D) Il resto:**
  - i rimandi alla chat e «Le tue conversazioni»;
  - la spazzata degli spec e2e, poi le cancellazioni;
  - documenti e mockup;
  - gli spec Playwright e axe, e la verifica.

Il mockup (Task 0) è già approvato.

**Tech Stack:** .NET 10, EF Core + Postgres, MediatR, xUnit + Testcontainers; Next.js 16, React 19, React Query, zod, Tailwind 4, react-pdf; Vitest, Playwright, axe.

**Spec:**
- il disegno `docs/for-developers/specs/2026-12-09-ui-si-parte-dal-gioco-design.md`: § «Chiedi alle regole: una chat per gioco», § «Le tappe», § «Come si verifica una tappa», § «Vincoli»;
- la issue #5367, con le decisioni dell'utente del 2026-12-14 e il commento di approvazione del mockup;
- il mockup approvato `admin-mockups/design_files/page-game-chat.html` (commit `5b85a4aee4`): la testata a commento e le descrizioni degli stati sono vincolanti.

Ricognizione: la mappa del codice della tappa (digest `t3digest.md`, verificato da un critico), poi quattro stesure d'area: A backend della chat, B backend fuori dalla chat, C frontend della chat, D resto e chiusura. Questo piano le assembla.

Convenzione: un conteggio che cambia da solo non si scrive. Si scrive `xx`, col comando che lo misura accanto.

## Da verificare

Rilievi delle stesure che contraddicono una decisione, o che la rendono possibile solo in parte. I punti tengono il loro numero, e si dividono in due gruppi:
- **(a) Decisi il 2026-12-14, prima dell'esecuzione:** 1 → C10, 3 → C16, 4 → B1, 11 → C16 dall'utente; 8 → D9 e 10b → D3 da me, con l'utente informato. La decisione è scritta sotto ciascun punto e nella issue #5367.
- **(b) Da riportare nella PR**, con la risposta dell'utente: gli altri. Il piano procede come scritto qui sotto.

1. **[a, deciso] D10: le domande «del job notturno» non vengono dal manuale.**
   - Cosa scrive il job: per ogni gioco del catalogo indicizzato, cinque modelli fissi col solo titolo, senza leggere il manuale (`KbSuggestedQuestionsJob.cs:12-18,143-158`). Sono «Come si svolge un turno in X?», «Quali sono le regole di base di X?», «Come si vince a X?», «Quanti giocatori possono giocare a X?», «Quanto dura una partita a X?».
   - Il contrasto col mockup di prima di `1f241ed5a2`: le chiamava «ricavate dal manuale» (state-02) e le metteva sotto «Il manuale parla di» (state-08). «Quanti giocatori» e «Quanto dura» stanno nei metadati più che nel regolamento, quindi invitano una rinuncia.
   - La prima stesura del piano applicava D10 con due correttivi (al più tre domande dal job, niente doppioni coi modelli del client); superata dalla decisione qui sotto.
   - **Deciso dall'utente (2026-12-14):** il job non è una fonte. All'avvio, per ogni gioco del catalogo o privato, tre modelli col nome del gioco e due frasi fisse; dopo NO_RESULTS, «Prova a chiedere» con le prime due. Le domande ricavate davvero dal manuale sono #5376. Il mockup è aggiornato (state-02, state-08, state-09).
2. **D6: il proxy Next non passa l'annullamento all'API.**
   - `apps/web/src/app/api/v1/[...path]/route.ts:96-101` chiama `fetch` senza `signal`, e dal browser lo stream passa sempre di lì (`httpClient.ts:51-56`). Senza correzione l'API completa e salva una risposta fermata.
   - C8 aggiunge `signal: request.signal`. Che Next e undici chiudano davvero la richiesta a monte non è provato: lo prova lo stack -sim (D17).
   - Se non basta, «Ferma» non è garantito lato server, e serve una decisione.
3. **[a, deciso] D14 contro il mockup: la valutazione non resta.**
   - Lo stato 01 mostra una conversazione riaperta con «utile» premuto e «Grazie!» (`page-game-chat.html:344`).
   - Nessuna lettura restituisce la valutazione, e ogni POST aggiunge una riga: l'indice su `message_id` non è unico (`KbUserFeedbackConfiguration.cs:25`), e i conteggi admin (`CountOutcomesByVersionAsync`) contano anche i doppi.
   - Il piano tiene il comportamento di oggi, cioè lo stato locale (`ChatMessageList.tsx:101-128`). Una valutazione per messaggio, sostituibile ed esposta nel DTO, è un dato nuovo.
   - **Deciso dall'utente (2026-12-14):** riaprendo la conversazione la valutazione non resta, come oggi. La lettura, con le parole dell'opzione scelta («Riaprendo, pollici non premuti e niente follow-up»): riaprendo, «utile» e «non utile» ci sono sotto ogni risposta salvata, e nessuno è premuto; i follow-up non ci sono (punto 11). C16 lo fissa con un test. Le righe doppie e le statistiche admin sono #5377. Il mockup lo dice in state-01.
4. **[a, deciso] D17 (#5363): `NoText` è più largo della decisione.**
   - Decisione e mockup (:1586) nominano l'indice vuoto e quello mai costruito.
   - B1 mette in `NoText` altri due casi, che non avanzano da soli: un indice `pending` orfano (#4725, `GetGamesWithKbQueryHandler.cs:140-141`) e uno `failed` su un PDF `Ready` (`IndexPdfCommandHandler.cs:710`). Segue la divisione di `KbStatusOf` (`GetGamesWithKbQueryHandler.cs:147-162`).
   - L'alternativa, scartata: per la lettura letterale si toglievano due righe della teoria, e la condizione diventava «nessun `vector_document`, o `completed` con zero chunk».
   - **Deciso dall'utente (2026-12-14):** tutti e quattro i casi vanno in `NoText`, come scrive B1.
5. **D4: «niente thread vuoti» vale per l'elenco, non per il database.**
   - Il thread si scrive alla POST (`CreateChatThreadCommandHandler.cs:63-82`). Un primo invio che finisce in errore, in quota o con «Ferma» lascia quindi un thread vuoto.
   - L'elenco (A9) e la riapertura (C11) lo saltano, ma nessuno lo cancella.
6. **D1: scritture concorrenti sul thread.**
   - Il thread non ha un token di concorrenza (`ChatThread.cs:193-197`), e `UpdateAsync` riscrive la riga intera (`ChatThreadRepository.cs:242-256`). Due schede sullo stesso thread possono perdere uno scambio, come già succedeva con `addMessage`.
   - `xmin` richiederebbe una migrazione, contro D2. Il limite è accettato, non corretto.
7. **D7: `PdfInlineViewer` si riusa a pezzi.**
   - Montato intero riscarica il PDF a ogni cambio di pagina: l'effetto dipende da `[downloadUrl, initialPage]` (`PdfInlineViewer.tsx:198-226`). In più la barra è in inglese (:285-300) e c'è un solo tipo d'errore (:373-377).
   - C13 ne esporta il documento e la pagina, e li usa anche nel visore di oggi. Cambia quindi un componente condiviso con l'anteprima admin (`KbDocPreviewPanel`, `PdfQuoteViewer`).
8. **[a, deciso] D12: il perimetro.**
   - La scheda chat dell'hub della libreria è viva (`LibraryHub.tsx:82,243-245`) e legge `chat_sessions` (`useHybridHubItems.ts:58`). D9 la porta sui thread invece di toglierla, perché toglierla cambierebbe `/library` prima della tappa 4.
   - Le cancellazioni toccano anche codice morto che non è solo chat: il gruppo `components/library/game-table/`, `HomeFeed` e `RecentSection`, i rami `agent` e `liveChatData` di `ExtraMeepleCardDrawer.tsx:88-91,259-271,328-340`.
   - **Deciso (2026-12-14, l'utente è informato):** come scritto. La scheda chat dell'hub passa ai thread, e il codice morto qui elencato si cancella.
9. **D11: stato senza lettori.** Tolto il proxy, `debugSteps`, `executionId` e il tipo `DebugStep` di `useAgentChatStream` restano senza lettori: `InlineChatPanel.tsx:41` usa invio, stato e stop. Alla lettera D11 li tiene; si possono togliere.
10. **Il mockup contro i vincoli e i dati.**
    - (a) Il nome della pagina resa, «Pagina 14 del Regolamento (IT), resa dal PDF» (:817, :929; «dell'Appendice carte» a :855), non si genera con l'articolo giusto per un nome qualsiasi. Il piano usa «Pagina 14 di «Regolamento (IT)», resa dal PDF».
    - (b) **[a, deciso]** Le righe di «Le tue conversazioni» hanno una miniatura nella tinta del gioco (:1461, e la testata del mockup la nomina). Il disegno però vuole `MeepleCard` per le entità (§ Vincoli), e il suo contratto non ha la tinta. D3 usa `MeepleCard` `list` con la copertina, o 🎲 se manca. **Deciso (2026-12-14, l'utente è informato):** `MeepleCard`.
    - (c) Su desktop «resta accesa «Tu»» (state-10), ma «Tu» non c'è fino alla tappa 4 (`navigation.ts:420`).
11. **[a, deciso] D1/D2 contro il mockup: i follow-up non restano riaprendo il thread.**
    - Lo stato 01 mostra «Puoi anche chiedere», con due domande, sotto l'ultima risposta di una conversazione riaperta (`page-game-chat.html:327`, `:356-360`).
    - Il piano non salva i follow-up: arrivano con l'evento 8, dopo il Complete e dopo il salvataggio, e vivono solo nello stato dell'hook (C12, che `reset` azzera).
    - Cosa fa il piano: accetta il limite, e C19 lo fissa con un test. Salvarli col messaggio sarebbe un dato nuovo, e una scrittura in più nell'endpoint dopo il Complete.
    - **Deciso dall'utente (2026-12-14):** i follow-up non si salvano.
12. **D6: un «Ferma» nell'istante del salvataggio può salvare.**
    - Il server controlla l'annullamento e poi salva (A6). Un «Ferma» che arriva fra il controllo e il commit salva uno scambio che il client ha appena tolto, rimettendo la domanda nel campo.
    - Il client dopo «Ferma» non rilegge il thread (C12), quindi la discrepanza resta fino alla riapertura. Il limite è accettato.
13. **La prova sul telefono vero, che il disegno chiede (§ «Come si verifica una tappa»), non si fa in questa tappa.**
    - Il disegno vuole lo stack locale su un telefono Android vero, con `adb reverse` sulle porte 3000, 8080 e 9000, e le schermate prese dal telefono.
    - Decisione dell'utente del 2026-12-09, scritta nella DoD di #5297 e in #5304: le tappe si provano in locale nel browser del PC, a 390×844 e a desktop, in chiaro e in scuro, con le schermate nella PR. Il telefono torna con #5304.
    - D17 segue questa decisione; la PR la riporta con il rimando.

## Decisioni

### D1–D19: decisioni tecniche già prese

1. **D1 — Domanda e risposta le salva il server**, nella pipeline dello stream, quando la richiesta porta un `chatId` del chiamante sullo stesso gioco, a risposta completa.
   - Non salva su un evento Error, su un annullamento («Ferma») o sulla quota. La rinuncia del modello è una risposta, e si salva.
   - «Continua» prolunga l'ultima risposta del thread.
   - Motivo: il server ha già il thread, le fonti, il testo consegnato e il punto in cui si conta la quota (`AnswerPipeline.cs:438-463`). Il client salvava solo il testo, e solo in due viste su quattro (digest §2).
   - → A5, A6, A7. I client non chiamano più `addMessage` né `persistAssistantAnswer` (C12, D5).
2. **D2 — I riferimenti sono `References = [{pdfId, page|null}]` sul messaggio del thread**, dentro `MessagesJson`, senza migrazione.
   - Vi entrano solo PDF risolti e visibili a chi chiede (`PdfVisibility.IsVisibleTo`), esposti nel DTO del messaggio.
   - Motivo: mai testo del manuale salvato. In più chiude i due buchi della mappa: le citazioni dei claim (`AnswerPipeline.cs:797-800`) e la ricaduta sull'id vettoriale (`TieredPassageSearch.cs:84-92`).
   - → A1, A2, A3, A6.
3. **D3 — Quali riferimenti:** quelli dell'evento InlineCitation dopo il Complete. Se mancano, al più tre passaggi, senza doppioni per (pdf, pagina). Il client li mostra solo a risposta finita.
   - Una rinuncia non ne porta, come dice il mockup («Una rinuncia non mostra riferimenti»).
   - → A3, C9, C16.
4. **D4 — Il thread nasce al primo invio**, con `POST /chat-threads` (gioco e stile), non all'apertura.
   - «Nuova conversazione» azzera lo stato locale; lo stile si cambia poi col PATCH.
   - Motivo: nessun thread vuoto nell'elenco a ogni apertura.
   - → C11, C12, C19.
5. **D5 — L'evento Citations della chat non porta più il testo del frammento** (copyright). Il prompt, il matcher, i follow-up e il registro admin continuano a riceverlo, lato server.
   - Consumatori verificati:
     - il KB globale usa un'altra rotta (`kbAskClient.ts:2`);
     - il live test admin serializza da sé (`RagDashboardEndpoints.cs:343-353`);
     - il playground admin usa la sua rotta (`agents/definitions/playground/page.tsx:184`);
     - `InlineChatPanel` non legge le citazioni.
   - → A8.
6. **D6 — «Ferma» annulla con un `AbortController` il fetch di `qaStream`.** La bolla della risposta sparisce, la domanda torna nel campo, e il server, annullato, non salva.
   - → A6 (guardia del server), C8 (il proxy), C12, C19.
7. **D7 — La pagina del manuale si mostra con `PdfInlineViewer`** (react-pdf, `ssr:false`, download con credenziali): a tutto schermo su telefono, in un pannello accanto su desktop.
   - Il nome viene dal `fileName` dei PDF del gioco (`GET /games/{id}/pdfs`, anche per i privati: B-8a); se non si risolve, «Manuale».
   - Stati: caricamento; 403/404 con il solo «Chiudi»; rete con «Riprova».
   - → C13, C14.
8. **D8 — Gli indirizzi.**
   - La chat sta a `/library/[gameId]/agent` (riscritta) e `/library/private/[id]/agent` (nuova).
   - `/chat` è «Le tue conversazioni». `/chat/new` rimanda alla chat del gioco con `?game` o `?gameId`, altrimenti a `/library`. `/chat/[threadId]` rimanda alla chat del gioco del thread, con `?thread=`.
   - «Chiedi alle regole» (anche del privato) e il librogame portano lì. In «Le tue domande» un tocco apre il thread, e «Nuova ›» diventa «Nuova conversazione».
   - → C1, C20, D1, D2, D5.
9. **D9 — Un endpoint nuovo per l'elenco, raggruppato in Oggi / Ultimi 7 giorni / Prima nel client.** Rinomina e cancellazione usano gli endpoint esistenti; la cancellazione chiede conferma.
   - → A9, D3; finestre in C2.
10. **D10 — Domande suggerite all'avvio:** al più cinque, uguali per i giochi del catalogo e privati: tre modelli col nome del gioco, poi due frasi fisse riviste (via «Edge case raro»). Le domande del job non sono una fonte: non vengono dal manuale (decisione dell'utente del 2026-12-14, «Da verificare» 1).
    - Dopo l'ultima risposta, due o tre follow-up dell'evento 8.
    - → C10, A10. Le domande ricavate davvero dal manuale sono #5376.
11. **D11 — `useAgentChatStream` resta per l'admin.** Se ne vanno i montaggi inerti, la scheda Debug, il ramo `proxyGameContext` e `/api/chat-proxy`, che va a OpenRouter senza autenticare l'utente.
    - → D5, D11.
12. **D12 — Si cancellano il codice di chat orfano della mappa, con i suoi test, e le liste su `chat_sessions` del frontend.** Il backend resta a #5366.
    - → D5–D10.
13. **D13 — Le notifiche `?tab=aiChat` restano col redirect di oggi.** Il test di C20 lo fissa.
14. **D14 — Nella chat nuova, su telefono e su desktop:** valutazione, rinomina, cancellazione, dettatura, «Continua la risposta», stile per thread.
    - → C2, C15, C16, C17.
15. **D15 — Quota esaurita: un avviso senza «Vedi i piani»**, con l'ora in cui riparte (A11 la fa dare al backend). Gli errori con un codice noto hanno le frasi del mockup.
    - → A11, C5, C6.
16. **D16 — La descrizione di «Risposta secca» cambia.** → C7.
17. **D17 — Dentro la tappa, ciascuno col suo commit:**
    - #5363 → B1;
    - #5362 → B2;
    - il residuo di #5308 → C21;
    - il link rotto e i documenti → D13;
    - i mockup, l'indice e il tetto BGG → D14.
18. **D18 — Verifica:**
    - TDD per ogni compito, e mutanti sui pezzi nuovi;
    - Playwright a viewport mobile (D15) e axe (D16), in locale;
    - lo stack -sim a 390×844 e 1280×860, chiaro e scuro, nel browser del PC e non sul telefono (D17, «Da verificare» 13);
    - i gate statici di Dev Fast verdi.
19. **D19 — Una PR sola.** I componenti sostituiti spariscono: `git grep` → 0, dichiarato nella PR (D12).

### Conflitti fra le stesure, risolti

- **K1 — Riferimenti e id della risposta: dal Complete, non dalla rilettura del thread.**
  - Le stesure: A li mette nel Complete (`references`, `answerMessageId`); C rileggeva il thread a stream chiuso e ignorava il Complete.
  - Scelta: il client mostra i riferimenti e la valutazione dal Complete (C9, C16), e rilegge il thread solo per sostituire il turno con il messaggio salvato.
  - Il turno se ne va quando il thread riletto contiene il messaggio `answerMessageId`, non quando cresce il conteggio dei messaggi.
  - Motivo: solo il server applica D2, e il Complete porta esattamente l'insieme salvato. La rilettura che fallisce non toglie niente.
- **K2 — L'ora in cui riparte la quota: un solo compito, lato server.**
  - Le stesure: A11 e B3 erano doppi; C la calcolava nel client.
  - Scelta: A11, con `DateTime?` UTC, `WindowEndOf` statico, e i test di B3 sul passaggio di mezzanotte e sull'admin.
  - Il client legge `resetsAt`. Se manca, ricade sulla regola di oggi, la mezzanotte UTC (`tier-limit.ts:60-71`): così vale «se il backend la dà» di D15.
- **K3 — #5363 lato web: nello stesso commit del backend (B1).** La stesura D15, un commit web a parte, cade.
  - Motivo: lo schema di `viewerAnswers` è un `z.enum` chiuso (`pdf.schemas.ts:65`), e un valore sconosciuto rende illeggibile l'intero elenco.
- **K4 — Gli indirizzi stanno in un modulo solo, `lib/chat/game-chat-href.ts` (C1).**
  - Prima esistevano due versioni: `GC/game-chat-href.ts` (`{thread}|'new'`) e `lib/chat/game-chat-href.ts` (`{thread}|{fresh:true}`).
  - Lì stanno anche `gamePageHref`, `ThreadSelection` e `threadSelectionFromParams`.
  - Motivo: li consumano la pagina del gioco, il librogame, l'elenco, l'hub e le rotte, non solo la chat.
- **K5 — Rinomina e cancellazione: condivise, prima della chat (C2).**
  - Le stesure: C8 e C14 le mettevano nella chat; D2 le condivideva con l'elenco.
  - La chat tiene il menu (C17) e lo stile (C11).
  - Titolo vuoto: vince D2, che manda la prima domanda, contro C14, che spegneva «Salva». Motivo: «Senza un titolo, vale la prima domanda» (mockup :647).
- **K6 — GameChatTab e soci si cancellano dopo la spazzata e2e (D6), non nel commit delle rotte (C20).**
  - Motivo: il cricchetto di `lint:orphan-testids` è per file (`lint-orphan-testids.mjs:293-304`).
  - Fra C20 e D6 i file vecchi restano senza importatori, ma compilati e testati.
- **K7 — L'`h1` della chat è il titolo del gioco (C17), come nella testata del mockup.** Lo spec `e2e/library/game-detail.spec.ts:134-140`, che si aspetta «Chiedi alle regole di…», si aggiorna nella spazzata (D4).
- **K8 — Il nome accessibile di un riferimento è il suo testo visibile**, «Regolamento (IT) · p. 9». C proponeva un `aria-label` diverso.
  - Motivo: il mockup non ha `aria-label` sui riferimenti, e così il nome contiene l'etichetta visibile (WCAG 2.5.3).
- **K9 — Il nome della pagina resa è «Pagina {p} di «{nome}», resa dal PDF».** È il punto 10a del «Da verificare».
- **K10 — L'elenco ha la forma di A9 (`game.isPrivate`, `game.title`).** D8 la riceveva come `kind` e `name`; lo schema zod di D3 la porta a `ChatGameRef`.
  - Il filtro `gameId` di A9 cade (YAGNI): la riapertura dell'ultimo thread usa `GET /chat-threads?gameId=`, la stessa cache di «Le tue domande» (`useGameQuestions.ts:38,82`).
  - Quell'elenco oggi non passa da zod (`chatClient.ts:141-146`). C3 lo fa validare con `ChatThreadDtoSchema`, così un thread arrivato di lì ha `backendMessageId` e i riferimenti filtrati, come uno letto per id. L'id di un messaggio, nel client, è `backendMessageId` (`chat.schemas.ts:52-55`).
- **K11 — Il titolo di una conversazione ha una funzione sola, `conversationTitle` (C2, `lib/chat/conversation-title.ts`).**
  - La regola: il titolo dato con Rinomina, altrimenti la prima domanda, altrimenti «Nuova conversazione».
  - La chiamano la testata della chat (`threadHeaderTitle`, C11, con la prima domanda visibile o quella in attesa), la riga dell'elenco (D3) e la voce dell'hub (D9).
  - Le stesure la scrivevano due volte, con lo stesso nome; ora la regola si prova una volta sola, in C2.
- **I componenti nuovi non hanno testid, salvo `game-chat` (C19) e `game-chat-rules-gate` (C18), che legge C20.** I test e gli spec cercano per ruolo e nome (D4, D15). Fino a D5 e D6 i testid della chat di oggi li dichiarano ancora i componenti vecchi, e D4 toglie dagli e2e ogni ricerca che li usa prima che spariscano.
- **K13 — Domande all'avvio:** superato dalla decisione dell'utente del 2026-12-14 («Da verificare» 1): tre modelli e due frasi fisse per ogni gioco, come il mockup aggiornato (state-02, state-09).
- **K14 — Le righe dell'elenco sono `MeepleCard` (vincolo del disegno), non una riga scritta a mano.**
  - Le stesure: C-21 chiedeva `MeepleCard`; D8 proponeva `ConversationRow` con `GameTintScope`.
  - `ListCard` impara `href` e `actionsSlot` come `GridCard` (#2858, #5081). Oggi li onora solo `GridCard` (`meeple-card/types.ts:139-146,166-172`). → D3.
- **K15 — Ogni copia di un'esportazione ha un solo posto.**
  - `StreamCitation.text` opzionale (richiesto da A8) va nel compito di `useAgentChatStream` (D11).
  - `AgentSelector`, che resta senza consumatori con `ChatThreadView`, entra nelle cancellazioni condizionali di D5.

### Decisioni di dettaglio delle stesure

**Backend della chat (A)**

- A-1. **Chi salva.** La pipeline salva, tramite `IChatAnswerRecorder`, subito prima del Complete, nel percorso fresco e in quello dalla cache (`AnswerPipeline.cs:258-260,457-463`), con la guardia `!IsCancellationRequested`.
  - Sul percorso fresco è la guardia della quota (`:460`). Su quello dalla cache la quota si conta senza guardia (`:259`): lì la guardia del salvataggio è nuova, non copiata.
  - L'endpoint dovrebbe rifare il raccordo di «Continua» sui token, e salverebbe dopo InlineCitation.
  - Il matcher in linea si calcola prima del Complete; l'evento esce dopo, come oggi (`:465-475`).
  - La latenza in più del Complete non è misurata.
- A-2. **Riferimenti e id nel Complete**, come proprietà `init` con `WhenWritingNull`. Gli altri produttori di `StreamingComplete` restano byte-identici, e `GroundingStatus` resta l'ultimo posizionale (`Contracts.cs:156-180`).
  - Il feedback trova solo un messaggio del thread (`SubmitKbFeedbackCommandHandler.cs:27-33`), quindi il client deve conoscerne l'id.
- A-3. **La regola di D3 è una funzione pura**, `AnswerReferences.Select`. Una rinuncia (`RulebookRefusal.IsRefusal`, `RulebookRefusal.cs:77`) o una risposta vuota non portano niente. Il tetto di tre vale solo per i passaggi.
- A-4. **Visibilità.** `GetByIdsAsync` più `PdfVisibility.IsVisibleTo` (`PdfVisibility.cs:43-48`).
  - Un id che non è un PDF cade, ed è il caso della ricaduta vettoriale.
  - Nessun controllo «PDF del gioco»: farebbe cadere i PDF legacy che la ricaduta sui privati raggiunge (`PdfDocumentRepository.cs:69-90`).
- A-5. **Dalla cache non c'è InlineCitation** (`AnswerPipeline.cs:220-275`): i riferimenti vengono dai passaggi, al più tre.
- A-6. **Formato:** la chiave `References` di ogni messaggio in `MessagesJson`. Quando è vuota la chiave manca, e lo chiede il campo: `[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]` su `PersistenceChatMessageDto.References`. `MapToPersistence` serializza con le opzioni predefinite, che scrivono anche i null; `s_jsonOptions` (`ChatThreadRepository.cs:25-29`, con `WhenWritingNull`) vale solo in lettura. Senza quell'attributo ogni messaggio senza riferimenti scriverebbe `"References": null`: lo fissa `TheKeyOfTheReferences_IsWrittenOnlyForTheAnswerThatHasThem`. La colonna è testo (`ChatThreadEntity.cs:28-29`).
  - La lettura non lancia mai per un riferimento.
  - L'export GDPR non cambia.
  - La vista del link condiviso costruisce il DTO a mano (`GetSharedThreadQueryHandler.cs:77`), e le opzioni HTTP non hanno `WhenWritingNull` (`Program.cs:485-507`). Guadagna quindi `"references": null`, come le altre facoltative che già manda null (`agentType`, `language`). Il suo schema web è un altro, non `strict` (`share-links.schemas.ts`), e la chiave la scarta.
- A-7. **Dominio.**
  - `AnswerReference` porta una pagina minore di 1 a null; un `PdfId` vuoto è un errore.
  - `RecordExchange` data la domanda con l'istante in cui è stata fatta (`askedAt`), che «Le tue domande» mostra. Su un thread chiuso dà `ConflictException`.
  - `ContinueAnswer` riusa `ReplaceAssistantAnswer` (#5231).
- A-8. **Il registro rilegge il thread al salvataggio** e riapplica `ChatThreadHistoryPolicy` e il controllo del thread chiuso. In più vuole il thread sullo stesso gioco e non dell'assistente in partita: `WhyNot` lascia passare un thread senza gioco (`ChatThreadHistoryPolicy.cs:44-48`), e quelli dell'assistente in partita non hanno gioco (`AssistantTurnRunner.cs:182-184`).
  - L'annullamento risale. Ogni altro errore va in `LogError` e dà un Complete senza `answerMessageId`: un errore dopo i token farebbe sparire una risposta già letta (`AiEndpoints.cs:221-234`).
  - Un thread cancellato durante lo stream vale «non salvare» e non si ricrea.
- A-9. **«Continua» prolunga il messaggio che il gettone nomina.** `ContinuationGrant` porta già il thread (`IContinuationTokenStore.cs:44-49`), e ora anche `AnswerMessageId`. Il client non sceglie il messaggio. Il testo intero è `ContinuationJoiner.Whole`, quello che le viste calcolavano a schermo (`persistAssistantAnswer.ts:52-64`).
- A-10. **D5 si applica nell'endpoint della chat (`QaStreamWire`), non nella pipeline.** Così il testo resta disponibile al prompt, al matcher (`InlineCitationMatcherService.cs:26-56`), ai follow-up (`AiEndpoints.cs:381-384`) e al registro admin (`AiEndpoints.cs:37-56`). Va tolto anche il `Quote` letterale delle schede meccaniche, che viaggia nello stesso evento.
- A-11. **D9 è un endpoint nuovo, `GET /chat-threads/conversations`**, e non un'estensione di `/my`.
  - `/my` restituisce tutti i messaggi, senza il gioco, e ha un consumatore con la sua forma (`GetUserChatThreadsQueryHandler.cs:45`, `useAgentData.ts:125,146`).
  - Sono esclusi i thread vuoti o coi soli messaggi cancellati, quelli dell'assistente in partita, quelli senza gioco e quelli su un gioco cancellato, del catalogo o privato. Anche il gioco privato si cancella in modo logico (`PrivateGameEntityConfiguration.cs:102`), e la cascata del thread (`ChatThreadEntityConfiguration.cs:21-25`) scatta solo su una cancellazione fisica.
  - `LastMessageAt` non è nullabile (`ChatThreadEntity.cs:26`): il rischio NULLS FIRST del digest non c'è.
- A-12. **Domande all'avvio: nessuna lettura dal server.** Decisione dell'utente del 2026-12-14: le domande del job (`KbSuggestedQuestionsJob.cs:147-158`, modelli fissi, il manuale non si legge) non sono una fonte. Le domande vengono da C10; quelle ricavate dal manuale sono #5376.
- A-13. **Follow-up:** al più tre, anche per i privati. Il titolo viene da `GetPrivateGameQuery` quando `GetGameByIdQuery`, che vede solo il catalogo (`GetGameByIdQueryHandler.cs:39-41`), non trova il gioco. Oggi sono cinque (`AiEndpoints.cs:1079`), e per un privato nessuno (`:1065-1071`).
  - Due tipi si chiamano `FollowUpQuestionsDto`: `Api.Models.FollowUpQuestionsDto` (`Contracts.cs:404`, posizionale) e quello che il gestore chiede al modello, `Api.BoundedContexts.KnowledgeBase.Application.Queries.FollowUpQuestionsDto` (`GenerateFollowUpQuestionsQueryHandler.cs:171,333`). Il doppio usa il secondo, col nome completo: il file dei test ha `using Api.Models;`.
- A-14. **D4 lato server: niente da cambiare.** `POST /chat-threads` accetta già `gameId` o `privateGameId` e i tre stili (`CreateChatThreadCommandHandler.cs:58-90`).
  - Il client non manda `title`, altrimenti l'elenco tratterebbe il thread come rinominato.
  - `initialMessage` è ignorato (`CreateChatThreadCommand.cs:14,23`).
- A-15. **«Ferma» nell'integrazione:** il test si sincronizza sulla riga `AiRequestLogs` con `Status = "Cancelled"` (`AiEndpoints.cs:203-209,408-437`), un osservabile, non un'attesa fissa (#3711).
- A-16. **Cronologia e cache.** La domanda non entra più due volte nel prompt, nella cronologia e come domanda. La prima domanda di un thread condivide ora la chiave di cache con la stessa domanda fuori da un thread: la nota di `QaCacheKey` (`AnswerPipeline.cs:875-878`) si aggiorna.
- A-17. **Restano senza chiamanti web:** `POST /chat-threads/{id}/messages` e `PUT …/messages/{id}/answer`. Il loro ritiro è di #5366.

**Backend fuori dalla chat (B)**

- B-1. **`NoText`:** il PDF è `Ready`, senza indice cercabile, e il suo indice non è in scrittura (`processing`). Nessun lavoro rielabora da solo gli altri casi (vedi «Da verificare» 4).
- B-2. **Precedenza: `Never` > `Read` > `NoText` > `NotYet`.** Dove l'accesso è negato non si leggono gli indici (`GetPdfDocumentsByGameQueryHandler.cs:134-142`).
- B-3. **`FindIdsWithIndexBeingWrittenAsync` gira solo se c'è almeno un candidato**, quindi il caso comune non aggiunge query. `FindIdsWithSearchableIndexAsync` non cambia: lo usano le risposte (`GameDocuments.cs:68`).
- B-4. **Etichette.** Le etichette di `NotYet` non cambiano (mockup :1606-1614). La spiegazione sotto `NoText` è quella del mockup (:1599). «Carica PDF» segue la fascia `missing`.
- B-5. **#5362:** `SessionQuotaExceededException` passa da `InvalidOperationException` (fallback 500, `ApiExceptionHandlerMiddleware.cs:542-546`) a `QuotaExceededException` (`quota_exceeded`, 400, `:478-482`).
  - Corregge `POST /game-sessions` e `POST /gamebook/campaigns`.
  - Le serate la catturano per tipo e restano 409 (`StartGameNightSessionCommandHandler.cs:173-183`, `AttachGamebookCampaignToGameNightCommandHandler.cs:167-172`). È la regola #2568.
- B-6. **Il test di #5362 riempie la quota con tre `POST /game-sessions` veri**, ad-hoc, e passa così dallo stesso conteggio (`SessionRepository.cs:60-70`). «La quarta non apre una serata» si misura su `GameNightEvents`.
- B-7. **OpenAPI:** `.Produces(422)` per `kb_not_ready` (`CreateSessionCommandHandler.cs:86-91`), letto dai metadati dell'endpoint. Il repository non ha uno snapshot OpenAPI.
- B-8. **Premesse del frontend, verificate. Nessun endpoint nuovo.**
  - (a) `GET /games/{privateGameId}/pdfs` risponde al proprietario (`GetPdfDocumentsByGameQueryHandler.cs:35-51`).
  - (b) `PATCH /chat-threads/{id}`: 400 con un titolo vuoto, 404, 403, 422 oltre i 200 caratteri (`UpdateChatThreadTitleCommandValidator.cs:17-21`).
  - (c) `DELETE` è definitivo, risponde 204 anche se il thread manca e 403 per il thread di un altro (`DeleteChatThreadCommandHandler.cs:29-44`).
  - (d) Il feedback vuole un thread di chi chiede, su quel gioco, con quel messaggio (`SubmitKbFeedbackCommandHandler.cs:27-34`); per un privato vale l'id privato (`ChatThread.cs:18-32`).
  - (e) Le domande del job non si usano: vedi A-12.
- B-9. **La PR chiude le issue con «Closes #5362», «Closes #5363» e «Closes #5367».** La parola chiave va in inglese: quelle italiane non chiudono.

**Frontend della chat (C)**

- C-1. **«Ferma» c'è solo prima del Complete.** Dopo, il campo aspetta la chiusura dello stream, che porta i follow-up (`AiEndpoints.cs:381-393`).
- C-2. **Il thread si crea con `{ gameId, agentType }`, anche per un gioco privato**: il server accetta l'id privato in `gameId` (`CreateChatThreadCommandHandler.cs:56`). `responseStyle` non si manda: tutto ciò che non è «detailed» vale «concise» (`AnswerPipeline.cs:903-907`).
- C-3. **Riapertura.** La riapertura usa `GET /chat-threads?gameId=` con `gameChatThreadsKey`, validato da C3, e apre l'ultimo thread con messaggi visibili.
  - `?thread=` legge `GET /chat-threads/{id}`.
  - Un thread di un altro gioco, un 404 o un 403 (thread di un altro utente, `KnowledgeBaseEndpoints.cs:640-644`) riportano all'ultimo senza ritentare, e il parametro esce dall'indirizzo.
  - `?new=1` apre una conversazione nuova.
- C-4. **Visore.** 403 e 404 non si riprovano: lo vieta la regola del download (`DownloadPdfQueryHandler.cs:67-85`, #5299).
  - Il riquadro accanto parte da 1024 px. Non è modale (`<aside>`, Esc chiude), come la griglia del mockup (`.dmain.split`).
  - Sotto 1024 px si apre un `Dialog` a tutto schermo.
  - La scala fa entrare la pagina intera; gli ingrandimenti sono `[1, 1.5, 2, 3]`.
  - Niente strato di testo né `antiLeak`: il PDF lo scarica già chi riceve la risposta (decisione dell'utente).
- C-5. **`TierLimitNotice` cambia per tutti i consumatori, compresa la KB globale** (`DrawerShell.tsx:18`): il motivo di #5286 vale ovunque.
- C-6. **Un errore senza un codice noto mostra una frase fissa, mai il testo del server:** il catch-all manda `An error occurred: {ex.Message}` (#4332).
  - `RAG_OWNERSHIP_REQUIRED`, `DOCUMENT_PROCESSING` e `DOCUMENTS_FAILED` fanno rileggere lo stato delle regole.
- C-7. **Una risposta finita senza riferimenti è tratteggiata**, come NO_RESULTS (`.ai.miss`, mockup :116, :1240, :1258). `GroundingStatus` non si salva (`AnswerGrounding.cs:17-23`): la mancanza di riferimenti è l'unico segno che si legge uguale dal vivo e riaprendo il thread.
  - Finita vuol dire salvata, o turno in `done`. Mentre scrive (state-04, :752, :783) e quando si interrompe (state-08, :1291) il bordo è pieno.
- C-8. **La dettatura scrive nel campo e non invia mai**, qualunque sia `autoSend`: il mockup dice «si legge prima di inviarla». Oggi invece invia (`ChatThreadView.tsx:162-169`).
  - `VoiceMicButton` passa all'italiano, a 44 px e ai token (oggi `VoiceMicButton.tsx:33-40,88-93`).
- C-9. **Valutazione:** due pulsanti da 44 px e «Grazie!», con lo stesso contratto di `ChatMessageList.tsx:104-128`. Funziona anche per i privati: `kb_user_feedback` non ha chiavi esterne verso `shared_games`.
- C-10. **Lo stile si sceglie con `DropdownMenuRadioGroup`** (`dropdown-menu.tsx:195-210`), che porta già i tasti freccia. Il pulsante legge «Stile: Auto», il gruppo si chiama «Stile delle risposte».
- C-11. **«Continua»** c'è solo con un gettone e una risposta salvata (`answerMessageId`). Altrimenti il prolungamento non si salverebbe e sparirebbe riaprendo il thread.
- C-12. **Il librogame resta nella chat.** `/library/[gameId]/agent` lo monta, mentre oggi lo rimanda alla sua vista (`agent/page.tsx:170-174`).
  - `libraryGameRoute` prende un parametro `chat`, che manda un id privato a `/library/private/{id}/agent` conservando `?thread`/`?new`.

**Indirizzi, elenco, pulizia (D)**

- D-1. **`/chat` passa sotto `(authenticated)`, e il gruppo `(chat)` sparisce nello stesso commit.** Next non ammette due gruppi sullo stesso indirizzo, e il layout di `(chat)` fa solo `UserShellClient` (`(chat)/layout.tsx:13-15`). `PROTECTED_ROUTES` tiene `/chat`; `public/sw.js:23` resta.
- D-2. **`/chat/new` è un rimando sul server**, come `/sessions/new` (`sessions/new/page.tsx:18-31`).
  - **`/chat/[threadId]` è un rimando sul client**, che legge il thread. Con 404 e 403 dice «Questa conversazione non c'è più» senza ritentare; un thread senza gioco va a `/chat`.
- D-3. **Il link di un thread privato usa `privateGameId`**: per un privato `gameId` e `privateGameId` coincidono (`chat.schemas.ts:70-74`).
- D-4. **Il passo «Chat» di `JourneyProgress` legge `useGameQuestions`.** Su `chat_sessions` non poteva mai completarsi per un privato, per la FK verso `shared_games`.
- D-5. **Si correggono solo i link che portano un gioco:** `PhotoUploader.tsx:349` e `buildGameConnections.ts:56-58`.
  - Restano su `/chat/new` i link senza gioco: `PublicFooter.tsx:45`, `WelcomeHero.tsx:71`, gli admin, `MeepleKbCard.tsx:106` e `next.config.js:325-326,345`.
  - Restano su `/chat` la barra, Ctrl/Cmd+N e il reset della password: la navigazione è della tappa 4.
- D-6. **`kbPanelStatus` si sposta in `lib/games/kb-readiness.ts`, col suo tipo.** `kbStatusLabel` lo leggevano solo i componenti del pannello.
- D-7. **Raggruppamento e data delle righe sono funzioni pure con `now`:** «14:20», «ieri», «sabato», poi `formatShortDay`, come nel mockup (:1468-1477). I test girano anche con `TZ=Asia/Tokyo`.
- D-8. **Il drawer dell'agente perde la chat** e cade nel ramo «non supportato» (`ExtraMeepleCardDrawer.tsx:290-291`). `CardDetailModal` non è reso da nessuno.
- D-9. **Il gruppo `components/library/game-table/` si cancella intero:** lo importa solo il barile (`library/index.ts:36-42`). Le tre card che ospitano `ChatDrawerSheet` perdono il foglio, ma restano.
- D-10. **La spazzata e2e decide per file:**
  - si cancella lo spec il cui soggetto è sparito;
  - si porta sulla chat nuova quello che prova un valore vero (LLM reale, possesso, librogame);
  - si corregge il passo dove la chat è solo un passo.

  L'elenco viene dai due comandi di D4, uno per le rotte e uno per i testid. `pnpm lint:orphan-testids --list` da solo non basta: non vede gli spec che cercano per id HTML, segnaposto o ruolo.
- D-11. **Il comando a zero conta anche i commenti.** Fanno eccezione le righe di storia di un'altra funzione, quelle che citano «PR #3189» («parity with HomeFeed / PR #3189»): il comando le toglie per contenuto, non per cartella.
- D-12. **Mockup.**
  - Gli obsoleti si marcano come nella tappa 2 (`sp4-game-detail-tab-chat.fidelity.json:28-35`).
  - La rotta segnaposto `knowledge-base/[id]/pdf` si cancella.
  - La storia di pagina usa MSW (`.storybook/preview.tsx:5,104-106`).
  - Il tetto di `lint:bgg-mockups` si misura dopo l'ultima cancellazione, non si stima.
- D-13. **Il budget del bundle segue la chat:** `/chat/[threadId]` → `/library/[gameId]/agent` (`.bundle-budgets.json:22-25`).
- D-14. **Il tema scuro negli axe si imposta con `localStorage.theme`**, e axe aspetta `data-theme="dark"`: `defaultTheme="light"` con `enableSystem` ignora il solo `colorScheme` (`session-summary.spec.ts:45-60`).
- D-15. **Il PDF degli spec lo genera `minimalPdf(n)`:** in `e2e/` non c'è nessun PDF.
- D-16. **La prova in locale usa immagini costruite da `git archive HEAD`:** prova i commit, non il worktree. Quota e rifiuti non si producono a comando sullo stack vero: le loro schermate vengono dagli scenari di D15 col finto backend, a 390×844 e a 1280×860, in chiaro e in scuro, e la PR lo dichiara.
- D-17. **Il link rotto si sostituisce col nome del file e il `git show` che lo rilegge.** Un link a un file cancellato verrebbe di nuovo segnalato da lychee.

## Global Constraints

- **Una PR, un commit per compito.**
  - La PR va verso `main-dev`, il genitore del ramo (`git config branch.feature/issue-5367-ui-tappa3-chat-gioco.parent`).
  - Ogni commit è `tipo(scope): descrizione`, ≤ 72 caratteri, con `(#5367)`; quelli di #5362 e #5363 li nominano.
  - Mai `--no-verify`. L'hook di pre-commit fa il typecheck: un modulo si cancella nello stesso commit dei suoi importatori.
- **I testi sono quelli del mockup approvato, alla lettera:** testata a commento e descrizioni degli stati. Testi già nel codice si riprendono da `GamePage.tsx`, `ANSWER_INTENT_DESCRIPTIONS`, `qaStreamErrors.ts` e `ContinueButton.tsx`.
- **Niente offerte d'acquisto:** nessun «Vedi i piani», «Passa a Premium» o rimando ai piani (#5286).
- **Copyright.**
  - Nessuna chiave `text` nelle citazioni dello stream della chat.
  - I riferimenti salvati sono solo `{pdfId, page}`.
  - Nessun testo del manuale nel DOM della chat.
- **Il contratto SSE cambia solo per aggiunta, salvo l'evento Citations della chat, che perde `text` e `Quote` (D5, A8).**
  - Nessun evento nuovo, e lo stesso ordine: Complete, InlineCitation, ContinuationAvailable, follow-up.
  - Il Complete aggiunge `references` e `answerMessageId`; l'Error della quota aggiunge `resetsAt`.
  - Ogni altro evento resta byte-identico.
- **Nessuna migrazione EF:** `dotnet ef migrations has-pending-model-changes` resta pulito dopo A2, B1 e B2.
- **Backend.**
  - Endpoint solo via `IMediator.Send`.
  - Eccezioni `NotFoundException`/`ConflictException`/`AccessDeniedException`/`QuotaExceededException`, mai `InvalidOperationException` per un codice HTTP (#2568).
  - Ogni servizio registrato in DI (#2565).
  - Una fixture per classe solo con almeno due test, e `BeginTestAsync()` per primo (#4050).
  - Nessuna attesa fissa nei test: ci si sincronizza su un osservabile (#3711).
- **Frontend.**
  - Solo token semantici; `SafeImg` per ogni `src` variabile; `MeepleCard` per le entità.
  - Le composizioni stanno in `components/features/<feature>/`, mai alberi `v2/`.
  - react-pdf solo dietro `dynamic(..., { ssr: false })` in `PdfInlineViewer.tsx` (`pnpm lint:ssr-pdf`).
  - Controlli da almeno 44 px.
  - I test React Query usano `makeQueryClient`, con i default di produzione.
- **Una pagina sola per ogni viewport**, senza doppio montaggio mobile/desktop nascosto col CSS.
- **Ordine delle cancellazioni: prima la spazzata e2e (D4), poi ogni cancellazione di produzione (D5–D10).** Il cricchetto di `lint:orphan-testids` e di `lint:blind-tests` è per file. Le baseline scendono e basta.
- **Mutanti solo dopo un commit verificato.** Ogni perturbazione si annulla con `git checkout -- <file>`, poi si tocca il file (`touch`) perché la build incrementale lo ricompili.
- **Prima di rilanciare una suite rossa, se ne salva il log su file.**

## Review Focus

1. **Quando si salva (D1).**
   - Si salva solo con tutte queste condizioni insieme: risposta non vuota, `chatId` del chiamante sullo stesso gioco, thread aperto, richiesta non annullata.
   - Mai su Error, NO_RESULTS, quota, rifiuto del gateway o «Ferma». La rinuncia si salva.
   - → A5 (`RecordAnswerAsync_*`); A6 (`Handle_*_RecordsNothing`, `AStoppedAnswer_IsNotSaved`, `AQuestionStoppedByTheQuota_IsNotSavedInTheThread`, `ARefusal_IsSaved_WithoutReferences`).
2. **«Ferma» da capo a fondo (D6).**
   - Il proxy passa l'annullamento: C8, `passa all'API l'annullamento del browser`.
   - Il client annulla, toglie il turno e restituisce la domanda: C12, `Ferma annulla la richiesta, toglie il turno e restituisce la domanda` e `Ferma durante Continua: resta la risposta salvata, senza Continua`; C19, `Ferma: la risposta e la domanda spariscono, la domanda torna nel campo`.
   - Il server non salva: A6, `AStoppedAnswer_IsNotSaved`.
   - In più la prova sullo stack -sim (D17): dopo «Ferma», `GET /chat-threads/{id}` non ha lo scambio, e `ai_request_logs` ha `Cancelled`.
3. **Riferimenti (D2, D3).**
   - Mai l'id di un documento vettoriale, mai un PDF che chi chiede non vede, nessuno per una rinuncia, al più tre dai passaggi. Il Complete porta esattamente l'insieme salvato, e il client li mostra solo dopo il Complete.
   - → A3 (`AnswerReferencesTests`); A6 (`Handle_References_LeaveOutPdfsTheAskerCannotRead`, `Handle_References_LeaveOutAnIdThatIsNotAPdf`); C16 (`durante la risposta: niente «Nel manuale»…`).
4. **Copyright (D5).**
   - Nessuna chiave `text` sul filo, né nella risposta fresca né in quella dalla cache: A8, `ForClient_Citations_SayWhereButNotWhat` e la caratterizzazione.
   - Nessun testo del manuale a schermo: C9, `le citazioni non entrano nel turno`; C19, `nessun testo del manuale arriva a schermo`.
   - Il matcher e il registro admin hanno ancora il testo: A8, `TheRulebookText_StaysOnTheServer_ForTheMatcherAndTheAdminDrill`.
5. **«Continua».**
   - Il messaggio da prolungare viene dal gettone: il `chatId` del client non conta. Il testo intero coincide con quello a schermo, e un gettone di una risposta non salvata non scrive niente.
   - → A4 (`Whole_*`); A7 (`Continua_ExtendsTheSavedAnswer_InTheSameMessage`, `Continua_WithAnotherThreadAsChatId_ExtendsTheThreadOfTheToken`, `Continua_OfAnAnswerAskedOutsideAThread_SavesNothing`).

---

### Task 0: Mockup della chat e di «Le tue conversazioni» (ADR-077)

**Files:** `admin-mockups/design_files/page-game-chat.html`, `page-game-chat.fidelity.json`.

- [x] Mockup con gli stati da 01 a 12, telefono e desktop, chiaro e scuro, approvato dall'utente il 2026-12-14 (commento su #5367, commit `5b85a4aee4`). La riga dell'indice, le rotte e la storia sono di D14.

## Fase A — backend della chat

### Task A1: Il riferimento al manuale nel messaggio del thread (dominio)

**Files:**
- Create: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Domain/ValueObjects/AnswerReference.cs`
- Modify: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Domain/ValueObjects/ChatMessage.cs` (`References`, `SetReferences`)
- Modify: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Domain/Entities/ChatThread.cs` (`RecordExchange`, `ContinueAnswer`)
- Test: `apps/api/tests/Api.Tests/BoundedContexts/KnowledgeBase/Domain/ValueObjects/AnswerReferenceTests.cs`, `apps/api/tests/Api.Tests/BoundedContexts/KnowledgeBase/Domain/Entities/ChatThreadRecordExchangeTests.cs`

**Interfaces:**
- Consumes: `ChatThread.AddMessage`, `ChatThread.ReplaceAssistantAnswer` (#5231), `ChatMessage.SetAnswerProvenance`.
- Produces:
```csharp
internal sealed record AnswerReference(Guid PdfId, int? Page); // costruttore AnswerReference(Guid pdfId, int? page)
IReadOnlyList<AnswerReference> ChatMessage.References;          // vuota di default
void ChatMessage.SetReferences(IEnumerable<AnswerReference> references);
ChatMessage ChatThread.RecordExchange(string question, DateTime askedAt, string answer, DateTime answeredAt,
    IReadOnlyList<AnswerReference> references, Guid? profileVersionId, string? language); // restituisce la risposta
ChatMessage ChatThread.ContinueAnswer(Guid answerMessageId, string wholeAnswer, IReadOnlyList<AnswerReference> moreReferences);
```

- [ ] **Test che falliscono.** Entrambe le classi con `[Trait("Category", TestCategories.Unit)]` e `[Trait("BoundedContext", "KnowledgeBase")]`.
```csharp
// AnswerReferenceTests
AnEmptyPdfId_IsRefused                   // new AnswerReference(Guid.Empty, 3) → Throw<ValidationException>()
APageBelowOne_IsNoPage(int page)         // [Theory] 0, -1 → Page.Should().BeNull()
TheSamePdfAndPage_AreTheSameReference    // new(PdfA, 14).Should().Be(new(PdfA, 14))
// ChatThreadRecordExchangeTests
RecordExchange_AddsTheQuestionThenTheAnswer
  // RecordExchange("Il faro si attiva subito?", Asked, "No, dal turno dopo.", Answered, [new(PdfA,14)], VersionId, "it")
  // Messages.Count == 2; [0] utente, Content la domanda, Timestamp == Asked, References vuote;
  // risposta BeSameAs(Messages[1]); References.Equal((PdfA,14)); ProfileVersionId == VersionId; Language "it"; LastMessageAt == Answered
RecordExchange_OnAClosedThread_IsAConflict_AndAddsNothing   // CloseThread(); Throw<ConflictException>(); Messages vuoti
SetReferences_KeepsOneOfEachPdfAndPage_InTheirOrder        // [(A,14),(B,null),(A,14),(A,15)] → Equal((A,14),(B,null),(A,15))
SetReferences_OnAQuestion_IsRefused                        // Throw<InvalidOperationException>()
ContinueAnswer_ReplacesTheText_AndAddsOnlyTheNewReferences // dopo [(A,14)]: ContinueAnswer(id, "No, dal turno dopo, poi una volta per round.", [(A,14),(A,15)])
                                                           // → Content quel testo; References.Equal((A,14),(A,15)); Messages.Count 2; stesso Id
ContinueAnswer_OfAMessageNotInTheThread_IsNotFound         // Throw<NotFoundException>()
```
- [ ] **Esecuzione che fallisce:** `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj --filter "FullyQualifiedName~AnswerReferenceTests|FullyQualifiedName~ChatThreadRecordExchangeTests"`. Atteso: non compila (`CS0246` su `AnswerReference`, `CS1061` su `RecordExchange`).
- [ ] **Implementazione.**
  - `AnswerReference`: con `Guid.Empty` lancia `Api.SharedKernel.Domain.Exceptions.ValidationException`; `Page = page is >= 1 ? page : null`.
  - `SetReferences`: solo su una risposta (altrimenti `InvalidOperationException`, come `SetAgentMetadata`); tiene i riferimenti distinti, nell'ordine d'arrivo.
  - `RecordExchange`: su un thread chiuso lancia `ConflictException`; altrimenti due `AddMessage`, e sulla risposta `SetAnswerProvenance` e `SetReferences`.
  - `ContinueAnswer`: `ReplaceAssistantAnswer`, poi `SetReferences(message.References.Concat(more))`.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(kb): riferimenti al manuale nei messaggi del thread (#5367)`
- [ ] **Mutanti.** Ognuno deve far diventare rosso il test indicato:
  - senza il `Distinct` → `SetReferences_KeepsOneOfEachPdfAndPage_InTheirOrder`;
  - senza la normalizzazione della pagina → `APageBelowOne_IsNoPage`;
  - senza il controllo del thread chiuso → `RecordExchange_OnAClosedThread_IsAConflict_AndAddsNothing`.

### Task A2: I riferimenti si salvano col thread e si rileggono

**Files:**
- Modify: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Infrastructure/Persistence/ChatThreadRepository.cs` (`PersistenceChatMessageDto` + `References`; nuovo `PersistenceReferenceDto(Guid PdfId, int? Page)`; `MapToDomain`, `MapToPersistence`)
- Modify: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Application/DTOs/ChatThreadDto.cs` (`ChatMessageDto` + `IReadOnlyList<ChatMessageReferenceDto>? References = null` in coda; nuovo `ChatMessageReferenceDto(Guid PdfId, int? Page)`)
- Modify: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Application/DTOs/ChatMessageDtoMapping.cs`
- Create: `apps/api/tests/Api.Tests/Integration/KnowledgeBase/QaStreamTestKit.cs`
- Modify: `apps/api/tests/Api.Tests/Integration/KnowledgeBase/StreamQaSseContractCharacterizationTests.cs` (usa il kit)
- Test: `apps/api/tests/Api.Tests/BoundedContexts/KnowledgeBase/Application/DTOs/ChatMessageDtoMappingTests.cs`, `apps/api/tests/Api.Tests/Integration/KnowledgeBase/ChatThreadAnswersEndpointTests.cs`

**Interfaces:**
- Consumes: A1.
- Produces:
  - Ogni `ChatMessageDto` porta `references: [{ pdfId: uuid, page: number | null }]`: vale per `GET /chat-threads/{id}`, per `GET /chat-threads?gameId=` e per le scritture che restituiscono il thread.
  - L'array è vuoto per le domande e per le risposte salvate prima di questa tappa.
  - In `MessagesJson` la chiave `References` manca quando è vuota (A-6).
  - `QaStreamTestKit` (`internal static`): le costanti `Question`, `SetupChunkText`, `SetupChunkPage` (3), `ScoringChunkText`, `ScoringChunkPage` (7), e i metodi:
```csharp
Task<(Guid UserId, string Token, Guid GameId)> SeedAskerWithOwnedGameAsync(IServiceProvider services, CancellationToken ct);
Task<Guid> SeedRulebookAsync(IServiceProvider services, Guid gameId, Guid askerId, bool uploadedByAsker, CancellationToken ct);
Task<List<JsonElement>> StreamQaAsync(HttpClient client, string token, object body, bool followUps, CancellationToken ct);
// più Answer, AnswerEndingWith, TypeOf, TypesOf, KeysOf
```

- [ ] **Spostamento senza cambiare comportamento.** Il seed di `InitializeAsync` e gli aiutanti della caratterizzazione passano nel kit, senza toccare un'asserzione. Lancia `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj --filter "FullyQualifiedName~StreamQaSseContractCharacterizationTests"`: verde come prima.
- [ ] **Test che falliscono.**
  - `ChatMessageDtoMappingTests` (Unit).
  - `ChatThreadAnswersEndpointTests`:
    - fixture `IClassFixture<StreamQaSseContractHostFixture>` in `[Collection("Integration-GroupD")]`;
    - Trait `Integration`, `PostgreSQL`, `KnowledgeBase` e `Issue 5367`;
    - in `InitializeAsync`, prima `BeginTestAsync()`, poi `Llm.Reset()`, `Cache.Clear()` e `SeedAskerWithOwnedGameAsync`;
    - aiutante `GetThreadAsync(Guid id)`.
```csharp
ToDto_CarriesTheReferencesOfAnAnswer   // SetReferences([(A,14),(B,null)]) → ToDto(answer).References.Equal(new(A,14), new(B,null))
ToDto_OfAQuestion_HasAnEmptyList       // References NotBeNull().And.BeEmpty()
AnAnswerSavedWithReferences_IsReadBackWithThem
  // nello scope: thread del chiamante, RecordExchange(..., [(pdf,14),(pdf,null)]), AddAsync, SaveChangesAsync
  // messages[0].references length 0; messages[1].references[0] = {pdfId: pdf, page: 14}; [1].page ValueKind Null
AMessageSavedBeforeReferences_IsReadWithNone // MessagesJson scritto a mano senza "References" → ogni references ha lunghezza 0
```
- [ ] **Esecuzione che fallisce:** `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj --filter "FullyQualifiedName~ChatMessageDtoMappingTests|FullyQualifiedName~ChatThreadAnswersEndpointTests"`. Atteso: non compila (`CS1061`: `ChatMessageDto` non ha `References`).
- [ ] **Implementazione.**
  - `MapToPersistence`: la lista vuota diventa `null`, quindi la chiave non si scrive.
  - `MapToDomain`: `SetReferences` solo per una risposta con `References is { Count: > 0 }`, saltando i `PdfId == Guid.Empty`; mai un'eccezione per un riferimento.
  - `ToDto`: mappa la lista.
  - Poi `cd apps/api/src/Api && dotnet ef migrations has-pending-model-changes`: nessuna modifica del modello.
- [ ] **Esecuzione che passa:** stesso comando, più `--filter "FullyQualifiedName~ChatThreadRepository"`, verde.
- [ ] **Commit:** `feat(kb): i riferimenti si salvano e si rileggono col thread (#5367)`

### Task A3: Quali riferimenti porta una risposta

**Files:**
- Create: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Application/Services/Answering/AnswerReferences.cs`
- Test: `apps/api/tests/Api.Tests/BoundedContexts/KnowledgeBase/Application/Services/Answering/AnswerReferencesTests.cs`

**Interfaces:**
- Consumes: `InlineCitationMatch`, `Snippet` (`Api.Models`), `RulebookRefusal.IsRefusal`, A1.
- Produces:
```csharp
internal static class AnswerReferences
{
    internal const int MaxPassageReferences = 3;
    internal static IReadOnlySet<Guid> CandidatePdfIds(IReadOnlyList<InlineCitationMatch> inline, IReadOnlyList<Snippet> passages);
    internal static IReadOnlyList<AnswerReference> Select(
        string answer, IReadOnlyList<InlineCitationMatch> inline, IReadOnlyList<Snippet> passages, IReadOnlySet<Guid> readablePdfIds);
}
```

- [ ] **Test che falliscono** (Unit). Il `source` dei passaggi è `"PDF:{id}"`; le corrispondenze hanno `PdfDocumentId` senza prefisso, come le emette `InlineCitationMatcherService`.
```csharp
Select_UsesTheInlineCitations_InTheOrderTheyAppearInTheAnswer // (B,7)@40, (A,3)@5 → Equal((A,3),(B,7))
Select_WithoutInlineCitations_TakesTheFirstThreeDistinctPassages // (A,3),(A,3),(B,7),(C,1),(D,2) → Equal((A,3),(B,7),(C,1))
Select_KeepsTwoPagesOfTheSamePdf                       // (A,3),(A,4) → Equal((A,3),(A,4))
Select_LeavesOutWhatTheAskerCannotRead                 // readable {A}; (B,7),(A,3) → Equal((A,3))
Select_WhenNoInlineCitationIsReadable_FallsBackToThePassages // inline solo B illeggibile; passaggi (A,3) → Equal((A,3))
Select_ForTheRefusal_IsEmpty                           // answer = RulebookRefusal.TextFor("it") → BeEmpty()
Select_ForABlankAnswer_IsEmpty                         // "  " → BeEmpty()
Select_ASourceThatIsNotAPdfId_IsLeftOut                // "PDF:not-a-guid" e un PdfDocumentId non Guid → BeEmpty()
Select_APassageWithoutAPage_IsAReferenceWithoutAPage   // (A,null) → Equal((A,null))
CandidatePdfIds_AreEveryPdfNamedByTheInlineCitationsAndThePassages // → BeEquivalentTo([A,B,C])
```
- [ ] **Esecuzione che fallisce:** `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj --filter "FullyQualifiedName~AnswerReferencesTests"`. Atteso: `CS0103` su `AnswerReferences`.
- [ ] **Implementazione.** Le regole, in quest'ordine:
  1. una risposta vuota o una rinuncia non porta riferimenti;
  2. le corrispondenze in linea, per `StartOffset`, leggibili e distinte per (pdf, pagina);
  3. se non ne resta nessuna, i passaggi nel loro ordine, leggibili e distinti, al più `MaxPassageReferences`.

  L'id si legge togliendo `"PDF:"`, se c'è, e poi con `Guid.TryParse`.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(kb): quali riferimenti porta una risposta (#5367)`
- [ ] **Mutanti:** `MaxPassageReferences` a 4, oppure senza il controllo della rinuncia, oppure senza il filtro dei leggibili. Ciascuno fa diventare rosso il test della regola tolta.

### Task A4: Il testo intero di una risposta continuata

**Files:**
- Modify: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Application/Services/Answering/ContinuationJoiner.cs`
- Test: `apps/api/tests/Api.Tests/BoundedContexts/KnowledgeBase/Application/Services/Answering/ContinuationJoinerTests.cs`

**Interfaces:**
- Produces: `internal string ContinuationJoiner.Whole`, il testo che il client ha a schermo. È la parte già consegnata, senza la riga incompleta se il raccordo l'ha sostituita, seguita da `Delivered`. Prima lo calcolava `persistContinuedAnswer` (`persistAssistantAnswer.ts:52-64`).

- [ ] **Test che falliscono.** Nell'aiutante `Screen`, dopo l'ultimo `Apply`: `joiner.Whole.Should().Be(result)`, così ogni caso esistente lo verifica. In più:
```csharp
Whole_AfterARewrite_ReplacesTheUnfinishedLine  // "Punteggio finale:\n- **10 punti" + ["- **10 punti** a chi ha più navi."]
                                               // → "Punteggio finale:\n- **10 punti** a chi ha più navi."
Whole_WithoutARewrite_AppendsAfterThePartial   // "First you" + [" shuffle the deck."] → "First you shuffle the deck."
```
- [ ] **Esecuzione che fallisce:** `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj --filter "FullyQualifiedName~ContinuationJoinerTests"`. Atteso: `CS1061` su `Whole`.
- [ ] **Implementazione:** il costruttore conserva `partialAnswer ?? ""`; `Decide` segna se ha sostituito; `Whole => (replaced ? partial[..^_tail.Length] : partial) + Delivered`.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(kb): il testo intero di una risposta continuata (#5367)`

### Task A5: Il registro di domanda e risposta nel thread

**Files:**
- Create: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Application/Services/Answering/ChatAnswerRecorder.cs`: interfaccia, record e implementazione, con `#pragma warning disable MA0048` come gli altri file del passo.
- Modify: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Infrastructure/DependencyInjection/KnowledgeBaseServiceExtensions.cs`: `AddScoped<IChatAnswerRecorder, ChatAnswerRecorder>()` accanto a `IAnswerPipeline` (`:493`).
- Create: `apps/api/tests/Api.Tests/BoundedContexts/KnowledgeBase/Application/Services/Answering/RecordingChatAnswerRecorder.cs`
- Test: `apps/api/tests/Api.Tests/BoundedContexts/KnowledgeBase/Application/Services/Answering/ChatAnswerRecorderTests.cs`

**Interfaces:**
- Consumes: `IChatThreadRepository`, `IUnitOfWork`, `ChatThreadHistoryPolicy.WhyNot`, `ChatThread.GameId` e `ChatThread.LiveSessionId`, A1.
- Produces:
```csharp
internal interface IChatAnswerRecorder
{
    Task<RecordedAnswer?> RecordAnswerAsync(ChatAnswerToRecord answer, CancellationToken cancellationToken);
    Task<RecordedAnswer?> RecordContinuationAsync(ContinuationToRecord continuation, CancellationToken cancellationToken);
}
internal sealed record ChatAnswerToRecord(Guid ThreadId, Guid UserId, Guid GameId, string Question, DateTime AskedAt,
    string Answer, DateTime AnsweredAt, IReadOnlyList<AnswerReference> References, Guid? ProfileVersionId, string? Language);
internal sealed record ContinuationToRecord(Guid ThreadId, Guid UserId, Guid GameId, Guid AnswerMessageId,
    string WholeAnswer, IReadOnlyList<AnswerReference> References);
internal sealed record RecordedAnswer(Guid AnswerMessageId, IReadOnlyList<AnswerReference> References);
// doppio: RecordingChatAnswerRecorder { List<ChatAnswerToRecord> Answers; List<ContinuationToRecord> Continuations; Guid? NextAnswerId }
//   NextAnswerId null (default) → restituisce null; valorizzato → RecordedAnswer(NextAnswerId, References);
//   per una continuazione → RecordedAnswer(c.AnswerMessageId, c.References)
```

- [ ] **Test che falliscono** (Unit). `Mock<IChatThreadRepository>` restituisce un `ChatThread` vero; `Mock<IUnitOfWork>`.
```csharp
RecordAnswerAsync_OnTheAskersThread_SavesQuestionAndAnswer   // AnswerMessageId == saved.Messages[1].Id; 2 messaggi; UpdateAsync e SaveChangesAsync Once
RecordAnswerAsync_OnAThreadOfAnotherUser_SavesNothing        // null; UpdateAsync Never
RecordAnswerAsync_OnAThreadOfAnotherGame_SavesNothing        // null; UpdateAsync Never
RecordAnswerAsync_OnAThreadWithoutAGame_SavesNothing         // thread con gameId null (WhyNot lo lascerebbe passare) → null; UpdateAsync Never
RecordAnswerAsync_OnAnInGameAssistantThread_SavesNothing     // thread con LiveSessionId, anche sullo stesso gioco → null; UpdateAsync Never
RecordAnswerAsync_OnAClosedThread_SavesNothing               // null; UpdateAsync Never
RecordAnswerAsync_OnAThreadThatIsGone_SavesNothing           // GetByIdAsync → null; null
RecordAnswerAsync_WhenTheSaveFails_ReturnsNull               // SaveChangesAsync → DbUpdateException; null, nessuna eccezione
RecordAnswerAsync_WhenCancelled_Throws                       // SaveChangesAsync → OperationCanceledException; ThrowAsync<OperationCanceledException>()
RecordContinuationAsync_ReplacesTheAnswer_AndAddsTheNewReferences // Content == WholeAnswer; References del messaggio vecchi ∪ nuovi; conteggio invariato;
                                                                  // result.References == vecchi ∪ nuovi, in ordine (il Complete della continuazione li porta così)
RecordContinuationAsync_OfAMessageThatIsNotAnAnswerOfTheThread_SavesNothing // id di una domanda, o assente → null; UpdateAsync Never
```
- [ ] **Esecuzione che fallisce:** `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj --filter "FullyQualifiedName~ChatAnswerRecorderTests"`. Atteso: `CS0246` su `IChatAnswerRecorder`.
- [ ] **Implementazione.** Il thread si rilegge con `GetByIdAsync` al momento del salvataggio.
  - Risultato null, con un log `Information`, quando:
    - il thread non c'è;
    - `WhyNot(thread, userId, gameId)` non è null;
    - `thread.GameId != gameId` (un thread senza gioco compreso);
    - `thread.LiveSessionId is not null` (il thread dell'assistente in partita);
    - il thread è chiuso;
    - nel caso della continuazione, il messaggio non è una risposta viva del thread.
  - Altrimenti: metodo di dominio, `UpdateAsync`, `SaveChangesAsync(ct)`.
  - `OperationCanceledException` risale; ogni altra eccezione va in `LogError` e dà null.
  - `RecordedAnswer.References` è l'insieme salvato sul messaggio: per una continuazione, i vecchi più i nuovi.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(kb): il registro di domanda e risposta nel thread (#5367)`
- [ ] **Mutanti:**
  - senza il controllo della policy → rosso `…AnotherUser…`;
  - senza il controllo del gioco del thread → rosso `…WithoutAGame…`;
  - senza il controllo di `LiveSessionId` → rosso `…InGameAssistantThread…`;
  - senza il controllo del thread chiuso → rosso `…ClosedThread…`;
  - una continuazione che restituisce solo i riferimenti nuovi → rosso `RecordContinuationAsync_ReplacesTheAnswer_AndAddsTheNewReferences`.

### Task A6: Il server salva domanda e risposta della chat

**Files:**
- Modify: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Application/Services/Answering/AnswerPipeline.cs`
- Modify: `apps/api/src/Api/Models/Contracts.cs`:
  - `StreamingComplete` riceve due proprietà `init`, `[JsonIgnore(Condition = WhenWritingNull)]`: `Guid? AnswerMessageId` e `IReadOnlyList<StreamingAnswerReference>? References`;
  - nuovo `internal sealed record StreamingAnswerReference(Guid PdfId, int? Page)`.
- Modify: `apps/api/tests/Api.Tests/BoundedContexts/KnowledgeBase/Application/Handlers/StreamQaQueryHandlerTests.cs`: campo `_answerRecorder = new RecordingChatAnswerRecorder()`, passato alle due costruzioni (`:144`, `:2427`).
- Create: `apps/api/tests/Api.Tests/BoundedContexts/KnowledgeBase/Application/Handlers/StreamQaQueryHandlerRecordingTests.cs` (`public partial class StreamQaQueryHandlerTests`)
- Modify: `apps/api/tests/Api.Tests/Integration/KnowledgeBase/StreamQaSseContractCharacterizationTests.cs`, in `ScriptedLlmService`, entrambe azzerate da `Reset()`:
  - `BeforeChunk : Func<int, CancellationToken, Task>?`, atteso prima di ogni chunk;
  - `UserPrompts : IReadOnlyList<string>`, il `userPrompt` di ogni chiamata a `GenerateCompletionStreamAsync`, in ordine.
- Modify: `apps/api/tests/Api.Tests/Integration/KnowledgeBase/ChatThreadAnswersEndpointTests.cs`, `apps/api/tests/Api.Tests/Integration/KnowledgeBase/AnswerQuotaEndpointsIntegrationTests.cs` (`AskAsync` + `Guid? chatId = null`)

**Interfaces:**
- Consumes: A1, A3, A5.
- Produces:
  - Il costruttore di `AnswerPipeline` prende `IChatAnswerRecorder answerRecorder`, prima di `ILogger<AnswerPipeline> logger`.
  - Il Complete (tipo 4) di `POST /api/v1/agents/qa/stream` porta sempre `references: [{ pdfId, page | null }]` su questo percorso (vuoto per una rinuncia), e `answerMessageId: uuid` solo se la risposta è stata salvata.
  - L'ordine degli eventi non cambia.
  - Per il frontend (C4, C9, C12, C16):
    - niente più `addMessage` né `persistAssistantAnswer` per la chat;
    - i riferimenti si leggono da `complete.references`;
    - l'id per la valutazione è `complete.answerMessageId`, che è il `messageId` di `POST /games/{gameId}/knowledge-base/feedback`.

- [ ] **Test che falliscono: unità** (`StreamQaQueryHandlerRecordingTests`). I PDF del doppio si costruiscono con `PdfDocumentBuilder().WithId(id).WithUploadedBy(uid).Build()`, più `MakePublic()` dove serve.
```csharp
Handle_InTheAskersThread_RecordsQuestionAndAnswer
  // NextAnswerId = AnswerId; thread vuoto → un Answers con ThreadId, UserId, Question, Answer "Answer with context",
  // AskedAt == _fakeTimeProvider.GetUtcNow().UtcDateTime, ProfileVersionId == AnswerPipelineTestDoubles.SeedVersionId;
  // CompleteOf(events).AnswerMessageId == AnswerId
Handle_WithoutAThread_RecordsNothing_AndCompleteHasNoMessageId   // Answers vuoto; AnswerMessageId null; References NotBeNull
Handle_WhenTheGatewayRefuses_RecordsNothing                       // chunk con ErrorCode
Handle_WhenNothingIsFound_RecordsNothing                          // ricerca vuota → NO_RESULTS
Handle_WhenTheQuotaIsUsedUp_RecordsNothing                        // APlanWith(used: 3, max: 3)
Handle_WhenTheClientGoesAwayMidAnswer_RecordsNothing              // cts.Cancel() al primo Token
Handle_ACachedAnswerStoppedAtItsLastWord_IsNotRecorded            // dalla cache; cts.Cancel() all'ultimo Token
Handle_ACachedAnswer_IsRecorded_WithTheFirstThreePassages         // 4 passaggi, due sulla stessa pagina → i primi tre distinti
Handle_ARefusal_IsRecorded_WithoutReferences                      // token = RulebookRefusal.TextFor("en") → salvata, References vuote
Handle_References_LeaveOutPdfsTheAskerCannotRead                  // GetByIdsAsync → PDF non pubblici di un altro → References vuote
Handle_References_LeaveOutAnIdThatIsNotAPdf                       // GetByIdsAsync → [] → References vuote
```
- [ ] **Test che falliscono: integrazione.** In `ChatThreadAnswersEndpointTests` il thread nasce con `POST /api/v1/chat-threads {gameId}`.
```csharp
AnAnswerInTheAskersThread_IsSavedWithItsQuestion_AndTheReferencesItUses
  // Answer(SetupChunkText); stream {gameId, query = Question, chatId} → complete.answerMessageId == messages[1].id;
  // complete.references == [{pdfId, page: 3}]; thread: messageCount 2, [0] la domanda, [1] SetupChunkText con [{pdfId, page: 3}]
AnAnswerWithoutInlineCitations_IsSavedWithTheFirstPassages  // Answer("Five.") → references [{p:3},{p:7}] in quest'ordine
ARefusal_IsSaved_WithoutReferences                          // Answer(RulebookRefusal.TextFor("en")) → salvata, references []
AGatewayRefusal_SavesNothing                                // ErrorCode "LLM_BUDGET_EXHAUSTED" → messageCount 0
AStoppedAnswer_IsNotSaved
  // Answer("Each", " player", " draws"); BeforeChunk: i == 1 → Task.Delay(30 s, ct);
  // ResponseHeadersRead, lettura fino al primo Token, Dispose della risposta;
  // (await WaitForRequestLogAsync(userId, "Cancelled", 15 s)).Should().BeTrue(); messageCount 0
AThreadOfAnotherUser_IsNeitherReadNorWritten                // chatId altrui → Complete senza answerMessageId; quel thread a 0
AReplayFromTheCache_IsSavedToo                              // stessa domanda in due thread; la seconda dalla cache → salvata con [{p:3},{p:7}]
TheSecondQuestionOfAThread_SeesTheFirstExchangeOnce          // A-16: due domande con lo stesso chatId, la seconda diversa dalla prima;
  // Llm.UserPrompts[1] contiene una volta la prima domanda, una volta la prima risposta, una volta la seconda domanda
// AnswerQuotaEndpointsIntegrationTests
AQuestionStoppedByTheQuota_IsNotSavedInTheThread            // AlreadyAnsweredTodayAsync(QuestionsADay); AskAsync(chatId) → TIER_LIMIT_EXCEEDED; messageCount 0
```
  `WaitForRequestLogAsync` interroga `db.AiRequestLogs` (`UserId`, `Status`) ogni 100 ms, fino al limite.
- [ ] **Esecuzione che fallisce:** `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj --filter "FullyQualifiedName~StreamQaQueryHandlerTests|FullyQualifiedName~ChatThreadAnswersEndpointTests|FullyQualifiedName~AnswerQuotaEndpointsIntegrationTests"`. Atteso: non compila, il costruttore non accetta `IChatAnswerRecorder`.
- [ ] **Implementazione** in `AnswerPipeline.cs`:
  - `askedAt` si legge in testa a `StreamAsync`.
  - Percorso fresco, dopo la quota: `_citationMatcher.Match`, ora prima del Complete; poi `ReferencesForAsync`; poi il salvataggio. Il Complete porta `{ AnswerMessageId = recorded?.AnswerMessageId, References = … }`; InlineCitation esce dopo, come oggi.
  - Percorso dalla cache: gli stessi due passi, con le corrispondenze vuote.
  - `ReferencesForAsync(answer, inline, passages, userId, ct)`: `CandidatePdfIds`, poi `GetByIdsAsync` se l'insieme non è vuoto, poi il filtro `PdfVisibility.IsVisibleTo(p.IsPublic, p.UploadedByUserId, PdfViewer.Of(userId))`, poi `AnswerReferences.Select`.
  - Si salva solo con `query.ThreadId` presente, `query.Continuation is null`, `answer.Length > 0` e `!cancellationToken.IsCancellationRequested`.
  - La nota di `QaCacheKey` (`:875-878`) si aggiorna (A-16).
- [ ] **Esecuzione che passa:** stesso comando, verde; poi `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj --filter "FullyQualifiedName~StreamQaSseContractCharacterizationTests"` (il compito ne cambia `ScriptedLlmService`), verde; poi `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj --filter "Category=Unit&BoundedContext=KnowledgeBase"`, verde.
- [ ] **Commit:** `feat(kb): il server salva domanda e risposta della chat (#5367)`
- [ ] **Mutanti:**
  - senza la guardia dell'annullamento sul percorso dalla cache → rosso `Handle_ACachedAnswerStoppedAtItsLastWord_IsNotRecorded`;
  - senza `IsVisibleTo` → rosso `Handle_References_LeaveOutPdfsTheAskerCannotRead`;
  - senza la registrazione in DI → rosso `AnAnswerInTheAskersThread_IsSaved…`.

### Task A7: «Continua» prolunga la risposta salvata

**Files:**
- Modify: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Application/Services/Answering/IContinuationTokenStore.cs` (`ContinuationGrant` + `Guid? AnswerMessageId = null` in coda)
- Modify: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Application/Services/Answering/IAnswerPipeline.cs` (`AnswerContinuation(string OriginalQuery, string PartialAnswer, Guid? ThreadId = null, Guid? AnswerMessageId = null)`)
- Modify: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Application/Services/Answering/AnswerPipeline.cs`, `apps/api/src/Api/Routing/AiEndpoints.cs:331`
- Test: `apps/api/tests/Api.Tests/BoundedContexts/KnowledgeBase/Application/Handlers/StreamQaQueryHandlerContinuationTests.cs`, `apps/api/tests/Api.Tests/BoundedContexts/KnowledgeBase/Application/Services/Answering/RedisContinuationTokenStoreTests.cs`, `apps/api/tests/Api.Tests/Integration/KnowledgeBase/ChatThreadAnswersEndpointTests.cs`

**Interfaces:**
- Consumes: A4 (`ContinuationJoiner.Whole`), A5, A6.
- Produces:
  - Il messaggio da prolungare viene dal gettone. Il client manda `{ gameId, query: "", continuationToken }`, e il suo `chatId` non conta.
  - Il Complete della continuazione porta lo stesso `answerMessageId` della risposta tagliata e i riferimenti uniti: quelli della risposta tagliata, poi i nuovi, senza doppioni (`RecordedAnswer.References` di A5).

- [ ] **Test che falliscono.**
```csharp
Handle_ATruncatedAnswerSavedInTheThread_IssuesAGrantWithItsMessageId // NextAnswerId = AnswerId; finish "length" → grant.AnswerMessageId == AnswerId, ThreadId == threadId
Handle_AContinuationOfASavedAnswer_RecordsTheWholeAnswerInTheSameMessage
  // Continuation = new AnswerContinuation(TruncatedQuestion, "First you", threadId, AnswerId); LLM [" shuffle the deck."]
  // un Continuations: AnswerMessageId AnswerId, WholeAnswer "First you shuffle the deck.", ThreadId; Answers vuoto; Complete.AnswerMessageId AnswerId
Handle_AContinuationWithoutASavedAnswer_RecordsNothing   // AnswerMessageId null → Continuations vuoto
ARedeemedGrant_KeepsTheMessageIdOfTheSavedAnswer         // RedisContinuationTokenStoreTests
Continua_ExtendsTheSavedAnswer_InTheSameMessage
  // AnswerEndingWith("length", "Each player", " draws") → M, token; poi Answer(" five cards.") con continuationToken
  // → complete.answerMessageId == M; messageCount 2; messages[1].id == M; content "Each player draws five cards."
Continua_WithAnotherThreadAsChatId_ExtendsTheThreadOfTheToken
  // due thread del chiamante sullo stesso gioco; gettone emesso nel primo (risposta M); continuazione con chatId del secondo
  // → complete.answerMessageId == M; il primo ha content "Each player draws five cards."; il secondo resta com'era
Continua_OfAnAnswerAskedOutsideAThread_SavesNothing      // prima domanda senza chatId → messageCount 0, niente answerMessageId
Continua_CarriesTheOldAndTheNewReferences
  // la risposta tagliata consegna SetupChunkText (complete.references [{p:3}]); la continuazione consegna ScoringChunkText
  // → complete.references == [{p:3},{p:7}], in quest'ordine; messages[1].references uguale
```
  Il test esistente di `StreamQaQueryHandlerContinuationTests.cs:48` resta verde: il doppio, per default, non salva.
- [ ] **Esecuzione che fallisce:** `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj --filter "FullyQualifiedName~StreamQaQueryHandlerTests|FullyQualifiedName~RedisContinuationTokenStoreTests|FullyQualifiedName~ChatThreadAnswersEndpointTests"`. Atteso: `ContinuationGrant` non ha `AnswerMessageId`.
- [ ] **Implementazione.**
  - Il gettone è `new ContinuationGrant(query.UserId, gameGuid, query.ThreadId, query.Query, delivered, recorded?.AnswerMessageId)`.
  - Il ramo della continuazione salva solo con `query.Continuation is { ThreadId: { } t, AnswerMessageId: { } m }` e le guardie di A6, via `RecordContinuationAsync(new ContinuationToRecord(t, query.UserId, gameGuid, m, joiner!.Whole, references))`.
  - Il Complete porta `recorded?.References ?? references`.
  - `AiEndpoints` passa i due id dal gettone riscattato.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(kb): Continua prolunga la risposta salvata nel thread (#5367)`
- [ ] **Mutanti:**
  - il ramo della continuazione prende il thread da `query.ThreadId` invece che dal gettone → rosso `Continua_WithAnotherThreadAsChatId_ExtendsTheThreadOfTheToken`;
  - il Complete della continuazione con i soli riferimenti nuovi (`references` invece di `recorded?.References`) → rosso `Continua_CarriesTheOldAndTheNewReferences`.

### Task A8: Lo stream della chat non manda il testo del manuale (D5)

**Files:**
- Create: `apps/api/src/Api/Routing/QaStreamWire.cs`
- Modify: `apps/api/src/Api/Models/Contracts.cs`:
  - `internal sealed record ClientCitation(string source, int? page, int line, float score)`, con `regions`, `charStart` e `charEnd` come proprietà `init` `[JsonIgnore(WhenWritingNull)]`;
  - `internal sealed record StreamingClientCitations(IReadOnlyList<ClientCitation> citations)`.
- Modify: `apps/api/src/Api/Routing/AiEndpoints.cs`: `ExecuteQaStreamingAsync` serializza `QaStreamWire.ForClient(evt)`; `streamContext.Snippets` legge ancora `evt.Data`.
- Modify: `AnswerPipeline.cs:556-561` (il commento rimanda a `QaStreamWire`)
- Test: `apps/api/tests/Api.Tests/Routing/QaStreamWireTests.cs`, `apps/api/tests/Api.Tests/Integration/KnowledgeBase/StreamQaSseContractCharacterizationTests.cs`

**Interfaces:**
- Produces: `internal static class QaStreamWire { internal static RagStreamingEvent ForClient(RagStreamingEvent evt); }`.
  - Sul filo di `/agents/qa/stream` ogni citazione è `{ source, page, line, score }`, più `regions`, `charStart` e `charEnd` solo per il tier Full. Mai `text`, e mai il `Quote` delle schede meccaniche.
  - Il prompt, il matcher, i follow-up, il registro admin, il live test admin e il KB globale non cambiano.

- [ ] **Test che falliscono.**
```csharp
ForClient_Citations_SayWhereButNotWhat          // KeysOf(c) BeEquivalentTo("source","page","line","score"); GetRawText() NotContain("five cards")
ForClient_Citations_KeepTheRegionsOfTheFullTier // regions/charStart/charEnd ci sono, "text" no
ForClient_AnyOtherEvent_IsTheSameObject         // Token, Complete, Error → BeSameAs(evt)
// caratterizzazione
Citations_HaveTheShapeTheChatReads_WithoutTheRulebookText_AndNoRegionsOnAProtectedRulebook // Contain([source,page,line,score]); NotContain("text")
RepeatedQuestion_…                              // + CitationsOf(replay) AllSatisfy(NotContain("text"))
TheRulebookText_StaysOnTheServer_ForTheMatcherAndTheAdminDrill // InlineCitation presente; AiRequestLogs.ChunksJson contiene SetupChunkText
```
- [ ] **Esecuzione che fallisce:** `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj --filter "FullyQualifiedName~QaStreamWireTests|FullyQualifiedName~StreamQaSseContractCharacterizationTests"`. Atteso: non compila; dopo lo stub, rossi i test su `text`.
- [ ] **Implementazione:** con `evt.Data is StreamingCitations c`, `evt with { Data = new StreamingClientCitations([..]) }`; altrimenti `evt`. È l'unico punto di serializzazione del ciclo.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `fix(kb): lo stream della chat non manda il testo del manuale (#5367)`
- [ ] **Mutante:** `ClientCitation` con un campo `text` copiato → rossa la caratterizzazione.

### Task A9: «Le tue conversazioni»: l'elenco per utente (D9)

**Files:**
- Modify: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Domain/Repositories/IChatThreadRepository.cs` (record `ConversationRow`, metodo `FindConversationsAsync`)
- Modify: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Infrastructure/Persistence/ChatThreadRepository.cs` (implementazione + `internal static string? FirstQuestionOf(string messagesJson)`)
- Create: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Application/Queries/GetMyConversations/GetMyConversationsQuery.cs`, `GetMyConversationsQueryHandler.cs`, `ChatConversationDtos.cs`
- Modify: `apps/api/src/Api/Routing/KnowledgeBaseEndpoints.cs` (in `MapChatHistoryEndpoints`, `:288-303`, la rotta e `HandleGetMyConversations`)
- Modify: `apps/api/tests/Api.Tests/Routing/EndpointContractTests.cs` (`KnownRoutes` + `["GET", "/api/v1/chat-threads/conversations"]`)
- Test: `apps/api/tests/Api.Tests/BoundedContexts/KnowledgeBase/Infrastructure/ChatThreadRepositoryFirstQuestionTests.cs`, `apps/api/tests/Api.Tests/Integration/KnowledgeBase/MyConversationsEndpointTests.cs` (fixture `MyConversationsHostFixture : SharedHostPerTestDatabaseFixture(shared, "chat_conversations")`)

**Interfaces:**
- Consumes:
  - `CoverUrlResolver.ResolveForUserAsync(SharedGameEntity, UserLibraryEntryEntity?, CoverContext.Card, IBlobStorageService)`, come in `GetUserLibraryQueryHandler.cs:166-170`;
  - `GameTintPicker.Effective(TintOverride, TintAuto)`;
  - `GameTint.Terracotta`.
- Produces:
```csharp
internal sealed record ConversationRow(Guid Id, string? Title, DateTime LastMessageAt, Guid? SharedGameId, Guid? PrivateGameId, string? FirstQuestion);
Task<(IReadOnlyList<ConversationRow> Rows, int TotalCount)> FindConversationsAsync(Guid userId, int page, int pageSize, CancellationToken cancellationToken = default);
internal sealed record ChatConversationListDto(IReadOnlyList<ChatConversationDto> Items, int TotalCount, int Page, int PageSize);
internal sealed record ChatConversationDto(Guid Id, string? Title, string? FirstQuestion, DateTime LastMessageAt, ChatConversationGameDto Game);
internal sealed record ChatConversationGameDto(Guid Id, bool IsPrivate, string Title, GameTint Tint, string? CoverUrl);
internal sealed record GetMyConversationsQuery(Guid UserId, int Page, int PageSize) : IQuery<ChatConversationListDto>;
```
  La rotta:
  - `GET /api/v1/chat-threads/conversations?page=&pageSize=`, con `RequireSession`, `WithName("GetMyConversations")`, `WithTags("ChatThreads")`, `Produces<ChatConversationListDto>(200)`;
  - `page` vale almeno 1; `pageSize` sta fra 1 e 100, 50 per default;
  - il segmento letterale precede `{threadId:guid}`, come `/my`.

  Corpo: `{ items: [{ id, title|null, firstQuestion|null, lastMessageAt, game: { id, isPrivate, title, tint, coverUrl|null } }], totalCount, page, pageSize }`. Il titolo da mostrare è `title ?? firstQuestion`.

- [ ] **Test che falliscono.**
```csharp
FirstQuestionOf_IsTheFirstUserMessageNotDeleted   // [utente cancellato, assistente, utente "Q2"] → "Q2"
FirstQuestionOf_AnEmptyThread_IsNull              // "[]" → null
FirstQuestionOf_MalformedJson_IsNull              // "{" → null
Conversations_AreTheCallersThreadsWithMessages_NewestFirst
  // del chiamante: A (catalogo, 2 msg, più vecchio), B (privato, 2 msg, più recente), C vuoto, D con LiveSessionId; E di un altro
  // items.Select(id) Equal(B, A); totalCount 2
ACatalogConversation_CarriesTheGame_AndNoTitleUntilRenamed
  // isPrivate false; title del catalogo; tint "Petrolio" (TintOverride); title null; firstQuestion la prima non cancellata;
  // coverUrl == CoverUrlResolver.ResolveForUserAsync(..., CoverContext.Card, blob) letto nello scope
APrivateConversation_CarriesThePrivateGame_WithTheHouseTint // isPrivate true; "Terracotta"; coverUrl == ThumbnailUrl con ImageUrl null
AConversationOnADeletedGame_IsLeftOut                       // gioco del catalogo IsDeleted, e gioco privato IsDeleted → assenti, totalCount li esclude
AConversationWithOnlyDeletedMessages_IsLeftOut              // RecordExchange, poi ChatThread.DeleteMessage(id, userId) su ogni messaggio, salvati dal repository → assente, totalCount lo esclude
PagesFollowTheOrder                                         // ?page=2&pageSize=1 → [A]; ?pageSize=500 → pageSize 100
```
- [ ] **Esecuzione che fallisce:** `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj --filter "FullyQualifiedName~ChatThreadRepositoryFirstQuestionTests|FullyQualifiedName~MyConversationsEndpointTests|FullyQualifiedName~EndpointContractTests"`. Atteso: non compila; dopo lo stub, 404.
- [ ] **Implementazione.**
  - `FindConversationsAsync`:
    - `AsNoTracking`, con `UserId == userId`, `LiveSessionId == null`, `MessagesJson != "[]"`;
    - almeno un messaggio non cancellato, con un filtro SQL sul testo del JSON: contiene `"IsDeleted":false`, oppure non contiene `"IsDeleted"` (messaggi scritti prima che il DTO di persistenza avesse la chiave). Il filtro sta prima del conteggio e della paginazione, così `totalCount` resta coerente; il test scrive i messaggi dal repository, quindi nel formato vero;
    - il gioco deve esistere: catalogo `!IsDeleted`, oppure privato con `db.PrivateGames.Any(p => p.Id == t.PrivateGameId)`, che col filtro di query esclude i cancellati;
    - `CountAsync`, poi `OrderByDescending(LastMessageAt).ThenBy(Id)` e `Skip`/`Take`;
    - `FirstQuestionOf` in memoria.
  - Il gestore legge in blocco:
    - `SharedGames` con `CoverAssignments`, e le voci di libreria dell'utente;
    - `PrivateGames`.
  - Copertina e tinta:
    - per il catalogo, `CoverUrlResolver` e `GameTintPicker.Effective`;
    - per un privato, `ImageUrl ?? ThumbnailUrl` e `Terracotta`.
  - La rotta passa da `IMediator.Send`.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(kb): l'elenco delle conversazioni col loro gioco (#5367)`
- [ ] **Mutanti:**
  - senza `MessagesJson != "[]"`, oppure senza `LiveSessionId == null` → rosso `Conversations_AreTheCallersThreadsWithMessages_NewestFirst`;
  - senza il filtro dei messaggi cancellati → rosso `AConversationWithOnlyDeletedMessages_IsLeftOut`;
  - il privato accettato senza leggere `PrivateGames` → rosso `AConversationOnADeletedGame_IsLeftOut`.

### Task A10: Al più tre domande dopo la risposta, anche per i giochi privati (D10)

**Files:**
- Create: `apps/api/src/Api/Routing/QaFollowUps.cs`
- Modify: `apps/api/src/Api/Routing/AiEndpoints.cs`: `StartFollowUpGenerationAsync` (`:1052-1087`) riceve `Guid userId`, usa `QaFollowUps.GameTitleAsync` e `MaxQuestions = QaFollowUps.MaxQuestions`.
- Modify: `StreamQaSseContractCharacterizationTests.cs`: `ScriptedLlmService.FollowUps : IReadOnlyList<string>?`. `GenerateJsonAsync<T>` restituisce `new Api.BoundedContexts.KnowledgeBase.Application.Queries.FollowUpQuestionsDto { Questions = [..FollowUps] }` quando `typeof(T)` è quel tipo, col nome completo in entrambi i punti (A-13); `Reset()` la azzera.
- Modify: `QaStreamTestKit.cs` (A2): `SeedAskerWithPrivateGameAsync`, col PDF indicizzato da `PrivateGameKbSeed.IndexPdfAsync` (`Integration/KnowledgeBase/PrivateGameKbSeed.cs:16`).
- Test: `apps/api/tests/Api.Tests/Routing/QaFollowUpsTests.cs`, `ChatThreadAnswersEndpointTests.cs`

**Interfaces:**
- Produces:
```csharp
internal static class QaFollowUps
{
    internal const int MaxQuestions = 3;
    internal static Task<string?> GameTitleAsync(IMediator mediator, Guid gameId, Guid userId, CancellationToken ct);
}
// QaStreamTestKit
Task<(Guid UserId, string Token, Guid PrivateGameId)> SeedAskerWithPrivateGameAsync(IServiceProvider services, CancellationToken ct);
```
  L'evento 8 porta al più tre domande, anche per un gioco privato del chiamante.

- [ ] **Test che falliscono.**
```csharp
GameTitleAsync_ACatalogGame_IsItsTitle             // GetGameByIdQuery → "Coloni"
GameTitleAsync_APrivateGameOfTheAsker_IsItsTitle   // GetGameByIdQuery → null; GetPrivateGameQuery(gameId, userId) → "Draghi di casa"
GameTitleAsync_AGameNobodyFinds_IsNull             // GetPrivateGameQuery lancia NotFoundException → null
GameTitleAsync_APrivateGameOfSomeoneElse_IsNull    // GetPrivateGameQuery lancia ForbiddenException (GetPrivateGameQueryHandler.cs:43) → null
AnAnswer_IsFollowedByAtMostThreeQuestions          // FollowUps = cinque; followUps: true → evento 8, questions.GetArrayLength() == 3
APrivateGameAnswer_IsFollowedByQuestionsToo        // SeedAskerWithPrivateGameAsync; FollowUps = due; followUps: true → evento 8 con quelle due
```
- [ ] **Esecuzione che fallisce:** `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj --filter "FullyQualifiedName~QaFollowUpsTests|FullyQualifiedName~ChatThreadAnswersEndpointTests"`. Atteso: non compila; dopo lo stub, 5 domande per il catalogo e nessun evento 8 per il privato.
- [ ] **Implementazione:** prima `GetGameByIdQuery`; con null, `GetPrivateGameQuery`. `NotFoundException` e `ForbiddenException` danno null. `AiEndpoints` passa `session.Principal!.Subject.Id`.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(kb): tre domande dopo la risposta, anche per i privati (#5367)`
- [ ] **Mutante:** `StartFollowUpGenerationAsync` che usa ancora solo `GetGameByIdQuery` → rosso `APrivateGameAnswer_IsFollowedByQuestionsToo`.

### Task A11: La quota delle domande dice quando riparte (metà server di D15)

**Files:**
- Modify: `apps/api/src/Api/SharedKernel/Services/ITierEnforcementService.cs:44-54` (`TierUsageCheck` + `DateTime? ResetsAt = null` in coda)
- Modify: `apps/api/src/Api/SharedKernel/Services/TierEnforcementService.cs` (`internal static DateTime? WindowEndOf(TierAction action, DateTime utcNow)` accanto a `GetDateBucket`, `:275-291`; `CheckUsageAsync`, `:106-117`)
- Modify: `apps/api/src/Api/BoundedContexts/KnowledgeBase/Application/Services/Answering/AnswerPreconditions.cs` (`AnswerQuota` + `DateTime? ResetsAt = null`; `CheckQuotaAsync` lo copia; `ToStreamingError` lo passa)
- Modify: `apps/api/src/Api/Models/Contracts.cs:236-247` (`StreamingError` + `[property: JsonIgnore(Condition = WhenWritingNull)] DateTime? resetsAt = null` in coda, con il commento #4168)
- Test: `apps/api/tests/Api.Tests/Shared/Services/TierEnforcementServiceTests.cs`, `apps/api/tests/Api.Tests/BoundedContexts/KnowledgeBase/Application/Services/Answering/AnswerPreconditionsTests.cs`, `apps/api/tests/Api.Tests/Integration/KnowledgeBase/AnswerQuotaEndpointsIntegrationTests.cs`

**Interfaces:**
- Produces: l'evento Error `TIER_LIMIT_EXCEEDED` porta `resetsAt`, ISO 8601 UTC con `Z`, cioè la fine del secchio del contatore. Gli altri errori restano byte-identici. Il 403 `tier_limit_exceeded` (`HandleTierLimitExceptionAsync`) non cambia. Lo legge C6.

- [ ] **Test che falliscono.**
```csharp
WindowEndOf_ADailyAction_IsTheNextUtcMidnight        // [Theory] AgentQuery, SessionAgentQuery, UploadSessionPhoto; 2026-12-14T23:59:59Z → 2026-12-15T00:00:00Z
WindowEndOf_AMonthlyAction_IsTheFirstOfTheNextMonth  // UploadPdf, TranslateGamebookParagraph; 2026-12-31T10:00Z → 2027-01-01T00:00Z
WindowEndOf_AWeeklyAction_IsTheNextIsoMonday         // ProposeToSharedCatalog; 2026-12-14T10:00Z (lunedì) e 2026-12-16T12:00Z → 2026-12-21T00:00Z
WindowEndOf_AnActionWithoutADateWindow_IsNull        // un'azione del ramo `_` di GetDateBucket → null
CheckUsageAsync_ALimitedAction_SaysWhenItsWindowEnds // FakeTimeProvider 2026-12-14T15:30Z, fuso locale lontano da UTC (come :425-450) → 2026-12-15T00:00Z, Kind Utc
CheckUsageAsync_AnUnlimitedPlan_HasNoResetTime       // max == int.MaxValue → ResetsAt null
CheckQuotaAsync_CarriesWhenTheCountRestarts          // TierUsageCheck(20, 20, true, At) → quota.ResetsAt == At
ToStreamingError_SaysWhenTheQuotaStartsAgain         // new AnswerQuota(User, 20, 20, true, true, At).ToStreamingError().resetsAt == At
// integrazione
TheQuestionAfterTheLastOfThePlan_IsStoppedInTheStream_WithTheNumbersOfThePlan
  // before/after attorno alla domanda: resetsAt BeOneOf(NextUtcMidnight(before), NextUtcMidnight(after)); GetString() EndWith("Z")
// in un test dello stesso file con un altro Error: data.TryGetProperty("resetsAt", out _) false
```
- [ ] **Esecuzione che fallisce:** `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj --filter "FullyQualifiedName~TierEnforcementServiceTests|FullyQualifiedName~AnswerPreconditionsTests|FullyQualifiedName~AnswerQuotaEndpointsIntegrationTests"`. Atteso: non compila (`WindowEndOf`, `ResetsAt`).
- [ ] **Implementazione.**
  - `WindowEndOf` segue i casi di `GetDateBucket`: giornaliero `utcNow.Date.AddDays(1)`, mensile il primo del mese dopo, settimanale ISO il lunedì dopo alle 00:00. Il ramo `_` dà null. Il risultato ha `DateTimeKind.Utc`.
  - `CheckUsageAsync` mette `ResetsAt` salvo che `max == int.MaxValue`.
- [ ] **Esecuzione che passa:** i filtri di sopra, più `StreamQaSseContractCharacterizationTests`, verdi.
- [ ] **Commit:** `feat(kb): la quota delle domande dice quando riparte (#5367)`
- [ ] **Mutante:** `AddDays(1)` sull'istante invece che sulla data → rossa la riga delle 23:59:59.

## Fase B — fuori dalla chat

### Task B1: `NoText`, il PDF pronto da cui non si è ricavato testo (#5363)

Backend e web vanno nello stesso commit (K3).

**Files:**
- Modify: `apps/api/src/Api/BoundedContexts/DocumentProcessing/Application/DTOs/PdfViewerAnswers.cs`: aggiunge `NoText` fra `NotYet` e `Never`, con il suo XML doc. Il doc di `NotYet` non elenca più «`Ready` senza indice».
- Modify: `apps/api/src/Api/BoundedContexts/DocumentProcessing/Application/DTOs/PdfDocumentDto.cs:10` (commento a quattro valori)
- Modify: `apps/api/src/Api/Infrastructure/Persistence/KbIndex.cs` (`public const string BeingWrittenStatus = "processing";`)
- Modify: `apps/api/src/Api/BoundedContexts/DocumentProcessing/Domain/Repositories/IPdfDocumentRepository.cs`, `.../Infrastructure/Persistence/PdfDocumentRepository.cs`
- Modify: `apps/api/tests/Api.Tests/Integration/DocumentProcessing/UploadPdfExtractionPersistenceIntegrationTests.cs`: il doppio `GatedPdfDocumentRepository` (`:952`) implementa l'interfaccia membro per membro, quindi riceve la delega `FindIdsWithIndexBeingWrittenAsync(...) => inner.FindIdsWithIndexBeingWrittenAsync(...)`. Senza, l'intero progetto di test non compila (`CS0535`). Gli implementatori si contano con `git grep -nE ":\s*IPdfDocumentRepository|, IPdfDocumentRepository" -- apps/api`.
- Modify: `apps/api/src/Api/BoundedContexts/DocumentProcessing/Application/Queries/GetPdfDocumentsByGameQueryHandler.cs` (`ToDtosAsync`, `AnswersOf`, il commento della regola `:74-114`)
- Modify: `apps/web/src/lib/api/schemas/pdf.schemas.ts:60-65`; `apps/web/src/components/features/game-page/GamePageSections/RulesDocumentsSection.tsx`: etichetta, riga di spiegazione e commento di testa `:3-23`. Sparisce il «Limite (revisione di F6)» sul `Ready`.
- Test: `apps/api/tests/Api.Tests/BoundedContexts/DocumentProcessing/Endpoints/GamePdfsViewerAnswersEndpointTests.cs`, `apps/api/tests/Api.Tests/BoundedContexts/DocumentProcessing/Application/Handlers/GetPdfDocumentsByGameQueryHandlerTests.cs`, `apps/web/src/lib/api/schemas/__tests__/pdf.schemas.test.ts`, `apps/web/src/components/features/game-page/GamePageSections/__tests__/RulesDocumentsSection.test.tsx`

**Interfaces:**
- Consumes: `FindIdsWithSearchableIndexAsync`, invariato; `VectorDocumentEntity.IndexingStatus`, dove `"processing"` è l'indice in scrittura (`IndexPdfCommandHandler.cs:312,352`).
- Produces:
  - `PdfViewerAnswers.NoText`, serializzato `"NoText"` in `viewerAnswers` di `GET /api/v1/games/{id}/pdfs`;
  - `Task<IReadOnlySet<Guid>> IPdfDocumentRepository.FindIdsWithIndexBeingWrittenAsync(IEnumerable<Guid> pdfIds, CancellationToken cancellationToken = default)`;
  - sul web `viewerAnswers: 'Read' | 'NotYet' | 'NoText' | 'Never' | undefined`.
- Regola (B-1, B-2), nell'ordine:
  1. `Never` come oggi;
  2. `Read` come oggi;
  3. `NoText` se il PDF è `Ready` e il suo indice non è in scrittura;
  4. altrimenti `NotYet`.

- [ ] **Decisione già presa:** il punto 4 del «Da verificare» è deciso (2026-12-14): tutti e quattro i casi in `NoText`, come qui sotto.
- [ ] **Test d'integrazione che fallisce.** `private const string NoText = "NoText";`. Righe della teoria `ForADeclaredOwner_EachPdfSaysWhetherTheirAnswersReadIt_WillReadIt_OrNever`:
```
[InlineData(Uploader.Other, true, "Ready", null, 0, true, NoText)]                     // Ready, nessun indice (era NotYet)
[InlineData(Uploader.Other, true, "Ready", KbIndex.CompletedStatus, 0, true, NoText)]  // indice vuoto (era NotYet)
[InlineData(Uploader.Other, true, "Ready", "pending", 0, true, NoText)]                // pending orfano (#4725) — «Da verificare» 4
[InlineData(Uploader.Other, true, "Ready", "failed", 3, true, NoText)]                 // rielaborazione fallita — «Da verificare» 4
[InlineData(Uploader.Me, false, "Ready", null, 0, true, NoText)]                       // mio, nessun indice
[InlineData(Uploader.Other, true, "Ready", "processing", 3, true, NotYet)]             // indice in scrittura
[InlineData(Uploader.Other, true, "Failed", null, 0, true, NotYet)]                    // fallito
[InlineData(Uploader.Other, false, "Ready", null, 0, true, Never)]                     // privato di un altro
[InlineData(Uploader.Other, true, "Ready", null, 0, false, Never)]                     // tolto dalle risposte
```
  L'asserzione della fascia resta: `BandIndexedCountAsync(_gameId, _myToken) == ReadCount(pdfs)`. In `ForTheOwnerOfAPrivateGame_EachPdfSaysWhetherTheirAnswersReadIt` si aggiunge un `Ready` senza indice → `NoText`.
- [ ] **Esecuzione che fallisce:** `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj -c Release --filter "FullyQualifiedName~GamePdfsViewerAnswersEndpointTests"`. Atteso: rosse le righe `NoText` e il test del privato, con `"NoText" … but … "NotYet"`.
- [ ] **Test unit che falliscono** (`GetPdfDocumentsByGameQueryHandlerTests`). Default del mock: `FindIdsWithIndexBeingWrittenAsync` → `new HashSet<Guid>()`.
  - `Handle_ADeclaredOwner_GetsForEachPdf…`: `readyWithoutIndex` → `NoText`, e `Verify(... ids.SequenceEqual(new[] { readyWithoutIndex.Id }) ..., Times.Once)`.
  - Nuovi:
    - `Handle_AReadyPdfWhoseIndexIsBeingWritten_IsNotYet`;
    - `Handle_NeverComesBeforeNoText`;
    - `Handle_WithNoReadyPdfLackingAnIndex_DoesNotAskWhichIndexesAreBeingWritten` (`Times.Never`).
  - `Handle_ARequesterWhoMayNotAskAboutTheGame_…` e `Handle_NobodyAsking_…`: `Times.Never` anche sul metodo nuovo.
  - `…_AndGetsTheThreeValues` diventa `…_AndGetsTheFourValues`.
- [ ] **Esecuzione che fallisce:** `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj -c Release --filter "FullyQualifiedName~GetPdfDocumentsByGameQueryHandlerTests"`. Atteso: `CS0117` (`NoText`) e `CS1061` (`FindIdsWithIndexBeingWrittenAsync`). Dopo lo stub nell'interfaccia, nel repository e nel doppio `GatedPdfDocumentRepository`, l'unico rosso atteso è nei test di B1.
- [ ] **Test web che falliscono.**
```ts
it.each(['Read', 'NotYet', 'NoText', 'Never'] as const)('legge «%s»', …)            // pdf.schemas.test.ts
it('un PDF da cui non si è ricavato testo dice «nessun testo letto», e che le risposte non lo leggono', …)
   // labelsOf('NoText') == EVERY_STATE.map(s => `${s}.pdfnessun testo lettoIl PDF c'è, ma non ne abbiamo ricavato testo: le risposte non lo leggono.`)
it('la spiegazione c’è solo per il PDF senza testo', …) // con un NoText e un NotYet → getAllByText(spiegazione).length === 1
// il test NotYet resta: 'Ready.pdfin attesa'
```
- [ ] **Esecuzione che fallisce:** `cd apps/web && pnpm vitest run src/lib/api/schemas/__tests__/pdf.schemas.test.ts src/components/features/game-page/GamePageSections/__tests__/RulesDocumentsSection.test.tsx`. Atteso: rossi `legge «NoText»` (`invalid_enum_value`) e i due test nuovi.
- [ ] **Implementazione.**
  - Il repository filtra su `idList.Contains(v.PdfDocumentId) && v.IndexingStatus == KbIndex.BeingWrittenStatus`; con una lista vuota restituisce un insieme vuoto senza query.
  - I candidati sono `mayAsk && visible && doc.IsActiveForRag && !searchable.Contains(doc.Id) && doc.ProcessingState == Ready`, e il metodo nuovo si chiama solo se ce n'è almeno uno.
  - `private static PdfViewerAnswers AnswersOf(bool mayAsk, bool visible, bool isActiveForRag, bool hasSearchableIndex, bool processingIsDone, bool indexIsBeingWritten)`.
  - Web: `const NO_TEXT_READ = 'nessun testo letto';` e la riga `<span className="block text-muted-foreground">` col testo del mockup (:1599). «Carica PDF» resta con la regola di oggi.
- [ ] **Esecuzione che passa:** i due `dotnet test` e il `pnpm vitest run`, verdi.
- [ ] **Commit:** `feat(pdfs): NoText per il PDF senza testo letto (#5363, #5367)`
- [ ] **Mutanti.** Ciascuno fa fallire un test:
  - senza `ProcessingState == Ready` → la riga «fallito»;
  - senza `!indexIsBeingWritten` → la riga «in scrittura»;
  - `NoText` prima di `Never` → la riga «privato di un altro»;
  - la query sempre chiamata → `…DoesNotAskWhichIndexesAreBeingWritten`.

### Task B2: La quota delle partite su `POST /api/v1/game-sessions` (#5362)

Prima il test d'integrazione che legge lo stato, poi la mappatura, poi l'OpenAPI. Un commit solo.

**Files:**
- Create: `apps/api/tests/Api.Tests/BoundedContexts/SessionTracking/Endpoints/CreateSessionQuotaIntegrationTests.cs`.
  - Fixture `CreateSessionQuotaHostFixture(SharedTestcontainersFixture shared) : SharedHostPerTestDatabaseFixture(shared, "session_quota")`.
  - `ConfigureHost` registra `AlwaysReadyKbReadinessHandler`, come `CreateSessionAttachToGameNightAccessIntegrationTests.cs:33-38`.
  - `[Collection("Integration-GroupC")]`; Trait `Integration`, `PostgreSQL`, `SessionTracking`, `Issue=5362`.
- Create: `apps/api/tests/Api.Tests/BoundedContexts/SessionTracking/Domain/SessionQuotaExceededExceptionTests.cs`
- Modify: `apps/api/src/Api/BoundedContexts/SessionTracking/Domain/Exceptions/SessionQuotaExceededException.cs` (base `QuotaExceededException`)
- Modify: `apps/api/src/Api/Routing/SessionTracking/SessionCommandEndpoints.cs:95-103` (commento della 400, `.Produces(422)`)
- Modify: `apps/api/src/Api/BoundedContexts/GameManagement/Application/Commands/GameNights/AttachGamebookCampaignToGameNightCommandHandler.cs:169-170` (solo il commento)
- Modify: `apps/api/tests/Api.Tests/Middleware/ApiExceptionHandlerMiddlewareTests.cs` (caso accanto a `:259`)
- Modify: `docs/for-claude/architecture/adr/adr-009-centralized-error-handling.md` (nota «2026-12-14, #5362» sotto quella del 2026-12-12, `:142`)

**Interfaces:**
- Consumes: `QuotaExceededException(string quotaType, string message)` e `(…, Exception innerException)`. Il middleware li traduce in 400 `quota_exceeded`.
- Produces:
  - `public class SessionQuotaExceededException : QuotaExceededException`, con `QuotaType == "SessionQuota"` (come `LifecycleCommandHandlers.cs:73`), e costruttori e proprietà (`CurrentCount`, `MaxAllowed`) invariati;
  - oltre la quota, `POST /game-sessions` e `POST /gamebook/campaigns` rispondono `400 {"error":"quota_exceeded","message":"Concurrent session limit reached …"}`;
  - l'OpenAPI di `POST /game-sessions` dichiara 400 e 422.

- [ ] **Test d'integrazione che fallisce.** `PostAdHocAsync(token)` manda `{ gameId, sessionType = "Generic", participants = [{ displayName = "Chi crea", isOwner = true }] }`. L'utente Free ha un limite di 3 (`SessionQuotaService.cs:19`).
```
CreateSession_OverTheTrackingQuota_Is400QuotaExceeded_AndCreatesNothing
  tre PostAdHocAsync → Created; la quarta → BadRequest; error "quota_exceeded"; message StartsWith "Concurrent session limit reached";
  SessionTrackingSessions(UserId == me) == 3; GameNightEvents(OrganizerId == me) == 3
CreateGamebookCampaign_OverTheTrackingQuota_Is400QuotaExceeded_AndLeavesNoCampaign
  tre ad-hoc; POST /gamebook/campaigns → BadRequest "quota_exceeded"; GamebookCampaignSessions(OwnerUserId == me) == 0; sessioni 3
TheEndpoint_DeclaresTheQuotaAndTheRulesNotReady
  IProducesResponseTypeMetadata di POST /api/v1/game-sessions contiene 400 e 422 (forma di CreateSessionAttachToGameNightAccessIntegrationTests.cs:217-235)
```
- [ ] **Esecuzione che fallisce:** `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj -c Release --filter "FullyQualifiedName~CreateSessionQuotaIntegrationTests"`. Atteso: i due test HTTP danno `… BadRequest {400}, but found InternalServerError {500}`; quello dei metadati è rosso per la 422. **Se lo stato letto non è 500, la premessa di #5362 cade:** ci si ferma, lo si scrive nella issue e nella PR, e resta solo l'OpenAPI.
- [ ] **Test unit che falliscono.**
  - `IsTheSessionQuota_NotAnInvalidOperation`: `BeAssignableTo<QuotaExceededException>()`, `QuotaType "SessionQuota"`, `NotBeAssignableTo<InvalidOperationException>()`, `CurrentCount 3`, `MaxAllowed 3`, `Message "m"`.
  - `…WithInner_KeepsTheInnerException`.
  - `InvokeAsync_SessionQuotaExceededException_Returns400WithTheQuotaCode`.
- [ ] **Esecuzione che fallisce:** `dotnet test … --filter "FullyQualifiedName~SessionQuotaExceededExceptionTests|FullyQualifiedName~ApiExceptionHandlerMiddlewareTests"`. Atteso: `CS1061` (`QuotaType`).
- [ ] **Implementazione.**
  - I costruttori diventano `: base("SessionQuota", message[, inner])`.
  - Sull'endpoint, `.Produces(400)` col commento su `quota_exceeded` e `.Produces(422)` per `kb_not_ready`.
  - I catch delle serate restano: lo specifico prima del generico, quindi il loro 409 non cambia.
  - La nota in ADR-009.
- [ ] **Esecuzione che passa:** verdi `CreateSessionQuotaIntegrationTests`, `SessionQuotaExceededExceptionTests`, `ApiExceptionHandlerMiddlewareTests`, `CreateSessionCommandHandlerTests`, `StartGameNightSessionLiveGameBridgeTests`, `AttachGamebookCampaignToGameNightCommandHandlerTests` e `CreateSessionAttachToGameNightAccessIntegrationTests`.
- [ ] **Commit:** `fix(sessions): quota di POST /game-sessions a 400 (#5362, #5367)`
- [ ] **Mutanti:**
  - di nuovo `: InvalidOperationException` → rossi i test HTTP e quello di dominio;
  - senza `.Produces(422)` → rosso il test dei metadati.

## Fase C — la chat nel frontend

Comandi da `apps/web`, in Git Bash: le fasi C e D usano graffe, glob, `$(…)`, `"$TEMP/…"` e `TZ=…` in testa al comando, che PowerShell non espande. `GC` = `apps/web/src/components/features/game-chat`. I file nuovi di `GC` hanno nomi diversi da quelli che se ne vanno in D6.

### Task C1: Gli indirizzi della chat del gioco

**Files:**
- Create: `apps/web/src/lib/chat/game-chat-href.ts`
- Test: `apps/web/src/lib/chat/__tests__/game-chat-href.test.ts`

**Interfaces:**
- Consumes: `ChatThreadDto` (`lib/api/schemas/chat.schemas.ts:68-80`).
- Produces (K4):
```ts
export interface ChatGameRef { readonly kind: 'catalog' | 'private'; readonly id: string }
export type GameChatHrefOptions = { readonly thread: string } | { readonly fresh: true };
export const CHAT_THREAD_PARAM = 'thread';
export const CHAT_NEW_PARAM = 'new';
export function gamePageHref(game: ChatGameRef): string;  // /library/{id} | /library/private/{id}
export function gameChatHref(game: ChatGameRef, options?: GameChatHrefOptions): string;
export function threadChatHref(thread: Pick<ChatThreadDto, 'id' | 'gameId' | 'privateGameId'>): string | null;
export type ThreadSelection = { readonly kind: 'latest' } | { readonly kind: 'thread'; readonly id: string } | { readonly kind: 'new' };
export function threadSelectionFromParams(params: { get(name: string): string | null } | null): ThreadSelection;
```

- [ ] **Test che falliscono:**
```ts
expect(gameChatHref({ kind: 'catalog', id: 'g1' })).toBe('/library/g1/agent');
expect(gameChatHref({ kind: 'private', id: 'p1' })).toBe('/library/private/p1/agent');
expect(gameChatHref({ kind: 'catalog', id: 'g1' }, { thread: 'a b' })).toBe('/library/g1/agent?thread=a%20b');
expect(gameChatHref({ kind: 'private', id: 'p1' }, { fresh: true })).toBe('/library/private/p1/agent?new=1');
expect(gameChatHref({ kind: 'catalog', id: '../admin' })).toBe('/library/..%2Fadmin/agent');
expect(gamePageHref({ kind: 'private', id: 'p1' })).toBe('/library/private/p1');
expect(threadChatHref({ id: 't1', gameId: 'p1', privateGameId: 'p1' })).toBe('/library/private/p1/agent?thread=t1');
expect(threadChatHref({ id: 't1', gameId: 'g1', privateGameId: null })).toBe('/library/g1/agent?thread=t1');
expect(threadChatHref({ id: 't1', gameId: 'g1' })).toBe('/library/g1/agent?thread=t1');
expect(threadChatHref({ id: 't1', gameId: null, privateGameId: null })).toBeNull();
expect(threadSelectionFromParams(params('thread=t1'))).toEqual({ kind: 'thread', id: 't1' });
expect(threadSelectionFromParams(params('new=1'))).toEqual({ kind: 'new' });
expect(threadSelectionFromParams(params('thread=t1&new=1'))).toEqual({ kind: 'thread', id: 't1' });
expect(threadSelectionFromParams(params('thread='))).toEqual({ kind: 'latest' });
expect(threadSelectionFromParams(null)).toEqual({ kind: 'latest' });
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/lib/chat/__tests__/game-chat-href.test.ts`. Atteso: il modulo non esiste.
- [ ] **Implementazione:** le firme sopra. `privateGameId` vince su `gameId`; l'id si codifica con `encodeURIComponent`.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(web): indirizzi della chat del gioco (#5367)`

### Task C2: Rinomina e cancella una conversazione, condivisi da chat ed elenco

**Files:**
- Create: `apps/web/src/lib/chat/conversation-title.ts` (K11), `apps/web/src/hooks/queries/chatThreadKeys.ts`, `apps/web/src/hooks/queries/useConversationMutations.ts`, `apps/web/src/components/features/conversations/ConversationRenameDialog.tsx`, `apps/web/src/components/features/conversations/ConversationDeleteDialog.tsx`
- Test: `apps/web/src/lib/chat/__tests__/conversation-title.test.ts`, `apps/web/src/hooks/queries/__tests__/useConversationMutations.test.tsx`, `apps/web/src/components/features/conversations/__tests__/ConversationRenameDialog.test.tsx`, `apps/web/src/components/features/conversations/__tests__/ConversationDeleteDialog.test.tsx`

**Interfaces:**
- Consumes: `api.chat.updateThreadTitle`, `api.chat.deleteThread` (`chatClient.ts:183-193`); `gameChatThreadsKey` (`useGameQuestions.ts:38`); `GameTintScope`; `Btn`.
- Produces (K5):
```ts
export const chatThreadKeys = { all: ['chat-threads'] as const, detail: (id: string) => ['chat-threads', 'detail', id] as const };
export const conversationsKeys = { all: ['chat-conversations'] as const, list: () => ['chat-conversations', 'list'] as const };
// lib/chat/conversation-title.ts (K11)
export const NEW_CONVERSATION_TITLE = 'Nuova conversazione';
export function conversationTitle(c: { readonly title: string | null; readonly firstQuestion: string | null }): string;
  // il titolo dato con Rinomina, altrimenti la prima domanda, altrimenti NEW_CONVERSATION_TITLE; i valori di soli spazi non contano
// useConversationMutations.ts
export function titleToSave(input: string, firstQuestion: string | null): string; // '' solo se input e prima domanda sono vuoti
export function useRenameConversation(): UseMutationResult<ChatThreadDto, Error, { threadId: string; title: string; firstQuestion: string | null }>;
  // nel dettaglio in cache, se c'è, fonde solo il titolo: stile e messaggi restano quelli della cache
export function useDeleteConversation(): UseMutationResult<void, Error, { threadId: string }>;
export interface ConversationRenameDialogProps { readonly open: boolean; readonly onOpenChange: (open: boolean) => void; readonly threadId: string;
  readonly currentTitle: string; readonly firstQuestion: string | null; readonly tint?: GameTint | null; readonly onRenamed?: (title: string) => void;
  readonly returnFocus?: () => HTMLElement | null }
export interface ConversationDeleteDialogProps { readonly open: boolean; readonly onOpenChange: (open: boolean) => void; readonly threadId: string;
  readonly title: string; readonly gameName: string; readonly onDeleted?: () => void; readonly returnFocus?: () => HTMLElement | null }
// returnFocus: dove torna il fuoco alla chiusura, chiesto in quel momento (ConversationDialogShell). Le finestre si aprono
// da una voce di menu, senza Dialog.Trigger, e Radix da solo lascerebbe il fuoco sul body
```

- [ ] **Test che falliscono.** `QueryClient` di `makeQueryClient`.
```ts
expect(titleToSave('  Il faro  ', 'q')).toBe('Il faro');
expect(titleToSave('   ', ' Quante carte? ')).toBe('Quante carte?');
expect(titleToSave('x'.repeat(250), 'q')).toHaveLength(200);
expect(titleToSave('  ', null)).toBe('');
// conversation-title.test.ts
expect(conversationTitle({ title: 'Il faro e la stiva', firstQuestion: 'Q' })).toBe('Il faro e la stiva');
expect(conversationTitle({ title: '   ', firstQuestion: ' Quante carte? ' })).toBe('Quante carte?');
expect(conversationTitle({ title: null, firstQuestion: null })).toBe('Nuova conversazione');
it('rinomina: PATCH col titolo da salvare, il dettaglio in cache, poi invalida elenco e «Le tue domande»')
   // updateThreadTitle('t1','Il faro'); getQueryData(chatThreadKeys.detail('t1')).title === 'Il faro';
   // invalidateQueries({queryKey:['chat-conversations']}) e ({queryKey:['game-chat-threads']})
it('cancella: DELETE, il dettaglio tolto dalla cache, le stesse due invalidazioni')
it('«Rinomina la conversazione» con «Senza un titolo, vale la prima domanda.»')
it('il campo parte dal titolo di oggi; «Salva» manda il titolo, chiude, onRenamed("Il faro")')
it('«Salva» spento finché il titolo da salvare è quello di oggi, e durante la richiesta')
it('senza titolo e senza prima domanda «Salva» resta spento')                // firstQuestion null, campo vuoto → disabled; nessuna PATCH
it('«Annulla» chiude senza richieste')
it('errore: role=alert «Non è stato possibile salvare il titolo. Riprova.», il dialogo resta aperto')
it('«Cancellare «Il faro e la stiva»?» e «La conversazione su Porto Ventoso sparisce, con tutte le risposte. Non si può annullare.»')
it('«Cancella» manda una DELETE, chiude, onDeleted; «Annulla» non manda niente')
it('errore: role=alert «Non è stato possibile cancellare la conversazione. Riprova.», resta aperto')
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/lib/chat/__tests__/conversation-title.test.ts src/hooks/queries/__tests__/useConversationMutations.test.tsx src/components/features/conversations`. Atteso: rosso.
- [ ] **Implementazione.**
  - Un solo Radix Dialog per finestra: dal basso su telefono, al centro da `lg`, un montaggio a ogni larghezza, come `WhoPlaysSheet.tsx:15,168-207`.
  - I testi vengono dal mockup (:644-652, :716-724, :1508-1520).
  - «Cancella» è distruttivo; «Salva» prende la tinta solo se arriva `tint`.
  - Il PATCH non parte mai con un titolo vuoto (`ChatThread.cs:261-264`): con `titleToSave` vuoto «Salva» resta spento.
  - `conversationTitle` è una funzione pura, senza dipendenze dal client.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(web): rinomina e cancella una conversazione (#5367)`

### Task C3: I riferimenti nei messaggi del thread, l'elenco per gioco validato, lo stile alla creazione

**Files:**
- Modify: `apps/web/src/lib/api/schemas/chat.schemas.ts` (`ManualReferenceSchema`; campo `references` in `ChatThreadMessageDtoSchema` prima della `.transform` di `:52-55`)
- Modify: `apps/web/src/lib/api/clients/chatClient.ts`:
  - `CreateChatThreadRequest.agentType?: AnswerIntent | null`;
  - `getThreadsByGame` (`:141-146`) passa a `httpClient.get` lo schema `z.object({ threads: z.array(ChatThreadDtoSchema), count: z.number() })`. Oggi non valida niente (`httpClient.ts:133`), quindi un thread arrivato da lì ha i messaggi con `id` e senza `backendMessageId`, e i riferimenti grezzi.
- Test: `apps/web/src/lib/api/schemas/__tests__/chat-thread-message-references.test.ts`, `apps/web/src/lib/api/clients/__tests__/chatClient-threads.test.ts`

**Interfaces:**
- Consumes: A2 (`references` nel DTO del messaggio); `POST /chat-threads` con `agentType` e con un id privato in `gameId` (C-2).
- Produces:
```ts
export const ManualReferenceSchema; // z.object({ pdfId: z.string().uuid(), page: z.number().int().positive().nullable() })
export type ManualReference = { readonly pdfId: string; readonly page: number | null };
// ChatThreadMessageDto.references: ManualReference[], sempre un array dopo il parse
// getThreadsByGame(gameId): Promise<ChatThreadDto[]>, ora validato: ogni messaggio ha backendMessageId (K10)
```

- [ ] **Test che falliscono:**
```ts
it('legge i riferimenti di una risposta')                    // [{UUID_A,14},{UUID_B,null}] → toEqual(stesso)
it('un messaggio senza il campo, o col campo null, ha riferimenti vuoti') // → toEqual([])
it('scarta un riferimento rotto e tiene gli altri')           // [{ 'vec-1', 3 }, { UUID_A, 0 }, { UUID_B, 2 }] → [{ UUID_B, 2 }]; success true
it('createThread manda il gioco e lo stile')                  // post('/api/v1/chat-threads', { gameId: G, agentType: 'tutor' }, ChatThreadDtoSchema)
it('getThreadsByGame valida i thread: l’id del messaggio è backendMessageId, i riferimenti filtrati')
   // get('/api/v1/chat-threads?gameId=G', schema) → threads[0].messages[1].backendMessageId === UUID_M; references [{ UUID_B, 2 }]
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/lib/api/schemas/__tests__/chat-thread-message-references.test.ts src/lib/api/clients/__tests__/chatClient-threads.test.ts`. Atteso: i casi dello schema e di `getThreadsByGame` rossi; il caso di `createThread` rosso in `pnpm typecheck`.
- [ ] **Implementazione:** `references` è un array opzionale, o `null`, di elementi qualunque, che a parse finito diventa la lista dei soli elementi validi. Un riferimento rotto non fa fallire il thread.
- [ ] **Esecuzione che passa:** stesso comando, più `pnpm exec vitest run src/hooks/queries src/components/features/game-page src/components/library`, cioè gli altri lettori dell'elenco: `useGameQuestions`, e `useGameChat` e `ChatDrawerSheet` che restano vivi fino a D6 e D10. Dopo questo compito i messaggi validati non hanno più `id`, ma `backendMessageId`. Un rosso nei test di `useGameChat` o di `ChatDrawerSheet` si corregge nel test, perché il componente se ne va. Poi `pnpm typecheck`.
- [ ] **Commit:** `feat(web): riferimenti al manuale nei messaggi del thread (#5367)`

### Task C4: Il client dello stream: parser fissato e decodifica degli eventi

**Files:**
- Create: `apps/web/src/lib/chat/qa-stream-events.ts`
- Modify: `apps/web/src/lib/api/clients/chatClient.ts`: solo la JSDoc di `qaStream` (`:420-426`), che oggi promette un Complete con `answer`, `snippets` e `followUpQuestions`.
- Test: `apps/web/src/lib/api/clients/__tests__/chatClient.qaStream.test.ts` (nuovo `describe` «qaStream — parser SSE»), `apps/web/src/lib/chat/__tests__/qa-stream-events.test.ts`

**Interfaces:**
- Consumes: `qaStream(request, signal?)` e `QA_EVENT_TYPES` (`chatClient.ts:373-437`), invariati; C3 (`ManualReferenceSchema`); A6 (forma del Complete).
- Produces:
```ts
export function qaTokenOf(data: unknown): string;
export interface QaStreamError { readonly code: string | null; readonly message: string | null }
export function qaErrorOf(data: unknown): QaStreamError;
export const FOLLOW_UPS_MAX = 3;
export function qaFollowUpsOf(data: unknown): string[];
export function qaContinuationTokenOf(data: unknown): string | null;
export interface QaComplete { readonly answerMessageId: string | null; readonly references: readonly ManualReference[] }
export function qaCompleteOf(data: unknown): QaComplete;
```

- [ ] **Test del parser.** Fissano il codice di oggi, quindi passano al primo giro. Il body è un `ReadableStream<Uint8Array>` costruito nel test.
```ts
it('ricompone un evento spezzato fra due letture')   // → [{ type: 7, data: { token: 'Sì' } }]
it('si ferma a [DONE] e ignora quello che segue')
it('salta un evento con JSON malformato e legge il successivo')
it('unisce le righe data: dello stesso evento')
it('con il segnale annullato rigetta con un AbortError') // rejects.toMatchObject({ name: 'AbortError' })
```
- [ ] **Test dei decodificatori.** Falliscono, perché il modulo non c'è.
```ts
expect(qaTokenOf({ token: 'Sì' })).toBe('Sì'); expect(qaTokenOf('Sì')).toBe('Sì'); expect(qaTokenOf(null)).toBe('');
expect(qaErrorOf({ errorCode: 'NO_RESULTS', errorMessage: 'x' })).toEqual({ code: 'NO_RESULTS', message: 'x' });
expect(qaErrorOf({ message: 'y' })).toEqual({ code: null, message: 'y' });
expect(qaErrorOf(undefined)).toEqual({ code: null, message: null });
expect(qaFollowUpsOf({ questions: [' A ', 'a', '', 'B', 'C', 'D'] })).toEqual(['A', 'B', 'C']);
expect(qaFollowUpsOf({ questions: 'x' })).toEqual([]);
expect(qaContinuationTokenOf({ continuationToken: 'tok', reason: 'length' })).toBe('tok');
expect(qaContinuationTokenOf({ continuationToken: '' })).toBeNull();
expect(qaCompleteOf({ answerMessageId: UUID_M, references: [{ pdfId: UUID_A, page: 9 }, { pdfId: 'vec-1', page: 3 }] }))
  .toEqual({ answerMessageId: UUID_M, references: [{ pdfId: UUID_A, page: 9 }] });
expect(qaCompleteOf({})).toEqual({ answerMessageId: null, references: [] });
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/lib/chat/__tests__/qa-stream-events.test.ts src/lib/api/clients/__tests__/chatClient.qaStream.test.ts`. Atteso: decodificatori FAIL, parser PASS.
- [ ] **Implementazione:** funzioni pure.
  - `qaErrorOf` ricade su `message` (`ChatThreadView.tsx:537-543`).
  - `qaFollowUpsOf` toglie gli spazi, i vuoti e i doppioni senza badare alle maiuscole, e tiene i primi tre.
  - `qaCompleteOf` valida ogni riferimento con `ManualReferenceSchema`.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `test(web): parser di qaStream e decodifica degli eventi (#5367)`

### Task C5: Le frasi dei rifiuti della chat (D15)

**Files:**
- Modify: `apps/web/src/components/chat-unified/qaStreamErrors.ts`
- Modify: `apps/web/src/components/chat-unified/__tests__/ChatThreadView.invariants.test.tsx` (`:437-460`, «invariant 4b»): con `errorCode: 'NO_RESULTS'` si aspetta il testo del backend, e d'ora in poi `qaStreamErrorMessage` dà la frase italiana. L'asserzione passa alla frase nuova; il file se ne va in D5.
- Test: `apps/web/src/components/chat-unified/__tests__/qaStreamErrors.test.ts`

**Interfaces:**
- Produces: in `MESSAGES`, cinque voci nuove:
  - `NO_RESULTS`: «Non l'ho trovato nel manuale. Prova con altre parole, o con il nome che usa il gioco.», composta con `NO_RESULTS_HINT` (la KB globale la legge così; la chat del gioco usa `noResultsLead` col titolo, C16)
  - `INVALID_QUERY`: «Scrivi una domanda di almeno tre caratteri.» (`QueryValidator.MinQueryLength = 3`)
  - `DOCUMENT_PROCESSING`: «Le regole sono in preparazione: quando sono pronte potrai fare domande.»
  - `DOCUMENTS_FAILED`: «Il PDF delle regole non è stato letto: caricalo di nuovo per fare domande.»
  - `RAG_OWNERSHIP_REQUIRED`: «Le regole sono di chi ha il gioco: dichiara di possederlo per fare domande.»

  Più:
```ts
export const NO_RESULTS = 'NO_RESULTS';
export const NO_RESULTS_HINT = 'Prova con altre parole, o con il nome che usa il gioco.';
export function noResultsLead(gameTitle: string): string; // «Non l'ho trovato nel manuale di {gameTitle}.» (mockup :1258)
export const QA_GENERIC_FAILURE_MESSAGE = 'Non sono riuscito a rispondere. Riprova tra poco.';
export const ACCESS_CHANGED_CODES: readonly string[]; // RAG_OWNERSHIP_REQUIRED, DOCUMENT_PROCESSING, DOCUMENTS_FAILED
export function isAccessChangedCode(code: string | null | undefined): boolean;
```

- [ ] **Test che falliscono:**
```ts
it.each(CINQUE_CODICI)('%s ha la sua frase', (code, phrase) => expect(qaStreamKnownErrorMessage(code)).toBe(phrase));
it('INTERNAL_ERROR non ha una frase: la chat usa quella generica')   // toBeUndefined()
it('NO_RESULTS col nome del gioco: la prima frase, poi il suggerimento') // noResultsLead('Porto Ventoso') === "Non l'ho trovato nel manuale di Porto Ventoso.";
                                                                     // qaStreamKnownErrorMessage('NO_RESULTS') === `Non l'ho trovato nel manuale. ${NO_RESULTS_HINT}`
it('i codici che cambiano l’accesso')                                 // DOCUMENT_PROCESSING true; NO_RESULTS false; null false
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/components/chat-unified/__tests__/qaStreamErrors.test.ts`. Atteso: FAIL.
- [ ] **Implementazione:** le voci e le esportazioni. `qaStreamErrorMessage` resta per la KB globale. Il suggerimento di NO_RESULTS sta solo in `NO_RESULTS_HINT`: la voce di `MESSAGES` lo compone, e C16 lo rende dopo `noResultsLead`.
- [ ] **Esecuzione che passa:** `pnpm exec vitest run src/components/chat-unified src/components/features/kb-globale src/hooks/__tests__/useKbAskStream.test.ts src/hooks/__tests__/useAgentChatStream.test.ts src/lib/api/schemas/__tests__/kb-ask.schemas.test.ts`. La cartella `chat-unified` intera comprende l'«invariant 4b» corretto sopra e `ChatThreadView.ownership.test.tsx`, che manda `RAG_OWNERSHIP_REQUIRED`.
- [ ] **Commit:** `feat(web): frasi italiane per i rifiuti della chat (#5367)`

### Task C6: La quota senza «Vedi i piani», con l'ora del server (D15, #5286)

**Files:**
- Modify: `apps/web/src/lib/tier-limit.ts`, `apps/web/src/components/chat-unified/TierLimitNotice.tsx`
- Create: `apps/web/src/lib/__tests__/tier-limit.test.ts`
- Test: `apps/web/src/components/chat-unified/__tests__/TierLimitNotice.test.tsx`
- Modify: i test che citano la frase vecchia (`git grep -ln "previste dal tuo piano\|Vedi i piani" -- apps/web/src`), e i chiamanti di `quotaResetLocalTime` (`git grep -n quotaResetLocalTime -- apps/web/src`). Fra i test ci sono `features/kb-globale/__tests__/DrawerShell.test.tsx`, `hooks/__tests__/useAgentChatStream.test.ts` e tre file che se ne andranno dopo: `chat/panel/__tests__/ChatMainArea.test.tsx`, `chat/panel/__tests__/ChatSlideOverPanel.test.tsx` (D7) e `features/game-chat/__tests__/GameChatTab.test.tsx` (D6). Si aggiornano anche quelli, perché fino ad allora girano.

**Interfaces:**
- Consumes: A11 (`resetsAt` nell'evento della quota).
- Produces (K2):
```ts
export interface TierLimit { current?: number; max?: number; upgradeUrl: string; resetsAt?: string } // resetsAt solo se è una data valida
export function quotaResetsAt(limit: TierLimit, now?: Date): Date; // limit.resetsAt; senza, la prossima mezzanotte UTC
export function localTimeOf(at: Date, timeZone?: string): string;  // «01:00», it-IT, h23
export const TIER_LIMIT_TITLE = 'Per oggi le domande sono finite';
export function tierLimitMessage(limit: TierLimit, resetsAtLocal?: string): string; // default localTimeOf(quotaResetsAt(limit))
// TierLimitNotice({ limit }): titolo e frase, nessun link; TierLimitRegion invariata (DrawerShell.tsx:18). quotaResetLocalTime se ne va.
```

- [ ] **Test che falliscono:**
```ts
expect(readTierLimit({ current: 20, max: 20, upgradeUrl: '/pricing', resetsAt: '2026-12-15T00:00:00Z' }).resetsAt).toBe('2026-12-15T00:00:00Z');
expect(readTierLimit({ resetsAt: 'domani' }).resetsAt).toBeUndefined();
expect(quotaResetsAt({ upgradeUrl: '/pricing', resetsAt: '2026-12-15T00:00:00Z' }).toISOString()).toBe('2026-12-15T00:00:00.000Z');
expect(quotaResetsAt({ upgradeUrl: '/pricing' }, new Date('2026-12-14T23:30:00Z')).toISOString()).toBe('2026-12-15T00:00:00.000Z');
expect(localTimeOf(new Date('2026-12-15T00:00:00Z'), 'Europe/Rome')).toBe('01:00');
expect(tierLimitMessage({ current: 20, max: 20, upgradeUrl: '/pricing' }, '01:00'))
  .toBe('Hai usato 20 domande su 20 del tuo piano. Il conteggio riparte alle 01:00.');
expect(tierLimitMessage({ upgradeUrl: '/pricing' }, '01:00'))
  .toBe('Hai usato tutte le domande di oggi del tuo piano. Il conteggio riparte alle 01:00.');
it('dice cosa è successo e quando riparte, senza rimandi ai piani (#5286)') // getByText(TIER_LIMIT_TITLE); queryByRole('link') null; queryByText(/piani|Premium|acquista/i) null
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/lib/__tests__/tier-limit.test.ts src/components/chat-unified/__tests__/TierLimitNotice.test.tsx`. Atteso: FAIL.
- [ ] **Implementazione.**
  - `TierLimitNotice` è un riquadro senza rosso (`bg-muted`, `border-border-strong`) con titolo e frase, senza `Link`.
  - `upgradeUrl` resta nel tipo, ma nessuno lo mostra.
  - Si aggiornano le asserzioni dei test elencati.
- [ ] **Esecuzione che passa:** `pnpm exec vitest run src/lib/__tests__/tier-limit.test.ts src/components/chat-unified src/components/chat/panel src/components/features/game-chat src/components/features/kb-globale src/hooks/__tests__/useAgentChatStream.test.ts`.
- [ ] **Commit:** `fix(web): la quota della chat non rimanda ai piani (#5367)`

### Task C7: «Risposta secca» promette la pagina del manuale (D16)

**Files:**
- Modify: `apps/web/src/lib/chat/answer-intent.ts:33`
- Test: `apps/web/src/lib/chat/__tests__/answer-intent.test.ts`; `apps/web/src/components/agent/__tests__/AgentSelector.test.tsx:63`, finché il file esiste

- [ ] **Test che fallisce:** `expect(ANSWER_INTENT_DESCRIPTIONS.secca).toBe('Una sola frase, con la pagina del manuale. Se il manuale non risponde, lo dice e basta')`, e la stessa stringa in `AgentSelector.test.tsx:63`.
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/lib/chat/__tests__/answer-intent.test.ts`. Atteso: FAIL.
- [ ] **Implementazione:** solo la stringa di `secca`.
- [ ] **Esecuzione che passa:** `pnpm exec vitest run src/lib/chat src/components/agent`.
- [ ] **Commit:** `fix(web): la risposta secca promette la pagina del manuale (#5367)`

### Task C8: Il proxy passa l'annullamento all'API (D6)

**Files:**
- Modify: `apps/web/src/app/api/v1/[...path]/route.ts` (`proxyRequest`, `:79-140`)
- Test: `apps/web/src/app/api/v1/[...path]/__tests__/route.test.ts` (nuovo)

**Interfaces:**
- Produces: ogni `fetch` del proxy riceve `signal: request.signal`. Un annullamento del browser non è un guasto: niente `logger.error`, e una risposta `499` senza corpo.

- [ ] **Test che falliscono.** `fetch` globale finto; `logger` finto.
```ts
it('passa all’API l’annullamento del browser')   // POST(new NextRequest(url, { method: 'POST', body, signal })) → fetch(…, objectContaining({ signal: request.signal }))
it('un annullamento prima della risposta non è un errore del proxy') // fetch rigetta con AbortError a segnale annullato → status 499; logger.error non chiamato
it('un guasto vero resta 502 con il log')       // fetch rigetta con TypeError → status 502; logger.error chiamato
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run "src/app/api/v1/[...path]/__tests__/route.test.ts"`. Atteso: i primi due FAIL, il terzo PASS.
- [ ] **Implementazione:** `signal: request.signal` nel `fetch`; nel `catch`, `if (request.signal.aborted) return new NextResponse(null, { status: 499 })`, prima del log.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `fix(web): il proxy passa l'annullamento all'API (#5367)`
- [ ] **Mutante:** senza `signal` → rosso `passa all’API l’annullamento del browser`.

### Task C9: Il turno della chat come macchina a stati

**Files:**
- Create: `GC/game-chat-turn.ts`
- Test: `GC/__tests__/game-chat-turn.test.ts`

**Interfaces:**
- Consumes:
  - C4 (decodificatori e `qaCompleteOf`);
  - C5 (`qaStreamKnownErrorMessage`, `QA_GENERIC_FAILURE_MESSAGE`, `CONTINUATION_INVALID`), più `QA_CONTINUATION_FAILED_MESSAGE` e `QA_TOO_MANY_REQUESTS_MESSAGE`, che `qaStreamErrors.ts` ha già (`:34`, `:60`);
  - C6 (`readTierLimit`, `TIER_LIMIT_EXCEEDED`);
  - `withoutReplacedLine` (`chat-unified/continuationReplace.ts`) e `QaTooManyRequestsError`.
- Produces:
```ts
export type ChatTurnPhase = 'searching' | 'writing' | 'finishing' | 'done' | 'interrupted' | 'failed' | 'no-results' | 'quota';
export interface ChatTurn {
  readonly kind: 'question' | 'continuation';
  readonly question: string;                    // '' per una continuazione
  readonly baseMessageId: string | null;        // continuazione: la risposta salvata che prosegue
  readonly baseAnswer: string;                  // continuazione: il testo salvato da cui parte; '' per una domanda
  readonly answer: string;
  readonly phase: ChatTurnPhase;
  readonly answerMessageId: string | null;      // dal Complete (K1)
  readonly references: readonly ManualReference[]; // dal Complete (K1)
  readonly followUps: readonly string[];
  readonly continuationToken: string | null;
  readonly errorCode: string | null;
  readonly errorMessage: string | null;
  readonly tierLimit: TierLimit | null;
}
export function questionTurn(question: string): ChatTurn;
export function continuationTurn(baseMessageId: string, savedAnswer: string): ChatTurn;
export function applyStreamEvent(turn: ChatTurn, event: QaStreamEvent): ChatTurn;
export function closeStream(turn: ChatTurn): ChatTurn;
export function failTransport(turn: ChatTurn, error: unknown): ChatTurn;
export function isAnswering(turn: ChatTurn | null): boolean; // searching | writing
```

- [ ] **Test che falliscono:**
```ts
it('un token porta da searching a writing e accoda il testo')
it('lo stato del server non cambia né fase né testo')            // type 0 → toEqual(prima)
it('le citazioni non entrano nel turno')                         // type 1 con citations [{ text: 'TESTO LETTERALE', source: 'PDF:…', page: 9 }] → toEqual(prima)
it('Complete porta a finishing, con l’id della risposta salvata e i riferimenti') // answerMessageId 'm2'; references [{ pdfId: A, page: 9 }]
it('un Complete senza id: answerMessageId null, riferimenti come arrivano')
it('la chiusura dello stream dopo Complete porta a done')
it('i follow-up si leggono, al più tre')
it('ContinuationAvailable tiene il gettone')
it('ContinuationReplace toglie la riga incompleta')              // 'a\nb' + { replace: 'b' } → 'a\n'
it('TIER_LIMIT_EXCEEDED: fase quota, con usate, massimo e resetsAt')
it('NO_RESULTS: fase no-results, senza frase')                    // errorMessage null: la frase col titolo la compone C16
it('un errore dopo del testo: interrupted, con la frase di AI_STREAM_INTERRUPTED')
it('un errore senza testo: failed, con la frase del codice o quella generica, mai il testo del server') // INTERNAL_ERROR → QA_GENERIC_FAILURE_MESSAGE
it('un errore dopo Complete non tocca la risposta')
it('lo stream chiuso senza Complete: interrupted con del testo, failed senza')
it('un guasto di trasporto: il 429 ha la sua frase; dopo Complete il turno è done')
it('una continuazione parte dal testo salvato e gli accoda i token') // baseAnswer === answer all'inizio
it('CONTINUATION_INVALID su una continuazione: failed, con la sua frase e senza gettone') // anche se answer, che è il testo salvato, non è vuoto
it('una continuazione interrotta dopo token nuovi: interrupted')      // answer più lungo di baseAnswer
it('una continuazione che non parte: failed con «Non è stato possibile continuare la risposta. Riprova.»; il 429 con la sua frase')
   // failTransport prima del primo token: QA_CONTINUATION_FAILED_MESSAGE; QaTooManyRequestsError: QA_TOO_MANY_REQUESTS_MESSAGE
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/components/features/game-chat/__tests__/game-chat-turn.test.ts`. Atteso: FAIL.
- [ ] **Implementazione:** funzioni pure. Gli eventi 0, 1 e 28, e i tipi non elencati, lasciano il turno com'è.
  - «Del testo» vuol dire testo arrivato in questo turno: `answer.length > baseAnswer.length`. Una continuazione parte col testo salvato, che non conta.
  - Un `Error` sceglie la fase in quest'ordine:
    0. su una continuazione, `CONTINUATION_INVALID` → `failed`, con `qaStreamKnownErrorMessage(CONTINUATION_INVALID)` e il gettone a null;
    1. `TIER_LIMIT_EXCEEDED` → `quota`;
    2. `NO_RESULTS` → `no-results`, con `errorMessage` null;
    3. con del testo → `interrupted`;
    4. altrimenti `failed`.
  - `closeStream` senza Complete segue la stessa regola del testo.
  - `failTransport` su una continuazione senza testo nuovo dà `failed` con `QA_CONTINUATION_FAILED_MESSAGE`, o con `QA_TOO_MANY_REQUESTS_MESSAGE` per il 429.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(web): il turno della chat come macchina a stati (#5367)`

### Task C10: Le domande suggerite (D10)

**Files:**
- Create: `GC/starting-questions.ts`
- Test: `GC/__tests__/starting-questions.test.ts`

**Interfaces:**
- Consumes: il titolo del gioco (`GamePageModel.title`); nessuna lettura dal server (A-12).
- Produces:
```ts
export const QUESTION_TEMPLATES: readonly string[]; // ['Come si prepara una partita a {game}?', 'Come si vince a {game}?', 'Quando finisce una partita a {game}?']
export const FIXED_QUESTIONS: readonly string[];    // ['Spiegami un turno in breve', 'Cosa succede in caso di pareggio?']
export function startingQuestions(gameTitle: string): string[];
export function noResultsQuestions(gameTitle: string): string[]; // le prime due di startingQuestions
```

- [ ] **Test che falliscono:**
```ts
it('catalogo e privato: tre modelli col nome del gioco, poi due frasi fisse (mockup state-02, state-09)')
   // 'Porto Ventoso' → ['Come si prepara una partita a Porto Ventoso?', 'Come si vince a Porto Ventoso?',
   //   'Quando finisce una partita a Porto Ventoso?', 'Spiegami un turno in breve', 'Cosa succede in caso di pareggio?']
it('un titolo con $& entra com’è')               // 'A$&B' → 'Come si prepara una partita a A$&B?'
it('un titolo vuoto o di soli spazi diventa «questo gioco»')
it('dopo NO_RESULTS, «Prova a chiedere»: le prime due domande d’avvio (mockup state-08)')
   // 'Porto Ventoso' → ['Come si prepara una partita a Porto Ventoso?', 'Come si vince a Porto Ventoso?']
```
  Il primo test fissa le cinque domande: il «al più cinque» di D10 e l'assenza di «Edge case raro» sono proprietà delle due costanti, e non servono test a parte, che non potrebbero diventare rossi da soli.
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/components/features/game-chat/__tests__/starting-questions.test.ts`. Atteso: FAIL, il modulo non esiste.
- [ ] **Implementazione:** i modelli con il titolo, poi le frasi fisse, senza tagli: tre più due fanno le cinque di D10. Il nome del gioco entra con una funzione di sostituzione (`agent-welcome.ts:62-64`), non con una stringa, così `$&` resta com'è.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(web): domande suggerite all'avvio della chat (#5367)`

### Task C11: Il thread da mostrare e lo stile (D4, D14)

**Files:**
- Create: `apps/web/src/hooks/queries/useGameChatThread.ts`, `apps/web/src/hooks/queries/useSwitchChatThreadStyle.ts`, `GC/thread-view.ts`
- Test: `apps/web/src/hooks/queries/__tests__/useGameChatThread.test.tsx`, `apps/web/src/hooks/queries/__tests__/useSwitchChatThreadStyle.test.tsx`, `GC/__tests__/thread-view.test.ts`

**Interfaces:**
- Consumes:
  - `api.chat.getThreadsByGame` (validato da C3), `getThreadById`, `switchThreadAgent` (`chatClient.ts:141-200`);
  - `gameChatThreadsKey`; C2 (`chatThreadKeys`, `conversationsKeys`, `conversationTitle`); C1 (`ThreadSelection`); `isNotFoundError` e `ForbiddenError` (`lib/api/core/errors.ts:77,283`).
- Produces:
```ts
export interface UseGameChatThreadResult {
  readonly thread: ChatThreadDto | null;  // null: conversazione nuova, o il thread non c'è ancora
  readonly isLoading: boolean;            // isPending di React Query: vero anche con la lettura in pausa senza rete
  readonly isError: boolean;              // lettura fallita, non un 404 né un 403
  readonly missing: boolean;              // ?thread= di un altro gioco, che non c'è più (404) o di un altro utente (403)
  readonly retry: () => void;
  readonly isSettled: boolean;            // la lettura partita all'apertura è finita (risposta o errore); vero per una nuova
}
export function latestThreadWithMessages(threads: readonly ChatThreadDto[]): ChatThreadDto | null;
export function useGameChatThread(gameId: string, selection: ThreadSelection): UseGameChatThreadResult;
// usate anche dal rimando di /chat/[threadId] (D5), sulla stessa chiave chatThreadKeys.detail:
export function isMissingThreadError(error: unknown): boolean;                       // un 404 o un 403
export function readChatThread(threadId: string): Promise<ChatThreadDto>;            // null del client (401) → errore
export function retryChatThreadRead(failureCount: number, error: unknown): boolean;  // un solo nuovo tentativo, mai su 404/403
export function useSwitchChatThreadStyle(): UseMutationResult<ChatThreadDto, Error, { threadId: string; gameId: string; intent: AnswerIntent }>;
// thread-view.ts
export function visibleMessages(thread: ChatThreadDto | null): ChatThreadMessageDto[];  // senza isDeleted
export function threadHeaderTitle(thread: ChatThreadDto | null, pendingQuestion: string | null): string;
  // K11: conversationTitle({ title: thread?.title ?? null, firstQuestion: prima domanda visibile ?? pendingQuestion })
export function questionBefore(thread: ChatThreadDto | null, messageId: string | null): string | null;
  // la domanda che precede una risposta del thread: «Riprova» dopo un «Continua» che non finisce la rifà
export function lastAssistantMessage(thread: ChatThreadDto | null): ChatThreadMessageDto | null;
export function referenceNames(documents: readonly PdfDocumentDto[] | undefined): ReadonlyMap<string, string>; // id → fileName
```

- [ ] **Test che falliscono:**
```ts
it('latest: il thread più recente con messaggi visibili, ignorando i vuoti e i soli cancellati')
it('latest: nessun thread con messaggi → thread null, niente creazione')     // createThread non chiamato
it('thread: legge quel thread')                                             // getThreadById('t2'), chiave chatThreadKeys.detail('t2')
it('thread di un altro gioco → missing, thread null')
it('thread che non c’è (404) → missing, non isError; nessun nuovo tentativo')
it('un 403 (thread di un altro) → missing, non isError; nessun nuovo tentativo')
it('un 500 → isError; retry rilegge')
it('new → thread null, nessuna richiesta')
it('lo stile manda il PATCH dell’intento, aggiorna il dettaglio, invalida «Le tue domande» e l’elenco') // switchThreadAgent('t1', 'secca')
it('threadHeaderTitle: la prima domanda visibile, e senza messaggi la domanda in attesa') // la regola del titolo è di conversationTitle (C2)
it('referenceNames: dall’id del PDF al suo fileName')
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/hooks/queries/__tests__/useGameChatThread.test.tsx src/hooks/queries/__tests__/useSwitchChatThreadStyle.test.tsx src/components/features/game-chat/__tests__/thread-view.test.ts`. Atteso: FAIL.
- [ ] **Implementazione:**
  - letture con `staleTime: 0` e `refetchOnMount: true`, come `useGameQuestions.ts:87-88`;
  - un 404 e un 403 non si ritentano, e valgono `missing`;
  - l'elenco per gioco usa `gameChatThreadsKey(gameId)`, condiviso con la pagina del gioco.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(web): il thread da mostrare e lo stile (#5367)`

### Task C12: Lo stream della chat del gioco (D4, D6, D14, D15)

**Files:**
- Create: `apps/web/src/hooks/useGameChatStream.ts`, `apps/web/src/__tests__/fixtures/scripted-qa-stream.ts`. Il secondo è un `qaStream` finto pilotato dal test: `push(event)`, `end()`, `fail(error)`, e `calls` con `{ request, signal }`.
- Test: `apps/web/src/hooks/__tests__/useGameChatStream.test.tsx`

**Interfaces:**
- Consumes: C3 (`createThread` con `agentType`), C5 (`isAccessChangedCode`), C6 (`quotaResetsAt`), C9, C11 (`visibleMessages`); `qaStream`, `isQaRequestCancelled`; A6 e A7 (il server salva; «Continua» col gettone).
- Produces:
```ts
export interface UseGameChatStreamOptions {
  readonly gameId: string;
  readonly thread: ChatThreadDto | null;
  readonly intent: AnswerIntent;
  readonly onThreadCreated: (thread: ChatThreadDto) => void;
  readonly reloadThread: (threadId: string) => Promise<ChatThreadDto | null>;
  readonly onAccessChanged: () => void;
  readonly onQuestionReturned: (question: string) => void;  // INVALID_QUERY: la domanda torna nel campo, come con «Ferma»
}
export interface ContinuableAnswer { readonly messageId: string; readonly token: string }
export interface UseGameChatStreamResult {
  readonly turn: ChatTurn | null;
  readonly followUps: readonly string[];
  readonly continuable: ContinuableAnswer | null;
  readonly quotaUntil: Date | null;
  readonly busy: boolean;                // dall'invio alla fine della rilettura del thread
  readonly send: (question: string) => void;
  readonly stop: () => string | null;    // la domanda fermata, da rimettere nel campo
  readonly continueAnswer: () => void;
  readonly retry: () => void;
  readonly reset: () => void;
}
export function useGameChatStream(options: UseGameChatStreamOptions): UseGameChatStreamResult;
```

- [ ] **Test che falliscono:**
```ts
it('al primo invio crea il thread col gioco e lo stile, poi chiede con quel chatId')
   // createThread({ gameId: 'g1', agentType: 'tutor' }); onThreadCreated(t1); calls[0].request toEqual({ gameId: 'g1', query: 'Q', chatId: 't1' })
it('con un thread aperto non ne crea un altro')                    // request.chatId === 't0'
it('non salva niente dal client (D1)')                             // dopo uno stream completo: api.chat.addMessage non chiamato
it('due invii ravvicinati mandano una sola domanda')               // calls.length 1; createThread calledTimes 1
it('Ferma annulla la richiesta, toglie il turno e restituisce la domanda (D6)') // stop() === 'Q'; signal.aborted; turn null; reloadThread non chiamato
it('Ferma durante Continua: resta la risposta salvata, senza Continua')
   // stop() === null; signal.aborted; turn null (resta la risposta salvata del thread); continuable null
it('Ferma non c’è più dopo Complete')                              // stop() === null; signal non annullato
it('a stream chiuso rilegge il thread; il turno se ne va quando il thread contiene answerMessageId') // K1; followUps dall'evento 8
it('senza answerMessageId, o se la rilettura fallisce, il turno resta, finito')
it('la quota spegne il campo fino a resetsAt, poi lo riaccende')
   // setSystemTime('2026-12-14T22:00:00Z'); Error con resetsAt '2026-12-15T00:00:00Z' → quotaUntil; +2 h → null
it('senza resetsAt la quota vale fino alla prossima mezzanotte UTC')
it('un invio durante la quota non parte')
it('un rifiuto che cambia l’accesso chiede di rileggere le regole') // DOCUMENT_PROCESSING → onAccessChanged 1 volta
it('Continua chiede col gettone e col thread, a domanda vuota')
   // continuable { messageId: answerMessageId del Complete, token: 'tok' }; request { gameId, query: '', chatId: 't1', continuationToken: 'tok' }
it('senza answerMessageId non c’è Continua (C-11)')
it('CONTINUATION_INVALID toglie Continua')
it('Continua non partito: Continua resta')                         // fail(TypeError) prima del primo token → turn failed; continuable invariato
it('Riprova rifà la stessa domanda')
it('reset annulla lo stream e azzera turno, seguito e Continua')
it('lo smontaggio annulla la richiesta in corso')
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/hooks/__tests__/useGameChatStream.test.tsx`. Atteso: FAIL.
- [ ] **Implementazione.**
  - Un `AbortController` per richiesta. `stop` agisce solo con `isAnswering`.
  - Una continuazione fermata toglie il turno, quindi a schermo torna la risposta salvata, e toglie `continuable`: il server ha già speso il gettone.
  - Una continuazione che non parte (guasto di trasporto prima del primo token) tiene `continuable`: il gettone non è stato riscattato. `CONTINUATION_INVALID` lo toglie.
  - Un'eccezione a segnale annullato non tocca lo stato.
  - A stream chiuso, `reloadThread`.
  - Una creazione del thread fallita dà un turno `failed` con `QA_GENERIC_FAILURE_MESSAGE`.
  - Il timer della quota usa `quotaResetsAt(turn.tierLimit)`.
  - `responseStyle` non si manda (C-2).
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(web): lo stream della chat del gioco (#5367)`
- [ ] **Mutante:** una continuazione fermata che tiene `continuable` → rosso `Ferma durante Continua: resta la risposta salvata, senza Continua`.

### Task C13: PdfInlineViewer: documento e pagina riusabili (D7)

**Files:**
- Modify: `apps/web/src/components/pdf/PdfInlineViewer.tsx`. Due esportazioni nuove, che usa anche il visore stesso; i `dynamic(..., { ssr: false })` restano qui.
- Test: `apps/web/src/components/pdf/__tests__/usePdfDocument.test.tsx` (nuovo), `PdfInlineViewer.test.tsx` (un caso). `ssr-boundary.test.ts` non cambia.

**Interfaces:**
- Produces:
```ts
export type PdfDocumentLoad =
  | { readonly status: 'loading' }
  | { readonly status: 'ready'; readonly blob: Blob }
  | { readonly status: 'error'; readonly reason: 'unavailable' | 'network'; readonly message: string };
export function usePdfDocument(documentId: string): { readonly load: PdfDocumentLoad; readonly retry: () => void };
export interface PdfPageCanvasProps {
  readonly file: Blob; readonly pageNumber: number; readonly scale: number;
  readonly onDocumentLoad: (numPages: number) => void;
  readonly onDocumentError: (error: Error) => void;
  readonly onPageSize?: (size: { readonly width: number; readonly height: number }) => void;
  readonly renderTextLayer?: boolean;                               // default false
  readonly customTextRenderer?: (item: { str: string }) => string;
  readonly onRenderTextLayerSuccess?: () => void;
  readonly children?: ReactNode;
}
export function PdfPageCanvas(props: PdfPageCanvasProps): ReactElement;
```

- [ ] **Test che falliscono:**
```ts
it('scarica il PDF dall’indirizzo del download, con le credenziali') // fetch(api.pdf.getPdfDownloadUrl(id), objectContaining({ credentials: 'include' }))
it.each([403, 404])('%i: non disponibile')    // { status: 'error', reason: 'unavailable', message: any(String) }
it.each([500, 502])('%i: rete')               // reason 'network'
it('una fetch rifiutata è un errore di rete') // TypeError('Failed to fetch')
it('retry rilegge')                           // fetch 2 volte, poi 'ready'
it('cambiare documento annulla la lettura di prima')
it('cambiare initialPage va alla pagina senza riscaricare il PDF') // PdfInlineViewer.test.tsx: fetch 1 volta; Page pageNumber 5
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/components/pdf`. Atteso: i nuovi FAIL.
- [ ] **Implementazione.**
  - `usePdfDocument` è la lettura di `:198-226`, che dipende solo dall'id: 403 e 404 danno `unavailable`; ogni altro stato e ogni rifiuto danno `network`; `AbortError` si ignora; `message` resta `HTTP 500: …`.
  - `PdfPageCanvas` è il blocco di `:379-408`.
  - Il cambio di `initialPage` porta solo alla pagina, senza riscaricare.
- [ ] **Esecuzione che passa:** `pnpm exec vitest run src/components/pdf`, con tutti i casi vecchi e `ssr-boundary.test.ts`; poi `pnpm lint:ssr-pdf`.
- [ ] **Commit:** `refactor(web): documento e pagina di PdfInlineViewer riusabili (#5367)`

### Task C14: La pagina del manuale (D7)

**Files:**
- Create: `GC/ManualPageViewer.tsx`, `GC/ManualPagePanel.tsx`
- Test: `GC/__tests__/ManualPageViewer.test.tsx`, `GC/__tests__/ManualPagePanel.test.tsx`. `@/components/pdf/PdfInlineViewer` è finto: il finto `PdfPageCanvas` chiama `onDocumentLoad(20)` e registra le props.

**Interfaces:**
- Consumes: C13; `useMediaQuery` (`hooks/useMediaQuery.ts:22`); Radix `Dialog` (`WhoPlaysSheet.tsx:167-190`).
- Produces:
```ts
export interface ManualPageTarget { readonly pdfId: string; readonly page: number | null; readonly name: string;
  readonly tap?: number }  // nuovo a ogni tocco: lo stesso riferimento, toccato di nuovo a pagina aperta, riporta alla sua pagina
export const MANUAL_ZOOM_STEPS: readonly number[];  // [1, 1.5, 2, 3]
export function fitPageScale(container: { width: number; height: number }, page: { width: number; height: number }): number;
export interface ManualPageViewerProps { readonly target: ManualPageTarget; readonly gameTitle: string | null; readonly headingId: string; readonly onClose: () => void }
export function ManualPageViewer(props: ManualPageViewerProps): JSX.Element;
export const MANUAL_PANEL_DESKTOP_QUERY = '(min-width: 1024px)';
export interface ManualPagePanelProps { readonly target: ManualPageTarget | null; readonly gameTitle: string; readonly onClose: () => void }
export function ManualPagePanel(props: ManualPagePanelProps): JSX.Element | null;
```

- [ ] **Test che falliscono** (testi di state-05):
```ts
it('mentre scarica: «Apro la pagina…», la barra «14 / …», i comandi spenti')
it('a documento pronto: «pagina 14 di 20» e la barra «14 / 20»')
it('‹ e › cambiano pagina entro i limiti')            // a 20 «Pagina successiva» disabled; a 1 «Pagina precedente» disabled
it('senza pagina apre la prima; oltre la fine apre l’ultima')
it('403/404: «Questa pagina non si può aprire», solo «Chiudi»')
   // role alert; «Il documento è stato tolto, o non è più disponibile per te. La risposta resta nella conversazione.»; nessun «Riprova»
it('la rete: «Non riesco a scaricare la pagina», «Riprova» rilegge')
   // «La connessione si è interrotta. Riprova, o chiudi e torna alla risposta.»; retry 1 volta
it('«Ingrandisci» passa al canvas 1,5 volte la scala iniziale; «Riduci» è spento alla scala iniziale')
it('la pagina resa si chiama «Pagina 14 di «Regolamento (IT)», resa dal PDF»') // K9: role img
it('la pagina non ha uno strato di testo')               // renderTextLayer falsy
it('su telefono il sottotitolo nomina il gioco')         // «Porto Ventoso · pagina 14 di 20»
it('fitPageScale fa entrare la pagina intera')          // ({400,600},{595,842}) → toBeCloseTo(0.672, 3)
it('da 1024 px è un riquadro accanto alla risposta, non modale') // getByRole('complementary', { name: 'Regolamento (IT)' }); nessun dialog
it('Esc chiude il riquadro')
it('sotto 1024 px è una finestra a tutto schermo')       // getByRole('dialog', { name: 'Regolamento (IT)' })
it('senza un riferimento non rende niente')
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/components/features/game-chat/__tests__/ManualPage*`. Atteso: FAIL.
- [ ] **Implementazione.**
  - La testata ha il nome del PDF e «Chiudi la pagina»; il canvas sta su `bg-muted`.
  - In fondo, la barra con «Pagina precedente», «{p} / {n}», «Pagina successiva», «Riduci» e «Ingrandisci»: pulsanti da 44 px, solo token.
  - La scala è `fitPageScale × passo`, col contenitore misurato da un `ResizeObserver`.
  - Un solo contenitore per larghezza (C-4).
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(web): la pagina del manuale accanto alla risposta (#5367)`

### Task C15: Il campo della domanda: stile, dettatura, Ferma (D6, D14)

**Files:**
- Modify: `apps/web/src/components/chat-unified/VoiceMicButton.tsx`:
  - le etichette diventano «Detta la domanda», «Chiedo il microfono…», «Ferma la dettatura», «Sto trascrivendo…» e «Dettatura non riuscita: tocca per riprovare»; spento, il microfono resta «Detta la domanda», come nel mockup (`aria-label="Detta la domanda" disabled` in state-04, `page-game-chat.html:764` e `:793`, e in state-07, `:1194` e `:1224`): quando il browser non detta il microfono non c'è, quindi «non disponibile» non ha uno stato suo;
  - `size: 'touch'` (`h-11 w-11`);
  - ascolto `bg-foreground text-background`, errore `text-destructive-text` (mai `text-destructive` nudo: lo vieta `src/__tests__/styles/destructive-text-5133.test.ts`).
- Create: `GC/ChatComposer.tsx`, `GC/AnswerStylePicker.tsx`
- Test: `apps/web/src/__tests__/voice/VoiceMicButton.test.tsx`, `GC/__tests__/ChatComposer.test.tsx`, `GC/__tests__/AnswerStylePicker.test.tsx`

**Interfaces:**
- Consumes:
  - `useVoiceInput` con `language` da `useVoicePreferencesStore`;
  - `ANSWER_INTENTS`, `ANSWER_INTENT_LABELS`, `ANSWER_INTENT_DESCRIPTIONS` (C7);
  - `DropdownMenuRadioGroup`; `Button variant="tint"`.
- Produces:
```ts
export type ComposerState = 'ready' | 'answering' | 'finishing' | 'quota' | 'unavailable';
export const QUESTION_MAX_LENGTH = 1000;
export interface ChatComposerProps {
  readonly value: string; readonly onChange: (value: string) => void;
  readonly onSend: (question: string) => void; readonly onStop: () => void;
  readonly state: ComposerState; readonly quotaResetsAt: string | null;   // ora locale, «01:00»
  readonly intent: AnswerIntent; readonly onIntentChange: (intent: AnswerIntent) => void; readonly intentPending: boolean;
}
export function ChatComposer(props: ChatComposerProps): JSX.Element; // textarea «La tua domanda»; invio «Invia la domanda»; nessun testid
export interface AnswerStylePickerProps { readonly value: AnswerIntent; readonly onChange: (intent: AnswerIntent) => void; readonly disabled: boolean }
export function AnswerStylePicker(props: AnswerStylePickerProps): JSX.Element;
```

- [ ] **Test che falliscono:**
```ts
it('l’invio è spento finché il campo è vuoto o di soli spazi')
it('Invio manda la domanda ripulita; Maiusc+Invio va a capo')
it('il campo accetta al più 1000 caratteri')
it('mentre risponde: «Ferma la risposta» al posto dell’invio, campo «Aspetta la risposta…» spento')
it('Ferma chiama onStop')
it('dopo Complete: niente Ferma, invio spento')                 // 'finishing'
it('quota: «Puoi chiedere di nuovo dalle 01:00», tutto spento')
it('lo stile si legge «Stile: Auto»; la scelta passa a onIntentChange')
   // gruppo «Stile delle risposte»; intestazione «Stile delle risposte · vale per questa conversazione»; descrizioni da ANSWER_INTENT_DESCRIPTIONS
it('la dettatura scrive nel campo e non invia, anche con autoSend nelle preferenze') // onChange('Ciao si può'); onSend non chiamato
it('durante la dettatura: «Ti ascolto…» e «Ferma la dettatura»')
it('senza riconoscimento vocale il microfono non c’è')
it('le etichette sono in italiano')                             // VoiceMicButton: 'Detta la domanda', 'Ferma la dettatura'
it('size touch è un bersaglio da 44 px')                        // h-11 w-11
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/components/features/game-chat/__tests__/ChatComposer.test.tsx src/components/features/game-chat/__tests__/AnswerStylePicker.test.tsx src/__tests__/voice/VoiceMicButton.test.tsx`. Atteso: FAIL.
- [ ] **Implementazione.**
  - Il campo ha il nome accessibile «La tua domanda» e il segnaposto «Chiedi una regola…». Durante `isComposing` l'Invio non invia.
  - L'invio è `Button variant="tint" size="icon"` con nome «Invia la domanda».
  - Lo stile è spento fuori da `ready` e con `intentPending`.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(web): il campo della domanda con stile, voce e Ferma (#5367)`

### Task C16: Le risposte: riferimenti, valutazione, seguito (D3, D10, D14, D15)

**Files:**
- Create: `GC/ManualReferenceButton.tsx`, `GC/AnswerRating.tsx`, `GC/AnswerBubble.tsx`, `GC/ChatTranscript.tsx`
- Test: `GC/__tests__/ManualReferenceButton.test.tsx`, `GC/__tests__/AnswerRating.test.tsx`, `GC/__tests__/AnswerBubble.test.tsx`, `GC/__tests__/ChatTranscript.test.tsx`

**Interfaces:**
- Consumes:
  - C3, C5 (`noResultsLead`, `NO_RESULTS_HINT`), C6 (`TierLimitNotice`), C9, C10, C11, C12, C14 (`ManualPageTarget`);
  - `AssistantMarkdown` (`chat/shared/AssistantMarkdown.tsx:53`);
  - `api.knowledgeBase.submitKbFeedback(gameId, { chatSessionId, messageId, outcome })` (`knowledgeBaseClient.ts:158`).
- Produces:
```ts
export function manualReferenceLabel(name: string | null, page: number | null): string; // K8: nome accessibile = testo visibile
export interface ManualReferenceButtonProps { readonly reference: ManualReference; readonly name: string | null; readonly pressed: boolean;
  readonly onOpen: (target: ManualPageTarget, opener: HTMLButtonElement) => void }
export type RatingOutcome = 'helpful' | 'not_helpful';
export interface SavedAnswer { readonly threadId: string; readonly messageId: string }
// lo stato delle valutazioni sta in chi monta l'elenco, per id del messaggio: la bolla si rimonta (thread riletto,
// «Continua»), la valutazione no
export interface AnswerRatings {
  readonly ratedOf: (messageId: string) => RatingOutcome | null;      // la voce confermata dal server, in questa sessione
  readonly rate: (answer: SavedAnswer, outcome: RatingOutcome) => void; // niente se un invio è in volo o la voce è già premuta
}
export function useAnswerRatings(gameId: string): AnswerRatings;
export interface AnswerRatingProps { readonly rated: RatingOutcome | null; readonly onRate: (outcome: RatingOutcome) => void }
export interface AnswerBubbleProps {
  readonly content: string; readonly references: readonly ManualReference[];
  readonly rating: AnswerRatingProps | null;  // null: niente valutazione
  readonly referenceNames: ReadonlyMap<string, string>; readonly openReference: ManualReference | null;
  readonly onOpenReference: (target: ManualPageTarget, opener: HTMLButtonElement) => void;
  readonly writing: boolean;
  readonly finished: boolean;   // salvata, o turno done: solo allora, senza riferimenti, è tratteggiata (C-7)
  readonly continuation: { readonly onContinue: () => void; readonly disabled: boolean } | null;  // pulsante «Continua la risposta»
  readonly notice: ReactNode | null;
}
export interface ChatTranscriptProps {
  readonly game: Pick<GamePageModel, 'kind' | 'id' | 'title' | 'coverUrl'>;
  readonly thread: ChatThreadDto | null;
  readonly stream: Pick<UseGameChatStreamResult, 'turn' | 'followUps' | 'continuable' | 'busy' | 'retry' | 'continueAnswer' | 'quotaUntil'>;
  readonly startingQuestions: readonly string[]; readonly noResultsQuestions: readonly string[];
  readonly referenceNames: ReadonlyMap<string, string>; readonly openReference: ManualReference | null;
  readonly onOpenReference: (target: ManualPageTarget, opener: HTMLButtonElement) => void;
  readonly onAsk: (question: string) => void;
}
// risposta: <article aria-label="Risposta" data-role="agent">; domanda: <article aria-label="Domanda" data-role="user">; nessun testid
```

- [ ] **Decisioni già prese:** i punti 3 e 11 del «Da verificare» sono decisi (2026-12-14): valutazione e follow-up vivono nella sessione, non si rileggono dal thread. Riaprendo, «utile» e «non utile» ci sono sotto ogni risposta salvata e nessuno è premuto; i follow-up non ci sono.
- [ ] **Test che falliscono** (testi degli stati 01, 02, 04, 07, 08 e 09):
```ts
it('«Regolamento (IT) · p. 9» è anche il nome del pulsante')
it('un id che non si risolve dice «Manuale»; senza pagina solo il nome') // «Manuale · p. 12»; «carte-vento.pdf»; nessuno dei due → «Manuale»
it('il tocco apre la pagina con l’id e la pagina del riferimento')       // onOpen({ pdfId, page: 9, name: 'Regolamento (IT)' }, bottone)
it('utile: manda il feedback del messaggio salvato e dice «Grazie!»')
   // getByRole('button', { name: 'Risposta utile' }) → submitKbFeedback('g1', { chatSessionId: 't1', messageId: 'm2', outcome: 'helpful' });
   // aria-pressed true; c'è anche getByRole('button', { name: 'Risposta non utile' }), aria-pressed false (mockup :343)
it('riaprendo, utile e non utile ci sono e nessuno è premuto')
   // thread salvato con una risposta, nessun turno → «Risposta utile» e «Risposta non utile» con aria-pressed false; niente «Grazie!»;
   // niente «Puoi anche chiedere» («Da verificare» 3 e 11)
it('se il feedback fallisce nessuna voce resta premuta e niente «Grazie!»')
it('una risposta finita senza riferimenti è tratteggiata')               // salvata, o turno done: data-grounded="false" (C-7)
it('mentre scrive la risposta non è tratteggiata')                        // turno writing senza riferimenti: data-grounded non vale "false"
it('una risposta interrotta non è tratteggiata')                          // turno interrupted: data-grounded non vale "false"
it('durante la risposta: niente «Nel manuale», valutazione o seguito; «Cerco nel manuale…» prima del primo token')
it('dopo il Complete: i riferimenti del Complete sotto «Nel manuale» e la valutazione col suo id') // K1
it('un Complete senza answerMessageId: riferimenti sì, valutazione no')
it('il seguito «Puoi anche chiedere» solo a stream chiuso, dopo l’ultima risposta')
it('conversazione vuota: «Cosa vuoi sapere su Porto Ventoso?», «Rispondo leggendo il manuale, e ti dico in che pagina guardare.», «Prova a chiedere»; un tocco invia così com’è')
it('gioco privato: «Rispondo leggendo il PDF che hai caricato, e ti dico dove guardare.»')
it("NO_RESULTS: «Non l'ho trovato nel manuale di Porto Ventoso.», il suggerimento, «Prova a chiedere» con le prime due domande d’avvio")
   // la prima frase è noResultsLead(game.title), in grassetto; poi NO_RESULTS_HINT (mockup :1258)
it('quota: la domanda resta, sotto l’avviso della quota, senza link')
it('interrotta: il testo arrivato, «Risposta incompleta», «Riprova» rifà la domanda')
it('fallita senza testo: la frase e «Riprova»')
it('Continua la risposta sotto l’ultima risposta quando c’è un gettone')
it('Continua rifiutato: «La risposta resta tagliata» con la frase di qaStreamErrors')
it('Continua non partito: «Non è stato possibile continuare la risposta. Riprova.», e il pulsante resta')
it('un turno che il thread riletto contiene già non si vede due volte')  // per answerMessageId
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/components/features/game-chat/__tests__/{ManualReferenceButton,AnswerRating,AnswerBubble,ChatTranscript}.test.tsx`. Atteso: FAIL.
- [ ] **Implementazione.**
  - Le bolle salvate vengono da `visibleMessages(thread)`, con `references` solo sulle risposte. Il turno si accoda; una continuazione sostituisce la risposta di base.
  - La risposta in corso ha `aria-live="polite"`, più `aria-busy` mentre scrive.
  - Le domande suggerite compaiono con zero messaggi e nessun turno, e i loro pulsanti sono spenti con `busy` o con la quota.
  - Un secondo tocco sulla stessa valutazione non rimanda.
  - NO_RESULTS si rende con `<b>{noResultsLead(game.title)}</b> {NO_RESULTS_HINT}`: la frase non si riscrive qui.
  - Una continuazione rifiutata mostra la frase del turno (`CONTINUATION_INVALID`) sotto la risposta salvata, senza «Continua»; una che non parte mostra `QA_CONTINUATION_FAILED_MESSAGE` e tiene «Continua» (C9, C12).
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(web): risposte con riferimenti, valutazione e seguito (#5367)`

### Task C17: Testata e menu della conversazione (D14)

**Files:**
- Create: `GC/ChatTopBar.tsx`, `GC/ThreadMenu.tsx`
- Test: `GC/__tests__/ChatTopBar.test.tsx`, `GC/__tests__/ThreadMenu.test.tsx`

**Interfaces:**
- Consumes: C1 (`gamePageHref`), `GameTintScope`, `SafeImg`, `DropdownMenu`. Le finestre sono di C2, e le monta C19.
- Produces:
```ts
export interface ChatTopBarProps { readonly game: Pick<GamePageModel, 'kind' | 'id' | 'title' | 'tint' | 'coverUrl'>; readonly subtitle: string; readonly menu: ReactNode } // h1 col titolo del gioco; nessun testid
export interface ThreadMenuActions { readonly onNew: () => void; readonly onRename: () => void; readonly onDelete: () => void; readonly canEditThread: boolean; readonly disabled: boolean }
export interface ThreadMenuProps { readonly actions: ThreadMenuActions | null }  // null: solo «Tutte le conversazioni»
```

- [ ] **Test che falliscono:**
```ts
it('«‹» è il link «Torna a Porto Ventoso» verso la pagina del gioco')   // '/library/g1'; privato '/library/private/p1'
it('il titolo del gioco è l’h1; sotto, il sottotitolo')                  // K7
it('la miniatura passa da SafeImg; senza copertina il segnaposto 🎲')
it('il menu «Menu della conversazione»: Nuova conversazione, Rinomina, Cancella, Tutte le conversazioni (→ /chat)')
it('senza thread salvato Rinomina e Cancella sono spenti; con disabled tutto tranne Tutte le conversazioni')
it('con actions null resta solo Tutte le conversazioni')
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/components/features/game-chat/__tests__/{ChatTopBar,ThreadMenu}.test.tsx`. Atteso: FAIL.
- [ ] **Implementazione:** la testata è `bg-tint text-tint-fg` dentro la tinta del gioco, alta almeno 56 px, senza opacità sul testo; i pulsanti sono da 44 px.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(web): testata e menu della conversazione (#5367)`

### Task C18: Le regole non pronte

**Files:**
- Create: `GC/RulesGate.tsx`
- Test: `GC/__tests__/RulesGate.test.tsx`

**Interfaces:**
- Consumes: `AskRulesAction` (`game-page-model.ts:98`); `OwnershipDeclarationDialog` (`components/library/OwnershipDeclarationDialog.tsx:30-38`); C1 (`gamePageHref`: per un gioco privato `links.upload` è null, `game-page-model.ts:244`, e «Carica PDF» porta alla pagina del gioco).
- Produces:
```ts
export function rulesGateSubtitle(action: Exclude<AskRulesAction, 'chat'>): string;
// wait → 'Regole in preparazione'; upload → 'Regole da caricare'; declare → 'Dichiara di avere il gioco'; owners-only → 'Solo per chi ha il gioco'
export interface RulesGateProps { readonly game: Pick<GamePageModel, 'kind' | 'id' | 'title' | 'links'>; readonly action: Exclude<AskRulesAction, 'chat'>; readonly onDeclared: () => void } // data-testid="game-chat-rules-gate"
```

- [ ] **Test che falliscono** (state-06):
```ts
it('in preparazione: «Le regole sono in preparazione», niente promessa di notifica, «Torna al gioco»') // role status
it('senza manuale: «Per fare domande servono le regole», «Carica PDF» → /library/g1/kb')
it('senza manuale, gioco privato: «Carica PDF» porta alla pagina del gioco') // '/library/private/p1'
it('possesso: «Le regole sono di chi ha il gioco», «Ho il gioco» apre la dichiarazione; dichiarato → onDeclared')
it('lista dei desideri: solo il perché e «Torna al gioco»')
it('i sottotitoli della testata')
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/components/features/game-chat/__tests__/RulesGate.test.tsx`. Atteso: FAIL.
- [ ] **Implementazione:** le parole di `agent/page.tsx:83-138` e del mockup; «Carica PDF» e «Ho il gioco» sono `variant="tint"`.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(web): la chat non si apre su regole non pronte (#5367)`

### Task C19: La chat del gioco, composta

**Files:**
- Create: `GC/GameChat.tsx`, `GC/GameChatPage.tsx` e `GC/GameChatSkeleton.tsx`.
  - Lo scheletro copia il contenuto di `agent/_components/ChatPageSkeleton.tsx`, che si cancella in D6.
  - Definisce `GAME_CHAT_PAGE = 'flex w-full flex-col h-[calc(100dvh-8rem)] md:h-[calc(100dvh-4rem)]'`, senza `max-w-5xl`.
- Modify: `GC/index.ts`: **aggiunge** `GameChatPage` e `GameChatSkeleton`. Le esportazioni vecchie le toglie D6.
- Test: `GC/__tests__/GameChat.test.tsx`, `GC/__tests__/GameChatPage.test.tsx`. Sono integrazioni con `scripted-qa-stream` (C12), `@/lib/api` finto e `@/components/pdf/PdfInlineViewer` finto.

**Interfaces:**
- Consumes:
  - C1 e C2 (finestre e mutazioni), C10–C18;
  - `useGameRulesStatus`, `pageRulesStatus`, `askRulesAction`, `GamePageModel`;
  - `useDocumentsByGame({ gameId })` per i nomi (B-8a); `libraryKeys.gameDetail`.
  - Il titolo della scheda non è di `GameChatPage`: è «Chiedi alle regole · {gioco} · MeepleAI» (`pages.library.gameDetail.documentTitle.chatFormat`), la forma delle altre pagine del gioco. Sul catalogo lo dà il layout di `library/[gameId]`; la rotta privata, che quel layout non ha, lo dà da sé con la stessa chiave (C20).
- Produces:
```ts
export interface GameChatProps { readonly game: GamePageModel; readonly initialSelection: ThreadSelection; readonly onAddressConsumed: () => void;
  readonly onAccessChanged: () => void } // data-testid="game-chat"; onAccessChanged: un rifiuto cambia l'accesso, chi ospita rilegge le regole
export interface GameChatPageProps { readonly model: GamePageModel; readonly selection: ThreadSelection; readonly onAddressConsumed: () => void }
```

- [ ] **Test che falliscono:**
```ts
// GameChat
it('si apre sull’ultima conversazione con messaggi, senza creare thread')
it('riaprendo una conversazione non c’è «Puoi anche chiedere»: i follow-up non si salvano') // «Da verificare» 11
it('?thread= apre quella conversazione')
it('?thread= di un altro gioco apre l’ultima e consuma l’indirizzo')   // onAddressConsumed 1 volta
it('dal primo invio alla risposta: thread creato una volta, riferimenti dopo il Complete')
   // tocco su una domanda suggerita → createThread 1 volta; token → testo; Complete con references → «Regolamento (IT) · p. 9»;
   // end → thread riletto: una sola risposta a schermo
it('nessun testo del manuale arriva a schermo')                       // evento 1 con text 'TESTO LETTERALE' → queryByText(/TESTO LETTERALE/) null
it('Ferma: la risposta e la domanda spariscono, la domanda torna nel campo (D6)') // getByRole('textbox', { name: 'La tua domanda' }) toHaveValue('Q')
it('la quota: avviso senza link e campo spento fino all’ora di ripartenza')
it('NO_RESULTS col nome del gioco; un errore sconosciuto non mostra mai il testo del server')
it('un riferimento apre la pagina; chiusa, il fuoco torna al riferimento')
it('su desktop, con la pagina aperta, il riferimento aperto è premuto')   // aria-pressed true
it('Nuova conversazione: nessuna richiesta al server, stile Auto, indirizzo consumato')
it('lo stile di una conversazione nuova va nella creazione; in un thread esistente va col PATCH, e su errore torna indietro')
it('Rinomina apre la finestra di C2 con la tinta; salvato, la testata dice il titolo nuovo')
it('Cancella apre la conferma di C2; confermato, la chat diventa una conversazione nuova')
it('valutazione col thread e l’id del messaggio salvato')
it('la conversazione non si carica: «Non riesco a caricare la conversazione.», «Riprova», campo spento')
it('la testata dice il titolo, poi la prima domanda, poi «Nuova conversazione»')
// GameChatPage
it('mentre legge lo stato delle regole: lo scheletro')
it.each(['processing', 'missing', 'locked', 'owners-only'])('%s: testata col sottotitolo, menu con sola «Tutte le conversazioni», RulesGate')
it('un guasto sullo stato apre la chat')
it('regole che diventano pronte mentre la pagina è aperta: compare la chat')
it('un rifiuto che cambia l’accesso rilegge lo stato delle regole')   // refetch dopo un Error DOCUMENT_PROCESSING
it('dichiarato il possesso: rilegge le regole e il dettaglio della libreria')
it('GameChatPage non tocca il titolo del documento')              // lo danno il layout del catalogo e la rotta privata
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/components/features/game-chat/__tests__/{GameChat,GameChatPage}.test.tsx`. Atteso: FAIL.
- [ ] **Implementazione.**
  - `GameChat` tiene la selezione, la bozza, l'intento (`intentOf(thread.agentType)`, `auto` per una conversazione nuova), la pagina aperta col bottone che l'ha aperta, e le due finestre.
  - Un thread creato porta la selezione a `{ kind: 'thread', id }`, col dettaglio in cache.
  - `reloadThread` è `queryClient.fetchQuery` su `chatThreadKeys.detail`, più l'invalidazione di `gameChatThreadsKey(game.id)` e di `conversationsKeys.all`.
  - La radice è `GameTintScope` con `GAME_CHAT_PAGE`. Con la pagina aperta, una griglia `lg:grid-cols-[minmax(0,1fr)_500px]`; la colonna della chat è larga al più 740 px.
  - `GameChatPage` sceglie fra scheletro, `RulesGate` e `GameChat`, con `onAccessChanged = rules.refetch`.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(web): la chat del gioco (#5367)`

### Task C20: Le due rotte della chat (D8, D13)

**Files:**
- Modify: `apps/web/src/app/(authenticated)/library/[gameId]/agent/page.tsx`. Riscritta: `'owned'` e `'libro'` montano `GameChatPage`, e `threadSelectionFromParams` legge `?thread=` e `?new=1`.
- Modify: `.../agent/loading.tsx` (`GameChatSkeleton`)
- Modify: `apps/web/src/app/(authenticated)/library/[gameId]/_lib/library-game-route.ts`:
```ts
LibraryGameRouteParams.chat?: { readonly options?: GameChatHrefOptions } // un id privato va a gameChatHref({ kind: 'private', id }, options)
```
- Create: `apps/web/src/app/(authenticated)/library/private/[id]/agent/page.tsx` (stessa lettura e verifica della cache di `library/private/[id]/page.tsx:52-80`) e `loading.tsx`
- Test: `agent/__tests__/page.test.tsx` (riscritto), `library/private/[id]/agent/__tests__/page.test.tsx`, `_lib/__tests__/library-game-route.test.ts`

Niente cancellazioni qui. GameChatTab e soci restano senza importatori fino a D6 (K6).

- [ ] **Test che falliscono:**
```ts
it('un gioco della libreria monta la chat del gioco')                 // regole pronte → getByTestId('game-chat')
it('regole non pronte: monta il cancello delle regole')               // in lavorazione → getByTestId('game-chat-rules-gate')
it('il librogame monta la chat e non torna alla sua vista')           // router.replace non chiamato (C-12)
it('un id privato va alla sua chat, col thread')                      // ?thread=t1 → replace('/library/private/p1/agent?thread=t1')
it('un id privato con ?new=1 va alla sua chat nuova')                 // → '/library/private/p1/agent?new=1'
it('un gioco del catalogo fuori dalla libreria va al catalogo')       // '/games/g9'
it('non trovato e guasto come la pagina del gioco')
it('?new=1 apre una conversazione nuova')
it('/library/<id>?tab=aiChat porta ancora a /library/<id>/agent (D13)') // library-game-route.ts:76-79
// privata
it('un gioco privato dell’utente monta la chat, con la tinta e il titolo')
it('non trovato: torna ai giochi privati; guasto: Riprova; un «non trovato» in cache si rilegge')
// route
expect(libraryGameRoute('p1', READ_PRIVATE, { chat: { options: { thread: 't1' } } })).toEqual({ kind: 'redirect', href: '/library/private/p1/agent?thread=t1' });
expect(libraryGameRoute('p1', READ_PRIVATE, { chat: {} })).toEqual({ kind: 'redirect', href: '/library/private/p1/agent' });
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run "src/app/(authenticated)/library"`. Atteso: FAIL.
- [ ] **Implementazione:** le rotte e il parametro.
- [ ] **Esecuzione che passa:** `pnpm typecheck`; `pnpm lint:orphan-testids` senza nessun file e2e cresciuto; `pnpm lint:ssr-pdf`; `pnpm exec vitest run "src/app/(authenticated)/library" src/components/features/game-chat src/components/pdf src/hooks`.
- [ ] **Commit:** `feat(web): le rotte della chat del gioco, anche privato (#5367)`

### Task C21: La chat legge lo stato delle regole all'apertura (residuo di #5308)

**Files:**
- Test: `apps/web/src/app/(authenticated)/library/[gameId]/agent/__tests__/page.test.tsx`: un caso nuovo, col `useGameRulesStatus` vero e `@/lib/api` finto.

- [ ] **Test:**
```ts
it('rilegge lo stato delle regole a ogni apertura, anche con una risposta in cache (#5308)')
   // setQueryData(gameRulesStatusKeys.byGame('g1'), READY) prima del render → getEmbeddingStatus 1 volta; smonta e rimonta → 2
```
- [ ] **Esecuzione:** `pnpm exec vitest run "src/app/(authenticated)/library/[gameId]/agent"` → PASS. La proprietà viene da `useGameRulesStatus.ts:79-81` (`staleTime: 0`, `refetchOnMount: true`); il pannello che non rileggeva se ne va in D7.
- [ ] **Commit:** `test(web): la chat rilegge lo stato delle regole all'apertura (#5367)`. Corpo: «Chiude il residuo di #5308: la chat a pagina intera legge lo stato quando si apre; il pannello che restava montato fra le pagine se ne va in questa PR.»
- [ ] **Perturbazione, dopo il commit:** `refetchOnMount: false` in `useGameRulesStatus.ts` → il test diventa rosso; poi `git checkout -- <file>` e `touch`.

## Fase D — indirizzi, elenco, pulizia, verifica

Percorsi relativi ad `apps/web/`, salvo dove scritto. Comandi in Git Bash, come nella fase C.

### Task D1: Dalla pagina del gioco alla chat nuova

**Files:**
- Modify:
  - `src/components/features/game-page/game-page-model.ts`: `GamePageLinks.chat: string`, non più nullable; i due costruttori con `gameChatHref`.
  - `src/components/features/game-page/GamePage.tsx`: via `useChatPanel` e il ramo del pannello (`:43,115,151-166`); `QuestionsSection` con `game` e `canStartNew` (`:299-303`).
  - `src/components/features/game-page/GamePageSections/QuestionsSection.tsx`.
- Test: `src/components/features/game-page/__tests__/GamePage.test.tsx` (`:354-369`, `:649-660`), `__tests__/game-page-model.test.ts` (`:240`), `GamePageSections/__tests__/QuestionsSection.test.tsx` (`:113-130`)

**Interfaces:**
- Consumes: C1.
- Produces: `QuestionsSectionProps { readonly questions: SectionData<readonly GameQuestion[]>; readonly game: ChatGameRef; readonly canStartNew: boolean }`.

- [ ] **Test che falliscono:**
```ts
it('regole pronte, gioco privato: la chat del gioco privato')  // push(`/library/private/${PRIVATE_ID}/agent`)
it('regole pronte, gioco del catalogo: la chat del gioco')     // push(`/library/${GAME_ID}/agent`)
it('«Nuova conversazione» apre una conversazione pulita, solo con le regole pronte') // href `/library/${GAME_ID}/agent?new=1`
it('il gioco privato ha la sua chat')                          // gamePageModelFromPrivate(game).links.chat === `/library/private/${game.id}/agent`
it('un tocco su una domanda apre il suo thread')               // '/library/game-1/agent?thread=thread-1'
it('gioco privato: il thread sulla rotta privata')             // '/library/private/p-1/agent?thread=thread-1'
it('«Nuova conversazione» si legge per intero')
it('canStartNew falso: «Nuova conversazione» non c’è')
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/components/features/game-page`. Atteso: rosso.
- [ ] **Implementazione:** `openChat` diventa `router.push(model.links.chat)`; le righe usano `gameChatHref(game, { thread })`; «Nuova conversazione ›» usa `gameChatHref(game, { fresh: true })`; i commenti di testa non nominano più il pannello.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(web): dalla pagina del gioco alla chat nuova (#5367)`

### Task D2: Librogame e scorciatoie verso la chat del gioco

**Files:**
- Modify: `src/components/features/gamebook/GamebookPlayShell.tsx` (`:13,36,83-94,116-123`), `LibroGameDetailView.tsx` (`:29,53,185-195,330-347`), `GamebookPlayShell.stories.tsx` (via il decoratore dello store, `:51-70`), `src/components/library/JourneyProgress.tsx` (`:25,106-125,178-184`), `src/app/(authenticated)/gamebook/upload/_components/PhotoUploader.tsx` (`:349`), `src/components/ui/data-display/meeple-card/nav-items/buildGameConnections.ts` (`:56-58`)
- Test: `gamebook/__tests__/GamebookPlayShell.test.tsx`, `LibroGameDetailView.test.tsx`, `library/__tests__/JourneyProgress.test.tsx`, `src/app/(authenticated)/gamebook/upload/__tests__/PhotoUploaderG1G6G8.test.tsx` (`:173`), `src/__tests__/components/ui/data-display/meeple-card/nav-items/buildGameConnections.test.ts` (`:19`)

**Interfaces:**
- Consumes: C1; `useGameQuestions(gameId)`.

- [ ] **Test che falliscono:**
```ts
it('«Apri chat con agente» è un link alla chat del gioco')   // getByTestId('gamebook-open-chat') href `/library/${GAME_ID}/agent`
it('C1: la scheda AI Chat porta alla chat del gioco')
it('passo «Chat» completo con almeno una domanda sul gioco privato') // D-4
it('passo «Chat» da fare porta alla chat del gioco privato') // `/library/private/${gameId}/agent`
it('«Inizia chat» porta alla chat del gioco caricato')       // start-chat-link `/library/${gameId}/agent`
it('sets href on each item when gameId provided')            // chat → '/library/abc123/agent'
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/components/features/gamebook src/components/library/__tests__/JourneyProgress.test.tsx "src/app/(authenticated)/gamebook/upload" src/__tests__/components/ui/data-display/meeple-card/nav-items`. Atteso: rosso.
- [ ] **Implementazione:**
  - `<Link>` al posto dei due pulsanti, col testid sullo stesso elemento (l'id è quello del catalogo, `GamebookPlayShell.tsx:110`);
  - JourneyProgress: `hasChat` da `useGameQuestions`;
  - PhotoUploader e `buildGameConnections` → `gameChatHref({ kind: 'catalog', id })`.
- [ ] **Esecuzione che passa:** stesso comando, verde.
- [ ] **Commit:** `feat(web): librogame e scorciatoie verso la chat del gioco (#5367)`

### Task D3: «Le tue conversazioni», dati e componente (D9)

**Files:**
- Create: `src/lib/api/schemas/chat-conversations.schemas.ts`, `src/lib/chat/conversation-groups.ts`, `src/hooks/queries/useMyConversations.ts`, `src/components/features/conversations/ConversationsPage.tsx`
- Modify:
  - `src/lib/api/clients/chatClient.ts`: `getMyConversations()` nell'interfaccia (`:73-75`) e nell'implementazione;
  - `src/lib/api/schemas/index.ts`;
  - `src/components/ui/data-display/meeple-card/variants/ListCard.tsx`: onora `href` e `actionsSlot` come `GridCard` (K14).
- Test: `src/lib/api/schemas/__tests__/chat-conversations.schemas.test.ts`, `src/lib/chat/__tests__/conversation-groups.test.ts`, `src/hooks/queries/__tests__/useMyConversations.test.tsx`, `src/components/features/conversations/__tests__/ConversationsPage.test.tsx`, `src/components/ui/data-display/meeple-card/variants/__tests__/ListCard.test.tsx` (gli altri due alberi dei test di MeepleCard si leggono con `git grep -l "ListCard" -- 'src/**/__tests__/**' '__tests__/**'`)

**Interfaces:**
- Consumes: A9 (`GET /api/v1/chat-threads/conversations`, K10); C1; C2 (finestre, `conversationsKeys` e `conversationTitle`, K11). Alle finestre passa `firstQuestion` com'è, anche null.
- Produces:
```ts
export type ConversationSummary = { readonly id: string; readonly title: string | null; readonly firstQuestion: string | null; readonly lastMessageAt: string;
  readonly game: ChatGameRef & { readonly title: string; readonly tint: GameTint | null; readonly coverUrl: string | null } };
export const ConversationSummarySchema: z.ZodType<ConversationSummary>; // game.isPrivate → kind; tint GameTintSchema.nullable().catch(null)
export type ConversationList = { readonly items: readonly ConversationSummary[]; readonly totalCount: number; readonly page: number; readonly pageSize: number };
export const ConversationListSchema: z.ZodType<ConversationList>;
getMyConversations(params?: { page?: number; pageSize?: number }): Promise<ConversationList>; // chatClient
export function useMyConversations(): UseQueryResult<ConversationList, Error>; // conversationsKeys.list()
export type ConversationGroupId = 'today' | 'week' | 'earlier';
export const CONVERSATION_GROUP_LABEL: Record<ConversationGroupId, string>; // Oggi · Ultimi 7 giorni · Prima
export function conversationGroupOf(iso: string, now: Date): ConversationGroupId;
export function groupConversations<T extends { lastMessageAt: string }>(items: readonly T[], now: Date): Array<{ id: ConversationGroupId; label: string; items: T[] }>;
export function conversationWhen(iso: string, now: Date): string;
export function ConversationsPage(): JSX.Element; // il titolo della riga è conversationTitle (C2)
```

- [ ] **Decisione già presa:** il punto 10b del «Da verificare» è deciso (2026-12-14): `MeepleCard` `list` con la copertina.
- [ ] **Test che falliscono.** Le date si costruiscono con `new Date(2026, 11, 14, 15, 0)`, cioè nel fuso di chi esegue.
```ts
it('oggi: today')                    // (2026,11,14,0,5)
it('ieri: week')                     // (2026,11,13,23,59)
it('sei giorni di calendario fa: week')
it('sette giorni fa: earlier')
it('un istante nel futuro (orologi sfasati): today')
it('raggruppa mantenendo l’ordine del server e salta i gruppi vuoti')
it('when: oggi «14:20»; ieri «ieri»; 2–6 giorni il giorno della settimana; poi «21 nov», con l’anno se diverso «28 nov 2025»')
it('schema: isPrivate diventa kind; una tinta sconosciuta vale null; senza isPrivate si rifiuta')
it('useMyConversations: GET dell’endpoint, una volta, con la chiave conversationsKeys.list()')
it('ListCard con href è un link; con actionsSlot il menu sta fuori dalla radice')   // nessun nested-interactive
it('titolo «Le tue conversazioni» e «Le domande sulle regole, gioco per gioco.»')
it('righe MeepleCard chat list nei gruppi; titolo, «<gioco> · <quando>», link a gameChatHref(game,{thread:id})')
   // una riga senza titolo mostra la prima domanda (conversationTitle di C2; la regola si prova lì)
it('«Rinomina» di una riga senza prima domanda apre la finestra con firstQuestion null')
it('riga di un gioco privato: link alla rotta privata; senza copertina 🎲')
it('menu della riga «Menu di «<titolo>»» con «Rinomina» e «Cancella»; «Cancella» apre la conferma di C2')
it('vuota: «Nessuna conversazione, per ora», «Apri un gioco della tua libreria e tocca «Chiedi alle regole»: le domande che fai finiscono qui.», «Vai alla libreria» → /library')
it('caricamento: righe scheletro con aria-busy; errore: «Non è stato possibile leggere le tue conversazioni.» e «Riprova»')
it('totalCount oltre le righe: «Qui ci sono le più recenti: le altre restano in «Le tue domande» di ciascun gioco.»')
it('«Indietro» solo sotto lg: router.back() se c’è storia, altrimenti /library')
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/lib/chat src/lib/api/schemas/__tests__/chat-conversations.schemas.test.ts src/hooks/queries/__tests__/useMyConversations.test.tsx src/components/features/conversations src/components/ui/data-display/meeple-card`. Atteso: rosso.
- [ ] **Implementazione.**
  - Le righe sono `MeepleCard entity="chat" variant="list"`, con `imageUrl` la copertina, `coverEmoji` 🎲, `href` e `actionsSlot`.
  - I testi vengono dal mockup (:1458-1580). Qui non c'è nessun «Nuova conversazione» (:1460).
  - `conversationWhen` usa `formatShortDay` (`lib/format/short-day.ts:14-21`) da sette giorni in su.
- [ ] **Esecuzione che passa:** stesso comando, più le cartelle dei test di `ListCard` negli altri due alberi, quelle che dà `git grep -l "ListCard" -- 'src/**/__tests__/**' '__tests__/**'`; una volta anche con `TZ=Asia/Tokyo pnpm exec vitest run src/lib/chat`.
- [ ] **Commit:** `feat(web): «Le tue conversazioni» lette dai thread (#5367)`

### Task D4: Spazzata e2e prima delle cancellazioni

L'elenco dei file viene da due comandi, non dalla memoria (D-10):
```bash
git grep -lE "goto\(\s*['\"\`][^'\"\`]*/chat|/chat/new|qa-test-utils" -- e2e                       # le rotte della chat
git grep -lE "(^|[^-a-z])(message-input|send-message-button)|chat-slide-over-panel|gamebook-chat-input|chat-message-bubble|agent-chat-sidebar" -- e2e  # i testid
```
Ogni file trovato ha una decisione qui sotto. Un file che i comandi trovano e qui non c'è riceve la sua decisione col criterio di D-10, scritta nel corpo del commit. I file che nominano `/api/v1/chat/…` solo in un finto di rete o nell'attesa di una risposta del wizard admin (`admin-wizard.spec.ts`, `api/authorization.api.spec.ts`, `fixtures/api-client.ts`, `fixtures/auth.ts`, `pages/helpers/AuthHelper.ts`, `utils/admin-setup-helpers.ts`, `admin-first-time-setup/03-…` e `05-…`) non dipendono dalle rotte di D5, e restano.

**Files:**
- Delete. Sono gli spec il cui soggetto è una superficie tolta (D-10):
  - `e2e/chat.spec.ts`;
  - `e2e/chat/{copy-response,export-conversation,message-regeneration,response-feedback,stop-streaming,thread-management}.spec.ts`;
  - `e2e/chat-{animations,answer-intent,context-switching,edit-delete,export,negative,streaming}.spec.ts`;
  - `e2e/chat-visual.chromatic.spec.ts`;
  - `e2e/qa-{accessibility,error-handling,multi-turn,performance,snippets,streaming-sse}.spec.ts`;
  - `e2e/pdf-viewer-modal.spec.ts`, `e2e/e2e-citation-journey-fast.spec.ts`, `e2e/document-source-filtering.spec.ts`, `e2e/rule-source-card.spec.ts`, `e2e/timeline.spec.ts`, `e2e/agent-content-gating.spec.ts`, `e2e/mobile-golden-path.spec.ts`, `e2e/agent/agent-rag-flow.spec.ts`, `e2e/visual-docs/user-flows/ai-chat.visual.spec.ts`;
  - `e2e/smoke-real-backend/game-night-{low-confidence,out-of-context,pdf-non-owner}.smoke.spec.ts`, con `e2e/smoke-real-backend/_helpers/game-chat.ts`;
  - `e2e/pages/chat/ChatPage.ts`, `e2e/pages/helpers/ChatHelper.ts`, `e2e/helpers/citation-test-utils.ts`;
  - `e2e/errors/rate-limiting.spec.ts` ed `e2e/errors/slow-response.spec.ts`: provano il campo della chat vecchia su `/chat`, contro `/api/v1/chat/messages`, che la chat nuova non chiama. Il 429 è in C9 e C12;
  - `e2e/sessions/multi-language.spec.ts`: risposte finte della chat vecchia su `/chat`;
  - `e2e/helpers/qa-test-utils.ts`, quando dopo `offline-resilience` non ha più importatori (`git grep -l qa-test-utils -- e2e` → vuoto).
- Modify. Si tolgono i blocchi della chat vecchia, e il resto corregge il passo verso `/library`:
  - `e2e/offline-resilience.spec.ts`: «Offline Banner» passa a `/library`, senza `setupQATestEnvironment`; via «Message Queue» e «SSE Reconnection», coda e riconnessione della chat vecchia;
  - `e2e/errors/offline-warning.spec.ts`: «Detect Offline Status» e «Offline Indicator» passano a `/library`; via «Queue Actions While Offline».
- Modify. Portati sulla chat nuova:
  - `e2e/pages/game/GameChatPage.ts`;
  - `e2e/smoke-real-llm/game-night-happy-path.spec.ts`, `e2e/smoke-real-llm/rag-ownership-journey.spec.ts`;
  - `e2e/flows/admin-embedding-flow.spec.ts` (`:408-411`), `e2e/flows/admin-user-onboarding.spec.ts`;
  - `e2e/demo-runthrough/nanolith-flow.spec.ts`, `e2e/gamebook-multi-config.spec.ts`;
  - `e2e/journeys/pre-game.spec.ts` (`:200-203,296`), `e2e/library/game-detail.spec.ts` (`:123-141`; h1 = titolo del gioco, K7).
- Modify. Specs dove la chat è un passo:
  - `e2e/authenticated.spec.ts` (`:52-60`): via il solo controllo su `message-input`. L'asserzione su «Le tue conversazioni» la scrive D5, che crea la pagina;
  - `e2e/admin-first-time-setup/04-bounded-contexts-access.spec.ts`: via «should verify RAG agent is operational» (`:184-215`), che su `/chat/${threadId}` usa l'aiutante del wizard admin `sendTestQuestion` (`utils/admin-setup-helpers.ts:177`). L'agente vero lo provano gli spec `smoke-real-llm` portati. «Chat Threads» (`:152-160`) lo corregge D5;
  - `e2e/keyboard-shortcuts.spec.ts`: via il test saltato «Ctrl/Cmd+Enter should send message in chat» (`:94-111`), che cerca il campo della chat su `/chat`: il soggetto sparisce in D5 (D-10). Il resto del file resta;
  - `e2e/audit/wave-ui-flussi.spec.ts`: via il test «la chat si apre da zero» (`:308`), il cui gesto, «Nuova chat» su `/chat`, non c'è più (mockup :1460). Il percorso nuovo lo prova D15;
  - `e2e/week3-critical-paths.spec.ts` (via il blocco «RAG Workflows»);
  - `e2e/fixtures/robust-selectors.ts`, `e2e/pages/index.ts`, `e2e/types/pom-interfaces.ts`, `e2e/README.md`.
- Restano: `/chat` è ancora una pagina protetta con controlli, e `/chat/new` un rimando protetto. Così per gli altri test di `keyboard-shortcuts.spec.ts` (Ctrl/Cmd+N resta su `/chat`, D-5), `responsive-layout.spec.ts`, `performance.spec.ts`, `share-links.spec.ts:92`, `smoke.spec.ts:37` e `visual-debug-demo.spec.ts`.
- Li corregge D5, che crea `/chat` e `/chat/new` (asseriscono quello che D5 produce): `e2e/authenticated.spec.ts` (l'asserzione), `e2e/session-expiration.spec.ts`, `e2e/admin-first-time-setup/04-bounded-contexts-access.spec.ts` («Chat Threads») ed `e2e/demo/alpha-happy-path.spec.ts`.
- Falsi positivi:
  - del vecchio comando dei testid, `e2e/chess-registration.spec.ts` (`chess-message-input`), che il confine di parola del comando sopra esclude;
  - del comando delle rotte, `e2e/admin/rag-pipeline.spec.ts` (`:227`, `goto('/admin/agents/chat-history')`) ed `e2e/pages/base/BasePage.ts` (`:26`, `page.goto('/chat')` in un commento). Restano.
- Modify: `orphan-testids-baseline.json`, `blind-tests-baseline.json`. Solo righe che scendono o spariscono.

**Interfaces:**
- Consumes i nomi accessibili dei compiti C:
  - il campo `getByPlaceholder('Chiedi una regola…')`;
  - i pulsanti «Invia la domanda», «Ferma la risposta», «Menu della conversazione», «Risposta utile» e «Chiudi la pagina»;
  - il riferimento col suo testo «<PDF> · p. N» (K8), e la pagina resa «Pagina N di «<PDF>», resa dal PDF» (K9);
  - le bolle come `article` «Risposta» e «Domanda»;
  - l'`h1` col titolo del gioco e il link «Torna a <titolo>».

- [ ] **Misura prima:** `pnpm lint:orphan-testids --list > "$TEMP/orphans-before.txt"` e `pnpm lint:blind-tests --list > "$TEMP/blind-before.txt"`, fuori dal repo.
- [ ] **Esecuzione che fallisce:** il comando dei testid in testa al compito dà file. A fine compito nessuno.
- [ ] **Implementazione.**
  - Cancellazioni dell'elenco.
  - `GameChatPage.goto()` va a `/library/{id}/agent` o a `/library/private/{id}/agent`; via il ramo del pannello (`:36-50`).
  - `rag-ownership-journey` va da `/chat/{threadId}` a `/library/{id}/agent?thread={threadId}` e asserisce «Le regole sono di chi ha il gioco».
- [ ] **Esecuzione che passa:**
  - il comando dei testid non dà file; quello delle rotte dà solo file che qui sopra si correggono, restano o sono falsi positivi, più quelli che corregge D5 (elencati sopra);
  - `pnpm lint:orphan-specs`, `pnpm lint:orphan-testids` e `pnpm lint:blind-tests` verdi, con solo «cleared» o «improved»;
  - `--update` delle due baseline, e il loro `git diff` ha solo righe tolte o abbassate;
  - `pnpm typecheck`.
- [ ] **Commit:** `test(e2e): via gli spec delle chat sostituite (#5367)`. Toccare `e2e/smoke-real-backend/**` avvia `e2e-cover-r2-strict` sulla PR: è atteso.

### Task D5: `/chat` è l'elenco, i link vecchi portano al gioco; via le viste di oggi

**Files:**
- Create:
  - `src/app/(authenticated)/chat/page.tsx`: server, `metadata.title = 'Le tue conversazioni'`, rende `ConversationsPage`;
  - `src/app/(authenticated)/chat/new/page.tsx`: rimando sul server;
  - `src/app/(authenticated)/chat/[threadId]/page.tsx`: client, `params: Promise<{ threadId: string }>` + `use(params)`, come vuole `dynamic-page-params-promise.test.ts`.
- Test: `src/app/(authenticated)/chat/new/__tests__/page.test.tsx`, `src/app/(authenticated)/chat/[threadId]/__tests__/page.test.tsx`
- Delete:
  - `src/app/(chat)/**`, comprese le storie e `chat/_lib/group-sessions-by-agent.ts` col suo test;
  - in `src/components/chat-unified/`: `ChatThreadView`, `ChatMobile`, `ChatNavigationContext`, `ChatListMobile`, `ChatConversationList`, `ChatEmptyState`, `NewChatView`, `ChatMessageList`, `ChatInfoPanel`, `ChatThreadHeader`, `CitationBadge`, `CitationBlock`, `DebugStepCard`, `DebugSummaryBar`, `TechnicalDetailsPanel`, `ResponseMetaBadge`, `TtsSpeakerButton`, `persistAssistantAnswer`, `utils/isLastAssistantMessage.ts`, `utils/toChatMessageProps.ts`, coi loro test (`__tests__/{ChatInfoPanel,ChatMessageList*,ChatMobile*,ChatNavigationContext,ChatQuickStartToThread,ChatThreadHeader,ChatThreadView*,CitationBadge,CitationBlock,DebugStepCard,DebugSummaryBar,persistAssistantAnswer,ResponseMetaBadge,TechnicalDetailsPanel}.test.ts(x)`, `utils/__tests__/*`, `apps/web/__tests__/components/chat-unified/CitationBlock.test.tsx`);
  - `src/components/chat/entry/**`, con `src/__tests__/components/chat/entry/*`;
  - `src/components/chat/viewer/PageViewerPanel.tsx`, col suo test.
- Delete **se nessun file vivo li importa più**. Comando: `git grep -lE "chat-unified/<Nome>['\"]|from '\./<Nome>'|components/agent/<Nome>" -- src | grep -vE "__tests__|\.test\.|\.stories\."` → vuoto. Altrimenti restano, e la PR li elenca come riusati.
  - `QuickPromptChips`, `ChatInputArea`, `RagEnhancementsBadge`, `VoiceSettingsPopover`, `VoiceTranscriptOverlay`, `ContinueButton`, `RagOwnershipRequiredNotice`;
  - `components/agent/AgentSelector` (K15);
  - i loro test.

  `VoiceMicButton` resta: lo usa C15.
- Modify: `src/lib/routing/protected-routes.ts` (commento `:19`), `.bundle-budgets.json` (`/chat/[threadId]` → `/library/[gameId]/agent`, `:22-25`)
- Modify, gli e2e che asseriscono le pagine di questo compito (stanno qui e non in D4, che viene prima che le pagine esistano):
  - `e2e/authenticated.spec.ts` (`:52-60`): `/chat` mostra «Le tue conversazioni»;
  - `e2e/session-expiration.spec.ts` (`:175`): l'heading atteso su `/chat` è «Le tue conversazioni», non «MeepleAI Chat»;
  - `e2e/admin-first-time-setup/04-bounded-contexts-access.spec.ts`: in «Chat Threads» (`:152-160`) `/chat` si riconosce dal titolo «Le tue conversazioni»;
  - `e2e/demo/alpha-happy-path.spec.ts` (`:253-260`): `/chat/new?game=` arriva alla chat del gioco col rimando di questo compito; via l'attesa di «Preparazione…» di `NewChatView`.

**Interfaces:**
- Consumes:
  - C1 (`threadChatHref`), D3 (`ConversationsPage`);
  - `api.chat.getThreadById`, che dà 404 se manca e 403 se è di un altro (`KnowledgeBaseEndpoints.cs:623-648`), letto con `readChatThread`, `retryChatThreadRead` e `isMissingThreadError` esportati da `useGameChatThread` (C11): la stessa chiave della chat, che trova la conversazione già in cache;
  - `NotFoundError`, `ForbiddenError` (`lib/api/core/errors.ts:77,87`);
  - il rimando privato di C20.

- [ ] **Test che falliscono:**
```ts
it('?game: la chat del gioco')                  // redirect('/library/g1/agent')
it('?gameId vale come ?game')
it('?game vince su ?gameId')
it('senza gioco: la libreria')                  // '/library'
it('id di soli spazi: la libreria; id con barre: codificato') // '/library/..%2Fadmin/agent'
it('parametro ripetuto: conta il primo')
it('thread di un gioco del catalogo: replace verso la chat col thread') // '/library/g1/agent?thread=t1'
it('thread di un gioco privato: la rotta privata')                    // '/library/private/p1/agent?thread=t1'
it('thread senza gioco: replace(\'/chat\')')
it('404: «Questa conversazione non c’è più» e il link «Le tue conversazioni» → /chat; nessun replace, nessun nuovo tentativo')
it('403 (thread di un altro): lo stesso messaggio, nessun replace')
it('guasto: «Non è stato possibile aprire la conversazione.» e «Riprova» che rilegge')
it('mentre legge: lo stato di caricamento con aria-busy')
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run "src/app/(authenticated)/chat"`. Atteso: rosso.
- [ ] **Implementazione e cancellazioni nello stesso commit (D-1).**
- [ ] **Esecuzione che passa:**
  - `git grep -nwE "ChatThreadView|ChatMobile|ChatNavigationContext|ChatListMobile|ChatConversationList|NewChatView|ChatMessageList|ChatInfoPanel|ChatThreadHeader|CitationBadge|CitationBlock|DebugStepCard|DebugSummaryBar|TechnicalDetailsPanel|ResponseMetaBadge|ChatEntryOrchestrator|PageViewerPanel|persistAssistantAnswer|persistContinuedAnswer" -- src e2e __tests__` dà solo commenti, che sistema D12;
  - `git ls-files "src/app/(chat)" src/components/chat/entry src/components/chat/viewer` è vuoto;
  - `pnpm typecheck`;
  - `pnpm exec vitest run "src/app/(authenticated)/chat" src/components/chat-unified src/__tests__/architecture`;
  - `pnpm lint:orphan-testids`.
- [ ] **Commit:** `feat(web): /chat è l'elenco, i link vecchi portano al gioco (#5367)`

### Task D6: Via GameChatTab e le sue citazioni

**Files:**
- Delete, in `GC/`:
  - `GameChatTab.tsx`, `GameChatTab.stories.tsx`, `CitationChip.tsx`, `CitationModal.tsx`, `CitationPdfTab.tsx`, `CitationPdfTab.stories.tsx`, `CitationOwnershipUpsell.tsx`;
  - `ChatBubble.tsx`, `ChatBubbleSkeleton.tsx`, `ChatHistoryBanner.tsx`, `ChatInputBar.tsx`, `ConfidenceBadge.tsx`, `GameChatHeader.tsx`, `LowConfidenceDisclaimer.tsx`, `OutOfContextActions.tsx`, `SuggestedPrompts.tsx`, `TypingIndicator.tsx`;
  - i loro test in `GC/__tests__/`.
- Delete:
  - `src/hooks/queries/useGameChat.ts` e `src/hooks/queries/useCanViewPdf.ts`, coi loro test;
  - `src/app/(authenticated)/library/[gameId]/agent/_components/ChatPageSkeleton.tsx`.
- Modify: `GC/index.ts` (`:6-61`: via le esportazioni tolte)

**Interfaces:**
- Consumes: C20 (nessuno importa più `GameChatTab`); D4 (spazzata fatta).

- [ ] **Esecuzione che fallisce:** `git grep -nwE "GameChatTab|CitationChip|CitationModal|CitationPdfTab|CitationOwnershipUpsell|useGameChat|useCanViewPdf|ChatPageSkeleton|ChatHistoryBanner|LowConfidenceDisclaimer|OutOfContextActions|SuggestedPrompts|GameChatHeader|ChatBubbleSkeleton" -- src e2e` dà righe.
- [ ] **Cancellazioni.** Si cancella per nome di file, mai per cartella: la chat nuova vive in `GC/`.
- [ ] **Esecuzione che passa:**
  - lo stesso `git grep` dà solo commenti (D12);
  - `pnpm typecheck`;
  - `pnpm exec vitest run src/components/features/game-chat src/hooks/queries`;
  - `pnpm lint:orphan-testids`.
- [ ] **Commit:** `refactor(web): via GameChatTab e le sue citazioni (#5367)`

### Task D7: Via il pannello laterale della chat

**Files:**
- Create: `src/lib/games/kb-readiness.ts` (da `src/components/chat/panel/kbPanelStatus.ts`, col tipo; senza `kbStatusLabel`)
- Modify:
  - `src/hooks/queries/useGameRulesStatus.ts` (`:22,27`), `src/lib/games/game-rules-status.ts` (commento `:13`);
  - `src/components/layout/UserShell/DesktopShell.tsx` (`:7,82`);
  - `src/config/component-registry.ts`: via le voci del pannello (`:3080-3260`) e la descrizione di DesktopShell (`:3060`);
  - `src/components/admin/ui-library/component-map.ts` (`:111-117,509-517`).
- Delete:
  - `src/components/chat/panel/**`, con i test;
  - `src/lib/stores/chat-panel-store.ts` + test;
  - `src/hooks/useChatPanel.ts` + test;
  - `src/components/session/RagQuickLinks.tsx` + test.
- Test: `src/lib/games/__tests__/kb-readiness.test.ts`, `src/components/layout/UserShell/__tests__/DesktopShell.test.tsx` (`:16-18`)

**Interfaces:**
- Consumes: D1 e D2 (nessuno apre più il pannello).
- Produces: `export type KbReadiness = 'ready' | 'no-index' | 'failed' | 'indexing' | 'unknown' | 'loading'; export interface LiveKbStatus {…}; export function kbReadiness(live: LiveKbStatus, documentCount?: number): KbReadiness;`

- [ ] **Test che fallisce.** `kb-readiness.test.ts` importa `kbReadiness` da `@/lib/games/kb-readiness`, coi casi di oggi:
  - `readinessErrorCode` null e indicizzati > 0 → `ready`;
  - `DOCUMENT_PROCESSING` → `indexing`;
  - `Completed` con 0 chunk → `no-index`;
  - `Pending` senza documenti → `no-index`;
  - errore o 404 → `unknown`;
  - niente → `loading`.
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/lib/games/__tests__/kb-readiness.test.ts`. Atteso: rosso.
- [ ] **Implementazione:** spostamento, cancellazioni, registro e mappa. Poi `git grep -nwE "useChatPanel|useChatPanelStore|ChatSlideOverPanel|RagQuickLinks|kbPanelStatus" -- src e2e` → 0 fuori dai commenti. Restano commenti in file che il compito non tocca, alla stesura `__tests__/fixtures/mockup-pilots/librogame/_mocks/SetupChatMock.tsx`, `…/librogame/librogame-play-session.ts`, `features/gamebook/_librogame/SetupChat.stories.tsx`, `hooks/queries/__tests__/useGameRulesStatus.test.tsx` e `hooks/queries/__tests__/panel-queries-enabled.test.tsx`: li riscrive D12.
- [ ] **Esecuzione che passa:** `pnpm exec vitest run src/lib/games src/hooks/queries/__tests__/useGameRulesStatus.test.tsx src/components/layout src/config src/components/admin/ui-library src/components/features/game-page src/components/features/gamebook`; `pnpm typecheck`; `pnpm lint:orphan-testids`.
- [ ] **Commit:** `refactor(web): via il pannello laterale della chat (#5367)`

### Task D8: Via la chat dal drawer dell'agente

**Files:**
- Modify: `src/components/ui/data-display/extra-meeple-card/ExtraMeepleCardDrawer.tsx` (via `case 'agent'` e `AgentDrawerContent`, `:259-260,328-340`; via `liveChatData` ed `EmbeddedChatView`, `:37,88-91,138,231,247-271`), `EntityExtraMeepleCard.tsx` (`:19-20`), `index.ts` (`:16`), `types.ts` (commento `:335`)
- Delete: `entities/AgentChatDrawerLayout.tsx`, `entities/AgentExtraMeepleCard.tsx`, coi loro test
- Test: `src/components/ui/data-display/extra-meeple-card/__tests__/ExtraMeepleCardDrawer.agent.test.tsx`

- [ ] **Test che fallisce:** `it('agent: nessuna chat nel drawer, «Tipo entità non supportato»')`.
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/components/ui/data-display/extra-meeple-card`. Atteso: rosso (rende lo scheletro di `AgentDrawerContent`).
- [ ] **Implementazione:** `agent` cade nel `default` di `DrawerEntityRouter` (D-8).
- [ ] **Esecuzione che passa:** stesso comando, verde; `pnpm typecheck`.
- [ ] **Commit:** `refactor(web): via la chat dal drawer dell'agente (#5367)`

### Task D9: Via le liste su `chat_sessions`; l'hub della libreria legge i thread

**Files:**
- Modify:
  - `src/hooks/queries/useHybridHubItems.ts`: la fonte chat è `useMyConversations` (`:34,58,65,73,81,89,97,102,114-117`);
  - `src/lib/library/hybrid-hub.mappers.ts`: `conversationToHubItem` al posto di `chatToHubItem` (`:18,118-128`);
  - `src/lib/api/index.ts` (`:44,103,283,458`), `src/lib/api/clients/index.ts` (`:28`), `src/lib/api/schemas/index.ts`, `src/components/dashboard/index.ts` (`:26`);
  - `src/__tests__/architecture/session-link-producers.test.ts` (`:52`);
  - `e2e/_helpers/seedAuthSession.ts` (`:211,258`: la rotta finta dell'elenco nuovo, vuoto).
- Delete:
  - `src/hooks/queries/useChatSessions.ts`, `src/lib/api/clients/chatSessionsClient.ts`, `src/lib/api/schemas/chat-sessions.schemas.ts`;
  - `src/components/dashboard/recent-chats-section.tsx`, `src/components/features/home/HomeFeed.tsx`, `src/components/features/home/RecentSection.tsx`, coi loro test;
  - `src/components/chat-unified/MeepleChatCard.tsx`.
- Test: `src/lib/library/__tests__/hybrid-hub.mappers.test.ts`, `src/hooks/queries/__tests__/useHybridHubItems.test.tsx`, `src/hooks/queries/__tests__/panel-queries-enabled.test.tsx` (via il blocco `useRecentChatSessions`, `:31,58-70`)

**Interfaces:**
- Consumes: C1, C2 (`conversationTitle`, K11), D3.
- Produces: `export function conversationToHubItem(c: ConversationSummary): ChatHubItem`. Il titolo è `conversationTitle(c)`.

- [ ] **Decisione già presa:** il punto 8 del «Da verificare» è deciso (2026-12-14): la scheda chat dell'hub passa ai thread.
- [ ] **Test che falliscono:**
```ts
it('una conversazione diventa una voce chat: titolo, gioco, quando, link al thread')
   // toEqual({ id, entity: 'chat', title: 'Il faro e la stiva', subtitle: 'Porto Ventoso', updatedAt: lastMessageAt,
   //           href: `/library/${game.id}/agent?thread=${id}`, gameName: 'Porto Ventoso' })
it('senza titolo, la prima domanda')
it('gioco privato: href sulla rotta privata')
it('la fonte chat dell’hub legge le conversazioni, non chat_sessions')
it('un errore dell’elenco svuota solo la fonte chat')
```
- [ ] **Esecuzione che fallisce:** `pnpm exec vitest run src/lib/library src/hooks/queries/__tests__/useHybridHubItems.test.tsx`. Atteso: rosso.
- [ ] **Implementazione e cancellazioni.** Poi:
  - `git grep -nwE "useChatSessions|useRecentChatSessions|chatSessionsClient|ChatSessionSummaryDto|chatToHubItem|MeepleChatCard|RecentChatsDashboardSection" -- src e2e` → 0 fuori dai commenti;
  - `git ls-files src/components/features/home/HomeFeed.tsx` → vuoto.
- [ ] **Esecuzione che passa:** `pnpm typecheck`; `pnpm exec vitest run src/lib/library src/hooks/queries "src/app/(authenticated)/library" src/__tests__/architecture src/components/dashboard`.
- [ ] **Commit:** `refactor(web): via le liste su chat_sessions (#5367)`

### Task D10: Via gli altri orfani della chat

**Files:**
- Delete:
  - `src/components/chat-unified/EmbeddedChatView.tsx`, con `__tests__/EmbeddedChatView.{stream,tierLimit}.test.tsx` e `src/__tests__/components/chat-unified/EmbeddedChatView.test.tsx`;
  - `src/components/library/game-table/**`, con `src/lib/stores/game-table-drawer-store.ts` e il suo test;
  - `src/components/game-detail/AgentChatPanel.tsx` + test, `src/components/library/ChatDrawerSheet.tsx`;
  - `src/components/chat-unified/{CitationSheet.tsx,CitationSheet.test.tsx,SourceReference.tsx,AiLoadingState.tsx,ChatContextBar.tsx}`;
  - `src/actions/chat.ts`;
  - `src/lib/session-live/map-citation-to-chat-citation.ts` + test.
- Delete **per simbolo**, in `src/components/chat/shared/`. `AssistantMarkdown` resta, perché lo usa C16 con un import diretto.
  - Il comando di D5 qui non basta: non vede gli import dal barile (`from '@/components/chat/shared'`), e il barile `index.ts` importa ogni modulo. Per ogni simbolo esportato da `index.ts`, i consumatori si cercano per nome: `git grep -nw <Simbolo> -- src | grep -v components/chat/shared`.
  - Alla stesura gli importatori del barile erano tutti fra i file cancellati in D5, D6 e D7 (`ChatThreadView`, `ChatMobile`, `ChatMessageList`, `CitationSheet`, `ChatEntryOrchestrator`, `chat/panel/*` e i loro test). Si cancellano `messages.ts`, `pendingFirstMessage.ts`, `useChatScroll.ts`, `useThreadMessages.ts` e `types.ts`, i loro test e le loro righe del barile; il barile, vuoto, si cancella.
  - Con `types.ts` se ne vanno anche `types.test-d.ts` e `tsconfig.test-types.json`, che esistono solo per lui.
  - **Precondizione:** per ogni simbolo di quei moduli, `git grep -nw <Simbolo> -- src | grep -v components/chat/shared` dà solo file già cancellati. Se dà altro, ci si ferma e si aggiorna D12, che vuole `ChatCitationCard` (in `types.ts`) a zero.
- Delete: `src/hooks/queries/useAgentData.ts` e `src/hooks/queries/__tests__/useAgentData.test.tsx`. L'orfano nasce in questa PR (i suoi consumatori sono `game-table/*` e le due entità di D8), e i tipi che riesporta restano in `extra-meeple-card/types.ts`.
  - **Precondizione:** dopo D8 e le cancellazioni di questo compito, `git grep -nwE "useAgentThreads|useGameThreads|useAgentKbDocs|agentDataKeys|mapThreads|mapKbDocs" -- src e2e | grep -v useAgentData` dà solo il barile `src/hooks/queries/index.ts:47-53`. Se dà altro, ci si ferma e si aggiorna D12, che vuole il file cancellato.
- Modify:
  - `src/components/library/index.ts` (`:36-42`), `src/components/game-detail/index.ts` (`:5-11`), `src/hooks/queries/index.ts` (`:47-53`);
  - `src/components/library/MeepleUserLibraryCard.tsx`, `MeepleLibraryGameCard.tsx`, `src/components/catalog/MeepleGameCatalogCard.tsx`: via il foglio e `onChatClick`/`onChatPlus`; resta l'href della connessione (D2);
  - `eslint.config.mjs` (`:591-609`): la regola di confine di `chat/shared/**` resta, perché `AssistantMarkdown` sta lì; il commento e il messaggio non nominano più `chat/panel`, cancellata in D7.

- [ ] **Esecuzione che fallisce:** `git grep -nwE "EmbeddedChatView|GameTableDrawer|AgentChatPanel|ChatDrawerSheet|CitationSheet|SourceReference|AiLoadingState|ChatContextBar|usePendingFirstMessage|stashPendingFirstMessage|takePendingFirstMessage|useAgentThreads|useGameThreads|useAgentKbDocs" -- src e2e` dà righe.
- [ ] **Cancellazioni e modifiche.**
- [ ] **Esecuzione che passa:**
  - lo stesso `git grep` dà solo commenti;
  - `pnpm typecheck`;
  - `pnpm exec vitest run src/components/library src/components/catalog src/components/game-detail src/components/chat src/hooks/queries src/lib`;
  - `pnpm lint`, per la regola di confine;
  - `pnpm lint:orphan-testids`.
- [ ] **Commit:** `refactor(web): via gli orfani della chat (#5367)`

### Task D11: `useAgentChatStream` solo per l'admin, via `/api/chat-proxy` (D11)

**Files:**
- Modify: `src/hooks/useAgentChatStream.ts`:
  - via `ProxyGameContext` (`:151-155`), `proxyGameContext` (`:194`), il ramo `NEXT_PUBLIC_USE_OPENROUTER_PROXY`/`/api/chat-proxy` (`:251-263`) e i parametri (`:582,752-756`);
  - `StreamCitation.text?: string` (`:100-106`), perché dopo A8 non arriva più.
- Delete: `src/app/api/chat-proxy/route.ts`, `rate-limit.ts`, `__tests__/route.test.ts`
- Test: `src/hooks/__tests__/useAgentChatStream.test.ts`

**Interfaces:**
- Produces: `sendMessage(gameId: string, message: string, chatThreadId?: string, gameSessionId?: string)`. L'unico consumatore resta `InlineChatPanel` (`InlineChatPanel.tsx:41`).

- [ ] **Esecuzione che fallisce:** `git grep -nE "chat-proxy|proxyGameContext|ProxyGameContext|USE_OPENROUTER_PROXY" -- src` dà righe.
- [ ] **Test:**
  - `it('con NEXT_PUBLIC_USE_OPENROUTER_PROXY=true la domanda va comunque a /api/v1/agents/qa/stream')`;
  - `it('una citazione senza text si legge')`;
  - via i casi del proxy.
- [ ] **Implementazione e cancellazioni.** Lo stesso `git grep` → 0.
- [ ] **Esecuzione che passa:** `pnpm exec vitest run src/hooks/__tests__/useAgentChatStream.test.ts src/components/admin/shared-games/rag-setup`.
- [ ] **Commit:** `fix(web): via /api/chat-proxy, la chat dell'admin resta (#5367)`

### Task D12: I commenti non nominano più le chat tolte; il grep a zero (D19)

**Files:**
- Modify: solo commenti, riscritti su ciò che il codice fa oggi, nei file vivi che il comando qui sotto trova. Alla stesura erano:
  - `src/app/(public)/dev/meeple-card/step-2-audit-fixtures.ts`;
  - `src/components/chat-unified/RuleSourceCard.tsx`, `src/components/features/game-detail/GameDetailChatTab.tsx`, `src/components/features/session-live/ActionLogTimeline.tsx`, `src/components/game-night/SessionChatWidget.tsx`;
  - `src/components/pdf/PdfInlineViewer.tsx`, `src/components/pdf/PdfQuoteViewer.tsx`;
  - `src/components/showcase/stories/metadata.ts`, `src/components/ui/meeple/chat-message.tsx`, `src/components/ui/meeple/meeple-avatar.tsx`;
  - `src/hooks/queries/useGameQuestions.ts` (`useGameChat` → `useGameChatThread`; e la chiave «del pannello delle conversazioni del gioco (`ChatDrawerSheet`)», `:37`);
  - `src/hooks/queries/__tests__/useGameRulesStatus.test.tsx`, `src/hooks/queries/__tests__/panel-queries-enabled.test.tsx` (`kbPanelStatus`, `ChatSlideOverPanel`);
  - `src/__tests__/fixtures/mockup-pilots/librogame/_mocks/SetupChatMock.tsx`, `…/librogame/librogame-play-session.ts`, `src/components/features/gamebook/_librogame/SetupChat.stories.tsx` (`useChatPanelStore`);
  - `src/lib/api/clients/chatClient.ts`, `src/lib/api/clients/pdfClient.ts`, `src/components/chat/shared/AssistantMarkdown.tsx:6`;
  - `src/__tests__/architecture/dynamic-page-params-promise.test.ts` (`:104`);
  - i test e gli helper e2e rimasti.

- [ ] **Esecuzione che fallisce.** I due comandi che la PR dichiara a zero:
```bash
git grep -nwE "ChatThreadView|ChatMobile|ChatSlideOverPanel|GameChatTab|ChatConversationList|ChatListMobile|NewChatView|ChatMessageList|ChatInfoPanel|ChatNavigationContext|ChatThreadHeader|EmbeddedChatView|MeepleChatCard|AgentChatPanel|ChatDrawerSheet|AgentChatDrawerLayout|AgentExtraMeepleCard|RagQuickLinks|PageViewerPanel|CitationModal|CitationPdfTab|CitationChip|CitationOwnershipUpsell|CitationBlock|CitationBadge|CitationSheet|DebugStepCard|DebugSummaryBar|TechnicalDetailsPanel|ResponseMetaBadge|ChatEntryOrchestrator|useGameChat|useCanViewPdf|useChatSessions|useRecentChatSessions|chatSessionsClient|useChatPanel|useChatPanelStore|kbPanelStatus|ProxyGameContext|proxyGameContext|persistAssistantAnswer|persistContinuedAnswer|ChatCitationCard|ChatContextSwitcher|ChatMainArea|ChatPanelHeader|ChatSidebar|GameTableDrawer|HomeFeed|useAgentThreads|useGameThreads|useAgentKbDocs" -- apps/web/src apps/web/e2e apps/web/__tests__ | grep -v "PR #3189"
git ls-files "apps/web/src/app/(chat)" apps/web/src/app/api/chat-proxy apps/web/src/components/chat/panel apps/web/src/components/chat/entry apps/web/src/components/chat/viewer apps/web/src/components/library/game-table apps/web/src/lib/stores/chat-panel-store.ts apps/web/src/lib/api/schemas/chat-sessions.schemas.ts apps/web/src/hooks/queries/useAgentData.ts
```
  Il filtro per contenuto toglie le righe di storia che citano «PR #3189» (D-11), e non nasconde nient'altro di quei file. Atteso: righe.
- [ ] **Riscrittura dei commenti trovati.**
- [ ] **Esecuzione che passa:** i due comandi danno 0 righe e nessun file.
- [ ] **Commit:** `docs(web): i commenti non nominano più le chat tolte (#5367)`

### Task D13: Documenti e link rotto (D17)

**Files:**
- Modify:
  - `docs/for-developers/testing/frontend/visual-state-coverage.md:125`: il link diventa il nome del file in backtick, più «si legge con `git show 15d26f57cd^:docs/for-developers/specs/2026-05-12-mockup-conformity-roadmap.md`» (D-17);
  - `docs/for-developers/testing/happy-path/U4-chat-rag.md`: nella matrice (`:31-38`) le rotte `/chat` e i due rimandi, la chat del gioco e quella privata con riferimenti e pagina; le note 1 e 5 (`:20-24`);
  - `docs/for-developers/frontend/v2-migration-matrix.md:241`: `sp4-game-chat-tab` obsoleto, sostituito da `page-game-chat`;
  - `docs/for-developers/frontend/mockup-designer-review-queue.md:126`: `[x]`, riclassificato `forward-refactor-obsolete` in #5367;
  - `docs/for-developers/frontend/site-map.md`: le righe `(chat)` `:27,37,74,111`, `/chat` e i rimandi, `/library/[gameId]/agent` `:1116`, la rotta privata nuova;
  - `apps/web/README.md:223-224`.

- [ ] **Esecuzione che fallisce:**
  - `git grep -n "mockup-conformity-roadmap.md)" docs/for-developers/testing/frontend/visual-state-coverage.md` dà una riga;
  - `git grep -nE "\(chat\)|ChatThreadView|GameChatTab|CitationModal" -- docs/for-developers/frontend/site-map.md docs/for-developers/testing/happy-path/U4-chat-rag.md apps/web/README.md` dà righe.
- [ ] **Modifiche:** i due comandi danno 0, salvo righe dichiarate storiche.
- [ ] **Commit:** `docs: la chat del gioco nei documenti, link rotto (#5367)`

### Task D14: Mockup obsoleti, indice, annotazioni, storia, tetto BGG (D17)

**Files:**
- Modify:
  - `admin-mockups/design_files/sp4-game-chat-tab.fidelity.json` e `sp4-citation-pdf-viewer.fidelity.json`: `design_intent: "forward-refactor-obsolete"`, `design_intent_tracking_issue: "5367"`, `design_intent_notes`, `obsolete_tracking_issue: "#5367"`, come `sp4-game-detail-tab-chat.fidelity.json:28-35`;
  - `admin-mockups/MOCKUPS_INDEX.md`: `:73-74` obsoleti dal #5367; la riga di `page-game-chat.html` (`:169`) con le rotte fra backtick (`/library/[gameId]/agent`, `/library/private/[id]/agent`, `/chat`), senza «in attesa di approvazione»; la riga di `primitive-nav-chat-panel.html` (`:179`), che descrive il pannello come vivo «via `useChatPanel`»: pannello tolto in #5367, mockup già obsoleto;
  - i documenti che nominano la rotta segnaposto cancellata qui sotto, nello stesso commit: `docs/for-developers/frontend/site-map.md` (`:2573`, `:2590-2591`, `:2639-2640`, `:2744`), `docs/for-developers/frontend/mockup-designer-review-queue.md:76`, `docs/for-developers/user-use-cases.md:142`, `docs/for-developers/testing/happy-path/U3-library-kb.md` (`:43`, `:293-304`, `:486`) e `_coverage-map.md:69`. Restano gli audit datati, `RESULTS.md` (l'esito di un giro) e `route-gap-analysis.md`: sono storia. I numeri di riga sono quelli della stesura, prima di D13, che modifica gli stessi `site-map.md` e `mockup-designer-review-queue.md`: le sedi si trovano col `git grep` del passo «I riferimenti che restano»;
  - `admin-mockups/design_files/page-game-chat.fidelity.json` (`story_path`);
  - `.github/workflows/ci.yml:453`: `--max-baseline` alla misura nuova, con la riga di commento datata come `:444-451`.
- Delete: `src/app/(authenticated)/knowledge-base/[id]/pdf/page.tsx`, il segnaposto di `sp4-citation-pdf-viewer`: `git grep "knowledge-base/\${.*}/pdf"` → 0.
- Create: `src/app/(authenticated)/library/[gameId]/agent/page.stories.tsx`.
  - Gestori MSW, con `parameters.canonicalStates: ['default','empty','loading','error','sse']`.
  - Una storia per stato: conversazione con riferimenti, conversazione nuova con le domande, regole in lettura, NO_RESULTS, risposta in arrivo.
- Modify (generato): i `page.tsx` delle tre rotte, col blocco `MOCKUP-ANNOTATION` di `pnpm mockup-annotations:inject`.

**Interfaces:**
- Consumes: le forme degli endpoint di A e B per i gestori MSW (`.storybook/preview.tsx:5,104-106`).

- [ ] **Esecuzione che fallisce:** dopo le rotte nell'indice e prima della storia, `cd apps/web && pnpm lint:storybook-states --strict --max-baseline 1`. Atteso: `page-game-chat.html` è `coverage-gap` (no-story-path).
- [ ] **Storia, `story_path`, `pnpm mockup-annotations:inject`.** Poi `pnpm lint:bgg-mockups` dà la misura, e `ci.yml` prende quel numero.
- [ ] **I riferimenti che restano:** `git grep -n "useChatPanel" -- admin-mockups/MOCKUPS_INDEX.md` → 0; `git grep -n "knowledge-base/\[id\]/pdf" -- docs/for-developers/frontend docs/for-developers/user-use-cases.md docs/for-developers/testing/happy-path ':!docs/for-developers/testing/happy-path/RESULTS.md'` → 0, salvo righe che dicono che la rotta è stata tolta.
- [ ] **Esecuzione che passa** in locale (sulle PR verso `main-dev` questi gate non girano, `ci.yml:4-5`):
  - `pnpm lint:fidelity`;
  - `pnpm mockup-annotations:audit --denominator mappable --threshold 80`;
  - `pnpm lint:storybook-states --strict --max-baseline 1`;
  - `pnpm lint:bgg-mockups --strict --max-baseline <misura>`;
  - `pnpm lint:tokens:mockups --strict --max-baseline 1500`.
- [ ] **Commit:** `docs(mockups): obsoleti, indice e storia della chat (#5367)`

### Task D15: Spec end-to-end: dalla libreria alla domanda, sul telefono

**Files:**
- Create: `e2e/_helpers/fakeGameChatBackend.ts`, `e2e/flows/library-to-rules-question.spec.ts`. Modelli:
  - `e2e/flows/library-to-live-game.spec.ts` (tappa 2: `context.route`, `seedAuthSession`);
  - gli aiutanti SSE di `chat-answer-intent.spec.ts`, cancellato in D4, che si rilegge con `git show main-dev:apps/web/e2e/chat-answer-intent.spec.ts`.

**Interfaces:**
- Consumes: i nomi accessibili di D4; le forme JSON e SSE di A e B. Lo stream usa gli eventi `STATE_UPDATE 0`, `CITATIONS 1` (senza `text`), `TOKEN 7`, `COMPLETE 4` (con `references` e `answerMessageId`), `INLINE_CITATION 28`, `CONTINUATION_AVAILABLE 29` (lo scenario `continuation-invalid`, prima del rifiuto) e `FOLLOW_UP 8`.
- Produces:
```ts
export interface RecordedRequest { readonly method: string; readonly path: string; readonly body: unknown }
export type FakeStreamScenario = 'answer' | 'quota' | 'no-results' | 'interrupted' | 'continuation-invalid';
export interface FakeGameChatOptions {
  readonly rules?: 'ready' | 'processing' | 'missing';
  readonly privateGame?: boolean;
  readonly stream?: FakeStreamScenario;           // default 'answer'
  readonly manualPage?: 'ok' | 'forbidden';       // 'forbidden': GET /pdfs/{id}/download → 403
}
export class FakeGameChatBackend {
  constructor(page: Page, options?: FakeGameChatOptions);
  install(): Promise<void>;                       // context.route('**/api/v1/**'), serviceWorkers 'block'
  requests(method: string, path: RegExp): RecordedRequest[];
  assertEveryRequestServed(): void;               // nello smontaggio della fixture
}
export function minimalPdf(pageCount: number): Buffer; // D-15
export function captureScreens(page: Page, testInfo: TestInfo, name: string): Promise<void>;
  // 390×844 e 1280×860 (page.setViewportSize), chiaro e scuro (localStorage.theme e data-theme, D-14), allegate con testInfo.attach
```
  Il finto salva domanda e risposta coi riferimenti alla fine dello stream, come il server (D1). Gli scenari `quota`, `no-results` e `interrupted` non salvano niente. `continuation-invalid` salva la prima risposta, tagliata e col gettone, perché «Continua» c'è solo sotto una risposta salvata (C-11); è il «Continua» rifiutato a non salvare niente.

- [ ] **Test**, progetto `mobile-chrome` (390×844):
```ts
test('gioco del catalogo: dalla libreria alla domanda, e la pagina del manuale')
   // /library → «Porto Ventoso» → «Chiedi alle regole» → /library/G/agent; al più 5 domande suggerite; scrive, «Invia la domanda»;
   // POST /chat-threads con {gameId: G}; stream[0].body.chatId === thread creato; button «Regolamento (IT) · p. 2»;
   // «Puoi anche chiedere» con 2 domande; tocco → «Pagina 2 di «Regolamento (IT)», resa dal PDF», GET /pdfs/P/download; «Chiudi la pagina»
test('gioco privato: la stessa chat sulla rotta privata, riferimento senza pagina') // button «regole-draghi.pdf»; il visore apre la pagina 1
test('riaprendo il gioco si ritrova l’ultimo thread con i riferimenti')
   // dopo una risposta: pagina del gioco → «Chiedi alle regole» → l'indirizzo non ha ?thread=, la conversazione è l'ultima,
   // il riferimento apre la pagina; poi «Le tue domande» → ?thread=<id> → la stessa conversazione
test('«Nuova conversazione» apre un thread pulito, e /chat elenca i due col nome del gioco')
test('lo stile si sceglie per conversazione')      // «Stile: Auto» → «Risposta secca» → PATCH /chat-threads/<id>/agent; la domanda dopo, stesso chatId
test('regole da caricare: la chat dice perché e porta al caricamento') // «Per fare domande servono le regole», «Carica PDF»; nessuna POST allo stream
test('i link vecchi portano alla chat del gioco')  // /chat/new?game=G → /library/G/agent; /chat/<t> → /library/G/agent?thread=<t>
// scenari dei rifiuti: ognuno chiama captureScreens, che danno le schermate della PR (D-16)
test('la quota spegne il campo e dice quando riparte')              // stream 'quota': TIER_LIMIT_TITLE, «Puoi chiedere di nuovo dalle …», nessun link
test('NO_RESULTS col nome del gioco e «Prova a chiedere»')           // stream 'no-results': «Non l'ho trovato nel manuale di Porto Ventoso.»
test('risposta interrotta con «Riprova»')                            // stream 'interrupted': «Risposta incompleta»; «Riprova» rifà la domanda
test('«Continua» rifiutato')                                         // stream 'continuation-invalid': «La risposta resta tagliata», niente «Continua»
test('la pagina del manuale che non si apre (403)')                  // manualPage 'forbidden': «Questa pagina non si può aprire», solo «Chiudi»
```
- [ ] **Esecuzione:** `pnpm exec playwright test e2e/flows/library-to-rules-question.spec.ts --project=mobile-chrome`. Atteso: verde. Per vederlo rosso, si perturba `GameChat` togliendo il campo.
- [ ] **Gate:** `pnpm lint:orphan-testids`, `pnpm lint:blind-tests`, `pnpm lint:orphan-specs` verdi.
- [ ] **Commit:** `test(e2e): dalla libreria alla domanda, sul telefono (#5367)`

### Task D16: Spec axe della chat e delle conversazioni

**Files:**
- Create: `e2e/a11y/game-chat.spec.ts`. Gira con `pnpm test:a11y:e2e` (`scripts/run-a11y-e2e.mjs:29-37`, progetto `desktop-chrome`).

**Interfaces:**
- Consumes: `FakeGameChatBackend` (D15), `seedAuthSession`, `seedCookieConsent`, `@axe-core/playwright` con `WCAG_TAGS = ['wcag2a','wcag2aa','wcag21a','wcag21aa']` (`e2e/a11y/game-detail.spec.ts:43`).

- [ ] **Test:**
```ts
for (const theme of ['light', 'dark'] as const) {
  test(`chat con risposta e riferimenti, ${theme}: nessuna violazione AA`) // localStorage.theme; html data-theme prima di axe (D-14)
  test(`pagina del manuale aperta accanto alla risposta, ${theme}`)
  test(`«Le tue conversazioni» piena, ${theme}`)
}
test('conversazione nuova con le domande suggerite')
test('regole non pronte (in lavorazione e da caricare)')
test('quota esaurita')
test('«Le tue conversazioni» vuota')
test('finestre di rinomina e cancellazione aperte')
// a 390×844 (page.setViewportSize), la resa del telefono, che il progetto desktop-chrome altrimenti non vede:
for (const theme of ['light', 'dark'] as const) {
  test(`telefono: pagina del manuale a tutto schermo, ${theme}`)   // il Dialog sotto i 1024 px (C14)
  test(`telefono: fogli di rinomina e cancellazione, ${theme}`)    // dal basso (C2)
}
// ogni test: expect(results.violations).toEqual([])
```
- [ ] **Esecuzione:** `pnpm exec playwright test e2e/a11y/game-chat.spec.ts --project=desktop-chrome`, poi `pnpm test:a11y:e2e` intero (esce 0).
- [ ] **Commit:** `test(e2e): axe sulla chat del gioco e sulle conversazioni (#5367)`

### Task D17: Verifica finale

- [ ] **Backend:**
  - `dotnet test apps/api/tests/Api.Tests/Api.Tests.csproj -c Release --filter "Category=Unit"`;
  - le integrazioni toccate per nome di classe: `ChatThreadAnswersEndpointTests`, `StreamQaSseContractCharacterizationTests`, `AnswerQuotaEndpointsIntegrationTests`, `MyConversationsEndpointTests`, `GamePdfsViewerAnswersEndpointTests`, `CreateSessionQuotaIntegrationTests`, `CreateSessionAttachToGameNightAccessIntegrationTests`;
  - `dotnet ef migrations has-pending-model-changes` pulito.
- [ ] **Frontend, i gate di Dev Fast:**
  - `pnpm lint` (`local/no-hardcoded-color-utility`, `local/no-unguarded-img`), `pnpm typecheck`;
  - `pnpm lint:tokens`, `pnpm lint:ssr-pdf`, `pnpm lint:orphan-specs`, `pnpm lint:orphan-testids`, `pnpm lint:blind-tests`;
  - `pnpm test:eslint-rules`;
  - `pnpm exec vitest run` intero, salvando il log su file prima di ogni rilancio.
- [ ] **I gate che girano solo verso `main`/`main-staging`, in locale:** quelli di D14, `pnpm build` e `node scripts/check-bundle-budgets.mjs`. La chiave `/library/[gameId]/agent` si fissa sulla misura.
- [ ] **I due comandi di D12 danno 0**, e si incollano nella PR.
- [ ] **Mutanti**, uno alla volta, dopo un commit verificato. Oltre a quelli dei compiti, ognuno di questi deve far cadere il test nominato:
  - `applyStreamEvent` che copia il `text` delle citazioni in `answer` → C9 «le citazioni non entrano nel turno» e C19 «nessun testo del manuale arriva a schermo»;
  - `stop` senza `abort()` → C12 «Ferma annulla la richiesta»;
  - la rilettura del thread saltata → C12 «a stream chiuso rilegge il thread»;
  - `ChatTranscript` che mostra i riferimenti durante `writing` → C16 «durante la risposta: niente «Nel manuale»»;
  - il `Link` di nuovo in `TierLimitNotice` → C6;
  - la sostituzione del titolo con una stringa invece che con una funzione → C10 «un titolo con $& entra com’è»;
  - un 403 classificato `network` → C13 e C14;
  - `createThread` all'apertura → C11 e C19 «senza creare thread»;
  - la dettatura che chiama `onSend` → C15;
  - `conversationGroupOf` con `days < 6` → D3 «sei giorni di calendario fa: week»;
  - `threadChatHref` con `gameId` prima di `privateGameId` → C1;
  - `/chat/new` senza l'alias `gameId` → D5;
  - `/chat/[threadId]` che su un 403 fa `replace('/chat')` → D5 «403»;
  - `QuestionsSection` senza `?thread=` → D1;
  - `conversationToHubItem` con href `/chat/<id>` → D9;
  - `titleToSave` che manda `''` → C2.
- [ ] **Niente telefono vero** («Da verificare» 13).
  - Il disegno (§ «Come si verifica una tappa») chiede un telefono Android con `adb reverse`.
  - Per decisione dell'utente del 2026-12-09, scritta nella DoD di #5297 e in #5304, le tappe si provano in locale nel browser del PC, a 390×844 e a desktop, in chiaro e in scuro, con le schermate nella PR. Il telefono torna con #5304.
  - La PR lo dice, con quel rimando.
- [ ] **Prova in locale con immagini costruite dall'albero committato** (D-16):
  - `SHA=$(git rev-parse --short HEAD)`;
  - `git archive --format=tar HEAD | docker build -t meepleai-api:sim-$SHA -f apps/api/src/Api/Dockerfile -`;
  - `git archive --format=tar HEAD:apps/web | docker build -t meepleai-web:sim-$SHA -f Dockerfile --build-arg NEXT_PUBLIC_API_BASE=http://localhost:18080 --build-arg NEXT_PUBLIC_APP_URL=http://localhost:13000 --build-arg NEXT_PUBLIC_SITE_URL=http://localhost:13000 -`;
  - container `meepleai-api-sim`, sulla rete `meepleai`, porta `127.0.0.1:18080:8080`:
    - `--entrypoint /scripts/load-secrets-env.sh` con argomenti `dotnet Api.dll`. L'immagine ha `ENTRYPOINT ["dotnet","Api.dll"]` (`Dockerfile:117`), e lo script non c'è: arriva da un bind come nel compose (`infra/docker-compose.yml:72-77`);
    - i due bind, in stile Windows con `MSYS_NO_PATHCONV=1`: `infra/scripts/load-secrets-env.sh:/scripts/load-secrets-env.sh:ro` e la cartella `infra/secrets` decifrata (`make secrets-sync`) su `/app/infra/secrets:ro`; più il volume `meepleai_pdf_uploads:/app/pdf_uploads`;
    - `-e Cors__AllowedOrigins__0=http://localhost:13000` (forma ad array), DB `meepleai_verify`;
  - container `meepleai-web-sim`: `API_BASE_URL=http://meepleai-api-sim:8080`, `127.0.0.1:13000:3000`;
  - il file env sta nello scratchpad, non si stampa mai, e si cancella a fine prova.
- [ ] **Percorso vero in Chrome** con `serviceWorkers: 'block'`, a 390×844 (`isMobile`, `hasTouch`) e a 1280×860, in chiaro e in scuro.
  - Gioco del catalogo indicizzato: libreria → «Chiedi alle regole» → domanda → riferimento → pagina del manuale (a tutto schermo e accanto) → riapertura da «Le tue domande» → «Nuova conversazione» → `/chat` con i due thread → rinomina → cancellazione.
  - Lo stesso per un gioco privato con PDF.
  - Gli altri casi: un gioco senza PDF; un PDF `NoText` in «Regole e documenti»; `/chat/new?game=` e `/chat/<id>`; `?tab=aiChat`.
  - **«Ferma» (Review Focus 2):** dopo «Ferma», `GET /chat-threads/{id}` non ha lo scambio e `ai_request_logs` ha `Cancelled`.
  - Le schermate vanno nella PR, una per schermata cambiata e per tema. Quota e rifiuti vengono dagli scenari di D15 (`captureScreens`), e la PR lo dichiara.
- [ ] **Gli spec in locale:** `pnpm exec playwright test e2e/flows/library-to-rules-question.spec.ts --project=mobile-chrome` e `pnpm test:a11y:e2e` verdi, con l'esito nella PR.
- [ ] **La PR, verso `main-dev`.**
  - Il corpo contiene l'elenco dei pezzi tolti, i comandi di D12 a zero e i file tenuti dal riuso (D5, D10).
  - Riporta i punti del «Da verificare»: quelli del gruppo (a) con la risposta già registrata nella issue, quelli del gruppo (b) con la risposta dell'utente.
  - Chiude con «Closes #5362», «Closes #5363» e «Closes #5367» (B-9).
  - Dopo il merge si aggiornano la checklist di #5297 e la DoD di #5367.

## Cosa resta fuori

- **#5365:** il controllo anti-copia sul testo della risposta. Questa tappa toglie solo il testo del frammento dallo stream (D5).
- **#5366:** il ritiro di `chat_sessions` nel backend (pila `ChatSession`, lettori in `GetGameInLibraryStatusQueryHandler`, `AchievementRuleEvaluator`, `GetActivityFeedQueryHandler` e gli altri del digest §4).
  - Comprende le due rotte rimaste senza chiamanti web: `POST /chat-threads/{id}/messages` e `PUT …/messages/{id}/answer`.
  - Comprende anche i client `api.chat.addMessage` e `replaceAssistantAnswer`.
- **La tappa 4:**
  - la navigazione: la scheda «Chat» della barra mobile, «Altro» su desktop, Ctrl/Cmd+N, il reset della password che porta a `/chat`;
  - «Tu» con l'elenco delle conversazioni (vedi il «Da verificare» 10c);
  - i mockup della navigazione (`primitive-nav-topbar`, `primitive-nav-bottom-mobile`) da marcare obsoleti.
- **#5350:** l'assistente della pagina live per i giochi privati (`LiveSessionAssistantDirectory`). La pagina live è fuori perimetro.
- **Pulizie trovate e non fatte:** lo stato di debug di `useAgentChatStream` è il «Da verificare» 9. `useAgentData`, che resta senza consumatori dopo D8, si cancella in D10.
- **Spec e2e già scollegati dalla chat di oggi:** `admin-first-time-setup/03-…` e `05-…`, e `utils/admin-setup-helpers.ts:186`, aspettano una risposta di `/api/v1/chat/messages` nel wizard admin. Non dipendono da questa tappa (D4).
