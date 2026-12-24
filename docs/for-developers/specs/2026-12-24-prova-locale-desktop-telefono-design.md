# Prova locale prima della serata: desktop, poi telefono

**Data:** 2026-12-24 · **Stato:** approvato dall'utente il 2026-12-24 · **Ordine vivo delle issue:** #5504 · **Piano:** `docs/superpowers/plans/2026-12-24-prova-locale-desktop-telefono.md` · **Scaletta:** `docs/for-developers/qa/2026-12-24-prova-locale-scaletta.md`

## Perché

L'utente vuole usare l'app a una serata di gioco vera. È una sua decisione del 2026-12-23, scritta in #5504, sezione «Prova a una serata di gioco». Prima della serata si fa una prova generale sul PC, poi una sul telefono. Non c'è un server: tutto gira sullo stack Docker locale, e il telefono dell'utente lo raggiunge con `adb reverse`.

## Decisioni dell'utente (2026-12-24)

- **La prima prova si fa senza l'entità serata.** Si giocano più partite di fila dalla pagina del gioco, con gli ospiti aggiunti per nome dal foglio «Chi gioca?». Era la proposta del panel in #5504.
- **I dati che arrivano a DeepSeek, o a un altro provider IA, non contano né per la prova né per la serata.** La protezione dei dati verso i modelli è una funzione del prodotto, che la serie su #5476 porta avanti nel suo ordine, non un prerequisito d'uso.
- **L'ordine è quello ibrido (C):**
  1. l'ambiente e le due correzioni brevi;
  2. la prova sul desktop;
  3. le correzioni di ciò che la prova ha bloccato;
  4. la prova sul telefono;
  5. la serata vera.

## Obiettivi

- Arrivare alla serata sapendo cosa funziona, con già corretti i difetti che falsano la prova.
- Raccogliere dall'uso ciò che la lettura del codice non vede: le letture del 2026-12-24 vengono dal codice di `origin/main-dev` `b933f5cc57`, non da risposte HTTP osservate.
- Trasformare le domande vere fatte alla chat in casi per il banco di misura di #4482.

## Non obiettivi

- **L'entità serata e l'ingresso degli altri giocatori con un loro dispositivo:** la tappa 5 di #5297, #5497, #5356, #5353, il blocco `kb_not_ready` di #4729, il link da ospite #5520, il codice #5492, e il 403 su `/sessions/{id}` per chi entra con il codice di una partita live (senza issue: si apre dopo averla cercata). Tornano dopo la serata.
- **I telefoni degli amici.** `adb reverse` porta allo stack solo il telefono dell'utente, e #5304 (il tunnel) resta parcheggiata.
- **Le esposizioni di dati che una prova fra amici non incontra.** Sono #5503, #5490, #5491, #5493, #5494, #5495 e #5515, e restano nei loro binari e nel loro ordine.
- **Le issue P1 di estetica e accessibilità,** che non fermano la prova: #4060, #4562, #5441, #5443, #5415, #5357, #5487, #4755, #4370 e #5375. Restano nei binari B e F. Durante la prova si annotano, non si correggono.

## Anti-obiettivi

- Provare contro un'immagine vecchia: oggi la web è dell'8/12 e non ha il foglio «Chi gioca?», l'API è del 20/12. Una prova così descrive il passato.
- Perdere il database locale con le migrazioni dal 21/12 in poi, che su quel database non sono mai state provate.
- Segnalare come nuovi i difetti già noti.

## Vincoli

- **Tre terminali lavorano sulla stessa macchina, con suite pesanti e Testcontainers.** La ricostruzione dello stack si fa a macchina libera o dentro `heavy.sh`, e non tocca i loro container.
- **La sessione libera porta #5515 fino in fondo** prima delle P1 della serata dei binari D, E, F e G (decisione del 2026-12-23). #4482 sta nel binario E.
- **Il modello.** Rispondono DeepSeek (il profilo v16 e la strategia Balanced) e, come riserva, Llama 3.3 70B via OpenRouter. L'assistente in partita funziona solo con `deepseek-flash`, l'unico che dichiara il tool calling. La prova usa questa configurazione così com'è. Il tetto è di 1 USD al giorno, e la chiave OpenRouter ha un limite di 1 USD.
- **Il login ha un limite di 10 al minuto per IP,** e PC e telefono contano come uno solo.
- **La fotocamera è bloccata da `Permissions-Policy: camera=()`.** Il mirino di «Foto» ripiega sul selettore di file.
- **Il reranker su CPU non riordina mai:** il timeout è di 5 s, gli servirebbero 50-93 s (#4504). Ogni domanda costa quindi 5 s in più.

## Approcci considerati

- **A. Provare subito, correggere dopo.** È veloce, ma #5592, il totale sbagliato nell'elenco dei giocatori, falsa la parte dei punteggi.
- **B. Correggere prima, poi provare.** #4482 richiede giorni di taratura sul banco, e per la decisione del 23/12 arriva solo dopo tutta #5515: la prova slitterebbe di settimane, e le correzioni non sarebbero provate dall'uso.
- **C. Ibrido. È quello scelto.** Si prova presto senza i difetti che falsano i punteggi, e la scelta su #4482 si rinvia a quando la prova avrà mostrato quanto pesa.

## Il percorso della prova (senza serata)

1. **Primo ingresso.**
   - Login con l'account del proprietario.
   - Invito di un secondo account da `/admin/users/invitations`: il link arriva in Mailpit, e lo si apre in un secondo profilo del browser.
   - Accettazione, onboarding, banner dei cookie.
2. **Libreria e pagina del gioco.**
   - Un gioco del catalogo con la KB pronta; un gioco privato creato con «Crea e Continua».
   - Documenti e regole della casa.
   - Il foglio «Chi gioca?»: ospiti per nome, più il secondo account, che conferma il posto dalle notifiche (#5368, PR #5521).
3. **Chat del gioco.** Domande in italiano su un manuale inglese, un seguito, e una domanda che dipende da una regola della casa.
4. **Partita live.**
   - Punteggi per round, e la correzione di un punteggio, che mostra il valore di prima.
   - L'assistente: proposta di punteggio, conferma, poi una nuova richiesta.
   - «Foto», con la galleria locale; «Strumenti», su un gioco del catalogo.
   - Fine della partita, poi una seconda partita di fila.
5. **Il secondo giocatore, in forma ridotta.** Il secondo account, dal secondo profilo del browser, segue la partita.

## Fasi

0. **Ambiente e correzioni brevi.**
   - Un worktree staccato su `origin/main-dev`. Build dell'API, e build della web con i build arg di `compose.dev.yml`.
   - `pg_dump` del database `meepleai_staging`.
   - Avvio con `API_IMAGE`/`WEB_IMAGE` e gli stessi file `-f` dello stack di oggi, più Mailpit.
   - Controllo nel bundle servito che la build sia quella di HEAD.
   - La correzione breve spetta al terminale UI: #5436, prima della fetta 3 di #4728. #5592 è già unita (#5593, `a94cdb58b4`).
1. **Prova sul desktop.**
   - Una scaletta per passo, con esito `PASS | FAIL | SKIP` nel formato di `docs/for-developers/qa/2026-06-09-manual-test-main-dev.md`, e l'elenco dei difetti noti con il loro aggiramento.
   - Ogni difetto nuovo diventa una issue, dopo averlo cercato fra le aperte.
   - Le domande alla chat si salvano come casi per #4482.
2. **Correzioni.**
   - Ciò che la prova ha bloccato.
   - Una decisione dell'utente, con i dati della prova davanti: #4482 resta dietro #5515, o la prende un'altra sessione?
   - Le candidate, secondo le letture: #4722 (la richiesta dopo una conferma), #5489 (le istantanee di «Foto»: riparare o ritirare, decisione aperta) e #4504.
3. **Prova sul telefono.** `adb connect` con la porta del debug wireless, `adb reverse` di 3000, 8080, 9000 e 8025, poi lo stesso percorso. Il secondo account resta sul PC.
4. **Serata vera.** Dopo, si riprendono le issue dell'entità serata.

## Lasciato al piano

- I comandi esatti della fase 0, e il punto in cui la si lancia rispetto alle suite degli altri terminali.
- La scaletta passo per passo, con i dati di prova: quale gioco del catalogo, quale manuale inglese, quali domande. Sta nella scaletta, non nel piano.
- L'elenco dei difetti noti, ciascuno con il suo aggiramento.
- Il file dell'esito: `docs/for-developers/qa/2026-12-xx-prova-locale-desktop.md`, e poi quello del telefono.
- L'aggiornamento di #5504, nella sezione «Prova a una serata di gioco», con le decisioni del 2026-12-24.
