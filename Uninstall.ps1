# Do not force-stop servicing or delete diagnostic history.
$ErrorActionPreference='Stop'
if (![Environment]::Is64BitProcess -and [Environment]::Is64BitOperatingSystem) {
    & "$env:SystemRoot\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $PSCommandPath
    exit $LASTEXITCODE
}
if ([Security.Principal.WindowsIdentity]::GetCurrent().User.Value -ne 'S-1-5-18') { exit 1 }
try {
    $name='Jornada365-WinAutoRepair'
    $task=Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
    if ($task) {
        Disable-ScheduledTask -TaskName $name | Out-Null
        $scheduler=New-Object -ComObject 'Schedule.Service'
        $scheduler.Connect()
        if ($scheduler.GetFolder('\').GetTask($name).GetInstances(0).Count -gt 0 -or (Get-Process dism,sfc,cleanmgr -ErrorAction SilentlyContinue)) { exit 1 }
        Unregister-ScheduledTask -TaskName $name -Confirm:$false
    }
    $root=Join-Path $env:ProgramFiles 'Jornada365-WinAutoRepair'
    foreach ($file in @('Engine.ps1','Invoke-WinAutoRepair.ps1','version.txt')) {
        $path=Join-Path $root $file
        if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
    }
    # Preserve state, logs and policy owned by MDM/GPO. Remove policy assignment separately.
    exit 0
} catch { exit 1 }
