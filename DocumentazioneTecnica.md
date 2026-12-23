# PokerFace · Planning Poker

## Avvio locale

Serve l'SDK .NET 10. Dalla radice del repository eseguire i due comandi in terminali separati.

```sh
dotnet run --project src/PokerFace.Api --launch-profile http
dotnet run --project src/PokerFace.Client --launch-profile http
```

Aprire [il client](http://localhost:7000) e creare un tavolo. Per simulare un secondo giocatore aprire il link del tavolo in un'altra finestra. Il profilo HTTP usa l'API sulla porta 5000. In sviluppo è disponibile anche [Swagger](http://localhost:5000/swagger).

Il profilo HTTPS usa le porte 5001 e 7001 e richiede un certificato locale attendibile. In altri ambienti impostare `ApiBaseUrl` nel client. Distribuire insieme client e API. Il metodo SignalR `JoinTableGroup` riceve ora il token del partecipante come secondo parametro. Anche le richieste di lettura dello stato del tavolo e del round richiedono il token.

## Simulazione locale a dodici posti

Per abilitare la pagina [demo](http://localhost:7000/demo), avviare l’API in locale come sopra. Su macOS o Linux usare il seguente comando per il client.

```sh
EnableTableDemo=true dotnet run --project src/PokerFace.Client --launch-profile http
```

La demo richiede l’ambiente Development e un’API su loopback. Ogni apertura interattiva crea un tavolo con un moderatore e undici partecipanti simulati. Per evitare che vengano conteggiati nelle statistiche di altri tavoli, usare un’istanza di sviluppo dedicata.

Con **Start demo** partono due round di circa un minuto complessivo. I partecipanti simulati votano a intervalli diversi e si lanciano oggetti. Se il moderatore non sceglie una carta, **Auto** gioca 5, scopre le carte e avvia il secondo round dopo sette secondi. Nel secondo round e nelle rivotazioni gli undici compagni giocano tutti 5. Per provare **Vote again** senza limite di tempo, disattivare **Auto** prima che la demo passi alla seconda storia. Con **Auto** disattivato si controllano il proprio voto, la rivelazione e il passaggio al round successivo. **Play again** mantiene il gruppo e ripete la sequenza.

## Test

### .NET e componenti Blazor

```sh
dotnet test PokerFace.slnx
dotnet test PokerFace.slnx -c Release --collect:"XPlat Code Coverage"
```

I test in `tests/PokerFace.Tests` usano una cartella temporanea per le statistiche. I test API e SignalR verificano le autorizzazioni, il voto, le operazioni concorrenti, il passaggio della moderazione e la riconnessione. Un orologio controllato dai test permette di verificare con precisione il limite dei lanci.

`FrontendTests.cs` usa bUnit per renderizzare Home e Table e Kestrel su una porta locale temporanea per le connessioni SignalR reali. I test coprono creazione e ingresso, correzione di dati errati, osservatori, cambio del nome, appunti non accessibili, lanci, errori JavaScript, voti rifiutati, cambio del voto, media, storico e rientro dopo una disconnessione.

Il rapporto Cobertura misura le righe .NET eseguite, compreso il codice dei componenti Razor. Le prove JavaScript nei browser si eseguono separatamente.

Il test di durata simula 50 storie con 12 votanti e due tentativi per storia. Verifica che ogni rivotazione riparta senza carte selezionate e che lo storico conservi in ordine tutti i 100 risultati. I test del contatore controllano gli ingressi e le uscite dopo la rivelazione. Testo e barra di avanzamento restano legati ai voti registrati, mentre il round successivo riparte dai posti effettivamente occupati.

### Prove nei browser

Servono Node.js 22, npm e i binari Debug. Dalla radice del progetto eseguire i comandi seguenti. Il comando `browsers` scarica le versioni di Chromium, Firefox e WebKit usate da Playwright.

```sh
dotnet build PokerFace.slnx
npm --prefix tests/browser ci
npm --prefix tests/browser run browsers
npm --prefix tests/browser test
```

Per selezionare un sottoinsieme o aggiungere Chrome ed Edge installati sul computer, impostare `BROWSERS`. Esempi per macOS e Linux.

```sh
BROWSERS=firefox,webkit npm --prefix tests/browser test
BROWSERS=chrome,msedge npm --prefix tests/browser test
```

`EDGE_EXECUTABLE` permette di indicare il percorso dell'eseguibile di Edge. Il profilo di prova Firefox usa una cartella temporanea anche per i dati dell'applicazione, in modo da evitare [problemi di accesso al profilo su macOS](https://bugzilla.mozilla.org/show_bug.cgi?id=2060476). Il target `webkit` avvia il motore distribuito con Playwright. La verifica in Safari per macOS è una prova separata.

Per ogni browser, `tests/browser/throws.test.mjs` avvia due giocatori isolati e due server su porte locali dinamiche. Usa gli stili locali dell'applicazione, controlla il mazzo a larghezze da 320 a 1440 px e prova il titolo della storia, lo storico e le preferenze per le animazioni. Per visualizzare i log di avvio e della partita impostare `DEBUG_TEST=1`.

La prova sulla homepage lascia il modulo aperto durante la creazione di due tavoli e l’ingresso di altri partecipanti via API. Verifica due aggiornamenti automatici consecutivi, il mantenimento del nome digitato e la visibilità dei tre contatori su schermi stretti.

La prova di riconnessione interrompe il WebSocket Blazor dopo il primo voto. L’altro giocatore vota durante l’interruzione. Al rientro, il test verifica il posto, la carta scelta e il conteggio aggiornato dei voti. Controlla anche che il giocatore possa cambiare carta e che la riconnessione non aumenti il numero di ingressi nelle statistiche.

Una partita separata verifica la disposizione a uno, quattro e dodici posti e la selezione delle carte nel ventaglio e la posizione del pulsante del moderatore. Il moderatore usa il browser e gli altri undici giocatori entrano e votano tramite API. Per salvare le schermate, impostare `PREVIEW_DIR` sul percorso assoluto di una cartella esistente.

Con `TEST_DEMO=1` si aggiunge una prova che segue due round completi, verifica il voto manuale e l’unanimità, poi ripete la partita con **Auto** disattivato e lo riattiva dopo la pausa.

La prova verifica che dopo 1.000 clic ravvicinati i giocatori conservino un solo contesto audio ciascuno. Riapre il menu per 12 lanci, alterna i quattro oggetti e controlla ogni ricezione. Simula inoltre 100 animazioni sul ricevente, verifica il limite di 12 elementi e attende la loro rimozione. Dopo un errore JavaScript simulato il test richiede che riescano un nuovo lancio, i voti, la rivelazione delle carte e l'avvio del round successivo da parte del nuovo moderatore.

I confronti visivi usano schermate della stessa esecuzione. Controllano che le statistiche a 390 e 1440 px tornino identiche dopo aver annullato il titolo della storia e che il contatore dei risultati resti invariato quando esce il moderatore. Per salvare le coppie di immagini in caso di differenze, impostare `DIFF_DIR`.

### GitHub Actions

Il [workflow Tests](.github/workflows/tests.yml) parte a ogni push e pull request e supporta l’avvio manuale. Un job esegue i test .NET in Release. Altri tre eseguono le prove Playwright con la demo attiva, uno per motore. GitHub conserva per 14 giorni i risultati TRX, la copertura Cobertura e le eventuali coppie di schermate diverse.

## Backend

`PokerFace.Api` espone i [controller HTTP e l'hub SignalR](docs/API_DOCUMENTATION.md). `PokerFace.Shared` contiene i DTO, le carte consentite e le impostazioni dei lanci.

- `TableService` è un singleton. Ogni tavolo ha un blocco di sincronizzazione distinto. Le operazioni di lettura costruiscono copie dei partecipanti e dei voti all'interno dello stesso blocco. Le notifiche di rete avvengono dopo il rilascio del blocco.
- I tavoli, i token e i round risiedono nella memoria del processo API. Riavviando il processo si perdono le partite. Più istanze indipendenti del server non condividono questi dati.
- Il moderatore può aprire un solo round alla volta. Un nuovo voto sostituisce il precedente dello stesso giocatore. Gli osservatori non votano. Il server maschera i valori fino alla chiusura del round. Il pulsante **Reveal cards** compare solo al moderatore quando tutti i votanti hanno scelto una carta e c’è almeno un votante. L’API verifica gli identificativi dei votanti sotto lo stesso blocco che protegge ingressi e voti, anche durante una rivotazione. Se nel frattempo è entrato un nuovo votante, il client aggiorna il tavolo senza chiudere il round. Il client esclude le carte speciali dalla media.
- Alla disconnessione dall'hub, il server attende tre secondi prima di rimuovere il partecipante. Verifica sotto blocco che la connessione sia ancora quella che ha avviato il timer. Se esce il moderatore, il server revoca il suo token e sceglie un nuovo moderatore, dando priorità ai partecipanti connessi. Il tavolo viene eliminato quando esce l'ultimo partecipante.

## Statistiche della homepage

`StatsFooter.razor` legge [i contatori aggregati](docs/API_DOCUMENTATION.md#statistiche) all'apertura della homepage interattiva, ogni 10 secondi e su richiesta. Se la risposta tarda più di 4 secondi o fallisce, il componente segnala il problema e mantiene gli ultimi dati disponibili. Chiudendo la homepage si annullano il timer e le richieste in corso.

`AppStatsService` salva i contatori dell'istanza API in `App_Data/stats.json` sotto la radice dell'applicazione. Il file viene scritto tramite sostituzione atomica ed è escluso dai nuovi pacchetti di pubblicazione. Se il rilascio sostituisce la cartella dell'app, impostare `StatsDirectory` su una directory persistente scrivibile dall'API e trasferirvi il file esistente prima del riavvio. Tenere un backup. Usare un solo processo API per file.

Se lo storico è illeggibile all'avvio, l'API risponde con HTTP 503 per le statistiche e lascia intatto il file. I nuovi ingressi si accumulano in memoria. Ripristinare un file valido prima di riavviare il processo. La lettura successiva combina i nuovi ingressi con lo storico. Se la scrittura fallisce, il processo ritenta al successivo accesso alle statistiche. Le modifiche ancora in memoria si perdono se il processo termina.

## Client e connessioni

`PokerFace.Client` usa Blazor Interactive Server. Il browser è collegato al processo Blazor, che a sua volta apre una connessione SignalR all'API per ogni partita. `PokerCircuitHandler` sincronizza la connessione all'hub con la disponibilità del circuito Blazor.

`PokerService` conserva il token nella sessione Blazor e lo invia nell'header `X-Participant-Token`. Il ruolo visualizzato deriva dai dati del partecipante. Dopo la riconnessione, `PokerRealTimeService` rientra nel gruppo e il client rilegge lo stato completo del tavolo. Se l'utente è già stato rimosso, l'interfaccia propone un nuovo ingresso.

`Home.razor` e `Table.razor` condividono `PokerLayout.razor` e gli stili locali in `wwwroot/poker.css`. Il moderatore può avviare subito il primo round con **Start round** e i successivi con **New round**. In entrambi i casi **+ Add story title** apre il campo facoltativo. Invio avvia il round, Esc o **Cancel** scarta la bozza. A votazione conclusa, se sono state giocate almeno due carte diverse, **Vote again** permette al moderatore di ripetere la stima con lo stesso titolo e numero di round. Il conteggio dei tentativi comprende la prima votazione. Lo storico raggruppa i tentativi conclusi per round, dal più recente, con il numero di voti, la media e il dettaglio espandibile delle carte rivelate. Resta disponibile ai partecipanti finché esiste il tavolo in memoria. Dal profilo si possono modificare nome, suoni e animazioni per il tavolo corrente. Il client rispetta anche la preferenza di sistema per la riduzione del movimento.

Il ramo `codex/tavolo-verde` usa il tavolo in panno verde. Ogni votante vede il proprio posto in basso. `VotingHand.razor` dispone le tredici carte a ventaglio, su due file fino a 704 px. La mano diventa inattiva e scompare alla rivelazione. Il moderatore può iniziare il round seguente dallo stesso punto del tavolo. Dopo la rivelazione, la percentuale di accordo indica la frequenza della carta più votata sul totale dei voti, incluse le carte speciali.

La variante con personaggi e ambientazione Giungla è conservata su `codex/gaming-elegante`. Il tavolo verde mantiene il protocollo di rete e non distribuisce le illustrazioni della giungla.

Il file `Table.razor.cs` gestisce le azioni, gli eventi asincroni, il conto alla rovescia e i suoni. Quando si lascia la pagina, il componente annulla le attività in corso e si scollega dagli eventi.

## Lanci e audio

1. Il client e il server applicano l'intervallo di 125 ms definito in `EmojiThrows.Interval`. Il server identifica il mittente dalla connessione e controlla l'oggetto e il destinatario prima di inviare `EmojiThrown`.
2. Ogni ricevente mantiene al massimo una chiamata JavaScript di lancio in corso. Se il browser è occupato, scarta l'effetto successivo per continuare a elaborare gli eventi della partita.
3. `wwwroot/pokerEffects.js` aggiunge al massimo 12 elementi in un contenitore dedicato. Rimuove ogni elemento al termine o all'annullamento dell'animazione, con un limite di 1,2 secondi se il browser non emette l'evento.
4. La pagina riutilizza un solo `AudioContext` per lanci, avvisi e fanfara. Gli effetti sono facoltativi. Una chiamata JavaScript fallita o scaduta viene registrata a livello Debug e la partita può continuare.
