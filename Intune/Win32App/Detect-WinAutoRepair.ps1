<#
.SYNOPSIS
    Intune Win32 app - detection script for Intune-WinAutoRepair.

.DESCRIPTION
    Detected (exit 0 + STDOUT) when:
      * %ProgramFiles%\WinAutoRepair\WinAutoRepair.ps1 exists;
      * HKLM\SOFTWARE\WinAutoRepair\Version >= $RequiredVersion;
      * the scheduled task "\WinAutoRepair\WinAutoRepair - Sync" exists.

    Works in both 32-bit and 64-bit PowerShell (uses the 64-bit registry view and ProgramW6432).
    ASCII only on purpose (Intune detection scripts must not depend on file encoding).

.NOTES
    https://github.com/sesantanajr/Intune-WinAutoRepair
#>
$RequiredVersion = '1.0.0'

try {
    $programFiles = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
    $engine = Join-Path $programFiles 'WinAutoRepair\WinAutoRepair.ps1'
    if (-not (Test-Path -LiteralPath $engine)) { exit 1 }

    $hklm = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    $key = $hklm.OpenSubKey('SOFTWARE\WinAutoRepair')
    if ($null -eq $key) { exit 1 }
    $version = [string]$key.GetValue('Version', '')
    $key.Close()
    if (-not $version -or ([version]$version -lt [version]$RequiredVersion)) { exit 1 }

    $task = Get-ScheduledTask -TaskPath '\WinAutoRepair\' -TaskName 'WinAutoRepair - Sync' -ErrorAction SilentlyContinue
    if ($null -eq $task) { exit 1 }

    Write-Output "WinAutoRepair $version installed"
    exit 0
}
catch {
    exit 1
}
