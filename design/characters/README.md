# Personaggi di PokerPlanning

Tavole di riferimento generate con ImageGen. I nomi delle mascotte identificano i disegni. Nella partita la targhetta mostra il nome del partecipante. Immagini e targhette sono unite in questi PNG di anteprima. L'app usa [immagini trasparenti con il testo separato](asset-giungla.md).

## Catalogo

![I sedici personaggi nella variante Giungla](catalogo-16-personaggi.png)

| Riga | Prima colonna | Seconda | Terza | Quarta |
|---|---|---|---|---|
| 1 | Mia, axolotl | Leo, capibara | Sam, pinguino | Nina, coniglia |
| 2 | Max, panda rosso | Zoe, pulcino | Ben, orso | Liv, koala |
| 3 | Kiko, gatto | Noa, rana | Ari, volpe | Tom, procione |
| 4 | Pip, tucano | Blu, elefante | Otto, riccio | Kiwi, tartaruga marina |

Il primo mondo disponibile è la giungla e resta lo stesso per tutti i round. Quando ci saranno altri mondi, l'estrazione avverrà alla creazione del tavolo. Ogni giocatore riceve all'ingresso un animale casuale tra quelli liberi, senza registrazione. Il personaggio resta lo stesso durante la sessione, anche alla riconnessione.

Per la distribuzione di questa versione occorre aggiornare insieme API e client. L’evento SignalR `UserJoined` include `AvatarId` come quarto parametro.

## Espressioni

![Nove espressioni di Kiko](kiko-9-espressioni.png)

| Posa | Momento proposto |
|---|---|
| Saluto | Breve saluto quando il giocatore si siede. |
| Pronto | Attesa dell'inizio di un round. |
| Ci penso | Votazione aperta, carta ancora da scegliere. |
| Ho votato | Voto confermato. Stessa espressione per ogni valore, incluse le carte speciali. |
| Attesa | Breve sbadiglio quando il giocatore ha già votato e aspetta gli altri. |
| Colpito! | Reazione a un lancio, poi ritorno alla posa precedente. |
| Sorpresa | Reazione alla rivelazione di stime molto diverse. |
| Confronto | Discussione dopo la rivelazione. |
| Unanimità! | Esultanza quando tutti hanno espresso la stessa stima numerica. |

## Prompt di riferimento per ImageGen

Versioni sintetiche dei due prompt. Per il catalogo i riferimenti visivi sono i tavoli nella giungla con dodici e quattro giocatori. Per le espressioni sono il catalogo e il primo piano del gatto con visiera al tavolo.

**Catalogo**
Create a square 4×4 production character roster sheet for PokerPlanning. Preserve the twelve original jungle animals and add four matching ones in the exact order of the roster above. One chest-up portrait with a rounded ivory name plaque per cell, dark navy rounded letters. Warm vanilla studio background, soft shadows, tactile 3D cartoon fur or smooth skin, chubby toy proportions, instantly recognizable silhouettes, green scout neckerchief with a gold leaf clasp. Keep Leo's black sunglasses and Kiko's royal blue sports visor. No game UI or extra lettering.

**Kiko**
Create a square 3×3 acting sheet of the same orange tabby Kiko, constant camera, costume, lighting, cream muzzle, amber eyes, pink paw pads and blue visor. Match the first sheet's plaques and background. In reading order show Saluto (wave), Pronto (attentive), Ci penso (paw under chin), Ho votato (wink and green check), Attesa (yawn), Colpito! (dizzy stars), Sorpresa (round eyes and mouth), Confronto (open paw and speech bubble), Unanimità! (both paws up, joyful confetti). Use only those Italian labels. No visible vote values.
