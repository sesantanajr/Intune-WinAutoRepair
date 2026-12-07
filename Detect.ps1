# Intune Win32 detection: stdout and exit 0 only when installation is present.
$ErrorActionPreference='Stop'
if (![Environment]::Is64BitProcess -and [Environment]::Is64BitOperatingSystem) {
    & "$env:SystemRoot\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $PSCommandPath
    exit $LASTEXITCODE
}
try {
    $root=Join-Path $env:ProgramFiles 'Jornada365-WinAutoRepair'
    if ((Get-Content -LiteralPath "$root\version.txt" -Raw).Trim() -ne '1.0.0-preview.1') { exit 1 }
    foreach ($name in @('Engine.ps1','Invoke-WinAutoRepair.ps1')) {
        if (!(Test-Path -LiteralPath (Join-Path $root $name) -PathType Leaf)) { exit 1 }
    }
    $t=Get-ScheduledTask -TaskName 'Jornada365-WinAutoRepair'
    if ($t.State -eq 'Disabled' -or $t.Principal.UserId -notin @('SYSTEM','NT AUTHORITY\SYSTEM','S-1-5-18') -or @($t.Actions).Count -ne 1) { exit 1 }
    if ($t.Actions[0].Execute -ne "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -or
        $t.Actions[0].Arguments -notlike "*-File $([char]34)$root\Invoke-WinAutoRepair.ps1$([char]34)") { exit 1 }
    if (@($t.Triggers | Where-Object { $_.CimClass.CimClassName -eq 'MSFT_TaskBootTrigger' -and $_.Enabled }).Count -ne 1 -or
        @($t.Triggers | Where-Object { $_.CimClass.CimClassName -eq 'MSFT_TaskDailyTrigger' -and $_.Enabled -and $_.Repetition.Interval -eq 'PT5M' }).Count -ne 1) { exit 1 }
    Write-Output 'WinAutoRepair 1.0.0-preview.1 installed'
    exit 0
} catch { exit 1 }
