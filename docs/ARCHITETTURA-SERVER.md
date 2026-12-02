# Fitab 3 — server ponte fra FITAB e l'app

Stato: **step 0–7 realizzati** sul branch `feature/server-ponte`; step 8 (notifiche)
solo progettato. Istruzioni di installazione in [RILASCIO.md](RILASCIO.md).

## Come e' stato realizzato (differenze dalla bozza)

Il progetto qui sotto e' quello approvato. Durante lo sviluppo alcune scelte sono
cambiate, sempre verso la semplicita':

- **Archivio a documenti.** Invece di una tabella per ogni tipo di dato FITAB, il
  worker salva le risposte in `fitab.Documento`: una riga per richiesta, con una
  chiave che ha la forma della richiesta (`news`, `classifica:1:all:51`,
  `live:classifica:{id}:{turno}:{girone}`) e un hash.
  - L'API risponde leggendo una riga e restituendo il JSON cosi' com'e', con
    l'hash come ETag.
  - Le tabelle strutturate restano dove servono query vere: classifica nazionale
    completa (`ClassificaVoce`, ricerca e posizione personale), storico, archivio
    dei tornei live, utenti e sessioni.
- **Lettura di passaggio.** Cio' che il worker non tiene aggiornato (classifiche
  degli anni passati, dettagli, calendario piu' vecchio dello storico) l'API lo
  scarica da FITAB la prima volta che qualcuno lo chiede, e da li' resta in
  archivio. Le richieste uguali contemporanee fanno una sola chiamata.
- **Il client implementa `IFitabApi` sopra la nostra API** (`Fitab.Client`).
  `Fitab.Data` (cache locale) resta com'era: pagine, cache e polling non sono
  cambiati, cambia solo da dove arrivano i dati.
- **La "mia coppia" nel live si chiede a FITAB con la tessera dell'utente.** Nel
  live FITAB identifica i giocatori con un id interno (`000000047901`), non con la
  tessera (`FS001NN`), quindi il server non puo' calcolarla da se'.
  - Per gli utenti autenticati l'API interroga FITAB con la loro tessera, con
    una copia di 20 secondi per utente; per tutti gli altri usa i dati condivisi.
  - Il codice fiscale non serve.
- **Classifica generale live calcolata dal client**, come prima. I dati che le
  servono arrivano gia' pronti dal server, quindi un endpoint dedicato non avrebbe
  dato vantaggi.
- **Il hub SignalR manda solo avvisi**, mai dati. Il client che riceve "il torneo X
  e' cambiato" rilegge con una GET; se il hub non e' raggiungibile resta il polling.

## Obiettivo

Oggi ogni client parla direttamente con `cms.fitab.it`: si scarica le classifiche
(~24 s a pagina), interroga il live ogni 25 s e conserva tessera e codice fiscale
per rimandarli a ogni chiamata personale.

Il nuovo modello mette **un solo ponte** fra FITAB e gli utenti:

```
                 ┌──────────────── srv-web (IIS) ───────────────┐
 cms.fitab.it ◄──┤ Fitab.Server.Sync (servizio Windows)         │
                 │      │ scrive                                 │
                 │      ▼                                        │      ┌─────────┐
                 │  srv-db: FitabDb (SQL Express) ◄── legge ──┐  │      │ App     │
                 │                                            │  │◄────►│ MAUI    │
                 │ Fitab.Server.Api   fitab.api.mazzuchelli.it ┘  │ HTTPS├─────────┤
                 │ Fitab.Web (WASM)   fitab.mazzuchelli.it        │◄────►│ Browser │
                 └──────────────────────────────────────────────┘      └─────────┘
```

- **Nessun client contatta più FITAB**, nemmeno per i PDF.
- Il server interroga FITAB **una volta per tutti**: meno carico per loro, risposte
  immediate per noi.
- I cambiamenti rilevati diventano **eventi**: la base per il live in push e, in
  fase 2, per le notifiche.

## Decisioni già prese

| Tema | Decisione |
|---|---|
| Server | `srv-web` e `srv-db`, VM su `srv-main`, raggiungibili dalla rete di Vicenza |
| Domini | API `fitab.api.mazzuchelli.it`, web `fitab.mazzuchelli.it` |
| Hosting | IIS per API e web; servizio Windows per il worker |
| Codice fiscale | Conservato **cifrato**, solo con **consenso esplicito** |

---

## Step 0 — Infrastruttura e prerequisiti

Il lavoro di sviluppo si fa in locale (LocalDB è già presente su questa macchina).
Il rilascio si fa da Vicenza, con gli script dello step 7.

### srv-web
- Windows Server con IIS: ruoli *WebSockets* (serve a SignalR) e *URL Rewrite*.
- **.NET 10 Hosting Bundle** (runtime ASP.NET Core + modulo IIS).
- Due siti IIS:
  - `fitab-api` → `fitab.api.mazzuchelli.it`, pool *No Managed Code*, identità
    `ApplicationPoolIdentity`;
  - `fitab-web` → `fitab.mazzuchelli.it`, sito statico (WASM), stesso tipo di pool.
- Servizio Windows `FitabSync` con un account dedicato a privilegi minimi
  (account virtuale `NT SERVICE\FitabSync` o gMSA se c'è un dominio).

### Certificati e rete
- **Due nomi, attenzione al certificato**: un wildcard `*.mazzuchelli.it` copre
  `fitab.mazzuchelli.it` ma **non** `fitab.api.mazzuchelli.it` (due livelli).
  Serve un certificato con entrambi i nomi (SAN) o due certificati. Proposta:
  Let's Encrypt con win-acme, rinnovo automatico.
- DNS pubblico dei due nomi verso l'IP pubblico di Vicenza; NAT/port forwarding
  della **sola 443** verso srv-web. La 80 solo se serve alla validazione ACME.
- **srv-db non è esposto**: firewall della 1433 aperto solo da srv-web.

### srv-db
- Database `FitabDb` su SQL Express (limite 10 GB: ampiamente sufficiente).
- Accesso: se le VM sono in dominio, autenticazione Windows con gli account di
  pool e servizio; altrimenti due login SQL distinti (vedi permessi allo step 2).
- SQL Express non ha l'Agent: i backup li fa un'attività pianificata (step 7).

### Da verificare a Vicenza
- Nome dell'istanza SQL (`srv-db` o `srv-db\SQLEXPRESS`), protocollo TCP abilitato.
- VM in dominio o in workgroup.
- Versione di Windows Server e IIS presenti su srv-web.

---

## Step 1 — Ristrutturazione della soluzione

```
src/
  Fitab.Core              (esiste)  modelli di dominio, calcoli (ClassificaGenerale), Testo
  Fitab.Sorgente          (era Fitab.Api) client di cms.fitab.it, usato SOLO dal server
  Fitab.Contracts         (nuovo)   DTO della NOSTRA API: pagine, sessione, profilo, errori
  Fitab.Server.Dati       (nuovo)   EF Core: DbContext, entità, migrazioni
  Fitab.Server.Sync       (nuovo)   worker di sincronizzazione (servizio Windows)
  Fitab.Server.Api        (nuovo)   ASP.NET Core: REST + SignalR
  Fitab.Client            (era Fitab.Data) client della nostra API + cache locale
  Fitab.UI                (nuovo)   Razor Class Library: pagine, componenti, CSS, font, immagini
  Fitab.App               (esiste)  host MAUI, solo bootstrap e servizi di piattaforma
  Fitab.Web               (nuovo)   host Blazor WebAssembly + PWA
  Fitab.Probe             (esiste)  sonda di contratto su FITAB
tests/
  Fitab.Tests             (nuovo)   xUnit: confronto/diff, auth, mapping, calcoli live
```

Direzione delle dipendenze:

```
Server.Api ─► Server.Dati ─► Core           App ─┐
Server.Sync ─► Server.Dati                       ├─► UI ─► Client ─► Contracts ─► Core
Server.Sync ─► Sorgente ─► Core            Web ─┘
```

- `Fitab.Sorgente` non è referenziato da nessun progetto client: un client
  **non può** chiamare FITAB nemmeno per errore.
- Rinominare `Fitab.Api` evita la confusione fra "API di FITAB" e "nostra API".
- `Fitab.UI` dipende da tre astrazioni di piattaforma, implementate dagli host:

| Astrazione | MAUI | WASM |
|---|---|---|
| `IArchivioSicuro` (token di rinnovo) | SecureStorage | non serve: il token sta in un cookie HttpOnly |
| `IPreferenze` (tema, filtri) | `Preferences` | `localStorage` |
| `IAperturaEsterna` (tel, mail, mappe, PDF) | `Launcher` | `window.open` / link |
| `ICacheStore` | file (esiste) | `localStorage` o IndexedDB |

---

## Step 2 — Database `FitabDb`

EF Core 10 con migrazioni. Due schemi, per separare i dati pubblici sincronizzati
da quelli personali.

### Schema `fitab` — copia dei dati FITAB (scritta solo dal worker)

| Tabella | Chiave | Note |
|---|---|---|
| `News` | Anno, Progressivo | + `Hash`, `PrimaVista`, `UltimaModifica`, `Rimossa` |
| `Torneo` | Anno, Progressivo | calendario completo, passato e futuro; FK logica al circolo |
| `Circolo` | Codice | testi già ripuliti dallo spam (`Testo.SenzaHtml`) |
| `Arbitro` | Id | per anno |
| `ClassificaVoce` | Tipo, Ambito, Tessera | Ambito = `N` (nazionale) o codice circolo |
| `ClassificaStorico` | Data, Tipo, Tessera | fotografia giornaliera: variazioni e notifiche |
| `LiveTorneo` | Codice (GUID) | **resta per sempre**: FITAB lo cancella dopo una settimana, noi no |
| `LiveTurno` | IdTorneo, Codice, Girone | |
| `LiveRiga` | IdTorneo, Turno, Girone, Coppia | contiene le tessere dei due giocatori |
| `TorneoLiveLink` | Anno, Progressivo, IdLive | aggancio calendario↔live (circolo + data + rilevanza), calcolato una volta |
| `Allegato` | Percorso | PDF scaricati in cache: nome file, hash, dimensione |
| `Evento` | Id (bigint) | outbox: `Tipo`, `Chiave`, `Dati` (JSON), `CreatoIl` |
| `StatoSync` | Lavoro | ultimo avvio, esito, errore, durata, prossimo avvio |

Conseguenze utili:
- I flag per utente (`SonoQui`, `SonoIo`, la posizione nel turno) **non** richiedono
  più di chiamare FITAB con la tessera: li calcola il server confrontando la
  tessera dell'utente con quelle delle righe.
- La posizione personale si legge da `ClassificaVoce`: niente codice fiscale.
- Lo storico live sopravvive alla settimana di FITAB: i risultati turno per turno
  restano consultabili.

### Schema `app` — utenti (scritta dall'API, letta dal worker)

| Tabella | Contenuto |
|---|---|
| `Utente` | Id, Tessera (unica), Nominativo, IdCircolo, Tipo, ValiditaTessera, `CodiceFiscaleCifrato` (varbinary, null senza consenso), `ConsensoVersione`, `ConsensoIl`, CreatoIl, UltimoAccesso |
| `Sessione` | Id, UtenteId, `HashTokenRinnovo` (SHA-256), Famiglia, CreataIl, ScadeIl, RevocataIl, SostituitaDa, Dispositivo |
| `Punteggio` | UtenteId, Anno, righe dello storico: solo per chi ha dato il consenso |
| `TentativoAccesso` | Tessera, IP (troncato), Momento, Esito: per il blocco temporaneo |
| *(fase 2)* `Dispositivo`, `PreferenzaNotifica` | token push e scelte dell'utente |

### Permessi SQL (privilegio minimo)
- `fitab_sync`: lettura/scrittura su `fitab`, lettura di `app.Utente` (solo colonne
  necessarie) e scrittura di `app.Punteggio`.
- `fitab_api`: lettura su `fitab`, lettura/scrittura su `app`.
- Le migrazioni le applica uno script di rilascio con un account `db_owner`
  separato, **mai** l'applicazione a runtime.

---

## Step 3 — Worker di sincronizzazione (`Fitab.Server.Sync`)

`BackgroundService` ospitato come servizio Windows (`UseWindowsService`). Una sola
istanza: un lock applicativo su SQL (`sp_getapplock`) evita doppioni.

### Accesso a FITAB
- Riusa `Fitab.Sorgente` così com'è.
- **Due corsie** verso FITAB, mai più di due richieste contemporanee:
  - *veloce*: live, news, calendario, classifiche dei circoli;
  - *lenta*: classifica nazionale (~24 s a pagina), che altrimenti bloccherebbe il live.
- Resilienza con `Microsoft.Extensions.Http.Resilience`: tentativi con attesa
  crescente e jitter, interruttore di circuito se FITAB è giù, timeout per chiamata.
- User-Agent identificabile e cortese.

### Frequenze

| Lavoro | Frequenza | Note |
|---|---|---|
| News | 15 min | |
| Calendario da oggi | 15 min | |
| Calendario storico (2,5 anni) | 6 h | |
| Circoli, arbitri | 24 h | |
| Classifica nazionale completa | ogni notte (~120 pagine, ~50 min) | corsia lenta |
| Classifiche dei circoli | 1 h | ~77 chiamate sotto il secondo |
| Elenco live | 2 min | |
| Turni e classifiche dei tornei live **di oggi** | 20–25 s | solo per i tornei attivi |
| Tornei live passati (ultima settimana) | 15 min | ritardi degli arbitri |
| Punteggi degli utenti con consenso | 24 h | uno alla volta, con pausa |
| Sonda di contratto | 24 h | allarme se FITAB cambia formato |

Un torneo live è *attivo* se è di oggi e ha avuto cambiamenti nell'ultima ora, o
se non ne ha ancora pubblicato nessuno. Si spegne da solo a fine serata.

### Rilevamento dei cambiamenti
- Ogni riga ha un `Hash` dei campi significativi: si scrive solo ciò che è cambiato.
- Ciò che sparisce da un elenco completo viene marcato `Rimosso`, non cancellato.
- Ogni cambiamento rilevante scrive un `Evento`, per esempio `news.nuova`,
  `torneo.nuovo`, `live.turno`, `live.classifica` (con le coppie che hanno cambiato
  posizione), `classifica.aggiornata`, `torneo.risultati` (è comparso il PDF).
- Gli eventi più vecchi di 30 giorni si eliminano.

### PDF (locandine, risultati, allegati delle news)
Il worker li scarica, li salva su disco in una cartella con ACL ristretta e li
registra in `Allegato`. L'API li serve solo per nome registrato: **nessun URL
arbitrario**, nessun rischio di SSRF.

---

## Step 4 — API REST (`Fitab.Server.Api`)

ASP.NET Core 10, Minimal API, prefisso `/api/v1`. Errori sempre in formato
`ProblemDetails`.

### Endpoint pubblici (anonimi)

```
GET  /news                              ?pagina&dimensione
GET  /news/{anno}/{progressivo}
GET  /tornei                            ?dal&al&circolo&rilevanza&risultati  (filtri lato server)
GET  /tornei/{anno}/{progressivo}       include l'aggancio al live, se c'è
GET  /circoli
GET  /circoli/{codice}
GET  /arbitri
GET  /classifiche/{tipo}                ?circolo&pagina&dimensione&cerca  (ricerca per nome: nuova)
GET  /classifiche/{tipo}/tesserati/{tessera}
GET  /live/tornei                       ?dal&circolo   (anche oltre la settimana di FITAB)
GET  /live/tornei/{id}
GET  /live/tornei/{id}/turni
GET  /live/tornei/{id}/turni/{turno}    ?girone
GET  /live/tornei/{id}/generale         ?girone   (calcolata dal server con ClassificaGenerale)
GET  /allegati/{tipo}/{nomeFile}        PDF dalla cache del server
GET  /stato                             ultimo aggiornamento per tipo di dato
```

### Endpoint personali (autenticati)

```
POST   /auth/accesso          tessera, codice fiscale, consenso → sessione
POST   /auth/rinnovo          ruota il token di rinnovo
POST   /auth/uscita           revoca la sessione corrente
GET    /me                    profilo, validità tessera
GET    /me/posizione          dalla classifica in DB
GET    /me/punteggi           ?anno   (richiede consenso)
PUT    /me/consenso           concede (richiede di reinserire il codice fiscale)
DELETE /me/consenso           revoca: cancella codice fiscale e punteggi
DELETE /me                    elimina l'account e tutte le sessioni
```

Le chiamate live, se autenticate, aggiungono i flag `sonoQui` / `sonoIo` calcolati
sulla tessera della sessione.

### Prestazioni
- `ETag` + `If-None-Match` (304) con la versione presa da `StatoSync`: il client
  scarica solo se qualcosa è cambiato.
- Output cache di pochi secondi sugli endpoint pubblici.
- Compressione Brotli e paginazione su tutto ciò che è lungo.

### Live in push (SignalR, `/hub/live`)
- Il client si iscrive al gruppo `torneo:{id}`.
- Un servizio interno all'API legge `Evento` ogni 2 s (dall'ultimo Id visto) e
  inoltra ai gruppi interessati.
- Se WebSocket non è disponibile, SignalR ripiega da solo; se il hub è
  irraggiungibile, il client torna al polling dell'API.

### Disponibilità
- `/health/live` e `/health/ready` (DB raggiungibile, sync non in ritardo):
  accessibili solo dalla rete interna.
- OpenAPI/Scalar solo in sviluppo.

---

## Sicurezza (trasversale)

### Autenticazione
1. `POST /auth/accesso`: il server verifica tessera e codice fiscale con il
   `LOGIN` di FITAB e fa l'upsert dell'utente. Con il consenso salva il codice
   fiscale cifrato, senza consenso non lo salva.
2. Rilascia un **token d'accesso** JWT di 15 minuti (firma HMAC-SHA256, chiave
   fuori dal repository; issuer, audience, scadenza e algoritmo sempre validati).
3. Rilascia un **token di rinnovo** casuale da 256 bit, valido 60 giorni. In DB
   ne salviamo solo l'hash; il token **ruota a ogni uso**, e il riuso di un token
   già ruotato revoca l'intera famiglia (rileva i furti).
4. Dove vive il token di rinnovo:
   - **Web**: cookie `HttpOnly; Secure; SameSite=Strict; Path=/api/v1/auth`.
     `fitab.mazzuchelli.it` e `fitab.api.mazzuchelli.it` sono lo stesso *sito*,
     quindi il cookie funziona e non è leggibile da JavaScript. Il token d'accesso
     resta solo in memoria.
   - **App**: SecureStorage (Keystore/Portachiavi).
5. Il codice fiscale **non viaggia più** dopo l'accesso.

### Protezione dell'accesso
Tessera e codice fiscale sono dati quasi pubblici: il nostro endpoint non deve
diventare un modo per verificare i tesserati altrui.
- Limite di frequenza per IP (es. 5/min) e blocco per tessera dopo 5 errori
  (15 min, crescente).
- Messaggio d'errore unico ("credenziali non valide"), tempi di risposta simili.

### Dati personali
- Codice fiscale cifrato con **ASP.NET Core Data Protection** (AES-256-CBC +
  HMAC). Le chiavi sono condivise fra API e worker, salvate in una cartella con
  ACL ristretta e protette da certificato; ruotano ogni 90 giorni.
- Consenso **versionato**: se cambia l'informativa, si richiede di nuovo.
- Revoca ed eliminazione immediate (`DELETE /me/consenso`, `DELETE /me`).
- Utenti inattivi da 12 mesi: codice fiscale e punteggi cancellati automaticamente.
- I log non contengono mai il codice fiscale, i token o l'IP completo.
- I backup contengono il codice fiscale solo cifrato; la cartella dei backup ha ACL
  ristretta.

### Superficie HTTP
- Solo HTTPS, HSTS (dopo il collaudo, con `includeSubDomains`), redirect dalla 80.
- CORS sull'API: **solo** `https://fitab.mazzuchelli.it`, con credenziali.
- Header: `Content-Security-Policy` sul web (`script-src 'self' 'wasm-unsafe-eval'`;
  `connect-src` limitato all'API e al suo `wss:`), `X-Content-Type-Options`,
  `Referrer-Policy`, `frame-ancestors 'none'`.
- Limite di frequenza globale per IP su tutta l'API.
- Input validati, query solo tramite EF (parametrizzate), dimensione delle
  richieste limitata.
- Segreti (stringhe di connessione, chiave JWT) in variabili d'ambiente del pool e
  del servizio, **mai** in `appsettings.json` né nel repository.
- Dipendenze controllate con `dotnet list package --vulnerable` in CI.

### Nota legale
Salvare classifiche con nomi di tesserati e codici fiscali è un trattamento di
dati personali. Prima della produzione servono il via libera di FITAB e
un'informativa privacy, mostrata al momento del consenso.

---

## Step 5 — Client: app MAUI e web WebAssembly

### Libreria condivisa `Fitab.UI`
- Pagine, componenti, CSS, font e immagini spostati da `Fitab.App`.
- `FitabData` mantiene la stessa forma (`Cached<T>` + callback di aggiornamento),
  quindi le pagine cambiano pochissimo. Sotto, invece di FITAB, chiama la nostra
  API con `If-None-Match`.
- **Spariscono**: `Precaricamento` (il server ha già tutto) e il polling verso
  FITAB (sostituito da SignalR, con fallback sul polling verso l'API).
- `SessioneUtente` conserva il token, non più le credenziali. All'avvio, chi aveva
  le credenziali salvate dalla 2.x viene migrato con un accesso silenzioso, poi le
  credenziali vengono cancellate dal dispositivo.

### Web (`Fitab.Web`, `fitab.mazzuchelli.it`)
- Blazor WebAssembly standalone, pubblicato come file statici su IIS.
- **PWA**: installabile, l'interfaccia si apre anche senza rete e mostra l'ultimo
  dato in cache.
- **Responsive**: oggi l'interfaccia è pensata per il telefono. Si aggiungono punti
  di rottura:
  - fino a 768 px: com'è oggi, barra delle schede in basso;
  - da 768 px: barra laterale di navigazione, contenuto centrato con larghezza
    massima, tabelle delle classifiche più larghe;
  - da 1200 px: dettaglio a fianco dell'elenco dove ha senso (classifiche, tornei).
- Download ridotto: trimming, compressione Brotli precalcolata, caricamento differito
  delle pagine meno usate.

### App (`Fitab.App`)
- Resta host MAUI Hybrid, con dentro solo il bootstrap e i servizi di piattaforma.
- Indirizzo dell'API in configurazione, solo HTTPS.

---

## Step 6 — Live in tempo reale

- Hub SignalR descritto allo step 4.
- `TorneoLive` si iscrive al torneo aperto, riceve le righe cambiate e applica gli
  stessi evidenziamenti di oggi (`DeltaPosizione`, `Cambiata`, `Nuova`), calcolati
  però dal server una volta sola.
- La riconnessione è automatica. Quando l'app va in background si chiude la
  connessione; al rientro si riallinea con una GET e si riapre l'iscrizione.

---

## Step 7 — Rilascio e gestione

- **Script PowerShell** nel repository (`deploy/`):
  - `Nuovo-Database.ps1`: crea `FitabDb`, i login e i permessi, applica le migrazioni
    (script SQL idempotente generato da EF);
  - `Installa-Api.ps1`, `Installa-Web.ps1`: creano/aggiornano i siti IIS, i pool e le
    variabili d'ambiente;
  - `Installa-Sync.ps1`: registra o aggiorna il servizio Windows;
  - `Pubblica.ps1`: compila tutto in pacchetti da copiare sui server.
- **Configurazione**: `appsettings.json` senza segreti; i valori di produzione in
  variabili d'ambiente.
- **Log**: Serilog su file a rotazione (14 giorni) più Registro eventi per gli errori,
  con mascheramento dei dati personali.
- **Backup**: attività pianificata su srv-db con `sqlcmd`: completo ogni notte,
  conservazione 14 giorni, copia fuori dalla VM.
- **Monitoraggio**: `StatoSync` + `/health/ready`; allarme (email, in un secondo
  momento) se un lavoro è in ritardo o la sonda fallisce.
- **CI** (GitHub Actions): build, test, controllo dipendenze vulnerabili. Il rilascio
  resta manuale da Vicenza, perché i server non sono raggiungibili dal cloud.

---

## Step 8 — Notifiche (fase 2, solo progettate)

- Fonte: la tabella `Evento`.
- Un servizio di consegna associa gli eventi alle preferenze degli utenti, per
  esempio:
  - torneo live del mio circolo;
  - la mia coppia è salita o scesa;
  - nuova news;
  - sono usciti i risultati di un torneo che ho giocato.
- Canali:
  - **Web Push** (VAPID) per web e PWA;
  - **FCM** per Android e **APNs** per iOS, con un **progetto Firebase nostro**
    (quello dell'app attuale non lo è).
- Nuove tabelle `Dispositivo` e `PreferenzaNotifica`, già previste nello schema `app`.

---

## Ordine di sviluppo proposto

1. Step 1, ristrutturazione: la soluzione compila e l'app 2.x funziona ancora.
2. Step 2 + 3: database e worker in locale su LocalDB. Lasciato girare un giorno
   contro FITAB, verifica che il DB si riempia correttamente.
3. Step 4: API e sicurezza, con test.
4. Step 5: `Fitab.UI` + `Fitab.Client`, app MAUI puntata sull'API locale, poi `Fitab.Web`.
5. Step 6: SignalR.
6. Step 7: script e primo rilascio a Vicenza.
7. Step 8: notifiche.
