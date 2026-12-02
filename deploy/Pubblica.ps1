<#
.SYNOPSIS
    Compila API, worker e sito web e prepara il pacchetto di rilascio.

.DESCRIPTION
    Da lanciare sul PC di sviluppo, dalla radice del repository. Produce
    deploy\out\Fitab-<data>\ con:
      api\        ASP.NET Core per IIS (fitab-api.mazzuchelli.it)
      web\        file statici del WebAssembly (fitab.mazzuchelli.it)
      sync\       servizio Windows di sincronizzazione
      database.sql  migrazioni EF in forma idempotente (si puo' rilanciare)
      *.ps1       script di installazione per srv-db e srv-web
    e lo stesso contenuto compresso in Fitab-<data>.zip, da copiare a Vicenza.

.EXAMPLE
    .\deploy\Pubblica.ps1
#>
[CmdletBinding()]
param(
    [string]$Configurazione = 'Release'
)

$ErrorActionPreference = 'Stop'
$radice = Split-Path -Parent $PSScriptRoot
$src = Join-Path $radice 'src'
$nome = 'Fitab-' + (Get-Date -Format 'yyyyMMdd-HHmm')
$uscita = Join-Path $PSScriptRoot "out\$nome"

Write-Host "Pacchetto: $uscita" -ForegroundColor Cyan
New-Item -ItemType Directory -Force $uscita | Out-Null

function Invoke-Dotnet {
    param([string[]]$Argomenti)
    & dotnet @Argomenti
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Argomenti -join ' ') non riuscito ($LASTEXITCODE)" }
}

Write-Host '1/5 Test' -ForegroundColor Cyan
Invoke-Dotnet @('test', (Join-Path $radice 'tests\Fitab.Tests'), '-c', $Configurazione, '--nologo')

Write-Host '2/5 API' -ForegroundColor Cyan
Invoke-Dotnet @('publish', (Join-Path $src 'Fitab.Server.Api'), '-c', $Configurazione,
    '-r', 'win-x64', '--self-contained', 'false', '-o', (Join-Path $uscita 'api'), '--nologo')

Write-Host '3/5 Worker' -ForegroundColor Cyan
Invoke-Dotnet @('publish', (Join-Path $src 'Fitab.Server.Sync'), '-c', $Configurazione,
    '-r', 'win-x64', '--self-contained', 'false', '-o', (Join-Path $uscita 'sync'), '--nologo')

Write-Host '4/5 Sito web (WebAssembly)' -ForegroundColor Cyan
$webTmp = Join-Path $uscita '_web'
Invoke-Dotnet @('publish', (Join-Path $src 'Fitab.Web'), '-c', $Configurazione, '-o', $webTmp, '--nologo')
Move-Item (Join-Path $webTmp 'wwwroot') (Join-Path $uscita 'web')
Remove-Item -Recurse -Force $webTmp

# In produzione non deve esistere la configurazione di sviluppo: punterebbe a localhost.
Get-ChildItem (Join-Path $uscita 'web') -Filter 'appsettings.Development.json*' | Remove-Item -Force

# CSS e JS dell'interfaccia hanno un nome fisso: index.html li richiama con
# ?v=<rilascio>, cosi' dopo un aggiornamento nessuna cache (Cloudflare, browser)
# puo' servire quelli vecchi. Le copie compresse di index.html vanno tolte, o IIS
# potrebbe servire quelle col segnaposto.
$versione = Get-Date -Format 'yyyyMMddHHmm'
$indice = Join-Path $uscita 'web\index.html'
(Get-Content $indice -Raw -Encoding utf8).Replace('__VERSIONE__', $versione) |
    Set-Content $indice -Encoding utf8 -NoNewline

# Il service worker scarica ogni file con il suo hash (integrity): index.html e'
# appena cambiato, quindi il manifesto va allineato, o l'aggiornamento della PWA
# fallirebbe. Cambia anche la versione, cosi' il browser installa il worker nuovo.
$hash = 'sha256-' + [Convert]::ToBase64String(
    [Security.Cryptography.SHA256]::Create().ComputeHash([IO.File]::ReadAllBytes($indice)))
$manifesto = Join-Path $uscita 'web\service-worker-assets.js'
$testo = Get-Content $manifesto -Raw -Encoding utf8
$testo = [regex]::Replace($testo, '"hash": "sha256-[^"]+",(\s*)"url": "index.html"', ('"hash": "' + $hash + '",$1"url": "index.html"'))
$testo = [regex]::Replace($testo, '"version": "[^"]+"', ('"version": "' + $versione + '"'))
Set-Content $manifesto $testo -Encoding utf8 -NoNewline

# Le copie precompresse dei due file sono ormai vecchie. Where-Object e non
# -Filter: per Windows 'index.html.*' comprende anche index.html.
Get-ChildItem (Join-Path $uscita 'web') |
    Where-Object { $_.Name -in 'index.html.gz', 'index.html.br', 'service-worker-assets.js.gz', 'service-worker-assets.js.br' } |
    Remove-Item -Force

Write-Host '5/5 Script del database' -ForegroundColor Cyan
Push-Location $radice
try {
    & dotnet tool restore | Out-Null
    Invoke-Dotnet @('ef', 'migrations', 'script', '--idempotent',
        '--project', (Join-Path $src 'Fitab.Server.Dati'),
        '--output', (Join-Path $uscita 'database.sql'))
}
finally {
    Pop-Location
}

# Gli script di installazione viaggiano col pacchetto.
Copy-Item (Join-Path $PSScriptRoot '*.ps1') $uscita -Exclude 'Pubblica.ps1'
Copy-Item (Join-Path $radice 'docs\RILASCIO.md') $uscita

# Nessun file di configurazione di sviluppo nel pacchetto.
Get-ChildItem $uscita -Recurse -Filter 'appsettings.Development.json' | Remove-Item -Force

$zip = Join-Path $PSScriptRoot "out\$nome.zip"
Compress-Archive -Path (Join-Path $uscita '*') -DestinationPath $zip -Force

Write-Host ''
Write-Host "Pronto: $zip" -ForegroundColor Green
Write-Host 'Copialo su srv-web e segui RILASCIO.md.'
