<#
.SYNOPSIS
    Intune Remediations - remediation script: re-syncs WinAutoRepair and starts a maintenance run.

.DESCRIPTION
    * If the engine is installed: runs "WinAutoRepair.ps1 -Mode Sync" (re-creates missing tasks) and, when the
      policy is enabled, queues an immediate maintenance run (reason "Remediation") through the SYSTEM task.
      Run conditions (power, free space, pending restart) and the startup delay still apply.
    * If the engine is not installed: exits 1 (deploy the Win32 app or the platform script first).

    ASCII only on purpose.

.NOTES
    https://github.com/sesantanajr/Intune-WinAutoRepair
#>
try {
    $programFiles = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
    $engine = Join-Path $programFiles 'WinAutoRepair\WinAutoRepair.ps1'
    if (-not (Test-Path -LiteralPath $engine)) {
        Write-Output 'WinAutoRepair engine not installed - deploy the Win32 app / platform script.'
        exit 1
    }

    # Always use 64-bit Windows PowerShell (Intune may run this script in 32-bit).
    $ps = Join-Path $env:SystemRoot 'SysNative\WindowsPowerShell\v1.0\powershell.exe'
    if (-not (Test-Path -LiteralPath $ps)) { $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe' }
    $sync = Start-Process -FilePath $ps -ArgumentList @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', ('"{0}"' -f $engine), '-Mode', 'Sync', '-Trigger', 'Task') -Wait -PassThru -WindowStyle Hidden

    $hklm = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    $policy = $hklm.OpenSubKey('SOFTWARE\Policies\WinAutoRepair')
    $enabled = $false
    if ($policy) { $enabled = ([int]$policy.GetValue('Enabled', 0) -eq 1); $policy.Close() }
    if (-not $enabled) {
        Write-Output "Sync done (exit $($sync.ExitCode)). Policy is not enabled - no maintenance queued."
        exit 0
    }

    $state = $hklm.CreateSubKey('SOFTWARE\WinAutoRepair')
    $state.SetValue('PendingReason', 'Remediation', [Microsoft.Win32.RegistryValueKind]::String)
    $state.Close()
    Start-ScheduledTask -TaskPath '\WinAutoRepair\' -TaskName 'WinAutoRepair - Maintenance' -ErrorAction Stop
    Write-Output "Sync done (exit $($sync.ExitCode)). Maintenance run queued (reason: Remediation)."
    exit 0
}
catch {
    Write-Output "Remediation failed: $($_.Exception.Message)"
    exit 1
}
