#requires -Version 5.1
$ErrorActionPreference='Stop'
if (![Environment]::Is64BitProcess -or [Security.Principal.WindowsIdentity]::GetCurrent().User.Value -ne 'S-1-5-18') { exit 1 }
$root=$PSScriptRoot
. (Join-Path $root 'Engine.ps1')
$statePath=Join-Path $root 'state.json'
$logDir=Join-Path $root 'Logs'
$ime=Join-Path $env:ProgramData 'Microsoft\IntuneManagementExtension\Logs'
# Do not follow junctions or symlinks into a user-controlled destination.
function Test-PlainPath([string]$Path) {
    $item=Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue
    if (!$item -or !$item.PSIsContainer) { return $false }
    while ($item) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { return $false }
        $item=$item.Parent
    }
    return $true
}
function Test-TrustedLogDirectory([string]$Path) {
    if (!(Test-PlainPath $Path)) { return $false }
    try {
        $acl=Get-Acl -LiteralPath $Path
        $trusted=@('S-1-5-18','S-1-5-32-544','S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')
        if ($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $trusted) { return $false }
        $writeMask=0x000D0156 # create/write/append, delete, delete child, change permissions/owner
        foreach ($ace in $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])) {
            if ($ace.AccessControlType -eq 'Allow' -and
                !($ace.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) -and
                ([int64]$ace.FileSystemRights -band $writeMask) -and $ace.IdentityReference.Value -notin $trusted) { return $false }
        }
        return $true
    } catch { return $false }
}
if (Test-TrustedLogDirectory $ime) { $logDir=$ime }
if (!(Test-PlainPath $logDir)) { exit 1 }
$mainLog=Join-Path $logDir 'WinAutoRepair-engine.log'
function Write-RepairLog([string]$Message) {
    # Never open a log file reparse point.
    $existing=Get-Item -LiteralPath $mainLog -Force -ErrorAction SilentlyContinue
    if ($existing -and ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe log path.' }
    if ($existing -and (Get-Acl -LiteralPath $mainLog).GetOwner([Security.Principal.SecurityIdentifier]).Value -notin @('S-1-5-18','S-1-5-32-544')) { throw 'Unexpected log owner.' }
    if ($existing -and $existing.Length -gt 5MB) {
        $archive=Join-Path $logDir ("WinAutoRepair-engine-{0}.log" -f [guid]::NewGuid())
        [IO.File]::Move($mainLog,$archive)
    }
    Add-Content -LiteralPath $mainLog -Value ("{0} {1}" -f [datetime]::UtcNow.ToString('o'),$Message) -Encoding UTF8
}
$mutex=New-Object Threading.Mutex($false,'Global\Jornada365.WinAutoRepair')
$locked=$false
$state=$null
try {
    try { $locked=$mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked=$true }
    if (!$locked) { exit 0 }
    $raw=Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Policies\Jornada365\WinAutoRepair' -ErrorAction SilentlyContinue
    $policy=Get-MaintenancePolicy $raw
    if (!$policy) { exit 0 }
    $slot=Get-LatestSlot -Now (Get-Date) -Days $policy.Days -Time $policy.Time
    $previous=Read-RunState $statePath
    # Preserve unfinished work even if a newer slot is due, unless policy changed.
    # Once it completes, coalesce any missed slots rather than replaying each one.
    if ($previous -and $previous.Config -eq $policy.Config -and !$previous.Done) { $state=$previous }
    else { $state=Get-NextState -State $previous -Slot $slot -Config $policy.Config }
    if ($state.Done) { exit 0 }
    $boot=(Get-CimInstance -ClassName Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().ToString('o')
    if ($state.RebootBoot -and $state.RebootBoot -eq $boot) { exit 0 }
    if ($state.RebootBoot) { $state.RebootBoot=''; Save-RunState $state $statePath }
    if ($state.RetryUtc -and [datetimeoffset]::Parse($state.RetryUtc) -gt [datetimeoffset]::UtcNow) { exit 0 }
    # Do not overlap other repair/cleanup processes; also avoid active servicing.
    if (Get-Process -Name dism,sfc,cleanmgr,DismHost,TiWorker -ErrorAction SilentlyContinue) { exit 0 }
    Save-RunState $state $statePath
    Write-RepairLog "Begin slot=$($state.Slot); steps=$($policy.Steps -join ','); attempt=$($state.Failures+1)"
    # Rotate only logs owned by this project; never remove IME logs.
    Get-ChildItem -LiteralPath $logDir -Filter 'WinAutoRepair-*.log' -File -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -ne 'WinAutoRepair-engine.log' -and $_.LastWriteTimeUtc -lt [datetime]::UtcNow.AddDays(-30) -and !($_.Attributes -band [IO.FileAttributes]::ReparsePoint) } |
        Remove-Item -Force -ErrorAction SilentlyContinue
    foreach ($step in $policy.Steps) {
        if ($step -in @($state.Completed)) { continue }
        # Re-read policy before each new stage; do not kill in-flight servicing.
        $current=Get-MaintenancePolicy (Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Policies\Jornada365\WinAutoRepair' -ErrorAction SilentlyContinue)
        if (!$current -or $current.Config -ne $policy.Config) { Write-RepairLog 'Policy changed; remaining stages deferred.'; exit 0 }
        $prefix=Join-Path $logDir ("WinAutoRepair-{0}-{1}-{2}" -f $state.Slot,$step,[guid]::NewGuid())
        Write-RepairLog "Start $step"
        $reboot=$false
        switch ($step) {
            'DISM' {
                $code=Invoke-NativeMaintenance -Name dism -Arguments "/Online /Cleanup-Image /RestoreHealth /NoRestart /Quiet /LogPath:$([char]34)$prefix.dism.log$([char]34)" -OutputPrefix $prefix
                Write-RepairLog "DISM exit code $code"
                if ($code -notin @(0,3010)) { throw "DISM failed: $code" }
                $reboot=($code -eq 3010)
            }
            'SFC' {
                $code=Invoke-NativeMaintenance -Name sfc -Arguments '/scannow' -OutputPrefix $prefix
                Write-RepairLog "SFC exit code $code; consult stdout and Windows CBS.log for integrity result."
                if ($code -ne 0) { throw "SFC returned nonzero: $code" }
            }
            'CLEANMGR' { Invoke-SelectedCleanup -Categories $policy.Categories -OutputPrefix $prefix }
        }
        $state.Completed=@($state.Completed)+@($step)
        $state.RetryUtc=''
        if ($reboot) { $state.RebootBoot=$boot }
        Save-RunState $state $statePath
        Write-RepairLog "Checkpoint $step"
        if ($reboot) { Write-RepairLog 'DISM requires restart; waiting for normal reboot.'; exit 0 }
    }
    $state.Done=$true
    # If another slot became due during retries, coalesce it into this completed run.
    $latest=Get-LatestSlot -Now (Get-Date) -Days $policy.Days -Time $policy.Time
    if ([string]::CompareOrdinal($latest,[string]$state.Slot) -gt 0) { $state.Slot=$latest }
    Save-RunState $state $statePath
    Write-RepairLog "Completed slot=$($state.Slot) (utility exit status only)"
    exit 0
} catch {
    $message=$_.Exception.Message
    try {
        if ($state -and !$state.Done) {
            $state.Failures=[int]$state.Failures+1
            $state.RetryUtc=[datetimeoffset]::UtcNow.AddMinutes(60).ToString('o')
            Save-RunState $state $statePath
        }
        Write-RepairLog "ERROR $message"
    } catch {}
    exit 1
} finally {
    if ($locked) { $mutex.ReleaseMutex() }
    $mutex.Dispose()
}
