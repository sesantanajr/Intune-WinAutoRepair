<#
.SYNOPSIS
    Intune Remediations - detection script: reports WinAutoRepair service and maintenance health.

.DESCRIPTION
    Prints a one-line summary in Intune Remediations ("Pre-remediation detection output") and exits:
      exit 0 -> healthy
      exit 1 -> needs remediation:
                * WinAutoRepair.exe or Windows Service "WinAutoRepair" missing / stopped;
                * last maintenance cycle Failed or was Interrupted;
                * policy enabled and no successful maintenance in > $MaxDaysWithoutSuccess days.

    ASCII only on purpose.

.NOTES
    https://github.com/sesantanajr/Intune-WinAutoRepair
#>
$MaxDaysWithoutSuccess = 35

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

function Format-Utc {
    param([string]$Text)
    if (-not $Text) { return '-' }
    try { return ([datetime]::Parse($Text, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind)).ToLocalTime().ToString('yyyy-MM-dd HH:mm') }
    catch { return $Text }
}

try {
    $programFiles = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
    $exePath = Join-Path $programFiles 'WinAutoRepair\WinAutoRepair.exe'
    $svc = Get-Service -Name 'WinAutoRepair' -ErrorAction SilentlyContinue

    if (-not (Test-Path -LiteralPath $exePath) -or $null -eq $svc) {
        Write-Output 'NOT INSTALLED | WinAutoRepair MSI or Windows Service missing - deploy WinAutoRepair.msi'
        exit 1
    }

    $version = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'Version')
    if (-not $version) { $version = [string](Get-Item -LiteralPath $exePath).VersionInfo.FileVersion }

    $policyEnabled = ([int](Get-Value64 'SOFTWARE\Policies\WinAutoRepair' 'Enabled') -eq 1)
    $state = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'RunState')
    if (-not $state) { $state = 'Idle' }
    $result = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'LastRunResult')
    if (-not $result) { $result = 'NeverRun' }
    $summary = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'LastRunSummary')
    $lastRun = Format-Utc ([string](Get-Value64 'SOFTWARE\WinAutoRepair' 'LastRunStartUtc'))
    $lastSuccessText = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'LastSuccessUtc')
    # Before the first successful run, count from the day the service first started on this device
    if (-not $lastSuccessText) { $lastSuccessText = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'FirstStartUtc') }

    $restart = ([int](Get-Value64 'SOFTWARE\WinAutoRepair' 'LastRunRebootRequired') -eq 1)
    $line = 'v{0} | Service={1} | Policy={2} | State={3} | Last={4} {5}{6} | {7}' -f $version, $svc.Status, $(if ($policyEnabled) { 'On' } else { 'Off' }), $state, $lastRun, $result, $(if ($restart) { ' (restart required)' } else { '' }), $summary
    if ($line.Length -gt 2000) { $line = $line.Substring(0, 2000) }

    $problem = $null
    if ($svc.Status -ne 'Running') { $problem = "SERVICE $($svc.Status.ToString().ToUpperInvariant())" }
    elseif ($result -in @('Failed', 'Interrupted')) { $problem = 'LAST RUN ' + $result.ToUpperInvariant() }
    elseif ($policyEnabled -and $lastSuccessText) {
        $lastSuccess = [datetime]::Parse($lastSuccessText, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind)
        if (((Get-Date).ToUniversalTime() - $lastSuccess.ToUniversalTime()).TotalDays -gt $MaxDaysWithoutSuccess) {
            $problem = "NO SUCCESS IN $MaxDaysWithoutSuccess DAYS"
        }
    }

    if ($problem) {
        Write-Output "$problem | $line"
        exit 1
    }

    Write-Output "OK | $line"
    exit 0
}
catch {
    Write-Output "ERROR | $($_.Exception.Message)"
    exit 1
}
