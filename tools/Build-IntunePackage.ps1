#requires -Version 5.1
<#
.SYNOPSIS
    Empacota o Intune-WinAutoRepair localmente (.intunewin + pacotes ZIP + hashes SHA-256).

.DESCRIPTION
    Baixa o Microsoft Win32 Content Prep Tool (IntuneWinAppUtil.exe) caso não seja informado,
    gera o pacote WinAutoRepair.intunewin pronto para upload no Microsoft Intune, além dos
    arquivos ZIP com ADMX/ADML e scripts auxiliares (Detecção, Correções e Conformidade).

.PARAMETER OutputDirectory
    Pasta de saída (padrão: .\dist na raiz do repositório).

.PARAMETER IntuneWinAppUtilPath
    Caminho opcional para um IntuneWinAppUtil.exe já existente.

.EXAMPLE
    .\tools\Build-IntunePackage.ps1
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [string]$IntuneWinAppUtilPath
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repoRoot 'dist' }

if (Test-Path -LiteralPath $OutputDirectory) {
    Remove-Item -LiteralPath $OutputDirectory -Recurse -Force
}
$outDir = New-Item -ItemType Directory -Path $OutputDirectory -Force

if (-not $IntuneWinAppUtilPath) {
    $IntuneWinAppUtilPath = Join-Path ([IO.Path]::GetTempPath()) 'IntuneWinAppUtil.exe'
}
if (-not (Test-Path -LiteralPath $IntuneWinAppUtilPath)) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Write-Host 'Baixando IntuneWinAppUtil.exe da Microsoft...' -ForegroundColor Cyan
    Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/microsoft/Microsoft-Win32-Content-Prep-Tool/raw/master/IntuneWinAppUtil.exe' -OutFile $IntuneWinAppUtilPath
}

$stageDir = Join-Path ([IO.Path]::GetTempPath()) ("war-pkg-{0}" -f [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $stageDir -Force
try {
    Copy-Item -LiteralPath (Join-Path $repoRoot 'src\WinAutoRepair.ps1') -Destination $stageDir -Force
    & $IntuneWinAppUtilPath -c $stageDir -s 'WinAutoRepair.ps1' -o $outDir.FullName -q
    $intuneWin = Join-Path $outDir.FullName 'WinAutoRepair.intunewin'
    if (-not (Test-Path -LiteralPath $intuneWin)) {
        throw 'Falha ao gerar WinAutoRepair.intunewin.'
    }
}
finally {
    Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue
}

Compress-Archive -Path (Join-Path $repoRoot 'ADMX\*') -DestinationPath (Join-Path $outDir.FullName 'WinAutoRepair-ADMX.zip') -Force
Compress-Archive -Path (Join-Path $repoRoot 'Intune\*') -DestinationPath (Join-Path $outDir.FullName 'WinAutoRepair-IntuneScripts.zip') -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'src\WinAutoRepair.ps1') -Destination $outDir.FullName -Force

$hashLines = Get-ChildItem -LiteralPath $outDir.FullName -File | Sort-Object Name | ForEach-Object {
    $h = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$h  $($_.Name)"
}
[IO.File]::WriteAllLines((Join-Path $outDir.FullName 'SHA256SUMS.txt'), [string[]]$hashLines, (New-Object Text.UTF8Encoding($false)))

Write-Host "`nPacotes gerados em '$($outDir.FullName)':" -ForegroundColor Green
Get-ChildItem -LiteralPath $outDir.FullName | Select-Object Name, Length
