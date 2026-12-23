# Protocollo Tavoletta, versione 2

Un solo flusso TCP: l'iPad ascolta su `127.0.0.1:27900`, il PC ci arriva attraverso il cavo con usbmuxd.
Tutti i numeri sono little endian. Ogni messaggio ha 4 byte di intestazione e un contenuto di lunghezza fissa.

| Byte | Campo | Tipo |
|---|---|---|
| 0 | versione, sempre `2` | u8 |
| 1 | tipo di messaggio | u8 |
| 2-3 | lunghezza del contenuto | u16 |

## Messaggi

| Tipo | Nome | Direzione | Lunghezza | Contenuto |
|---|---|---|---|---|
| 1 | Superficie | iPad → PC | 4 | larghezza u16, altezza u16 dell'area di disegno, in punti |
| 2 | Penna | iPad → PC | 19 | vedi sotto |
| 3 | Ping | PC → iPad | 8 | valore opaco scelto dal PC |
| 4 | Pong | iPad → PC | 8 | lo stesso valore del ping |
| 5 | Area | PC → iPad | 8 | x, y, larghezza, altezza dell'area attiva, u16, `65535` = 1 |
| 6 | Dita | iPad → PC | 9 | fase u8 come per la penna, poi x e y del primo dito e x e y del secondo, u16, `65535` = 1 |
| 7 | Comando | iPad → PC | 1 | 1 annulla, 2 ripeti |

Contenuto del messaggio Penna:

| Byte | Campo | Tipo | Scala |
|---|---|---|---|
| 0 | fase: 0 giù, 1 movimento, 2 su | u8 | |
| 1-2 | x | u16 | `65535` = bordo destro |
| 3-4 | y | u16 | `65535` = bordo inferiore |
| 5-6 | pressione | u16 | `65535` = forza massima della Pencil |
| 7-8 | altitudine | u16 | `65535` = 90° (penna verticale) |
| 9-10 | azimut | u16 | `65536` = 360°, 0 = verso destra, senso orario |
| 11-18 | istante del campione | u64 | microsecondi dall'avvio dell'iPad |

## Regole

- L'iPad invia Superficie appena il PC si collega e ogni volta che l'area di disegno cambia dimensione.
- Un tocco annullato da iPadOS viene inviato come fase "su".
- Le due dita vanno giù, si muovono e si alzano insieme: un solo messaggio Dita le contiene entrambe.
- Versione, tipo, direzione, lunghezza o valori non previsti: chi riceve chiude la connessione. Il PC solleva la penna e si ricollega.
- `vettori.txt` contiene un esempio di ogni messaggio: i test C# e quelli Swift devono produrre esattamente quei byte.
