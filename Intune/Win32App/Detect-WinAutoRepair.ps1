<#
.SYNOPSIS
    Intune Win32 app - version-based detection script for WinAutoRepair (MSI) 2.1+.

.DESCRIPTION
    Recommended detection rule when the "Agent self-update" ADMX policy is used.

    Why: MSI product-code detection breaks after a self-update, because every new version of
    WinAutoRepair.msi has a new ProductCode (MajorUpgrade). Intune would then report the app as
    missing and try to reinstall the OLDER package, which the MSI blocks (downgrade). Detecting
    "installed version >= minimum" keeps the app compliant while the agent updates itself.

    Detected (exit 0 + STDOUT) when:
      * %ProgramFiles%\WinAutoRepair\WinAutoRepair.exe exists with FileVersion >= $RequiredVersion;
      * Windows Service "WinAutoRepair" is registered.

    Set $RequiredVersion to the version of the .intunewin you upload (the minimum baseline).
    ASCII only on purpose.

.NOTES
    https://github.com/sesantanajr/Intune-WinAutoRepair
#>
$RequiredVersion;
      * Windows Service "WinAutoRepair" is registered.

    ASCII only on purpose.

.NOTES
    https://github.com/sesantanajr/Intune-WinAutoRepair
#>
$RequiredVersion = [version]'2.1.0.0'

try {
    $programFiles = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
    $exePath = Join-Path $programFiles 'WinAutoRepair\WinAutoRepair.exe'
    if (-not (Test-Path -LiteralPath $exePath)) { exit 1 }

    $fileVerRaw = (Get-Item -LiteralPath $exePath).VersionInfo.FileVersion
    if (-not $fileVerRaw -or ([version]$fileVerRaw -lt $RequiredVersion)) { exit 1 }

    $svc = Get-Service -Name 'WinAutoRepair' -ErrorAction SilentlyContinue
    if ($null -eq $svc) { exit 1 }

    Write-Output "WinAutoRepair $fileVerRaw installed (Service: $($svc.Status))"
    exit 0
}
catch {
    exit 1
}
