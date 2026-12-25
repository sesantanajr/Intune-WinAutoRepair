#requires -Version 5.1
<#
.SYNOPSIS
    Builds the agent (WinAutoRepair.exe), the 64-bit WinAutoRepair.msi (WiX v5), the WinAutoRepair.intunewin
    package for Microsoft Intune, the self-update manifest, the ZIP packages and SHA256SUMS.txt.

.PARAMETER OutputDirectory
    Output folder (default: .\dist). It is emptied first.

.PARAMETER SkipIntuneWin
    Skips the .intunewin package (faster builds of the MSI only).

.PARAMETER Repository
    GitHub repository (owner/name) written to the self-update manifest WinAutoRepair-update.json.
    Default: $env:GITHUB_REPOSITORY (GitHub Actions) or sesantanajr/Intune-WinAutoRepair.

.PARAMETER Version
    Overrides the version from Directory.Build.props (x.y.z). Used by CI to build a newer test package for the
    self-update end-to-end test.

.EXAMPLE
    .\tools\Build-Release.ps1
.EXAMPLE
    .\tools\Build-Release.ps1 -Version 1.2.1 -OutputDirectory .\dist-next -SkipIntuneWin
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [switch]$SkipIntuneWin,
    [string]$Repository,
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repoRoot 'dist' }

if (Test-Path -LiteralPath $OutputDirectory) {
    Remove-Item -LiteralPath $OutputDirectory -Recurse -Force
}
$outDir = New-Item -ItemType Directory -Path $OutputDirectory -Force

$versionArgs = @()
if ($Version) { $versionArgs = @("/p:WarVersion=$Version") }

Write-Host '[1/4] Building WinAutoRepair.Agent (.NET Framework 4.8, x64 and Arm64)...' -ForegroundColor Cyan
& dotnet build (Join-Path $repoRoot 'src\WinAutoRepair.Agent\WinAutoRepair.Agent.csproj') -c Release -v minimal @versionArgs
if ($LASTEXITCODE -ne 0) { throw "WinAutoRepair.Agent build failed (exit code $LASTEXITCODE)." }

Write-Host '[2/4] Building the 64-bit Windows Installer package (WinAutoRepair.msi)...' -ForegroundColor Cyan
& dotnet build (Join-Path $repoRoot 'installer\WinAutoRepair.Installer.wixproj') -c Release -v minimal @versionArgs
if ($LASTEXITCODE -ne 0) { throw "WinAutoRepair.msi build (WiX v5) failed (exit code $LASTEXITCODE)." }

$builtMsi = Get-ChildItem -Path (Join-Path $repoRoot 'installer\bin\Release') -Recurse -Filter 'WinAutoRepair.msi' | Select-Object -First 1
if (-not $builtMsi) { throw 'WinAutoRepair.msi not found after the WiX build.' }
$distMsi = Join-Path $outDir.FullName 'WinAutoRepair.msi'
Copy-Item -LiteralPath $builtMsi.FullName -Destination $distMsi -Force

# Self-update manifest: the agent reads github.com/<repo>/releases/latest/download/WinAutoRepair-update.json
# (an asset download, outside the 60 requests/hour quota of the anonymous GitHub API). The URL points to the exact tag.
$propsRaw = Get-Content -LiteralPath (Join-Path $repoRoot 'Directory.Build.props') -Raw
$productVersion = if ($Version) { $Version } else { [regex]::Match($propsRaw, '<WarVersion>([^<]+)</WarVersion>').Groups[1].Value }
if (-not $productVersion) { throw 'WarVersion not found in Directory.Build.props.' }
if (-not $Repository) { $Repository = if ($env:GITHUB_REPOSITORY) { $env:GITHUB_REPOSITORY } else { 'sesantanajr/Intune-WinAutoRepair' } }
$manifest = [ordered]@{
    version   = $productVersion
    url       = "https://github.com/$Repository/releases/download/v$productVersion/WinAutoRepair.msi"
    sha256    = (Get-FileHash -LiteralPath $distMsi -Algorithm SHA256).Hash.ToLowerInvariant()
    published = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
}
[IO.File]::WriteAllText((Join-Path $outDir.FullName 'WinAutoRepair-update.json'), ($manifest | ConvertTo-Json), (New-Object Text.UTF8Encoding($false)))
Write-Host "    Self-update manifest: v$productVersion ($Repository)" -ForegroundColor DarkGray

if (-not $SkipIntuneWin) {
    Write-Host '[3/4] Building WinAutoRepair.intunewin (from WinAutoRepair.msi)...' -ForegroundColor Cyan
    # Microsoft Win32 Content Prep Tool v1.8.7, pinned to its commit and checked against the git blob hash of that commit
    $toolCommit = '99dbe4bed2e558e5e14722eded97a7538da015b6'
    $toolBlobSha1 = '566b5e0371a82ef5bd4e59f4314d72f0996d57f3'
    $toolDir = Join-Path ([IO.Path]::GetTempPath()) ("war-intunewin-{0}" -f [guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $toolDir -Force
    $intuneTool = Join-Path $toolDir 'IntuneWinAppUtil.exe'
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -UseBasicParsing -Uri "https://raw.githubusercontent.com/microsoft/Microsoft-Win32-Content-Prep-Tool/$toolCommit/IntuneWinAppUtil.exe" -OutFile $intuneTool
    $toolBytes = [IO.File]::ReadAllBytes($intuneTool)
    $header = [Text.Encoding]::ASCII.GetBytes("blob $($toolBytes.Length)`0")
    $sha1 = [Security.Cryptography.SHA1]::Create()
    $null = $sha1.TransformBlock($header, 0, $header.Length, $null, 0)
    $null = $sha1.TransformFinalBlock($toolBytes, 0, $toolBytes.Length)
    $blobSha1 = -join ($sha1.Hash | ForEach-Object { $_.ToString('x2') })
    if ($blobSha1 -ne $toolBlobSha1) { throw "IntuneWinAppUtil.exe does not match the pinned version (git blob $blobSha1)." }
    $stageDir = Join-Path ([IO.Path]::GetTempPath()) ("war-msi-stage-{0}" -f [guid]::NewGuid().ToString('N'))
    $null = New-Item -ItemType Directory -Path $stageDir -Force
    try {
        Copy-Item -LiteralPath $distMsi -Destination $stageDir -Force
        # Uninstall by UpgradeCode: keeps working after self-updates (the ProductCode changes with every version)
        Copy-Item -LiteralPath (Join-Path $repoRoot 'Intune\Win32App\Uninstall-WinAutoRepair.ps1') -Destination $stageDir -Force
        & $intuneTool -c $stageDir -s 'WinAutoRepair.msi' -o $outDir.FullName -q
        if (-not (Test-Path -LiteralPath (Join-Path $outDir.FullName 'WinAutoRepair.intunewin'))) {
            throw 'IntuneWinAppUtil did not produce WinAutoRepair.intunewin.'
        }
    }
    finally {
        Remove-Item -LiteralPath $stageDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host '[4/4] Packaging the ADMX/ADML templates, Intune scripts and SHA-256 checksums...' -ForegroundColor Cyan
Compress-Archive -Path (Join-Path $repoRoot 'ADMX\*') -DestinationPath (Join-Path $outDir.FullName 'WinAutoRepair-ADMX.zip') -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'ADMX\WinAutoRepair.admx') -Destination $outDir.FullName -Force
Copy-Item -LiteralPath (Join-Path $repoRoot 'ADMX\en-US\WinAutoRepair.adml') -Destination $outDir.FullName -Force
Compress-Archive -Path (Join-Path $repoRoot 'Intune\*') -DestinationPath (Join-Path $outDir.FullName 'WinAutoRepair-IntuneScripts.zip') -Force

$hashLines = Get-ChildItem -LiteralPath $outDir.FullName -File | Sort-Object Name | ForEach-Object {
    $h = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    "$h  $($_.Name)"
}
[IO.File]::WriteAllLines((Join-Path $outDir.FullName 'SHA256SUMS.txt'), [string[]]$hashLines, (New-Object Text.UTF8Encoding($false)))

Write-Host "`nArtifacts written to '$($outDir.FullName)':" -ForegroundColor Green
Get-ChildItem -LiteralPath $outDir.FullName | Select-Object Name, Length
