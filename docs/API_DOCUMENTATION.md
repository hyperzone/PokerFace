# PokerFace API Documentation

API Backend per Planning Poker - Stima collaborativa dei task in stile planningpokeronline.

**Base URL:** `http://localhost:5000/api`

---

## Indice

1. [Autenticazione](#autenticazione)
2. [Tavoli (Tables)](#tavoli-tables)
3. [Partecipanti (Participants)](#partecipanti-participants)
4. [Sessioni di Voto (Voting Sessions)](#sessioni-di-voto-voting-sessions)
5. [Voti (Votes)](#voti-votes)
6. [Valori di Voto Validi](#valori-di-voto-validi)
7. [Codici di Errore](#codici-di-errore)
8. [Statistiche](#statistiche)

---

## Autenticazione

L'API non utilizza autenticazione tradizionale. Invece, ogni utente riceve un **token univoco** al momento della creazione o dell'ingresso in un tavolo.

### Header Richiesto

Per tutte le chiamate che richiedono autenticazione, includere:

```
X-Participant-Token: <token>
```

### Tipi di Token

| Token | Descrizione | Ottenuto da |
|-------|-------------|-------------|
| `participantToken` | Identifica l'utente, permette azioni base | Creazione tavolo o Join |
| `moderatorToken` | Permette azioni di gestione tavolo | Solo creazione tavolo |

---

## Tavoli (Tables)

### Crea Tavolo

Crea un nuovo tavolo da gioco e diventa il moderatore.

**Endpoint:** `POST /api/tables`

**Autenticazione:** Nessuna

**Request Body:**

| Campo | Tipo | Obbligatorio | Descrizione |
|-------|------|--------------|-------------|
| `tableName` | string | Sì | Nome del tavolo (max 100 caratteri) |
| `moderatorName` | string | Sì | Nome del moderatore (max 50 caratteri) |
| `isObserver` | boolean | No | Se `true`, il moderatore non può votare (default: `false`) |

**Esempio Request:**

```http
POST /api/tables
Content-Type: application/json

{
  "tableName": "Sprint Planning Q1",
  "moderatorName": "Scrum Master",
  "isObserver": false
}
```

**Esempio Response (201 Created):**

```json
{
  "tableId": "81e51a01-b4f3-446f-9b47-e43feccf978d",
  "tableName": "Sprint Planning Q1",
  "moderatorToken": "9OfXmlDOF6VBlmUiDYbECcJhJfW_p7HCfFMGGeHuraM",
  "participantToken": "Vq3p5Zfyq8yPCHqb9Kdz1yGxoDrvDrYEF4a5m_MsMLc",
  "participantId": "4c3584c3-eb30-47b4-b484-a0b68220d2b7"
}
```

> Il moderatore può usare il proprio `participantToken` anche per aprire e chiudere i round. Il `moderatorToken` iniziale viene revocato quando il ruolo passa a un altro partecipante.

---

### Ottieni Stato Tavolo

Recupera lo stato corrente del tavolo, inclusi partecipanti e sessione di voto attiva.

**Endpoint:** `GET /api/tables/{tableId}`

**Autenticazione:** `X-Participant-Token` (partecipante)

**Path Parameters:**

| Parametro | Tipo | Descrizione |
|-----------|------|-------------|
| `tableId` | GUID | ID del tavolo |

**Esempio Request:**

```http
GET /api/tables/81e51a01-b4f3-446f-9b47-e43feccf978d
X-Participant-Token: Vq3p5Zfyq8yPCHqb9Kdz1yGxoDrvDrYEF4a5m_MsMLc
```

**Esempio Response (200 OK):**

```json
{
  "tableId": "81e51a01-b4f3-446f-9b47-e43feccf978d",
  "tableName": "Sprint Planning Q1",
  "isClosed": false,
  "createdAt": "2024-01-15T10:30:00Z",
  "participants": [
    {
      "id": "4c3584c3-eb30-47b4-b484-a0b68220d2b7",
      "displayName": "Scrum Master",
      "avatarId": 2,
      "isModerator": true,
      "isObserver": false,
      "isConnected": true,
      "lastHeartbeat": "2024-01-15T10:35:00Z",
      "hasVoted": true
    },
    {
      "id": "83971885-6373-4a3b-9520-bdd49caed199",
      "displayName": "Developer 1",
      "avatarId": 8,
      "isModerator": false,
      "isObserver": false,
      "isConnected": true,
      "lastHeartbeat": "2024-01-15T10:34:50Z",
      "hasVoted": false
    }
  ],
  "currentSession": {
    "id": "009eba4d-4876-4f83-8dbd-c9172950c9bf",
    "sessionNumber": 1,
    "roundNumber": 1,
    "attemptNumber": 1,
    "canRevote": false,
    "topic": "User Story #42",
    "isActive": true,
    "startedAt": "2024-01-15T10:32:00Z",
    "endedAt": null,
    "votes": [
      {
        "participantId": "4c3584c3-eb30-47b4-b484-a0b68220d2b7",
        "participantName": "Scrum Master",
        "value": null
      }
    ]
  },
  "totalSessions": 1
}
```

> **Nota:** I valori dei voti (`value`) sono `null` mentre la sessione è attiva. Vengono rivelati solo dopo la chiusura della sessione.

---

### Chiusura del tavolo

Il server rimuove il tavolo dopo la disconnessione e la rimozione dell'ultimo partecipante.

---

## Partecipanti (Participants)

### Unisciti al Tavolo

Permette a un utente di unirsi a un tavolo esistente. Il server assegna un `avatarId` casuale da 0 a 15 e lo mantiene per tutta la permanenza al tavolo. L’evento SignalR `UserJoined(participantId, displayName, isObserver, avatarId)` comunica la stessa assegnazione agli altri client.

**Endpoint:** `POST /api/tables/{tableId}/participants`

**Autenticazione:** Nessuna

**Path Parameters:**

| Parametro | Tipo | Descrizione |
|-----------|------|-------------|
| `tableId` | GUID | ID del tavolo |

**Request Body:**

| Campo | Tipo | Obbligatorio | Descrizione |
|-------|------|--------------|-------------|
| `displayName` | string | Sì | Nome visualizzato (max 50 caratteri) |
| `isObserver` | boolean | No | Se `true`, l'utente non può votare (default: `false`) |

**Esempio Request (Partecipante - può votare):**

```http
POST /api/tables/81e51a01-b4f3-446f-9b47-e43feccf978d/participants
Content-Type: application/json

{
  "displayName": "Developer 1",
  "isObserver": false
}
```

**Esempio Request (Osservatore - non può votare):**

```http
POST /api/tables/81e51a01-b4f3-446f-9b47-e43feccf978d/participants
Content-Type: application/json

{
  "displayName": "Product Owner",
  "isObserver": true
}
```

**Esempio Response (201 Created):**

```json
{
  "participantId": "83971885-6373-4a3b-9520-bdd49caed199",
  "avatarId": 8,
  "token": "_0GN8hFzARh4dKwSk_X2xIZgQs8aJP1zlNgs_bD780g",
  "tableId": "81e51a01-b4f3-446f-9b47-e43feccf978d",
  "tableName": "Sprint Planning Q1",
  "isModerator": false
}
```

---

### Modifica del nome

Inviare `PUT /api/tables/{tableId}/participants/me` con l'header `X-Participant-Token` e un corpo JSON come `{"displayName":"Anna"}`. Il nome deve contenere almeno un carattere diverso dallo spazio e può essere lungo fino a 50 caratteri. Il server risponde con `200 OK` e invia `UserUpdated` al gruppo.

### Connessione SignalR

Aprire una connessione a `/pokerhub` e chiamare `JoinTableGroup(tableId, participantToken)`. Usare `participantToken` ottenuto alla creazione o `token` restituito dall'ingresso. Il GUID pubblico del partecipante da solo non consente l'accesso. Ogni connessione può iscriversi una volta.

Per lanciare un oggetto, chiamare `ThrowEmoji(targetId, emoji)`. I valori ammessi sono ✈️, 🏀, ⚾ e 🤘. Il server accetta al massimo un lancio ogni 125 ms per mittente, verso un altro giocatore connesso e seduto allo stesso tavolo. I lanci validi generano `EmojiThrown(senderId, targetId, emoji)`. Gli altri vengono ignorati.

Alla chiusura della connessione il gruppo riceve `UserDisconnected`. Dopo tre secondi senza riconnessione il server invia `UserLeft` ed eventualmente `ModeratorChanged`. Alla riconnessione occorre iscriversi nuovamente e rileggere il tavolo.

---

## Sessioni di Voto (Voting Sessions)

### Avvia Sessione di Voto

Avvia una nuova sessione di voto. Solo il moderatore può farlo.

**Endpoint:** `POST /api/tables/{tableId}/sessions`

**Autenticazione:** `X-Participant-Token` (moderatore)

**Request Body:**

| Campo | Tipo | Obbligatorio | Descrizione |
|-------|------|--------------|-------------|
| `topic` | string | No | Descrizione del task da stimare (max 500 caratteri) |
| `revoteOf` | GUID | No | ID dell’ultimo tentativo concluso da ripetere. In questo caso omettere il titolo |

Una richiesta con `revoteOf` avvia una votazione vuota sullo stesso round. L’API recupera il titolo originale, anche quando assente. Solo il moderatore può ripetere l’ultimo tentativo concluso con almeno due valori distinti, incluse le carte speciali. Un ID superato, una votazione ancora attiva o l’assenza di voti differenti producono HTTP 409. Specificare anche un titolo non nullo produce HTTP 400.

Ogni tentativo riceve un nuovo `id` e un `sessionNumber` progressivo nel tavolo. Il campo `roundNumber` identifica la storia nel tavolo e `attemptNumber` conta i tentativi a partire da 1. Senza `revoteOf` inizia un nuovo round anche se il titolo coincide. Gli eventi `SessionStarted` e `SessionEnded` restituiscono gli stessi campi. `previousSessions` conserva separatamente ogni tentativo concluso. Il flag `canRevote` indica voti differenti già rivelati e si usa per l’ultima sessione del tavolo.

**Esempio Request:**

```http
POST /api/tables/81e51a01-b4f3-446f-9b47-e43feccf978d/sessions
Content-Type: application/json
X-Participant-Token: 9OfXmlDOF6VBlmUiDYbECcJhJfW_p7HCfFMGGeHuraM

{
  "topic": "User Story #123 - Implementare login OAuth"
}
```

**Esempio Response (201 Created):**

```json
{
  "id": "009eba4d-4876-4f83-8dbd-c9172950c9bf",
  "sessionNumber": 1,
  "roundNumber": 1,
  "attemptNumber": 1,
  "canRevote": false,
  "topic": "User Story #123 - Implementare login OAuth",
  "startedAt": "2024-01-15T10:32:00Z"
}
```

> **Nota:** Non è possibile avviare una nuova sessione se ce n'è già una attiva.

---

### Ottieni Sessione Corrente

Recupera i dettagli della sessione di voto attiva.

**Endpoint:** `GET /api/tables/{tableId}/sessions/current`

**Autenticazione:** `X-Participant-Token` (partecipante)

**Esempio Request:**

```http
GET /api/tables/81e51a01-b4f3-446f-9b47-e43feccf978d/sessions/current
X-Participant-Token: Vq3p5Zfyq8yPCHqb9Kdz1yGxoDrvDrYEF4a5m_MsMLc
```

**Esempio Response (200 OK):**

```json
{
  "id": "009eba4d-4876-4f83-8dbd-c9172950c9bf",
  "sessionNumber": 1,
  "roundNumber": 1,
  "attemptNumber": 1,
  "canRevote": false,
  "topic": "User Story #123 - Implementare login OAuth",
  "isActive": true,
  "startedAt": "2024-01-15T10:32:00Z",
  "endedAt": null,
  "votes": [
    {
      "participantId": "4c3584c3-eb30-47b4-b484-a0b68220d2b7",
      "participantName": "Scrum Master",
      "value": null
    },
    {
      "participantId": "83971885-6373-4a3b-9520-bdd49caed199",
      "participantName": "Developer 1",
      "value": null
    }
  ]
}
```

Se manca una sessione attiva, il server risponde con `404 Not Found`. Lo stato del tavolo continua a mostrare l'ultimo round concluso.

---

### Termina Sessione di Voto

Il moderatore può rivelare le carte solo se è presente almeno un votante e ogni votante ha giocato una carta. Gli osservatori sono esclusi. Le carte speciali valgono come voto. La verifica include chi entra a votazione iniziata e chi è ancora nel periodo di riconnessione.

Se mancano voti o non c’è un round attivo, l’API risponde con `409 Conflict`. Un tentativo di chiusura prematuro lascia aperto il round, mantiene i valori nascosti e non genera l’evento `SessionEnded`.

**Endpoint:** `PUT /api/tables/{tableId}/sessions/current/end`

**Autenticazione:** `X-Participant-Token` (moderatore)

**Esempio Request:**

```http
PUT /api/tables/81e51a01-b4f3-446f-9b47-e43feccf978d/sessions/current/end
X-Participant-Token: 9OfXmlDOF6VBlmUiDYbECcJhJfW_p7HCfFMGGeHuraM
```

**Esempio Response (200 OK):**

```json
{
  "id": "009eba4d-4876-4f83-8dbd-c9172950c9bf",
  "sessionNumber": 1,
  "roundNumber": 1,
  "attemptNumber": 1,
  "canRevote": true,
  "endedAt": "2024-01-15T10:40:00Z",
  "votes": [
    {
      "participantId": "4c3584c3-eb30-47b4-b484-a0b68220d2b7",
      "participantName": "Scrum Master",
      "value": "5"
    },
    {
      "participantId": "83971885-6373-4a3b-9520-bdd49caed199",
      "participantName": "Developer 1",
      "value": "8"
    }
  ]
}
```

---

## Voti (Votes)

### Vota

Registra o aggiorna il voto dell'utente nella sessione corrente.

**Endpoint:** `POST /api/tables/{tableId}/sessions/current/votes`

**Autenticazione:** `X-Participant-Token` (partecipante)

**Requisiti:**
- L'utente NON deve essere un osservatore (`isObserver: false`)
- Deve esistere una sessione di voto attiva

**Request Body:**

| Campo | Tipo | Obbligatorio | Descrizione |
|-------|------|--------------|-------------|
| `value` | string | Sì | Valore del voto (vedi [valori validi](#valori-di-voto-validi)) |

**Esempio Request:**

```http
POST /api/tables/81e51a01-b4f3-446f-9b47-e43feccf978d/sessions/current/votes
Content-Type: application/json
X-Participant-Token: Vq3p5Zfyq8yPCHqb9Kdz1yGxoDrvDrYEF4a5m_MsMLc

{
  "value": "5"
}
```

Un voto valido riceve `200 OK` senza corpo. Un valore fuori dal mazzo, il voto di un osservatore o l'assenza di un round attivo producono `400 Bad Request`.

> **Nota:** Se l'utente ha già votato, il voto viene aggiornato con il nuovo valore.

---

## Valori di Voto Validi

| Valore | Descrizione |
|--------|-------------|
| `0` | Zero story points |
| `1` | 1 story point |
| `2` | 2 story points |
| `3` | 3 story points |
| `5` | 5 story points |
| `8` | 8 story points |
| `13` | 13 story points |
| `21` | 21 story points |
| `34` | 34 story points |
| `55` | 55 story points |
| `89` | 89 story points |
| `?` | Non so / Ho bisogno di più informazioni |
| `coffee` | Pausa caffè |

---

## Codici di Errore

| Codice | Descrizione |
|--------|-------------|
| `200 OK` | Richiesta completata con successo |
| `201 Created` | Risorsa creata con successo |
| `204 No Content` | Operazione completata (nessun contenuto da restituire) |
| `400 Bad Request` | Richiesta non valida (es. valore voto errato) |
| `401 Unauthorized` | Token mancante o non valido |
| `403 Forbidden` | Non autorizzato (es. non sei il moderatore) |
| `404 Not Found` | Risorsa non trovata (es. tavolo chiuso, nessuna sessione attiva) |
| `409 Conflict` | Conflitto (es. sessione già attiva) |

---

## Flusso Tipico di Utilizzo

```
1. Moderatore crea tavolo          → POST /api/tables
2. Moderatore condivide tableId    → (fuori dall'API)
3. Partecipanti si uniscono        → POST /api/tables/{id}/participants
4. Tutti si collegano a /pokerhub  → JoinTableGroup(tableId, participantToken)
5. Moderatore avvia sessione       → POST /api/tables/{id}/sessions
6. Partecipanti votano             → POST /api/tables/{id}/sessions/current/votes
7. Moderatore termina sessione     → PUT /api/tables/{id}/sessions/current/end
8. (Ripetere dal punto 5 per altri task)
9. I giocatori escono              → Chiusura delle connessioni SignalR
```

---

## Note Importanti

### Osservatori vs Partecipanti

- **Partecipante** (`isObserver: false`): Può votare nelle sessioni
- **Osservatore** (`isObserver: true`): Può vedere tutto ma NON può votare

Il ruolo viene scelto al momento del join e non può essere modificato.

### Sicurezza Token

- I token sono generati crittograficamente (256-bit)
- Ogni token è univoco e associato a un solo utente
- Non condividere il `moderatorToken` - dà controllo completo sul tavolo

## Statistiche

`GET /api/stats` restituisce tre contatori storici dell'istanza API. L'accesso è pubblico e la risposta non viene memorizzata nella cache.

| Campo | Significato |
|---|---|
| `totalTablesCreated` | Tavoli creati con successo |
| `totalPlayersConnected` | Ingressi cumulativi, inclusi il creatore e gli osservatori. Un nuovo ingresso conta di nuovo, una riconnessione con lo stesso token non incrementa il totale |
| `maxSimultaneousUsersAtTable` | Record di partecipanti presenti contemporaneamente a un singolo tavolo, osservatori inclusi |

I voti e i cambi di round non incrementano questi valori. Le simulazioni eseguite sulla stessa API rientrano nei conteggi. Se l'API non riesce a caricare lo storico, restituisce `503 Service Unavailable` finché il file non torna leggibile.
