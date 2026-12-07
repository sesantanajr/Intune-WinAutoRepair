# Destructive servicing is intentionally disabled. Only run on a disposable CI VM.
# Requires an elevated PowerShell and no existing product/policy.
$ErrorActionPreference='Stop'
$project=Split-Path $PSScriptRoot -Parent
$task='Jornada365-WinAutoRepair'
$root=Join-Path $env:ProgramFiles $task
$key='HKLM:\SOFTWARE\Policies\Jornada365\WinAutoRepair'
if ((Test-Path $key) -or (Test-Path $root) -or (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue)) {
    throw 'Refusing to run against existing installation or policy.'
}
$harnessName='Jornada365-WinAutoRepair-CI-'+[guid]::NewGuid().ToString('N')
$exe="$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
$principal=New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
function Invoke-AsSystem([string]$Script) {
    Unregister-ScheduledTask -TaskName $harnessName -Confirm:$false -ErrorAction SilentlyContinue
    $output=Join-Path $project ("ci-system-{0}.log" -f [guid]::NewGuid())
    $command="& '$exe' -NoProfile -NonInteractive -ExecutionPolicy Bypass -File '$Script' *> '$output'; exit " + '$LASTEXITCODE'
    $encoded=[Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
    $action=New-ScheduledTaskAction -Execute $exe -Argument "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand $encoded"
    Register-ScheduledTask -TaskName $harnessName -Action $action -Principal $principal -Force | Out-Null
    Start-ScheduledTask -TaskName $harnessName
    $deadline=(Get-Date).AddMinutes(2)
    do {
        Start-Sleep -Milliseconds 500
        $info=Get-ScheduledTaskInfo -TaskName $harnessName
        $current=Get-ScheduledTask -TaskName $harnessName
        if ((Test-Path -LiteralPath $output) -and $current.State -notin @('Running','Queued') -and $info.LastTaskResult -ne 267011) {
            if ($info.LastTaskResult -ne 0) { if (Test-Path $output) { Get-Content $output | Write-Host }; throw "$Script returned $($info.LastTaskResult)" }
            if (Test-Path $output) { Get-Content $output | Write-Host; Remove-Item -LiteralPath $output -Force }
            return
        }
    } while ((Get-Date) -lt $deadline)
    throw "Harness timeout: $Script"
}
try {
    Invoke-AsSystem "$project\Install.ps1"
    $t=Get-ScheduledTask -TaskName $task
    if ($t.Principal.UserId -notin @('SYSTEM','NT AUTHORITY\SYSTEM','S-1-5-18')) { throw 'Wrong principal' }
    if ($t.Settings.MultipleInstances -ne 'IgnoreNew' -or !$t.Settings.StartWhenAvailable) { throw 'Wrong scheduler settings' }
    Invoke-AsSystem "$project\Detect.ps1"
    $deadline=(Get-Date).AddMinutes(1)
    while ((Get-ScheduledTask -TaskName $task).State -eq 'Running' -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 1 }
    if ((Get-ScheduledTaskInfo -TaskName $task).LastTaskResult -ne 0) { throw 'Disabled dispatcher did not exit successfully.' }
    if (Test-Path "$root\state.json") { throw 'State created without policy.' }
    Invoke-AsSystem "$project\Uninstall.ps1"
    if (Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue) { throw 'Task remained after uninstall.' }
    if (Test-Path "$root\Engine.ps1") { throw 'Engine remained after uninstall.' }
    'SYSTEM installation, inactive dispatcher, detection and removal passed.'
} finally {
    Unregister-ScheduledTask -TaskName $harnessName -Confirm:$false -ErrorAction SilentlyContinue
    # The hosted VM is disposable. Do not force-stop any task or native maintenance.
}
