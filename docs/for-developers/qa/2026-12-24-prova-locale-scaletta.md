# Prova locale: scaletta per desktop e telefono

**Design:** `docs/for-developers/specs/2026-12-24-prova-locale-desktop-telefono-design.md` · **Piano:** `docs/superpowers/plans/2026-12-24-prova-locale-desktop-telefono.md` · **Ordine delle issue:** #5504

La scaletta si usa due volte: la prima sul web desktop, la seconda sul telefono. Per ogni prova se ne fa una copia, `2026-12-<gg>-prova-locale-desktop.md` e poi `…-telefono.md`, e si compila la colonna di quel dispositivo.

Ogni riga riceve un esito:
- `PASS`;
- `FAIL`, con il numero della issue, già aperta o nuova;
- `SKIP`, con il motivo.

Un `FAIL` su un difetto già noto non è un difetto nuovo: lo si annota con la issue della tabella «Difetti noti».

La prima prova si fa **senza l'entità serata**: partite dalla pagina del gioco, con gli ospiti aggiunti per nome. Le serate, i link da ospite e l'ingresso con il codice non fanno parte di questa prova.

## Ambiente

| Componente | Indirizzo | Verifica |
|---|---|---|
| Web | http://localhost:3000 | 200, e la build è quella di HEAD (riga P1) |
| API | http://localhost:8080/health | 200 |
| Mailpit | http://localhost:8025 | 200: le email di invito e di verifica arrivano qui |
| Postgres | `meepleai-postgres`, database `meepleai_staging` | backup fatto prima delle migrazioni |
| Embedding | `meepleai-embedding`, `intfloat/multilingual-e5-base` | sano |
| Reranker | `meepleai-reranker` | sano, ma su CPU non riordina mai entro i 5 s (#4504) |

**Sul telefono.** Si usa solo `http://localhost:3000`, attraverso `adb reverse`. Mai l'IP del PC: con quello si perdono i cookie `Secure`, `crypto.randomUUID`, il CORS e gli hub.

## Account

| Chi | Dove | Credenziale |
|---|---|---|
| Proprietario, host | profilo A del browser (sul telefono: Chrome del telefono) | account superadmin personale, `SEED_BADSWORM_PASSWORD` in `infra/secrets/admin.secret` |
| Amico con account | profilo B del browser, **sempre sul PC** | l'account creato al passo 1.3 dall'invito |
| Ospiti | nessun dispositivo | solo un nome: «Anna» e «Bruno» |

Le password non si scrivono in questo file.

## Dati di prova

- **Gioco principale:** Catan, del catalogo, con il regolamento inglese pronto per la RAG (12 pagine), per 3-4 giocatori.
- **Confronto con un manuale italiano:** Pandemic e 7 Wonders. Le stesse domande in italiano su un manuale italiano dicono se il difetto di #4482 dipende dalla lingua.
- **Gioco privato:** «Gioco di prova», creato al passo 2.4.
- **Regola della casa su Catan:** «Al primo giro, se esce il 7 si ritirano i dadi.»

## Difetti noti

Si annotano, non si segnalano di nuovo.

| Issue | Dove | Cosa si vede | Come si aggira |
|---|---|---|---|
| #4060 | ogni pagina, al primo ingresso | il banner dei cookie copre il fondo, ed è alto sul telefono | «Accetta» subito |
| #5375 | 1.4 | chi accetta un invito si chiama «Player-…» | cambiare il nome da `/profile` |
| #4370 | tutte | lingua, tema e privacy salvati non si applicano | la lingua segue quella del browser |
| #5436 | 2.4 | «Salta PDF» dice «Gioco "null" aggiunto» e non crea niente | «Crea e Continua →», poi saltare il PDF al secondo passo. Va provato dopo la correzione |
| #5573 | 2.5, gioco privato | dopo un ricaricamento il foglio «Chi gioca?» si riapre | non ricaricare con il foglio aperto |
| #5359 | `/games/[id]`, regole della casa | dopo «Elimina» il fuoco si perde | usare le regole della casa della pagina del gioco in libreria |
| #5428 | libreria | un gioco tolto risulta in libreria per circa 100 s | aspettare |
| #4482, #4504 | 3, 4.7 | in italiano su un manuale inglese il passaggio giusto non arriva; ogni risposta costa 5 s in più | nessuno: si annota nella tabella «Casi per #4482» |
| #5567 | 3.4 | la chat ignora le regole della casa e la partita in corso | chiedere all'assistente in partita (4.7) |
| #5568 | 3.2 | un seguito («e se…?») si cerca alla lettera | fare domande complete |
| #5441 | 3, menu «Stile» | la descrizione della voce evidenziata non si legge | leggere il nome della voce |
| #4728 | 4.4 | manca «Annulla» su un punteggio corretto | riscrivere a mano il valore di prima |
| #4722 | 4.6 | dopo una conferma, la richiesta successiva spesso non crea la proposta | riformulare, o segnare a mano in «Punti» |
| #5426 | 4.6 | l'assistente regge un solo dispositivo per host | usare l'assistente da un dispositivo solo |
| #5489 | 4.8 | le istantanee di «Foto» restano su «Caricamento…» e poi vuote | usare la galleria locale |
| #5351 | 4.9 | «Strumenti»: avvisi in inglese, colori fissi; su un errore torna alla pagina del gioco senza dire perché | punti e turni dalle schede della pagina live |
| #5350 | 4.12 | sul gioco privato l'assistente non ha il contesto del gioco | giocare un gioco del catalogo |
| #4755 | 5 | le partite finite non stanno in «Partite attive» | cercarle in `/play-records` |
| #4562, #5443, #5487 | varie | contrasto basso, avviso offline in inglese, barra della partita in corso | nessuno, si annotano |
| — | 4.8, sul telefono | la fotocamera live è vietata da `Permissions-Policy: camera=()` | il selettore di file, con «Scatta» del telefono |

**Limiti da tenere a mente.**
- Login: 10 al minuto per IP, e PC e telefono contano come uno solo.
- IA: 1 USD al giorno (UTC), e la chiave OpenRouter ha un limite di 1 USD.
- Piano gratuito: tre partite attive (alla quarta: 400 «Session limit reached») e tre giochi privati.

## Passi

`D` = desktop, `T` = telefono.

### P · Preparazione

| # | Azione | Atteso | D | T | Note |
|---|---|---|---|---|---|
| P1 | `docker image inspect meepleai-web` e `meepleai-api`: tag e data; `docker exec meepleai-web sh -c 'grep -rl "al posto di {before}" /app/.next \| head -1'` | tag `main-dev-<sha>` uguale a `git rev-parse --short=10 origin/main-dev`; il grep trova un file | | | |
| P2 | `curl` di `localhost:8080/health`, `localhost:3000`, `localhost:8025` | tutti 200 | | | |
| P3 | solo T: `adb connect <ip>:<porta>` del debug wireless, poi `adb reverse` di `tcp:3000`, `tcp:8080`, `tcp:9000` e `tcp:8025` | `adb reverse --list` mostra le quattro porte | — | | |
| P4 | dati del sito: alla prima apertura dopo una build nuova, cancellarli (service worker) | la pagina non serve il bundle vecchio | | | |

### 1 · Primo ingresso

| # | Azione | Atteso | D | T | Note |
|---|---|---|---|---|---|
| 1.1 | profilo A: login con l'account del proprietario | si entra; il banner dei cookie si accetta (#4060) | | | |
| 1.2 | `/admin/config` → General → Registration Mode: leggere, non cambiare | è solo su invito | | — | |
| 1.3 | `/admin/users/invitations`: invitare un indirizzo inventato (es. `amico.prova@example.com`) | l'email arriva in Mailpit | | — | |
| 1.4 | profilo B: aprire il link di Mailpit, scegliere la password, fare l'onboarding | si entra; il nome «Player-…» si cambia da `/profile` (#5375) | | — | |
| 1.5 | profilo B: se è richiesta la verifica dell'email, aprirla da Mailpit | le pagine successive non rimbalzano al login | | — | |

### 2 · Libreria e pagina del gioco (profilo A)

| # | Azione | Atteso | D | T | Note |
|---|---|---|---|---|---|
| 2.1 | `/library`: Catan c'è; se manca, aggiungerlo dal catalogo | Catan in libreria, con la copertina | | | |
| 2.2 | pagina di Catan: «Documenti» | il regolamento inglese è pronto | | | |
| 2.3 | pagina di Catan: regole della casa: aggiungere la regola dei «Dati di prova», poi aggiungerne e cancellarne una di prova | la regola resta dopo un ricaricamento; la cancellazione sparisce | | | |
| 2.4 | «Aggiungi» → gioco privato «Gioco di prova» con «Crea e Continua →»; dopo la correzione di #5436, provare anche «Salta PDF» | il gioco compare in libreria | | | |
| 2.5 | pagina di Catan: aprire e chiudere il foglio «Chi gioca?» senza avviare | si apre, si chiude, l'indirizzo torna pulito | | | |

### 3 · Chat del gioco (Catan)

Ogni domanda va anche nella tabella «Casi per #4482».

| # | Domanda | Atteso | D | T | Note |
|---|---|---|---|---|---|
| 3.1 | «Quando esce il 7, chi deve scartare e quante carte?» | chi ha più di 7 carte ne scarta la metà, arrotondata per difetto; con la citazione della pagina | | | |
| 3.2 | seguito: «E se ne ho esattamente 7?» | nessuno scarto (#5568, se manca) | | | |
| 3.3 | «Quanti punti vale la strada più lunga, e quante strade servono?» | 2 punti, almeno 5 strade di fila | | | |
| 3.4 | «Al primo giro cosa succede se esce il 7?» | la regola del manuale; la regola della casa non arriva (#5567) | | | |
| 3.5 | confronto su Pandemic: «Quante carte giocatore si pescano alla fine del turno?» | 2 | | | |
| 3.6 | confronto su 7 Wonders: «Quante ere ci sono in una partita?» | 3 | | | |
| 3.7 | il tempo di risposta di 3.1 (dal clic alla prima parola) | annotato in secondi | | | |

### 4 · Partita live (Catan, profilo A host)

| # | Azione | Atteso | D | T | Note |
|---|---|---|---|---|---|
| 4.1 | pagina di Catan → foglio «Chi gioca?»: ospiti «Anna» e «Bruno» per nome, più il posto proposto all'account B | il foglio mostra quattro giocatori | | | |
| 4.2 | profilo B: confermare il posto dalle notifiche | B risulta seduto | | | |
| 4.3 | avviare la partita | si apre la pagina live, con l'elenco dei giocatori | | | |
| 4.4 | «Punti», round 1: un punteggio a testa, poi correggerne uno | l'elenco dei giocatori mostra i **totali** (#5592, corretta); la correzione dice «scritto X al posto di Y»; «Annulla» manca (#4728) | | | |
| 4.5 | round 2: un punteggio a testa | i totali sommano i due round | | | |
| 4.6 | assistente: «Segna 2 punti ad Anna per la strada più lunga» → conferma; subito dopo, «Segna 1 punto a Bruno» | la prima proposta si conferma e il totale cambia; la seconda può non creare la proposta (#4722) | | | |
| 4.7 | assistente: «Al primo giro cosa succede se esce il 7?» | risponde con la regola della casa | | | |
| 4.8 | «Foto»: aggiungere una foto (sul telefono, con il selettore e «Scatta») | la foto compare nella galleria locale; le istantanee restano vuote (#5489) | | | |
| 4.9 | «Strumenti»: dadi o timer | funzionano; testi in inglese (#5351) | | | |
| 4.10 | profilo B, sul PC: guardare la partita mentre A scrive un punteggio | i totali si aggiornano senza ricaricare | | | |
| 4.11 | chiudere la partita | si vede il riepilogo | | | |
| 4.12 | seconda partita di fila dalla pagina del gioco, con gli stessi giocatori | parte; se il limite del piano risponde 400, annotarlo e chiudere le partite vecchie | | | |
| 4.13 | partita breve sul «Gioco di prova», con una domanda all'assistente | l'assistente risponde senza il contesto del gioco (#5350) | | | |

### 5 · Dopo la partita

| # | Azione | Atteso | D | T | Note |
|---|---|---|---|---|---|
| 5.1 | `/play-records` | le partite chiuse ci sono, con i totali giusti | | | |
| 5.2 | pagina di Catan: la storia delle partite | le due partite di Catan | | | |

### Solo telefono

| # | Azione | Atteso | T | Note |
|---|---|---|---|---|
| T1 | ogni pagina della prova, in verticale | niente scorrimento orizzontale; la tastiera non copre il campo in cui si scrive | | |
| T2 | pagina live con lo schermo che si spegne e si riaccende | la partita riprende, i punteggi ci sono | | |
| T3 | Wi-Fi spento per dieci secondi e poi riacceso | compare l'avviso offline (#5443), poi la pagina riprende | | |

## Casi per #4482

| Domanda | Gioco | Lingua del manuale | La risposta ha il passaggio giusto? | Pagina citata | Secondi |
|---|---|---|---|---|---|
| | | | | | |

## Un difetto nuovo

1. Cercarlo fra le aperte: `gh issue list --state open --search "<parole del sintomo>"`.
2. Se non c'è, aprire una issue con il passo della scaletta, l'atteso, l'osservato, lo screenshot e lo SHA di `origin/main-dev` della riga P1.
3. Priorità: P1 se blocca un passo, P2 se lo peggiora, P3 se è estetica.
4. Annotarla nella colonna dell'esito e nella sezione «Prova a una serata di gioco» di #5504.
