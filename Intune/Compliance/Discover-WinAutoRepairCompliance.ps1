<#
.SYNOPSIS
    Intune Custom Compliance - discovery script for Intune-WinAutoRepair.

.DESCRIPTION
    Outputs a single-line compressed JSON object evaluated against
    Intune/Compliance/WinAutoRepair-ComplianceRules.json:
      * EngineInstalled      (Boolean) : WinAutoRepair.ps1 present in %ProgramFiles%\WinAutoRepair
      * SyncTaskReady        (Boolean) : "\WinAutoRepair\WinAutoRepair - Sync" registered and enabled
      * LastRunHealthy       (Boolean) : LastRunResult is not Failed or Interrupted
      * DaysSinceLastSuccess (Int64)   : days since LastSuccessUtc (or since InstalledUtc before first run; 999 if missing)

    Intune settings:
      Run this script using the logged on credentials : No
      Enforce script signature check                  : No (or Yes if signed)
      Run script in 64-bit PowerShell Host            : Yes

    ASCII only on purpose.

.NOTES
    https://github.com/sesantanajr/Intune-WinAutoRepair
#>
function Get-Value64 {
    param([string]$SubKey, [string]$Name)
    try {
        $hklm = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
        $key = $hklm.OpenSubKey($SubKey)
        if ($null -eq $key) { return $null }
        $val = $key.GetValue($Name, $null)
        $key.Close()
        return $val
    }
    catch { return $null }
}

$programFiles = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
$enginePath = Join-Path $programFiles 'WinAutoRepair\WinAutoRepair.ps1'
$engineInstalled = Test-Path -LiteralPath $enginePath

$syncTask = Get-ScheduledTask -TaskPath '\WinAutoRepair\' -TaskName 'WinAutoRepair - Sync' -ErrorAction SilentlyContinue
$syncReady = ($null -ne $syncTask) -and ($syncTask.State -ne 'Disabled')

$lastResult = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'LastRunResult')
$lastRunHealthy = $lastResult -notin @('Failed', 'Interrupted')

$anchorText = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'LastSuccessUtc')
if (-not $anchorText) { $anchorText = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'InstalledUtc') }

$daysSince = [int64]999
if ($anchorText) {
    $parsed = [datetime]::MinValue
    if ([datetime]::TryParse($anchorText, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind, [ref]$parsed)) {
        $daysSince = [int64][Math]::Max(0, [Math]::Floor(((Get-Date).ToUniversalTime() - $parsed.ToUniversalTime()).TotalDays))
    }
}

$payload = [ordered]@{
    EngineInstalled      = [bool]$engineInstalled
    SyncTaskReady        = [bool]$syncReady
    LastRunHealthy       = [bool]$lastRunHealthy
    DaysSinceLastSuccess = [int64]$daysSince
}

Write-Output ($payload | ConvertTo-Json -Compress)
