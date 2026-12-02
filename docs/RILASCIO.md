# Rilascio di Fitab 3 su srv-db e srv-web

Il pacchetto si prepara su un PC di sviluppo, poi si installa dalla rete di
Vicenza: srv-db e srv-web non sono raggiungibili da fuori.

## 0. Una volta sola: rete, DNS e certificati

### DNS (Cloudflare o Aruba, dove sta la zona `mazzuchelli.it`)

| Nome | Tipo | Valore |
|---|---|---|
| `fitab.api` | A | IP pubblico di Vicenza |
| `fitab` | A | IP pubblico di Vicenza |

**Se la zona sta su Cloudflare**, i due record possono essere "proxied" (nuvola
arancione):
- *SSL/TLS → Overview*: modalità **Full (strict)**;
- *SSL/TLS → Edge Certificates*: **Always Use HTTPS** attivo, **Minimum TLS 1.2**;
- *Network*: **WebSockets** attivo (serve al live in tempo reale; è attivo di
  default);
- *Caching*: nessuna regola sull'API. Cloudflare non mette in cache il JSON, e va
  bene così.

L'API riconosce gli IP di Cloudflare e legge il vero IP del client da
`CF-Connecting-IP`, quindi i limiti di frequenza restano per utente e non per
Cloudflare.

> **Attenzione al secondo livello.** Il certificato gratuito di Cloudflare
> (Universal SSL) copre `mazzuchelli.it` e `*.mazzuchelli.it`, non
> `fitab.api.mazzuchelli.it`. Con la nuvola arancione su quel nome il browser
> riceve un errore TLS. Le strade possibili sono tre:
> - **Advanced Certificate Manager** di Cloudflare (a pagamento), che aggiunge il
>   nome `fitab.api.mazzuchelli.it`;
> - **`fitab.api` in "DNS only"** (nuvola grigia), con un certificato Let's
>   Encrypt su srv-web. In questo caso l'IP di Vicenza resta visibile;
> - rinominare l'API in **`fitab-api.mazzuchelli.it`**, che il certificato
>   gratuito copre. Bisogna cambiare il dominio in app, sito e configurazione.

**Se la zona sta su Aruba**, bastano i due record A: niente proxy.

### Router/firewall di Vicenza
- NAT della **porta 443** (TCP) dall'IP pubblico verso **srv-web**.
- La porta 80 serve solo se il certificato si rinnova con Let's Encrypt in HTTP-01.
- **srv-db non va esposto.** La 1433 deve essere aperta solo da srv-web.

### Certificato HTTPS su srv-web
Un certificato wildcard `*.mazzuchelli.it` **non copre** `fitab.api.mazzuchelli.it`,
perché ha due livelli. Le strade possibili sono tre:
- **Cloudflare Origin Certificate** (se si usa il proxy): da *SSL/TLS → Origin
  Server* si genera un certificato per `fitab.mazzuchelli.it` e
  `fitab.api.mazzuchelli.it`, valido 15 anni. Si importa in *LocalMachine\My*.
- **Let's Encrypt con win-acme**, un solo certificato con i due nomi e rinnovo
  automatico.
- Un certificato commerciale con i due nomi (SAN).

Annotare l'**impronta** (thumbprint): serve a `Installa-Server.ps1`.

### srv-db
- SQL Express in **modalità di autenticazione mista** (SSMS → Proprietà server →
  Sicurezza).
- Protocollo **TCP/IP abilitato** (SQL Server Configuration Manager) e firewall
  della 1433 aperto da srv-web.

### srv-web
- **.NET 10 Hosting Bundle**: https://dotnet.microsoft.com/download/dotnet/10.0
- **IIS URL Rewrite**: https://www.iis.net/downloads/microsoft/url-rewrite
- I ruoli IIS (con WebSocket) li installa lo script, se mancano.

## 1. Preparare il pacchetto (PC di sviluppo)

```powershell
.\deploy\Pubblica.ps1
```

Esegue i test, compila API, worker e sito, genera lo script SQL e produce
`deploy\out\Fitab-<data>.zip`.

## 2. Database (da srv-web o srv-db, come amministratore SQL)

```powershell
.\Installa-Database.ps1 -Istanza 'srv-db\SQLEXPRESS'
```

Lo script:
- crea `FitabDb` e applica le migrazioni;
- crea i login `fitab_api` e `fitab_sync`, ciascuno coi permessi minimi.

**Le password si vedono solo questa volta**: vanno subito nel gestore password.
Rilanciare lo script per gli aggiornamenti è sicuro: le migrazioni sono
idempotenti e i login esistenti non vengono toccati.

## 3. Server applicativo (su srv-web, PowerShell da amministratore)

Prima installazione:

```powershell
.\Installa-Server.ps1 -IstanzaSql 'srv-db\SQLEXPRESS' `
    -PasswordApi (Read-Host 'Password fitab_api' -AsSecureString) `
    -PasswordSync (Read-Host 'Password fitab_sync' -AsSecureString) `
    -CertificatoApi '<impronta>' -CertificatoWeb '<impronta>'
```

Aggiornamenti successivi (solo file nuovi, configurazione e segreti invariati):

```powershell
.\Installa-Server.ps1
```

| Cosa | Dove |
|---|---|
| API (IIS, sito `fitab-api`, pool `FitabApi`) | `C:\Fitab\api` |
| Sito web (IIS, sito `fitab-web`, pool `FitabWeb`) | `C:\Fitab\web` |
| Worker (servizio `FitabSync`) | `C:\Fitab\sync` |
| PDF scaricati da FITAB | `C:\FitabDati\allegati` |
| Chiavi Data Protection (cifratura del codice fiscale) | `C:\FitabDati\chiavi` |
| Log (14 giorni) | `C:\FitabDati\log\{api,sync}` |

Segreti (stringhe di connessione, chiave dei token, sale degli IP) stanno in
`appsettings.Production.json`, leggibile solo dall'account che lo usa e dagli
amministratori. **Non vanno copiati altrove né nel repository.**

> **Le chiavi in `C:\FitabDati\chiavi` vanno salvate.** Senza di loro i codici
> fiscali cifrati nel database non si leggono più: gli utenti dovrebbero ridare
> il consenso. Una copia va tenuta fuori dalla VM.

## 4. Backup (su srv-db)

```powershell
.\Backup-Database.ps1 -Istanza 'localhost\SQLEXPRESS' -Cartella 'D:\Backup\Fitab' -Registra
```

Backup completo ogni notte alle 03:30, verificato, con 14 giorni di conservazione.
Con `-CopiaIn \\nas\backup\fitab` lo copia anche fuori dalla VM.

## 5. Verifiche dopo il rilascio

```powershell
curl.exe -s https://fitab.api.mazzuchelli.it/api/v1/stato
```

Al primo avvio il worker impiega circa un minuto per news, calendario, circoli e
live. Le classifiche dei circoli arrivano in qualche minuto, la nazionale completa
in circa 50 minuti (poi ogni notte alle 02:00). `/api/v1/stato` mostra l'ultimo
successo di ogni lavoro: un lavoro con `inErrore: true` ha il dettaglio nel log
`C:\FitabDati\log\sync`.

`/health/ready` risponde solo dalla rete interna e controlla il database.
