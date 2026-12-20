# AgentMemory Bounded Context

## Responsabilita

Gestisce la memoria persistente degli agenti AI relativa ai giochi e ai gruppi di gioco.

Cosa arriva davvero a un prompt (#5386):
- le house rule vanno tutte nel contesto dell'assistente della partita live, e una sola, quella che corrisponde alla domanda, nella Q&A non in streaming;
- le note e le preferenze del gruppo non arrivano a nessun prompt. Il vecchio `AgentMemoryContextBuilder`, che le avrebbe portate, non aveva chiamanti ed è stato tolto. Se debbano arrivarci si decide in una issue a parte.

Limiti delle house rule, per gioco e proprietario (`HouseRuleLimits`, #5386):
- al massimo 20 regole, 6000 caratteri in totale e 2000 per regola;
- il dominio li applica a ogni aggiunta e modifica. Una modifica che non fa crescere il totale supera il controllo del totale, ma la regola modificata deve stare nei 2000 caratteri: una regola salvata più lunga si può solo accorciare fino a 2000;
- il prompt dell'assistente usa gli stessi limiti, per le righe salvate prima del tetto.

Limiti delle note e del glossario, per gioco e proprietario (`GameMemoryLimits`, #5421). Stanno nella stessa riga delle house rule, e l'assistente della partita live la legge e la deserializza intera a ogni turno e a ogni chiamata dei suoi strumenti:
- al massimo 20 note, di 5000 caratteri ciascuna;
- al massimo 100 voci di glossario, tutte le lingue insieme. Un termine arriva a 200 caratteri, una definizione a 2000 (misurati dopo il trim, come si salvano), la lingua a 16;
- il dominio li applica a ogni aggiunta, con l'errore 400 `game_memory_limit`. I validatori danno il 422 per una nota o una voce troppo lunga, misurata come la misura il dominio;
- una riga salvata oltre i limiti si carica com'è, e rifiuta solo le aggiunte nuove. Non ci sono rotte per modificare o togliere note e voci (#5418);
- un termine già presente nella stessa lingua resta un doppione (409) anche a glossario pieno. Il confronto è sul termine com'è salvato, dopo il trim, e senza distinguere maiuscole e minuscole.

## Funzionalita Principali

- **Game Memory**: Memoria per-gioco e per-utente contenente house rules, checklist di setup personalizzate e note
- **Group Memory**: Memoria collettiva di un gruppo di gioco con membri (registrati o guest), preferenze e statistiche aggregate
- **House Rules**: Regole della casa aggiunte manualmente o generate automaticamente dalla risoluzione di dispute
- **Event-Driven Stats**: Aggiornamento automatico delle statistiche del gruppo alla conclusione di sessioni di gioco live
- **Feature Flag**: Il contesto e protetto dal feature flag `Features:AgentMemory.Enabled`

## Struttura

### Domain/

Logica di business pura e modelli di dominio:

- **Entities/**: Aggregate roots principali
  - `GameMemory`: Memoria per-gioco e per-owner con house rules, setup personalizzato e note
  - `GroupMemory`: Memoria collettiva di un gruppo con membri, preferenze e statistiche
- **Models/**: Modelli di dominio (owned types)
  - `HouseRule`: Regola della casa con descrizione, data e sorgente (UserAdded | DisputeOverride)
  - `MemoryNote`: Nota testuale con data e autore opzionale
  - `GroupMember`: Membro del gruppo (UserId per registrati, GuestName per ospiti)
  - `GroupPreferences`: Preferenze del gruppo (durata massima, complessita preferita, note)
  - `GroupStats`: Statistiche aggregate (sessioni totali, conteggio partite per gioco, ultima sessione)
- **Enums/**:
  - `HouseRuleSource`: Origine della house rule (UserAdded, DisputeOverride)
  - `PreferredComplexity`: Livello di complessita preferito (Light, Medium, Heavy)
- **Repositories/**: Interfacce repository
  - `IGameMemoryRepository`: Accesso per GameId+OwnerId o per Id
  - `IGroupMemoryRepository`: Accesso per Id o per CreatorId

### Application/

Orchestrazione e casi d'uso (CQRS pattern con MediatR):

- **Commands/**: Operazioni di scrittura
  - `AddHouseRuleCommand`: Aggiunge una house rule a un gioco (crea GameMemory se non esiste)
  - `AddMemoryNoteCommand`: Aggiunge una nota alla memoria di un gioco
  - `CreateGroupMemoryCommand`: Crea un gruppo di gioco con membri iniziali (utenti e/o guest)
  - `UpdateGroupPreferencesCommand`: Aggiorna le preferenze di un gruppo
- **Queries/**: Operazioni di lettura
  - `GetGameMemoryQuery`: Recupera la memoria di un gioco per un owner specifico
  - `GetGroupMemoryQuery`: Recupera i dettagli di un gruppo
- **DTOs/**: Data Transfer Objects per le risposte API
  - `GameMemoryDto`, `HouseRuleDto`, `MemoryNoteDto`
  - `GroupMemoryDto`, `GroupMemberDto`, `GroupPreferencesDto`, `GroupStatsDto`
- **Validators/**: FluentValidation per ogni command
- **EventHandlers/**: Gestori di domain events cross-context
  - `OnSessionCompletedUpdateStatsHandler`: Alla conclusione di una sessione live di un gruppo, aggiorna le statistiche del gruppo

### Infrastructure/

Implementazioni concrete e adattatori:

- **Persistence/**: Implementazioni EF Core dei repository
  - `GameMemoryRepository`, `GroupMemoryRepository`
- **Entities/**: Entita EF Core per il mapping database
  - `GameMemoryEntity`, `GroupMemoryEntity`
- **Configurations/**: Configurazioni EF Core (Entity Type Configuration)
  - `GameMemoryEntityConfiguration`, `GroupMemoryEntityConfiguration`
- **DependencyInjection/**: Registrazione servizi
  - `AgentMemoryServiceExtensions.AddAgentMemoryContext()`: Registra i repository nel DI container

## Pattern Architetturali

- **CQRS**: Separazione tra Commands (scrittura) e Queries (lettura)
- **MediatR**: Tutti gli endpoint HTTP usano `IMediator.Send()` per invocare handlers
- **Domain-Driven Design**: Aggregate roots con factory methods (`Create`), private setters, owned types per i modelli
- **Repository Pattern**: Astrazione dell'accesso ai dati con interfacce nel Domain e implementazioni in Infrastructure
- **Event-Driven Architecture**: Reazione a domain events di altri bounded contexts (GameManagement) per aggiornamento automatico
- **Feature Flags**: Protezione del contesto tramite `IFeatureFlagService` per abilitazione graduale

## API Endpoints

```
POST   /api/v1/agent-memory/groups                              → CreateGroupMemoryCommand
GET    /api/v1/agent-memory/groups/{groupId}                    → GetGroupMemoryQuery
PUT    /api/v1/agent-memory/groups/{groupId}/preferences        → UpdateGroupPreferencesCommand
GET    /api/v1/agent-memory/games/{gameId}/memory               → GetGameMemoryQuery
POST   /api/v1/agent-memory/games/{gameId}/memory/house-rules   → AddHouseRuleCommand
POST   /api/v1/agent-memory/games/{gameId}/memory/notes         → AddMemoryNoteCommand
```

Tutti gli endpoint richiedono autenticazione (`RequireAuthenticatedUser`).

## Modelli di Dominio

### GameMemory Aggregate

- **Identita**: Id (GUID), chiave composta logica GameId + OwnerId
- **Proprieta**: GameId, OwnerId, HouseRules (collection), CustomSetup, Notes (collection), CreatedAt
- **Invarianti**:
  - GameId e OwnerId non possono essere vuoti
  - Descrizione house rule e contenuto nota non possono essere vuoti

### GroupMemory Aggregate

- **Identita**: Id (GUID)
- **Proprieta**: Name, CreatorId, Members (collection), Preferences, Stats, CreatedAt
- **Invarianti**:
  - CreatorId non puo essere vuoto
  - Name non puo essere vuoto o whitespace
  - UserId membri non puo essere vuoto, GuestName non puo essere vuoto

### Statistiche per giocatore (ritirate)

L'aggregato `PlayerMemory`, con l'endpoint che restituiva le statistiche dell'utente, è stato ritirato da #4876: nessuna pagina mostrava quelle statistiche. La tabella `player_memories` è stata tolta dal contract della stessa issue (migrazione `DropPlayerMemories`), con i valori di `game_stats_json` che conteneva.

## Dipendenze

- **EF Core**: Persistence (JSONB per modelli complessi)
- **MediatR**: CQRS orchestration e domain events
- **FluentValidation**: Validazione input per tutti i commands
- **SharedKernel**: `AggregateRoot<T>`, `IUnitOfWork`
- **GameManagement BC**: Evento `LiveSessionCompletedEvent`, `ILiveSessionRepository` (il gestore di `StructuredDisputeResolvedEvent` è stato ritirato con la disputa v2, #4936)
- **IFeatureFlagService**: Abilitazione condizionale del contesto

## Related Documentation

- `docs/01-architecture/overview/system-architecture.md`
- `docs/03-api/board-game-ai-api-specification.md`
- `apps/api/src/Api/Routing/AgentMemoryEndpoints.cs`
