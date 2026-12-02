<#
.SYNOPSIS
    Installa o aggiorna su srv-web: API (IIS), sito web (IIS) e worker (servizio Windows).

.DESCRIPTION
    Da lanciare su srv-web come amministratore, dalla cartella del pacchetto prodotto
    da Pubblica.ps1. E' rilanciabile: al primo giro installa, ai successivi aggiorna i
    file lasciando intatti configurazione e segreti.

    Prima installazione: servono le password dei login SQL (stampate da
    Installa-Database.ps1) e le impronte dei certificati HTTPS gia' importati in
    LocalMachine\My.

    Cosa fa:
      - verifica i prerequisiti (IIS, WebSocket, URL Rewrite, .NET 10 Hosting Bundle);
      - copia i file in C:\Fitab\{api,web,sync};
      - prepara C:\FitabDati\{allegati,chiavi,log} con permessi ristretti;
      - genera, solo la prima volta, la chiave dei token e il sale degli IP;
      - scrive appsettings.Production.json leggibili solo dall'account che li usa;
      - crea pool, siti e binding HTTPS; registra il servizio FitabSync;
      - toglie la query string dai log IIS dell'API (SignalR vi passa il token).

.EXAMPLE
    # Prima installazione
    .\Installa-Server.ps1 -IstanzaSql 'srv-db\SQLEXPRESS' `
        -PasswordApi (Read-Host -AsSecureString) -PasswordSync (Read-Host -AsSecureString) `
        -CertificatoApi 'A1B2...' -CertificatoWeb 'C3D4...'

.EXAMPLE
    # Aggiornamento: solo file nuovi, configurazione invariata
    .\Installa-Server.ps1
#>
[CmdletBinding()]
param(
    [string]$IstanzaSql,
    [securestring]$PasswordApi,
    [securestring]$PasswordSync,
    [string]$CertificatoApi,
    [string]$CertificatoWeb,
    [string]$DominioApi = 'fitab-api.mazzuchelli.it',
    [string]$DominioWeb = 'fitab.mazzuchelli.it',
    [string]$Cartella = 'C:\Fitab',
    [string]$CartellaDati = 'C:\FitabDati',
    [string]$Database = 'FitabDb',
    # File JSON scritto da Installa-Database.ps1 -FileCredenziali, al posto di -PasswordApi/-PasswordSync.
    [string]$FileCredenziali
)

$ErrorActionPreference = 'Stop'
$qui = $PSScriptRoot

if ($FileCredenziali) {
    $letto = Get-Content $FileCredenziali -Raw | ConvertFrom-Json
    if ($letto.fitab_api) { $PasswordApi = ConvertTo-SecureString $letto.fitab_api -AsPlainText -Force }
    if ($letto.fitab_sync) { $PasswordSync = ConvertTo-SecureString $letto.fitab_sync -AsPlainText -Force }
    Remove-Variable letto
}

# --- 0. Prerequisiti --------------------------------------------------------------

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).
    IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { throw 'Serve una PowerShell avviata come amministratore.' }

foreach ($p in 'api', 'web', 'sync') {
    if (-not (Test-Path (Join-Path $qui $p))) { throw "Manca la cartella '$p': lancia lo script dal pacchetto di Pubblica.ps1." }
}

Write-Host '0/7 Prerequisiti' -ForegroundColor Cyan
if (Get-Command Install-WindowsFeature -ErrorAction SilentlyContinue) {
    $funzioni = 'Web-Server', 'Web-WebSockets', 'Web-Static-Content', 'Web-Default-Doc', 'Web-Http-Errors',
                'Web-Http-Logging', 'Web-Filtering', 'Web-Stat-Compression', 'Web-Mgmt-Console'
    $mancanti = $funzioni | Where-Object { -not (Get-WindowsFeature $_).Installed }
    if ($mancanti) {
        Write-Host "   Installo: $($mancanti -join ', ')"
        Install-WindowsFeature $mancanti | Out-Null
    }
}

$ancm = Join-Path $env:ProgramFiles 'IIS\Asp.Net Core Module\V2\aspnetcorev2.dll'
if (-not (Test-Path $ancm)) {
    throw "Manca il .NET 10 Hosting Bundle (modulo ASP.NET Core per IIS). Scaricalo da https://dotnet.microsoft.com/download/dotnet/10.0 (voce 'Hosting Bundle'), installalo e rilancia."
}
if (-not (Test-Path (Join-Path $env:SystemRoot 'System32\inetsrv\rewrite.dll'))) {
    throw 'Manca il modulo IIS URL Rewrite: https://www.iis.net/downloads/microsoft/url-rewrite'
}

Import-Module WebAdministration

$poolApi = 'FitabApi'
$poolWeb = 'FitabWeb'
$servizio = 'FitabSync'
$idApi = "IIS AppPool\$poolApi"
$idWeb = "IIS AppPool\$poolWeb"
$idSync = "NT SERVICE\$servizio"

$dirApi = Join-Path $Cartella 'api'
$dirWeb = Join-Path $Cartella 'web'
$dirSync = Join-Path $Cartella 'sync'
$dirAllegati = Join-Path $CartellaDati 'allegati'
$dirChiavi = Join-Path $CartellaDati 'chiavi'
$dirLogApi = Join-Path $CartellaDati 'log\api'
$dirLogSync = Join-Path $CartellaDati 'log\sync'

$primaInstallazione = -not (Test-Path (Join-Path $dirApi 'appsettings.Production.json'))
if ($primaInstallazione -and (-not $IstanzaSql -or -not $PasswordApi -or -not $PasswordSync)) {
    throw 'Prima installazione: servono -IstanzaSql, -PasswordApi e -PasswordSync.'
}

# --- 1. Fermo ---------------------------------------------------------------------

Write-Host '1/7 Fermo i servizi esistenti' -ForegroundColor Cyan
if (Get-Service $servizio -ErrorAction SilentlyContinue) { Stop-Service $servizio -Force }
foreach ($pool in $poolApi, $poolWeb) {
    if ((Test-Path "IIS:\AppPools\$pool") -and (Get-WebAppPoolState $pool).Value -ne 'Stopped') {
        Stop-WebAppPool $pool
    }
}
Start-Sleep -Seconds 3

# --- 2. File ----------------------------------------------------------------------

Write-Host '2/7 Copio i file' -ForegroundColor Cyan
foreach ($coppia in @(@('api', $dirApi), @('web', $dirWeb), @('sync', $dirSync))) {
    New-Item -ItemType Directory -Force $coppia[1] | Out-Null
    # /MIR allinea la cartella; la configurazione di produzione non sta nel pacchetto e resta.
    robocopy (Join-Path $qui $coppia[0]) $coppia[1] /MIR /XF appsettings.Production.json /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw "robocopy $($coppia[0]) non riuscito ($LASTEXITCODE)" }
}

foreach ($d in $dirAllegati, $dirChiavi, $dirLogApi, $dirLogSync) { New-Item -ItemType Directory -Force $d | Out-Null }

# --- 3. Pool, siti, servizio (prima dei permessi: creano gli account) -------------

Write-Host '3/7 Pool e siti IIS' -ForegroundColor Cyan
foreach ($pool in $poolApi, $poolWeb) {
    if (-not (Test-Path "IIS:\AppPools\$pool")) { New-WebAppPool $pool | Out-Null }
    Set-ItemProperty "IIS:\AppPools\$pool" managedRuntimeVersion ''
    Set-ItemProperty "IIS:\AppPools\$pool" processModel.identityType ApplicationPoolIdentity
    Set-ItemProperty "IIS:\AppPools\$pool" processModel.loadUserProfile $true
}
# L'API tiene SignalR e il distributore di eventi: niente spegnimento per inattivita'.
Set-ItemProperty "IIS:\AppPools\$poolApi" processModel.idleTimeout ([TimeSpan]::Zero)
Set-ItemProperty "IIS:\AppPools\$poolApi" startMode AlwaysRunning

function Set-Sito {
    param([string]$Nome, [string]$Percorso, [string]$Pool, [string]$Dominio, [string]$Impronta)

    if (-not (Get-Website $Nome -ErrorAction SilentlyContinue)) {
        New-Website -Name $Nome -PhysicalPath $Percorso -ApplicationPool $Pool `
            -HostHeader $Dominio -Port 443 -Ssl -SslFlags 1 | Out-Null
    }
    else {
        Set-ItemProperty "IIS:\Sites\$Nome" physicalPath $Percorso
        Set-ItemProperty "IIS:\Sites\$Nome" applicationPool $Pool
    }

    if ($Impronta) {
        $cert = Get-Item "Cert:\LocalMachine\My\$Impronta" -ErrorAction SilentlyContinue
        if (-not $cert) { throw "Certificato $Impronta non trovato in LocalMachine\My." }
        $binding = Get-WebBinding -Name $Nome -Protocol https -HostHeader $Dominio
        $binding.AddSslCertificate($Impronta, 'My')
    }
}

Set-Sito 'fitab-api' $dirApi $poolApi $DominioApi $CertificatoApi
Set-Sito 'fitab-web' $dirWeb $poolWeb $DominioWeb $CertificatoWeb
Set-ItemProperty 'IIS:\Sites\fitab-api' applicationDefaults.preloadEnabled $true

# I file statici si leggono con l'identita' del pool, non con IUSR: la cartella e'
# leggibile solo da quella (altrimenti IIS risponde 401.3).
foreach ($sito in 'fitab-api', 'fitab-web') {
    Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Location $sito `
        -Filter 'system.webServer/security/authentication/anonymousAuthentication' -Name userName -Value ''
}

# Log IIS dell'API senza query string: SignalR vi passa il token d'accesso.
Set-ItemProperty 'IIS:\Sites\fitab-api' logFile.logExtFileFlags `
    'Date,Time,ClientIP,Method,UriStem,HttpStatus,Win32Status,TimeTaken,ServerPort,UserAgent,HttpSubStatus'

Write-Host '4/7 Servizio Windows' -ForegroundColor Cyan
$exeSync = Join-Path $dirSync 'Fitab.Server.Sync.exe'
if (-not (Get-Service $servizio -ErrorAction SilentlyContinue)) {
    # Account virtuale: nessuna password da gestire, nessun privilegio oltre a quelli dati qui.
    sc.exe create $servizio binPath= "`"$exeSync`"" start= delayed-auto obj= "NT SERVICE\$servizio" DisplayName= 'Fitab - sincronizzazione FITAB' | Out-Null
    sc.exe description $servizio 'Scarica i dati da cms.fitab.it e aggiorna FitabDb.' | Out-Null
}
else {
    sc.exe config $servizio binPath= "`"$exeSync`"" | Out-Null
}
# Riavvio automatico se il processo cade.
sc.exe failure $servizio reset= 86400 actions= restart/60000/restart/60000/restart/300000 | Out-Null

# --- 5. Permessi ------------------------------------------------------------------

Write-Host '5/7 Permessi sulle cartelle' -ForegroundColor Cyan
function Set-Permessi {
    param([string]$Percorso, [string[]]$Lettura = @(), [string[]]$Modifica = @())
    # Eredita niente: solo amministratori, SYSTEM e gli account indicati.
    icacls $Percorso /inheritance:r /grant:r 'BUILTIN\Administrators:(OI)(CI)F' 'NT AUTHORITY\SYSTEM:(OI)(CI)F' | Out-Null
    foreach ($a in $Lettura) { icacls $Percorso /grant:r "${a}:(OI)(CI)RX" | Out-Null }
    foreach ($a in $Modifica) { icacls $Percorso /grant:r "${a}:(OI)(CI)M" | Out-Null }
}

Set-Permessi $dirApi -Lettura $idApi
Set-Permessi $dirWeb -Lettura $idWeb
Set-Permessi $dirSync -Lettura $idSync
Set-Permessi $dirAllegati -Modifica $idApi, $idSync
Set-Permessi $dirChiavi -Modifica $idApi, $idSync
Set-Permessi $dirLogApi -Modifica $idApi
Set-Permessi $dirLogSync -Modifica $idSync

# --- 6. Configurazione e segreti --------------------------------------------------

Write-Host '6/7 Configurazione' -ForegroundColor Cyan
function ConvertFrom-Segreto([securestring]$s) {
    [System.Net.NetworkCredential]::new('', $s).Password
}
function New-Casuale([int]$byte) {
    $b = [byte[]]::new($byte)
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b)
    [Convert]::ToBase64String($b)
}
function Write-Config {
    param([string]$Percorso, [hashtable]$Contenuto, [string]$Account)
    $Contenuto | ConvertTo-Json -Depth 5 | Set-Content -Path $Percorso -Encoding utf8
    # Leggibile solo da amministratori, SYSTEM e dall'account che lo usa.
    icacls $Percorso /inheritance:r /grant:r 'BUILTIN\Administrators:F' 'NT AUTHORITY\SYSTEM:F' "${Account}:R" | Out-Null
}

$cfgApi = Join-Path $dirApi 'appsettings.Production.json'
$cfgSync = Join-Path $dirSync 'appsettings.Production.json'

if ($primaInstallazione -or $PasswordApi) {
    $esistente = if (Test-Path $cfgApi) { Get-Content $cfgApi -Raw | ConvertFrom-Json } else { $null }
    $chiave = if ($esistente.Token.Chiave) { $esistente.Token.Chiave } else { New-Casuale 48 }
    $sale = if ($esistente.Accesso.SaleOrigine) { $esistente.Accesso.SaleOrigine } else { New-Casuale 32 }
    $istanza = if ($IstanzaSql) { $IstanzaSql } else { throw 'Per cambiare la password serve anche -IstanzaSql.' }

    Write-Config $cfgApi @{
        ConnectionStrings = @{ FitabDb = "Server=$istanza;Database=$Database;User ID=fitab_api;Password=$(ConvertFrom-Segreto $PasswordApi);Encrypt=True;TrustServerCertificate=True" }
        Token = @{ Chiave = $chiave }
        Accesso = @{ SaleOrigine = $sale }
        Allegati = @{ Cartella = $dirAllegati }
        Protezione = @{ CartellaChiavi = $dirChiavi }
        Log = @{ Cartella = $dirLogApi }
    } $idApi
}

if ($primaInstallazione -or $PasswordSync) {
    if (-not $IstanzaSql) { throw 'Per cambiare la password serve anche -IstanzaSql.' }
    Write-Config $cfgSync @{
        ConnectionStrings = @{ FitabDb = "Server=$IstanzaSql;Database=$Database;User ID=fitab_sync;Password=$(ConvertFrom-Segreto $PasswordSync);Encrypt=True;TrustServerCertificate=True" }
        Allegati = @{ Cartella = $dirAllegati }
        Protezione = @{ CartellaChiavi = $dirChiavi }
        Log = @{ Cartella = $dirLogSync }
    } $idSync
}

# --- 7. Avvio e verifica ----------------------------------------------------------

Write-Host '7/7 Avvio' -ForegroundColor Cyan
Start-WebAppPool $poolApi
Start-WebAppPool $poolWeb
Start-Website 'fitab-api' -ErrorAction SilentlyContinue
Start-Website 'fitab-web' -ErrorAction SilentlyContinue
Start-Service $servizio

Start-Sleep -Seconds 5
foreach ($prova in @(
        @($DominioApi, '/health/ready'),
        @($DominioApi, '/api/v1/stato'),
        @($DominioWeb, '/'))) {
    $esito = curl.exe -sk -o NUL -w '%{http_code}' --resolve "$($prova[0]):443:127.0.0.1" "https://$($prova[0])$($prova[1])"
    $colore = if ($esito -eq '200') { 'Green' } else { 'Yellow' }
    Write-Host ("   https://{0}{1} -> {2}" -f $prova[0], $prova[1], $esito) -ForegroundColor $colore
}

Write-Host ''
Write-Host 'Fatto. Log in:' $CartellaDati'\log' -ForegroundColor Green
if (-not $CertificatoApi -and $primaInstallazione) {
    Write-Host 'ATTENZIONE: nessun certificato indicato. Associa i certificati ai binding HTTPS (vedi RILASCIO.md).' -ForegroundColor Yellow
}
