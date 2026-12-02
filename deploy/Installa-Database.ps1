<#
.SYNOPSIS
    Crea (o aggiorna) il database FitabDb su SQL Express e i due login applicativi.

.DESCRIPTION
    Da lanciare da una macchina che vede srv-db (srv-db stesso o srv-web), con un
    account amministratore di SQL Server e con sqlcmd installato.

    Cosa fa, in ordine:
      1. crea il database FitabDb se non esiste;
      2. applica database.sql (migrazioni idempotenti: rilanciarlo non fa danni);
      3. crea i login SQL fitab_api e fitab_sync, ciascuno coi soli permessi che gli
         servono (privilegio minimo), e ne stampa le password UNA volta sola.

    Le VM non sono in dominio (o i processi girano con account virtuali locali), quindi
    l'autenticazione e' SQL: va abilitata la modalita' mista sull'istanza
    (SSMS > Proprieta' server > Sicurezza > "SQL Server e Windows").

.PARAMETER Istanza
    Istanza SQL, es. "srv-db\SQLEXPRESS" oppure "srv-db".

.PARAMETER RigeneraPassword
    Reimposta le password dei login esistenti (andranno aggiornate su srv-web).

.PARAMETER FileCredenziali
    Invece di stampare le password, le scrive in questo file (leggibile solo da
    amministratori). Installa-Server.ps1 lo legge con lo stesso parametro: va
    cancellato subito dopo.

.EXAMPLE
    .\Installa-Database.ps1 -Istanza 'srv-db\SQLEXPRESS'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Istanza,
    [string]$Database = 'FitabDb',
    [switch]$RigeneraPassword,
    [string]$FileCredenziali
)

$ErrorActionPreference = 'Stop'
$qui = $PSScriptRoot
$script = Join-Path $qui 'database.sql'
if (-not (Test-Path $script)) { throw "Manca ${script}: usa il pacchetto prodotto da Pubblica.ps1." }

if (-not (Get-Command sqlcmd -ErrorAction SilentlyContinue)) {
    throw 'sqlcmd non trovato. Installa "sqlcmd" (winget install Microsoft.Sqlcmd) o gli strumenti di SQL Server.'
}

function Invoke-Sql {
    param([string]$Query, [string]$Db = 'master', [string]$File)
    $argomenti = @('-S', $Istanza, '-d', $Db, '-E', '-b', '-C', '-I')
    if ($File) { $argomenti += @('-i', $File) } else { $argomenti += @('-Q', $Query) }
    $out = & sqlcmd @argomenti 2>&1
    if ($LASTEXITCODE -ne 0) { throw "sqlcmd: $($out -join [Environment]::NewLine)" }
    return $out
}

function New-Password {
    # 32 caratteri casuali: lettere, cifre e simboli che non danno fastidio nelle
    # stringhe di connessione (niente ; ' " =).
    $alfabeto = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!#%*+-_.'.ToCharArray()
    $bytes = [byte[]]::new(32)
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
    -join ($bytes | ForEach-Object { $alfabeto[$_ % $alfabeto.Length] })
}

Write-Host "1/3 Database $Database su $Istanza" -ForegroundColor Cyan
Invoke-Sql "IF DB_ID(N'$Database') IS NULL CREATE DATABASE [$Database];" | Out-Null
Invoke-Sql "ALTER DATABASE [$Database] SET RECOVERY SIMPLE;" | Out-Null

Write-Host '2/3 Migrazioni' -ForegroundColor Cyan
Invoke-Sql -Db $Database -File $script | Out-Null

Write-Host '3/3 Login applicativi' -ForegroundColor Cyan
$credenziali = @{}

foreach ($login in 'fitab_api', 'fitab_sync') {
    $esiste = (Invoke-Sql "SET NOCOUNT ON; SELECT COUNT(*) FROM sys.server_principals WHERE name = N'$login';" |
        Select-Object -Last 1).Trim() -eq '1'

    if (-not $esiste) {
        $parola = New-Password
        Invoke-Sql "CREATE LOGIN [$login] WITH PASSWORD = N'$parola', CHECK_POLICY = ON, DEFAULT_DATABASE = [$Database];" | Out-Null
        $credenziali[$login] = $parola
    }
    elseif ($RigeneraPassword) {
        $parola = New-Password
        Invoke-Sql "ALTER LOGIN [$login] WITH PASSWORD = N'$parola';" | Out-Null
        $credenziali[$login] = $parola
    }

    Invoke-Sql -Db $Database "IF USER_ID(N'$login') IS NULL CREATE USER [$login] FOR LOGIN [$login];" | Out-Null
}

# Permessi: nessuno dei due e' db_owner, nessuno puo' cambiare lo schema.
$permessi = @"
-- API: legge i dati FITAB, scrive solo cio' che legge di passaggio e i propri utenti.
GRANT SELECT ON SCHEMA::fitab TO [fitab_api];
GRANT INSERT, UPDATE ON fitab.Documento TO [fitab_api];
GRANT INSERT ON fitab.Evento TO [fitab_api];
GRANT INSERT, UPDATE ON fitab.Allegato TO [fitab_api];
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::app TO [fitab_api];

-- Worker: padrone dei dati FITAB, sugli utenti solo cio' che serve a dati personali e pulizia.
GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::fitab TO [fitab_sync];
GRANT SELECT, UPDATE ON app.Utente TO [fitab_sync];
GRANT SELECT, INSERT, UPDATE, DELETE ON app.DatoPersonale TO [fitab_sync];
GRANT SELECT, DELETE ON app.Sessione TO [fitab_sync];
GRANT SELECT, DELETE ON app.TentativoAccesso TO [fitab_sync];

-- sp_getapplock (istanza unica del worker) non richiede permessi aggiuntivi.
"@
# Da file: PowerShell 5.1 spezza gli argomenti multi-riga passati a sqlcmd.
$filePermessi = Join-Path $env:TEMP 'fitab-permessi.sql'
Set-Content -Path $filePermessi -Value $permessi -Encoding utf8
try { Invoke-Sql -Db $Database -File $filePermessi | Out-Null }
finally { Remove-Item $filePermessi -ErrorAction SilentlyContinue }

Write-Host ''
Write-Host 'Database pronto.' -ForegroundColor Green

if ($credenziali.Count -gt 0 -and $FileCredenziali) {
    $credenziali | ConvertTo-Json | Set-Content -Path $FileCredenziali -Encoding utf8
    icacls $FileCredenziali /inheritance:r /grant:r 'BUILTIN\Administrators:F' 'NT AUTHORITY\SYSTEM:F' | Out-Null
    Write-Host "Password scritte in $FileCredenziali (solo amministratori). Cancellalo dopo l'uso." -ForegroundColor Yellow
}
elseif ($credenziali.Count -gt 0) {
    Write-Host ''
    Write-Host 'PASSWORD DEI LOGIN (mostrate solo ora: copiale nel gestore password):' -ForegroundColor Yellow
    foreach ($k in $credenziali.Keys) { Write-Host "  $k : $($credenziali[$k])" }
    Write-Host ''
    Write-Host 'Su srv-web passale a Installa-Server.ps1 (-PasswordApi / -PasswordSync).'
}
