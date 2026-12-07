<#
.SYNOPSIS
    Intune Remediations - detection script: reports WinAutoRepair health to the Intune console.

.DESCRIPTION
    Prints a one-line status (shown in Intune > Devices > Scripts and remediations > device status,
    column "Pre-remediation detection output") and returns:
      exit 0 -> healthy
      exit 1 -> needs remediation:
                * engine not installed / sync task missing;
                * policy enabled but maintenance task missing;
                * last run failed or was interrupted;
                * no successful run for more than $MaxDaysWithoutSuccess days (while the policy is enabled).

    Run settings in Intune: "Run this script using the logged-on credentials" = No,
    "Run script in 64-bit PowerShell" = Yes (recommended; the script also works in 32-bit).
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
        $value = $key.GetValue($Name, $null)
        $key.Close()
        return $value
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
    $engine = Join-Path $programFiles 'WinAutoRepair\WinAutoRepair.ps1'
    $version = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'Version')
    $syncTask = Get-ScheduledTask -TaskPath '\WinAutoRepair\' -TaskName 'WinAutoRepair - Sync' -ErrorAction SilentlyContinue

    if (-not (Test-Path -LiteralPath $engine) -or -not $version -or -not $syncTask) {
        Write-Output 'NOT INSTALLED | WinAutoRepair engine or sync task missing - deploy the Win32 app / platform script'
        exit 1
    }

    $policyEnabled = ([int](Get-Value64 'SOFTWARE\Policies\WinAutoRepair' 'Enabled') -eq 1)
    $runTask = Get-ScheduledTask -TaskPath '\WinAutoRepair\' -TaskName 'WinAutoRepair - Maintenance' -ErrorAction SilentlyContinue
    $next = '-'
    if ($runTask) {
        try {
            $info = Get-ScheduledTaskInfo -TaskPath '\WinAutoRepair\' -TaskName 'WinAutoRepair - Maintenance' -ErrorAction Stop
            if ($info.NextRunTime) { $next = $info.NextRunTime.ToString('yyyy-MM-dd HH:mm') }
        }
        catch { }
    }

    $result = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'LastRunResult')
    $summary = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'LastRunSummary')
    $lastRun = Format-Utc ([string](Get-Value64 'SOFTWARE\WinAutoRepair' 'LastRunStartUtc'))
    $lastSuccessText = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'LastSuccessUtc')
    $state = [string](Get-Value64 'SOFTWARE\WinAutoRepair' 'RunState')
    if (-not $result) { $result = 'NeverRun' }

    $line = 'v{0} | Policy={1} | State={2} | Last={3} {4} | Next={5} | {6}' -f $version, $(if ($policyEnabled) { 'On' } else { 'Off' }), $state, $lastRun, $result, $next, $summary
    if ($line.Length -gt 2000) { $line = $line.Substring(0, 2000) }

    $problem = $null
    if ($policyEnabled -and -not $runTask) { $problem = 'MAINTENANCE TASK MISSING' }
    elseif ($result -in @('Failed', 'Interrupted')) { $problem = 'LAST RUN ' + $result.ToUpperInvariant() }
    elseif ($policyEnabled -and $lastSuccessText) {
        $lastSuccess = [datetime]::Parse($lastSuccessText, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind)
        if (((Get-Date).ToUniversalTime() - $lastSuccess.ToUniversalTime()).TotalDays -gt $MaxDaysWithoutSuccess) { $problem = "NO SUCCESS IN $MaxDaysWithoutSuccess DAYS" }
    }

    if ($problem) { Write-Output "$problem | $line"; exit 1 }
    Write-Output "OK | $line"
    exit 0
}
catch {
    Write-Output "ERROR | $($_.Exception.Message)"
    exit 1
}
