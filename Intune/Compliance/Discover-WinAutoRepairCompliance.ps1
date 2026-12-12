<#
.SYNOPSIS
    Intune Custom Compliance - discovery script for WinAutoRepair (MSI and Windows service).

.DESCRIPTION
    Outputs a single-line compressed JSON object evaluated against
    Intune/Compliance/WinAutoRepair-ComplianceRules.json:
      * AgentInstalled       (Boolean) : %ProgramFiles%\WinAutoRepair\WinAutoRepair.exe exists
      * ServiceRunning       (Boolean) : Windows Service "WinAutoRepair" is Running
      * LastRunHealthy       (Boolean) : LastRunResult is not Failed or Interrupted
      * DaysSinceLastSuccess (Int64)   : days since LastSuccessUtc (or since the service first started, before the first successful run; 999 if missing)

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
$exePath = Join-Path $programFiles 'WinAutoRepair\WinAutoRepair.exe'
$agentInstalled = Test-Path -LiteralPath $exePath

$svc = Get-Service -Name 'WinAutoRepair' -ErrorAction SilentlyContinue
$serviceRunning = ($null -ne $svc) -and ($svc.Status -eq 'Running')

$lastResult = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'LastRunResult')
$lastRunHealthy = $lastResult -notin @('Failed', 'Interrupted')

$anchorText = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'LastSuccessUtc')
if (-not $anchorText) { $anchorText = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'FirstStartUtc') }

$daysSince = [int64]999
if ($anchorText) {
    $parsed = [datetime]::MinValue
    if ([datetime]::TryParse($anchorText, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind, [ref]$parsed)) {
        $daysSince = [int64][Math]::Max(0, [Math]::Floor(((Get-Date).ToUniversalTime() - $parsed.ToUniversalTime()).TotalDays))
    }
}

$payload = [ordered]@{
    AgentInstalled       = [bool]$agentInstalled
    ServiceRunning       = [bool]$serviceRunning
    LastRunHealthy       = [bool]$lastRunHealthy
    DaysSinceLastSuccess = [int64]$daysSince
}

Write-Output ($payload | ConvertTo-Json -Compress)
