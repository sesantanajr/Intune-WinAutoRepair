# Windows PowerShell 5.1; pure scheduling helpers plus native execution.
function Get-LatestSlot {
    param([datetime]$Now,[string[]]$Days,[string]$Time)
    if ($Time -notmatch '^(?:[01][0-9]|2[0-3]):[0-5][0-9]$') { throw 'Invalid time (HH:mm).' }
    $valid = @('Sunday','Monday','Tuesday','Wednesday','Thursday','Friday','Saturday')
    if (-not $Days.Count -or @($Days | Where-Object { $_ -notin $valid }).Count) { throw 'Invalid days.' }
    $offset = [TimeSpan]::ParseExact($Time,'hh\:mm',[Globalization.CultureInfo]::InvariantCulture)
    for ($i=0; $i -le 7; $i++) {
        $candidate = $Now.Date.AddDays(-$i).Add($offset)
        if ($candidate -le $Now -and $candidate.DayOfWeek.ToString() -in $Days) {
            return $candidate.ToString('yyyyMMddHHmm',[Globalization.CultureInfo]::InvariantCulture)
        }
    }
    throw 'No schedule slot found.'
}

function Get-NextState {
    param($State,[string]$Slot,[string]$Config)
    if ($null -eq $State -or $State.Config -ne $Config -or [string]::CompareOrdinal($Slot,[string]$State.Slot) -gt 0) {
        return [pscustomobject]@{ Schema=1; Config=$Config; Slot=$Slot; Completed=@(); Done=$false; RetryUtc=''; RebootBoot=''; Failures=0 }
    }
    return $State
}

function Save-RunState {
    param($State,[string]$Path)
    $tmp = "$Path.new"
    [IO.File]::WriteAllText($tmp,($State | ConvertTo-Json -Depth 5),[Text.UTF8Encoding]::new($false))
    if ([IO.File]::Exists($Path)) { [IO.File]::Replace($tmp,$Path,"$Path.bak") }
    else { [IO.File]::Move($tmp,$Path) }
}

function Read-RunState {
    param([string]$Path)
    if (!(Test-Path -LiteralPath $Path)) { return $null }
    $s = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    if ($s.Schema -ne 1 -or $s.Slot -notmatch '^[0-9]{12}$' -or !$s.Config -or
        $null -eq $s.Done -or $null -eq $s.Failures -or !$s.PSObject.Properties['Completed'] -or
        !$s.PSObject.Properties['RetryUtc'] -or !$s.PSObject.Properties['RebootBoot'] -or
        @($s.Completed | Where-Object { $_ -notin @('DISM','SFC','CLEANMGR') }).Count) {
        throw 'Invalid state; inspect state.json before manual reset.'
    }
    return $s
}

function Get-CleanupMap {
    return [ordered]@{
        CleanTemporary='Temporary Files'
        CleanThumbnails='Thumbnail Cache'
        CleanDelivery='Delivery Optimization Files'
        CleanShaders='D3D Shader Cache'
        CleanReports='Windows Error Reporting Files'
        CleanDumps='System error memory dump files'
        CleanMiniDumps='System error minidump files'
        CleanUpdates='Update Cleanup'
        CleanDownloadedPrograms='Downloaded Program Files'
    }
}

function Get-PolicyFlag {
    param($Policy,[string]$Name)
    return ($Policy.PSObject.Properties[$Name] -and $Policy.$Name -eq 1)
}

function Get-MaintenancePolicy {
    param($Policy)
    if (!$Policy -or !(Get-PolicyFlag $Policy 'Enabled')) { return $null }
    $days = @(([string]$Policy.Days -split ',') | ForEach-Object { $_.Trim() } | Sort-Object -Unique)
    $time = [string]$Policy.Time
    $null = Get-LatestSlot -Now (Get-Date) -Days $days -Time $time
    $steps = @()
    if (Get-PolicyFlag $Policy 'RunDISM') { $steps += 'DISM' }
    if (Get-PolicyFlag $Policy 'RunSFC') { $steps += 'SFC' }
    $selected = @()
    if (Get-PolicyFlag $Policy 'RunCleanup') {
        $map = Get-CleanupMap
        $selected = @($map.Keys | Where-Object { Get-PolicyFlag $Policy $_ } | ForEach-Object { $map[$_] })
        if (!$selected.Count) { throw 'Cleanup enabled without any selected category.' }
        $steps += 'CLEANMGR'
    }
    if (!$steps.Count) { return $null }
    $config = "$($days -join ',')|$time|$($steps -join ',')|$($selected -join ',')"
    return [pscustomobject]@{ Days=$days; Time=$time; Steps=$steps; Categories=$selected; Config=$config }
}

function Invoke-NativeMaintenance {
    param([string]$Name,[string]$Arguments,[string]$OutputPrefix,[int]$TimeoutMinutes=240)
    $exe = Join-Path "$env:SystemRoot\System32" "$Name.exe"
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Missing native utility: $exe" }
    $p = Start-Process -FilePath $exe -ArgumentList $Arguments -WindowStyle Hidden -PassThru -RedirectStandardOutput "$OutputPrefix.stdout.log" -RedirectStandardError "$OutputPrefix.stderr.log"
    try {
        if (!$p.WaitForExit($TimeoutMinutes * 60000)) { throw "$Name exceeded timeout; process not forcibly terminated." }
        return [int]$p.ExitCode
    } finally { $p.Dispose() }
}

function Invoke-SelectedCleanup {
    param([string[]]$Categories,[string]$OutputPrefix)
    $root='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches'
    $flag='StateFlags4871'
    $keys=@(Get-ChildItem -LiteralPath $root)
    $available=@($keys | Where-Object { $_.PSChildName -in $Categories })
    foreach ($name in $Categories) {
        if ($name -notin $available.PSChildName) { Write-RepairLog "Unavailable cleanup category: $name" }
    }
    if (!$available.Count) { throw 'No requested cleanup handler exists on this build.' }
    if ($available.Count -ne $Categories.Count) { Write-RepairLog 'Cleanup will run only available selected handlers.' }
    # Reserve this profile exclusively. Do not touch generic flags or other profiles.
    try {
        foreach ($key in $keys) {
            $value=0
            if ($key.PSChildName -in $Categories) { $value=2 }
            New-ItemProperty -LiteralPath $key.PSPath -Name $flag -PropertyType DWord -Value $value -Force | Out-Null
        }
        Write-RepairLog "Cleanup handlers: $($available.PSChildName -join ', ')"
        $code=Invoke-NativeMaintenance -Name cleanmgr -Arguments '/sagerun:4871' -OutputPrefix $OutputPrefix
        if ($code -ne 0) { throw "Cleanmgr exit code $code" }
        Write-RepairLog 'Cleanmgr returned 0; individual handler outcomes are not independently verified.'
    } finally {
        # Leave reserved flags disabled when the invocation returns; a crash may leave them set.
        foreach ($key in $keys) {
            if (Test-Path -LiteralPath $key.PSPath) {
                try { New-ItemProperty -LiteralPath $key.PSPath -Name $flag -PropertyType DWord -Value 0 -Force | Out-Null }
                catch { Write-RepairLog "Could not reset cleanup flag: $($key.PSChildName)" }
            }
        }
    }
}
