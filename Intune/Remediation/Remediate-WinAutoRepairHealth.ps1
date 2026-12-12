<#
.SYNOPSIS
    Intune Remediations - remediation script: restarts WinAutoRepair Windows Service and triggers a cycle.

.DESCRIPTION
    * Ensures the WinAutoRepair Windows Service is set to Automatic and Running.
    * When the maintenance policy is enabled, signals the service via "WinAutoRepair.exe trigger"
      to start an immediate maintenance cycle in Session 0 (SYSTEM).
    * Exits 1 if WinAutoRepair.msi is not installed.

    ASCII only on purpose.

.NOTES
    https://github.com/sesantanajr/Intune-WinAutoRepair
#>
try {
    $programFiles = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
    $exePath = Join-Path $programFiles 'WinAutoRepair\WinAutoRepair.exe'
    $svc = Get-Service -Name 'WinAutoRepair' -ErrorAction SilentlyContinue

    if (-not (Test-Path -LiteralPath $exePath) -or $null -eq $svc) {
        Write-Output 'WinAutoRepair MSI is not installed - deploy WinAutoRepair.msi via Intune.'
        exit 1
    }

    Set-Service -Name 'WinAutoRepair' -StartupType Automatic -ErrorAction SilentlyContinue
    if ($svc.Status -ne 'Running') {
        Start-Service -Name 'WinAutoRepair' -ErrorAction Stop
    }

    $hklm = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    $polKey = $hklm.OpenSubKey('SOFTWARE\Policies\WinAutoRepair')
    $enabled = $false
    if ($polKey) {
        $enabled = ([int]$polKey.GetValue('Enabled', 0) -eq 1)
        $polKey.Close()
    }

    if (-not $enabled) {
        Write-Output 'WinAutoRepair service is running. Policy is not enabled - no cycle triggered.'
        exit 0
    }

    $out = & $exePath trigger 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) {
        Write-Output "Service running, but trigger returned $($LASTEXITCODE): $($out.Trim())"
        exit 1
    }

    Write-Output "Service running and maintenance cycle triggered: $($out.Trim())"
    exit 0
}
catch {
    Write-Output "Remediation failed: $($_.Exception.Message)"
    exit 1
}
