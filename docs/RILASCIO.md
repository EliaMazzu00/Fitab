# Rilascio di Fitab 3 su srv-db e srv-web

Il pacchetto si prepara su un PC di sviluppo, poi si installa dalla rete di
Vicenza: srv-db e srv-web non sono raggiungibili da fuori.

## 0. Una volta sola: Cloudflare Tunnel, certificati, database

La zona `mazzuchelli.it` sta su Cloudflare. Gli altri siti su srv-web passano
già dal **Cloudflare Tunnel `srv-web`**, e Fitab segue la stessa strada. Quindi:
- niente record A;
- niente NAT sul router di Vicenza;
- l'IP di Vicenza non compare da nessuna parte.

### Hostname pubblici del tunnel
Si configurano in *Zero Trust → Networks → Tunnels → srv-web → Public Hostname →
Add*. Cloudflare crea da solo il record DNS (tipo "Tunnel", nuvola arancione).

| Hostname | Service | Additional settings → TLS |
|---|---|---|
| `fitab.mazzuchelli.it` | `https://localhost:443` | Origin Server Name = `fitab.mazzuchelli.it` |
| `fitab.api.mazzuchelli.it` | `https://localhost:443` | Origin Server Name = `fitab.api.mazzuchelli.it` |

In *Additional settings → HTTP Settings* imposta **HTTP Host Header** uguale
all'hostname. IIS sceglie il sito in base al nome, e i binding usano SNI.

Il tunnel trasporta anche i WebSocket del live, senza bisogno di altre
impostazioni.

> **Attenzione al secondo livello.** Il certificato gratuito di Cloudflare
> (Universal SSL) copre `mazzuchelli.it` e `*.mazzuchelli.it`, non
> `fitab.api.mazzuchelli.it`, e vale anche con il tunnel. Le strade possibili sono
> due:
> - rinominare l'API in **`fitab-api.mazzuchelli.it`**, che il certificato
>   gratuito copre (bisogna cambiare il dominio in app, sito e configurazione);
> - **Advanced Certificate Manager** di Cloudflare (a pagamento), che aggiunge il
>   nome `fitab.api.mazzuchelli.it`.

Impostazioni della zona:
- *SSL/TLS → Edge Certificates*: **Always Use HTTPS** attivo, **Minimum TLS 1.2**;
- *Caching*: nessuna regola sull'API. Cloudflare non mette in cache il JSON.

**IP dei client.** `cloudflared` chiama IIS da `127.0.0.1`. L'API considera
fidato il loopback e legge il vero IP da `CF-Connecting-IP`, così i limiti di
frequenza restano per utente. Una richiesta arrivata da Cloudflare non è mai
"interna": `/health/ready` resta chiuso da Internet.

Se `cloudflared` gira su un'altra macchina e non su srv-web, aggiungi il suo IP a
`Rete:ProxyFidati` in `appsettings.Production.json`.

### Certificato HTTPS su srv-web
Il tratto tra `cloudflared` e IIS resta in HTTPS. Basta un **Cloudflare Origin
Certificate**:
- si genera da *SSL/TLS → Origin Server* con i due nomi, dura 15 anni;
- si importa in *LocalMachine\My* come `.pfx` con la chiave privata;
- `cloudflared` lo riconosce senza altre impostazioni.

Annotare l'**impronta** (thumbprint): serve a `Installa-Server.ps1`. Per
entrambi i siti si usa la stessa.

### Rete di Vicenza
- **srv-db non va esposto.** La 1433 deve essere aperta solo da srv-web.
- Nessuna porta da aprire verso Internet: il tunnel esce, non entra.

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
