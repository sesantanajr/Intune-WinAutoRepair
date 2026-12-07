<#
.SYNOPSIS
    Intune Win32 app - optional custom detection script for WinAutoRepair v2.0 (MSI).

.DESCRIPTION
    Note: When deploying WinAutoRepair.msi (LOB or Win32 .intunewin), Microsoft Intune automatically
    detects installation via the MSI ProductCode. Use this script only if you prefer custom script
    detection validating both the binary version and the Windows Service registration.

    Detected (exit 0 + STDOUT) when:
      * %ProgramFiles%\WinAutoRepair\WinAutoRepair.exe exists with FileVersion >= $RequiredVersion;
      * Windows Service "WinAutoRepair" is registered.

    ASCII only on purpose.

.NOTES
    https://github.com/sesantanajr/Intune-WinAutoRepair
#>
$RequiredVersion = [version]'2.0.0.0'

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
