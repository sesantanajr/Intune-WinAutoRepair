#requires -Version 5.1
<#
.SYNOPSIS
    Compila o agente nativo C# (WinAutoRepair.exe), gera o instalador 64-bit WinAutoRepair.msi (WiX v5),
    empacota o WinAutoRepair.intunewin (baseado no MSI) para Microsoft Intune e gera os pacotes ZIP e SHA256SUMS.

.PARAMETER OutputDirectory
    Pasta de saída dos artefatos (padrão: .\dist).

.PARAMETER SkipIntuneWin
    Pula a geração do arquivo .intunewin (útil para builds rápidos apenas do MSI).

.PARAMETER Repository
    Repositório GitHub (dono/nome) gravado no manifesto de autoatualização WinAutoRepair-update.json.
    Padrão: $env:GITHUB_REPOSITORY (no GitHub Actions) ou sesantanajr/Intune-WinAutoRepair.

.EXAMPLE
    .\tools\Build-Release.ps1
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [switch]$SkipIntuneWin,
    [string]$Repository
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repoRoot 'dist' }

if (Test-Path -LiteralPath $OutputDirectory) {
    Remove-Item -LiteralPath $OutputDirectory -Recurse -Force
}
$outDir = New-Item -ItemType Directory -Path $OutputDirectory -Force

Write-Host '[1/4] Compilando WinAutoRepair.Agent (net48 x64)...' -ForegroundColor Cyan
& dotnet build (Join-Path $repoRoot 'src\WinAutoRepair.Agent\WinAutoRepair.Agent.csproj') -c Release -v minimal
if ($LASTEXITCODE -ne 0) { throw "Falha ao compilar WinAutoRepair.Agent (código $LASTEXITCODE)." }

Write-Host '[2/4] Compilando instalador Windows Installer 64-bit (WinAutoRepair.msi)...' -ForegroundColor Cyan
& dotnet build (Join-Path $repoRoot 'installer\WinAutoRepair.Installer.wixproj') -c Release -v minimal
if ($LASTEXITCODE -ne 0) { throw "Falha ao compilar WinAutoRepair.msi via WiX v5 (código $LASTEXITCODE)." }

$builtMsi = Get-ChildItem -Path (Join-Path $repoRoot 'installer\bin\Release') -Recurse -Filter 'WinAutoRepair.msi' | Select-Object -First 1
if (-not $builtMsi) { throw 'WinAutoRepair.msi não encontrado após o build do WiX.' }
$distMsi = Join-Path $outDir.FullName 'WinAutoRepair.msi'
Copy-Item -LiteralPath $builtMsi.FullName -Destination $distMsi -Force

# Manifesto de autoatualização: o agente o lê em github.com/<repo>/releases/latest/download/WinAutoRepair-update.json
# (download de ativo, fora da cota de 60 req/h da API anônima do GitHub). A URL aponta para a tag exata.
$propsRaw = Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props') -Raw
$productVersion = [regex]::Match($propsRaw, '<WarVersion>([^<]+)</WarVersion>').Groups[1].Value
if (-not $productVersion) { throw 'WarVersion não encontrada em Directory.Build.props.' }
if (-not $Repository) { $Repository = if ($env:GITHUB_REPOSITORY) { $env:GITHUB_REPOSITORY } else { 'sesantanajr/Intune-WinAutoRepair' } }
$manifest = [ordered]@{
    version   = $productVersion
    url       = "https://github.com/$Repository/releases/download/v$productVersion/WinAutoRepair.msi"
    sha256    = (Get-FileHash -LiteralPath $distMsi -Algorithm SHA256).Hash.ToLowerInvariant()
    published = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
}
[IO.File]::WriteAllText((Join-Path $outDir.FullName 'WinAutoRepair-update.json'), ($manifest | ConvertTo-Json), (New-Object Text.UTF8Encoding($false)))
Write-Host "    Manifesto de autoatualização: v$productVersion ($Repository)" -ForegroundColor DarkGray

if (-not $SkipIntuneWin) {
    Write-Host '[3/4] Gerando pacote WinAutoRepair.intunewin (a partir do WinAutoRepair.msi)...' -ForegroundColor Cyan
    $intuneTool = Join-Path ([IO.Path]::GetTempPath()) 'IntuneWinAppUtil.exe'
    if (-not (Test-Path -LiteralPath $intuneTool)) {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/microsoft/Microsoft-Win32-Content-Prep-Tool/raw/master/IntuneWinAppUtil.exe' -OutFile $intuneTool
    }
    $stageDir = Join-Path ([IO.Path]::GetTempPath()) ("war-msi-stage-{0}" -f [guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $stageDir -Force
    try {
        Copy-Item -LiteralPath $distMsi -Destination $stageDir -Force
        # Desinstalação por UpgradeCode: continua funcionando depois de autoatualizações (o ProductCode muda a cada versão)
        Copy-Item -LiteralPath (Join-Path $repoRoot 'Intune\Win32App\Uninstall-WinAutoRepair.ps1') -Destination $stageDir -Force
        & $intuneTool -c $stageDir -s 'WinAutoRepair.msi' -o $outDir.FullName -q
        if (-not (Test-Path -LiteralPath (Join-Path $outDir.FullName 'WinAutoRepair.intunewin'))) {
            throw 'IntuneWinAppUtil falhou ao gerar WinAutoRepair.intunewin.'
        }
    }
    finally {
        Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host '[4/4] Empacotando templates ADMX/ADML, scripts do Intune e checksums SHA-256...' -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $repoRoot 'ADMX\*') -DestinationPath (Join-Path $outDir.FullName 'WinAutoRepair-ADMX.zip') -Force
Compress-Archive -Path (Join-Path $repoRoot 'Intune\*') -DestinationPath (Join-Path $outDir.FullName 'WinAutoRepair-IntuneScripts.zip') -Force

$hashLines = Get-ChildItem -LiteralPath $outDir.FullName -File | Sort-Object Name | ForEach-Object {
    $h = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$h  $($_.Name)"
}
[IO.File]::WriteAllLines((Join-Path $outDir.FullName 'SHA256SUMS.txt'), [string[]]$hashLines, (New-Object Text.UTF8Encoding($false)))

Write-Host "`nArtefatos gerados com sucesso em '$($outDir.FullName)':" -ForegroundColor Green
Get-ChildItem -LiteralPath $outDir.FullName | Select-Object Name, Length
