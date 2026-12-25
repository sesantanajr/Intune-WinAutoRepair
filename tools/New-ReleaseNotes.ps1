#requires -Version 5.1
<#
.SYNOPSIS
    Writes the notes of a GitHub release from the changelogs (used by .github/workflows/release.yml).

.DESCRIPTION
    Takes the section of the version from CHANGELOG.md and, folded, from CHANGELOG.pt-BR.md. Relative links are turned
    into links to the files of the release tag, because a release page has no folder of its own.
    Fails when a changelog has no section for the version, so a release cannot go out undocumented.

.EXAMPLE
    .\tools\New-ReleaseNotes.ps1 -Version 1.2.0 -OutFile .\release-notes.md
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Version,

    [Parameter(Mandatory)]
    [string]$OutFile,

    [string]$Repository = 'sesantanajr/Intune-WinAutoRepair'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent

function Get-ChangelogSection {
    param([string]$File)
    $text = [IO.File]::ReadAllText((Join-Path $root $File), [Text.Encoding]::UTF8) -replace "`r`n", "`n"
    $section = [regex]::Match($text, '(?ms)^## \[' + [regex]::Escape($Version) + '\][^\n]*\n(.*?)(?=^## \[|^\[[^\]\n]+\]: |\z)')
    if (-not $section.Success) { throw "$File has no section for version $Version." }
    return $section.Groups[1].Value.Trim() -replace '\]\((?!https?://|#)([^)]+)\)', "](https://github.com/$Repository/blob/v$Version/`$1)"
}

$notes = @(
    (Get-ChangelogSection -File 'CHANGELOG.md'), '',
    '<details>', "<summary>Portugu$([char]0xEA)s (Brasil)</summary>", '',
    (Get-ChangelogSection -File 'CHANGELOG.pt-BR.md'), '',
    '</details>', ''
) -join "`n"

$path = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutFile)
[IO.File]::WriteAllText($path, $notes, (New-Object Text.UTF8Encoding($false)))
Write-Host "Release notes for $Version written to $path"
