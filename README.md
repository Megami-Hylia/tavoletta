# Tavoletta

Usa l'iPad con Apple Pencil come tavoletta grafica del PC, attraverso il cavo USB. L'iPad manda ogni campione della Pencil (posizione, pressione, inclinazione); il PC muove una vera penna di Windows Ink, che PhotoCraft, Photoshop, Krita e Clip Studio vedono come una tavoletta.

Serve: iPad con iPadOS 15 o successivo e Apple Pencil, un cavo che trasmetta anche i dati, un PC con Windows 11 a 64 bit.

- [Installazione](#installazione)
- [Uso](#uso)
- [Programmi di disegno](#programmi-di-disegno)
- [Problemi comuni](#problemi-comuni)
- [Latenza: cosa è stato misurato](#latenza-cosa-è-stato-misurato)
- [Modificare il codice](#modificare-il-codice)

## Installazione

### 1. Prepara il PC

1. Se hai iTunes o iCloud dal Microsoft Store, disinstallali: Sideloadly non funziona con quelle versioni.
2. Installa [iTunes dal sito di Apple](https://www.apple.com/itunes/download/win64): contiene il servizio che fa passare i dati nel cavo, necessario anche a Tavoletta: non disinstallarlo dopo aver installato l'app.
3. Dalla pagina di [Sideloadly](https://sideloadly.io) installa "Web iCloud" e poi Sideloadly.
4. Riavvia il PC.
5. Collega l'iPad con il cavo, sbloccalo, tocca **Autorizza** e inserisci il codice.
6. Copia `Tavoletta.exe` dove preferisci. Non va installato. Se Windows avvisa che l'autore è sconosciuto: **Ulteriori informazioni**, poi **Esegui comunque**.

### 2. Procurati l'app per l'iPad

`Tavoletta.ipa` viene compilata su un Mac di GitHub, quindi non serve averne uno:

1. Apri il repository su GitHub, scheda **Actions**, **App iPad**.
2. Se non c'è un'esecuzione recente con la spunta verde, premi **Run workflow** e aspetta qualche minuto.
3. Apri l'esecuzione e scarica **Tavoletta-ipa** in fondo alla pagina. Dentro lo zip c'è `Tavoletta.ipa`.

GitHub conserva il file per 90 giorni: tienine una copia. Le esecuzioni su Mac consumano i minuti gratuiti di un repository privato dieci volte più in fretta di quelle normali.

### 3. Installa l'app con Sideloadly

1. Apri Sideloadly con l'iPad collegato e sbloccato: deve comparire in **iDevice**.
2. Trascina `Tavoletta.ipa` nella finestra.
3. Scrivi il tuo Apple ID gratuito e premi **Start**. Password e codice di verifica vanno inseriti da te in Sideloadly, che dichiara di mandarli solo ad Apple. Se preferisci, usa un Apple ID creato apposta.
4. Aspetta "Done".

### 4. Autorizza l'app sull'iPad

1. **Impostazioni > Generali > VPN e gestione dispositivo** ("dispositivi" su iPadOS 15), tocca il tuo Apple ID, **Autorizza**. Serve internet. Da iPadOS 18 il pulsante è **Consenti e riavvia**.
2. Da iPadOS 16: **Impostazioni > Privacy e sicurezza > Modalità sviluppatore** (**Modalità Sviluppo** da iPadOS 18), attivala, riavvia e conferma. La voce compare solo dopo aver installato l'app.
3. Apri Tavoletta sull'iPad: schermo scuro e, in alto a sinistra, "In attesa del PC".

### 5. Ogni 7 giorni

Con un Apple ID gratuito Apple fa scadere l'app dopo 7 giorni: l'icona resta ma non si apre più. Per rinnovarla ripeti il passo 3 **con lo stesso Apple ID**. In alternativa attiva l'aggiornamento automatico di Sideloadly quando la installi: la rinnova da solo se il PC è acceso e l'iPad collegato.

Limiti dell'account gratuito: 3 app per dispositivo e 10 identificativi nuovi ogni 7 giorni.

### Da fare una volta: schermo intero e gesti dell'iPad

Da iPadOS 26 un'app non può più imporsi a schermo intero: in **Impostazioni > Multitasking e gesti** scegli la modalità con le app a schermo intero ("Full Screen Apps" in inglese), non quella a finestre né Stage Manager. In una finestra Tavoletta funziona, ma l'area per disegnare è più piccola.

Tavoletta chiede a iPadOS di ritardare i gesti dai bordi, ma alcuni si spengono solo dalle impostazioni:

- **Impostazioni > Multitasking e gesti**: disattiva i gesti con quattro e cinque dita, che il palmo può attivare.
- Gesto della Pencil dagli angoli in basso (schermata e nota rapida): su iPadOS 27 è in **Impostazioni > App > Note > Gesti da un angolo**, metti entrambi gli angoli su **Non attivo**. Nelle versioni precedenti cerca nelle impostazioni di **Note** o di **Apple Pencil**.
- Per bloccare tutto: **Impostazioni > Accessibilità > Accesso Guidato**, poi tre pressioni del tasto Home dentro Tavoletta.

## Uso

1. Collega l'iPad, apri l'app, avvia `Tavoletta.exe`. L'ordine non conta e il ricollegamento è automatico.
2. Quando la finestra dice "Collegato: puoi disegnare", la Pencil comanda il monitor scelto.

| Impostazione | Cosa fa |
|---|---|
| Monitor | Su quale schermo disegni |
| Grandezza dell'area attiva | Quanta parte dell'iPad usi. Al massimo è l'area più grande con le proporzioni del monitor; il bordo compare anche sull'iPad. I cerchi restano sempre cerchi |
| Posizione | Dove sta l'area attiva, se è più piccola dell'iPad |
| Pressione | Verso "morbida" basta meno forza per il tratto pieno. Il massimo della Pencil richiede molta forza: se il tratto è troppo leggero, comincia da qui |

Le impostazioni sono in `%APPDATA%\Tavoletta\impostazioni.json`.

### Gesti con le dita

| Sull'iPad | Sul PC |
|---|---|
| Due dita che si muovono | Sposta il foglio; allargandole o stringendole, zooma |
| Un tocco veloce con due dita | Annulla (Ctrl+Z) |
| Un tocco veloce con tre dita | Ripeti (Ctrl+Maiusc+Z) |

Le dita vanno appoggiate insieme. Mentre disegni, e per mezzo secondo dopo, i gesti sono spenti per non far scattare niente con il palmo. Per lo spostamento Windows riceve un vero tocco a due dita nel punto corrispondente del monitor, quindi tieni le dita sopra il foglio e non sopra i pannelli. Annulla e ripeti vanno al programma in primo piano.

**Prova senza iPad** disegna tre tratti simulati attraverso tutto il programma e controlla cosa riceve Windows. Se riesce, il PC è a posto e un eventuale problema sta tra cavo e iPad. Lo stesso controllo da riga di comando è `Tavoletta.exe --prova` (codice di uscita 0 se riesce).

La Pencil di prima generazione non viene vista finché non tocca lo schermo: sul PC il cursore si sposta solo mentre disegni.

## Programmi di disegno

### Windows, prima di tutto

In **Impostazioni > Bluetooth e dispositivi > Penna e Windows Ink**:

- **Impostazioni aggiuntive per la penna**: disattiva la pressione prolungata per il clic destro, altrimenti chi tiene ferma la penna vede un cerchio e il tratto parte in ritardo.
- Se danno fastidio, disattiva gli effetti visivi della penna.

### PhotoCraft (ArtCraft)

- Scegli il pennello e accendi, nella barra in alto, il pulsante della pressione per la dimensione (il cerchio a destra dell'angolo).
- Metti **Levigatura** a 0%. Di serie è al 10% e accorcia la fine dei tratti veloci: nella prova un trattino da 108 pixel ne misurava circa 50.
- Nelle preferenze degli strumenti lascia com'è di serie: casella WinTab spenta, gesti touch attivi.
- Con Windows Ink PhotoCraft 0.24.6 legge la pressione ma non l'inclinazione: è un limite suo.

Provato con PhotoCraft 0.24.6 e un iPad simulato: 22 tratti su 22, pressione, spostamento, zoom, annulla e ripeti.

### Photoshop

- Usa Windows Ink da solo. Dalla versione 27.11, in **Modifica > Preferenze > Strumenti**, l'opzione **Use WinTab** deve essere spenta.
- Se in passato hai creato `PSUserConfig.txt` con `UseSystemStylus 0`, toglilo: spegne Windows Ink.
- Nel pannello **Impostazioni pennello > Dinamica forme** scegli "Pressione penna" o "Inclinazione penna" come controllo.
- Riavvia Photoshop dopo le modifiche.

### Krita

- **Impostazioni > Configura Krita > Impostazioni delle tavolette grafiche**: scegli **Input puntatore di Windows 8+ (Windows Ink)** e riavvia Krita. Di solito Krita parte con WinTab.
- Nella stessa pagina c'è un tester: deve mostrare gli eventi della tavoletta mentre disegni.

### Clip Studio Paint

- **File > Preferences > Tablet** (Preferenze, Tavoletta): in **Using tablet service** scegli **TabletPC** e riavvia.
- Se il tratto è a scatti, attiva **Use more accurate coordinate detection** se la tua versione la offre.

I nomi dei comandi cambiano un poco secondo versione e lingua.

## Problemi comuni

| Cosa vedi | Cosa fare |
|---|---|
| La penna funziona sul desktop ma **non in un programma** | Quel programma è aperto come amministratore e Windows scarta l'input di chi non lo è. Apri quel programma senza diritti di amministratore oppure, se ti servono, chiudi Tavoletta e aprila con tasto destro, **Esegui come amministratore** |
| "Manca il servizio di Apple" | Installa iTunes dal sito di Apple e riavvia. Se il servizio c'è già: `services.msc`, riavvia **Apple Mobile Device Service**. Con l'app Dispositivi Apple del Microsoft Store, tienila aperta |
| "Collega l'iPad al PC con il cavo" | Sblocca l'iPad, prova un'altra porta o un altro cavo: alcuni portano solo la corrente |
| "Sblocca l'iPad e tocca Autorizza" | Se la domanda non compare, scollega e ricollega. Se hai toccato "Non autorizzare": **Generali > Trasferisci o inizializza iPad > Ripristina > Ripristina posizione e privacy** |
| "Apri l'app Tavoletta sull'iPad" | L'app deve essere in primo piano con lo schermo acceso. Se non si apre è scaduta: [rinnovala](#5-ogni-7-giorni) |
| "Non sono della stessa versione" | Installa `Tavoletta.exe` e `Tavoletta.ipa` della stessa versione |
| Il tratto non ha pressione | Controlla le impostazioni di Windows Ink del programma, qui sopra |
| Il tratto parte in ritardo o diventa un clic destro | Disattiva la pressione prolungata, qui sopra |
| Il tratto va sul monitor sbagliato | Scegli il monitor nella finestra di Tavoletta |
| Il palmo fa scattare i gesti, o un gesto non parte | I limiti (tempi, distanza, larghezza del contatto) sono in cima a `FingerGestures` in `ipad/Canvas.swift` |
| Il ping è alto o irregolare | Collega l'iPad direttamente al PC, senza hub; chiudi iTunes se sta sincronizzando |
| L'antivirus blocca il programma | L'eseguibile non è firmato. Puoi compilarlo da te, vedi in fondo |

## Latenza: cosa è stato misurato

Il programma mostra il ping di andata e ritorno sul cavo (mediana e 95° percentile degli ultimi 10 secondi) e i campioni al secondo. Sono sempre valori misurati in quel momento.

Misure fatte sul PC di sviluppo (Windows 11, Ryzen 7 5700G), **senza cavo e senza iPad**:

| Tratto | Mediana | 95° percentile |
|---|---|---|
| Dall'invio dell'iPad simulato alla consegna dell'ultimo campione del gruppo a una penna finta (640 campioni) | 0,08 ms | 0,12 ms |
| Dalla penna virtuale di Windows alla finestra che riceve il punto (4 prove da 643 punti, due monitor) | 0,24-0,27 ms | 0,42-0,48 ms |

**Non ancora misurati**: il ping sul cavo, quindi l'obiettivo di 5 ms di mediana è da verificare con il tuo iPad, e il tempo tra la punta della Pencil e l'app. Quest'ultimo il ping non lo comprende, come non comprende il disegno del programma e il monitor. Da iPadOS 18 l'app chiede la consegna rapida della Pencil: l'effetto non è stato misurato.

## Modificare il codice

| Cartella | Contenuto |
|---|---|
| `protocollo/` | [Formato dei messaggi](protocollo/PROTOCOLLO.md) e vettori di prova comuni alle due app |
| `windows/app/` | Programma per il PC, C# e .NET 10, senza pacchetti esterni |
| `windows/test/` | Test automatici, anche del collegamento completo contro un iPad simulato |
| `ipad/` | App per l'iPad, Swift e UIKit, senza dipendenze |
| `.github/workflows/ipad.yml` | Prove su Mac e compilazione dell'ipa |

Per il PC serve l'SDK di .NET 10:

```powershell
winget install Microsoft.DotNet.SDK.10
```

Test:

```powershell
dotnet run --project windows/test -c Release
```

Programma in un solo file, in `dist\Tavoletta.exe`:

```powershell
dotnet publish windows/app -c Release -r win-x64 --self-contained -o dist
```

Per l'iPad basta caricare le modifiche su GitHub: a ogni modifica di `ipad/` parte una nuova compilazione. Con **Run workflow** si può anche provare l'app nel simulatore.
