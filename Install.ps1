#requires -Version 5.1
$ErrorActionPreference='Stop'
if (![Environment]::Is64BitProcess -and [Environment]::Is64BitOperatingSystem) {
    & "$env:SystemRoot\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $PSCommandPath
    exit $LASTEXITCODE
}
if (![Environment]::Is64BitProcess -or [Security.Principal.WindowsIdentity]::GetCurrent().User.Value -ne 'S-1-5-18') { exit 1 }
$task='Jornada365-WinAutoRepair'
$root=Join-Path $env:ProgramFiles 'Jornada365-WinAutoRepair'
$old=Get-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue
try {
    if ($old) {
        Disable-ScheduledTask -TaskName $task | Out-Null
        $scheduler=New-Object -ComObject 'Schedule.Service'
        $scheduler.Connect()
        if ($scheduler.GetFolder('\').GetTask($task).GetInstances(0).Count -gt 0 -or (Get-Process dism,sfc,cleanmgr -ErrorAction SilentlyContinue)) {
            throw 'Maintenance in progress; retry installation later.'
        }
    }
    foreach ($dir in @($root,(Join-Path $root 'Logs'))) {
        if (!(Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
        $item=Get-Item -LiteralPath $dir -Force
        if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Unsafe install directory: $dir" }
        $acl=New-Object Security.AccessControl.DirectorySecurity
        $acl.SetSecurityDescriptorSddlForm('O:SYG:SYD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)')
        Set-Acl -LiteralPath $dir -AclObject $acl
    }
    foreach ($name in @('Engine.ps1','Invoke-WinAutoRepair.ps1')) {
        $dest=Join-Path $root $name
        $existing=Get-Item -LiteralPath $dest -Force -ErrorAction SilentlyContinue
        if ($existing -and ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Unsafe file: $dest" }
        Copy-Item -LiteralPath (Join-Path "$PSScriptRoot\src" $name) -Destination $dest -Force
    }
    $exe=[Security.SecurityElement]::Escape("$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe")
    $args=[Security.SecurityElement]::Escape("-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File $([char]34)$root\Invoke-WinAutoRepair.ps1$([char]34)")
    $start=(Get-Date).Date.ToString('yyyy-MM-ddTHH:mm:ss')
    $xml=@"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.3" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>Jornada365 policy-driven Windows maintenance dispatcher</Description></RegistrationInfo>
  <Triggers>
    <CalendarTrigger><Repetition><Interval>PT5M</Interval><Duration>P1D</Duration><StopAtDurationEnd>false</StopAtDurationEnd></Repetition><StartBoundary>$start</StartBoundary><Enabled>true</Enabled><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay></CalendarTrigger>
    <BootTrigger><Enabled>true</Enabled><Delay>PT2M</Delay></BootTrigger>
  </Triggers>
  <Principals><Principal id="System"><UserId>S-1-5-18</UserId><LogonType>ServiceAccount</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
  <Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><StartWhenAvailable>true</StartWhenAvailable><AllowStartOnDemand>true</AllowStartOnDemand><Enabled>true</Enabled><Hidden>false</Hidden><WakeToRun>false</WakeToRun><ExecutionTimeLimit>PT0S</ExecutionTimeLimit></Settings>
  <Actions Context="System"><Exec><Command>$exe</Command><Arguments>$args</Arguments></Exec></Actions>
</Task>
"@
    Register-ScheduledTask -TaskName $task -Xml $xml -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $root 'version.txt'),'1.0.0-preview.1')
    Start-ScheduledTask -TaskName $task
    exit 0
} catch {
    if ($old) { Enable-ScheduledTask -TaskName $task -ErrorAction SilentlyContinue | Out-Null }
    Write-Error $_ -ErrorAction Continue
    exit 1
}
