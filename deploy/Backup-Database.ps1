<#
.SYNOPSIS
    Backup completo di FitabDb, con conservazione limitata. Pensato per srv-db.

.DESCRIPTION
    SQL Express non ha SQL Agent: il backup lo pianifica Windows. Con -Registra lo
    script crea un'attivita' pianificata che si richiama ogni notte alle 03:30
    (dopo la classifica nazionale delle 02:00).

    I backup contengono il codice fiscale solo cifrato (le chiavi stanno su srv-web,
    non nel database), ma restano dati personali: la cartella ha permessi ristretti
    e va copiata fuori dalla VM (-CopiaIn).

.EXAMPLE
    .\Backup-Database.ps1 -Istanza 'localhost\SQLEXPRESS' -Cartella 'D:\Backup\Fitab' -Registra
#>
[CmdletBinding()]
param(
    [string]$Istanza = 'localhost\SQLEXPRESS',
    [string]$Database = 'FitabDb',
    [string]$Cartella = 'C:\Backup\Fitab',
    [int]$Giorni = 14,
    [string]$CopiaIn,
    [switch]$Registra
)

$ErrorActionPreference = 'Stop'

if ($Registra) {
    $argomenti = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -Istanza `"$Istanza`" -Database `"$Database`" -Cartella `"$Cartella`" -Giorni $Giorni"
    if ($CopiaIn) { $argomenti += " -CopiaIn `"$CopiaIn`"" }

    $azione = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $argomenti
    $quando = New-ScheduledTaskTrigger -Daily -At '03:30'
    Register-ScheduledTask -TaskName 'Fitab - backup database' -Action $azione -Trigger $quando `
        -User 'NT AUTHORITY\SYSTEM' -RunLevel Highest -Force | Out-Null
    Write-Host 'Attivita'' pianificata registrata: ogni notte alle 03:30.' -ForegroundColor Green
    return
}

New-Item -ItemType Directory -Force $Cartella | Out-Null
icacls $Cartella /inheritance:r /grant:r 'BUILTIN\Administrators:(OI)(CI)F' 'NT AUTHORITY\SYSTEM:(OI)(CI)F' | Out-Null

# Il file lo scrive il servizio SQL Server, col suo account virtuale.
$nomeIstanza = if ($Istanza -match '\\(.+)$') { $Matches[1] } else { 'MSSQLSERVER' }
$accountSql = if ($nomeIstanza -eq 'MSSQLSERVER') { 'NT Service\MSSQLSERVER' } else { "NT Service\MSSQL`$$nomeIstanza" }
icacls $Cartella /grant:r "${accountSql}:(OI)(CI)M" | Out-Null
if ($LASTEXITCODE -ne 0) { Write-Warning "Non riesco a dare i permessi a ${accountSql}: concedili a mano all'account del servizio SQL." }

$file = Join-Path $Cartella ("{0}_{1}.bak" -f $Database, (Get-Date -Format 'yyyyMMdd_HHmm'))
& sqlcmd -S $Istanza -E -b -C -Q "BACKUP DATABASE [$Database] TO DISK = N'$file' WITH INIT, CHECKSUM, NAME = N'$Database completo';"
if ($LASTEXITCODE -ne 0) { throw 'Backup non riuscito.' }

& sqlcmd -S $Istanza -E -b -C -Q "RESTORE VERIFYONLY FROM DISK = N'$file' WITH CHECKSUM;"
if ($LASTEXITCODE -ne 0) { throw "Il backup $file non supera la verifica." }

Get-ChildItem $Cartella -Filter "${Database}_*.bak" |
    Where-Object LastWriteTime -lt (Get-Date).AddDays(-$Giorni) |
    Remove-Item -Force

if ($CopiaIn) {
    New-Item -ItemType Directory -Force $CopiaIn | Out-Null
    Copy-Item $file $CopiaIn
}

Write-Host "Backup completato: $file" -ForegroundColor Green
