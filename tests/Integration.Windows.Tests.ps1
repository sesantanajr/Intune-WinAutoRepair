#requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.5.0'; MaximumVersion = '5.99.99' }
<#
    End-to-end tests of WinAutoRepair on a real Windows machine (GitHub Actions windows-2025, build 26100,
    the same servicing base as Windows 11 24H2). Everything that matters runs in the SYSTEM context:
    the service itself, policy changes to the protected key, and the Intune-style uninstall.

      1. MSI: build gate (26100+), silent install, SYSTEM service, delayed start, recovery, English-only ADMX
      2. Policy: live reload (RegNotifyChangeKeyValue) and a burst of rapid changes
      3. Disk cleanup as SYSTEM across user profiles: temp, browser caches, crash dumps, WER, recycle bin,
         thumbnails; recent files, files in use, data behind a junction and browser data outside caches survive
      4. Audit mode changes nothing
      5. Real repair: a WRP-protected file is corrupted, the cycle is interrupted during DISM (the Job Object must
         end the tool tree), resumes after the service restarts, and SFC really restores the original file
      6. Single-cycle guarantee with a console run and a service trigger at the same time
      7. Self-update 1.1.0 -> 1.1.1 from a local source, with a tampered package rejected first
      8. Uninstall protection: blocked without or with a wrong password (password never in the MSI log),
         protected registry key, and the Intune uninstall script run as SYSTEM with the password
#>

BeforeAll {
    $Root = Split-Path -Parent $PSScriptRoot
    $DistDir = Join-Path $Root 'dist'
    $NextDir = Join-Path $Root 'dist-next'
    $MsiPath = Join-Path $DistDir 'WinAutoRepair.msi'
    $ExePath = Join-Path $env:ProgramFiles 'WinAutoRepair\WinAutoRepair.exe'
    $PolicyKey = 'HKLM:\SOFTWARE\Policies\WinAutoRepair'
    $StateKey = 'HKLM:\SOFTWARE\WinAutoRepair'
    $LogDir = Join-Path $env:ProgramData 'Microsoft\IntuneManagementExtension\Logs'
    $LogFile = Join-Path $LogDir 'WinAutoRepair.log'
    $Work = Join-Path $env:RUNNER_TEMP 'war-it'
    $null = New-Item -ItemType Directory -Path $Work -Force
    $UpgradeCode = '{7E6A94D8-4C3B-49A2-9E15-8D2B1F54C201}'
    $CiPassword = 'War-CI-Pass#1'

    function Set-Pol {
        param([string]$Sub, [string]$Name, $Value, [string]$Type = 'DWord')
        $p = if ($Sub) { Join-Path $PolicyKey $Sub } else { $PolicyKey }
        if (-not (Test-Path $p)) { $null = New-Item -Path $p -Force }
        $null = New-ItemProperty -Path $p -Name $Name -Value $Value -PropertyType $Type -Force
    }

    function Get-St {
        param([string]$Name)
        (Get-ItemProperty -Path $StateKey -ErrorAction SilentlyContinue).$Name
    }

    function Wait-Condition {
        param([scriptblock]$Predicate, [int]$TimeoutSeconds = 30)
        $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
        while ((Get-Date) -lt $deadline) {
            if (& $Predicate) { return $true }
            Start-Sleep -Milliseconds 500
        }
        return $false
    }

    function Wait-RunEnd {
        param([string]$PreviousEnd, [int]$TimeoutMinutes = 60)
        $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
        while ((Get-Date) -lt $deadline) {
            Start-Sleep -Seconds 5
            $end = Get-St 'LastRunEndUtc'
            if ($end -and $end -ne $PreviousEnd -and (Get-St 'RunState') -eq 'Idle') { return $true }
        }
        return $false
    }

    function Start-OnDemand {
        param([int]$Scope, [string]$Token, [int]$Bypass = 1)
        Set-Pol 'OnDemand' 'Enabled' 1
        Set-Pol 'OnDemand' 'Scope' $Scope
        Set-Pol 'OnDemand' 'BypassSafeguards' $Bypass
        Set-Pol 'OnDemand' 'RunToken' $Token 'String'
    }

    function Get-LogText {
        if (Test-Path $LogFile) {
            $fs = [IO.File]::Open($LogFile, 'Open', 'Read', 'ReadWrite')
            try { (New-Object IO.StreamReader($fs, [Text.Encoding]::UTF8)).ReadToEnd() } finally { $fs.Dispose() }
        } else { '' }
    }

    # Runs a script block as NT AUTHORITY\SYSTEM through a one-shot scheduled task; returns output and exit code.
    function Invoke-AsSystem {
        param([string]$Script, [int]$TimeoutSeconds = 600)
        $id = [guid]::NewGuid().ToString('N')
        $out = Join-Path $env:ProgramData "war-sys-$id.txt"
        $wrapped = @"
`$ErrorActionPreference = 'Continue'
`$rc = 0
try {
    & { $Script } *>&1 | Out-File -FilePath '$out' -Encoding utf8
    if (`$LASTEXITCODE) { `$rc = `$LASTEXITCODE }
} catch { `$_ | Out-String | Out-File -FilePath '$out' -Append -Encoding utf8; `$rc = 99 }
Set-Content -Path '$out.rc' -Value `$rc -Encoding ascii
"@
        $enc = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($wrapped))
        $task = "WAR-IT-$id"
        $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand $enc"
        $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
        $null = Register-ScheduledTask -TaskName $task -Action $action -Principal $principal -Force
        try {
            Start-ScheduledTask -TaskName $task
            $ok = Wait-Condition -TimeoutSeconds $TimeoutSeconds -Predicate { Test-Path "$out.rc" }
            if (-not $ok) { throw "SYSTEM task $task timed out." }
            [pscustomobject]@{
                ExitCode = [int](Get-Content "$out.rc" -Raw).Trim()
                Output   = if (Test-Path $out) { Get-Content $out -Raw } else { '' }
            }
        }
        finally {
            Unregister-ScheduledTask -TaskName $task -Confirm:$false -ErrorAction SilentlyContinue
            Remove-Item "$out", "$out.rc" -Force -ErrorAction SilentlyContinue
        }
    }

    function New-AgedFile {
        param([string]$Path, [int]$Bytes = 4096, [int]$AgeDays = 10)
        $null = New-Item -ItemType Directory -Path (Split-Path $Path) -Force
        [IO.File]::WriteAllBytes($Path, (New-Object byte[] $Bytes))
        $t = (Get-Date).AddDays(-$AgeDays)
        $i = Get-Item -LiteralPath $Path -Force
        $i.CreationTime = $t; $i.LastWriteTime = $t; $i.LastAccessTime = $t
        $Path
    }

    function Get-InstalledProductCode {
        $installer = New-Object -ComObject WindowsInstaller.Installer
        @($installer.RelatedProducts($UpgradeCode)) | Select-Object -First 1
    }

    function Invoke-Msiexec {
        param([string]$Arguments)
        (Start-Process -FilePath "$env:SystemRoot\System32\msiexec.exe" -ArgumentList $Arguments -Wait -PassThru -WindowStyle Hidden).ExitCode
    }

    $null = Invoke-AsSystem "Remove-Item -Path '$PolicyKey' -Recurse -Force -ErrorAction SilentlyContinue"
}

AfterAll {
    $null = Invoke-AsSystem "Remove-Item -Path '$PolicyKey' -Recurse -Force -ErrorAction SilentlyContinue"
}

Describe 'MSI package and installation' {
    It 'Ships the MSI, Intune package, English-only ADMX, update manifest and checksums' {
        Test-Path -LiteralPath $MsiPath | Should -BeTrue
        Test-Path -LiteralPath (Join-Path $DistDir 'WinAutoRepair.intunewin') | Should -BeTrue
        Test-Path -LiteralPath (Join-Path $DistDir 'SHA256SUMS.txt') | Should -BeTrue
        $zip = Join-Path $DistDir 'WinAutoRepair-ADMX.zip'
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $entries = [IO.Compression.ZipFile]::OpenRead($zip).Entries.FullName -replace '\\', '/'
        $entries | Should -Contain 'WinAutoRepair.admx'
        $entries | Should -Contain 'en-US/WinAutoRepair.adml'
        ($entries | Where-Object { $_ -match 'pt-BR' }) | Should -BeNullOrEmpty
        $manifest = Get-Content -LiteralPath (Join-Path $DistDir 'WinAutoRepair-update.json') -Raw | ConvertFrom-Json
        $manifest.sha256 | Should -Be ((Get-FileHash -LiteralPath $MsiPath -Algorithm SHA256).Hash.ToLowerInvariant())
    }

    It 'Blocks Windows builds older than 26100 and protects the uninstall with a hidden SYSTEM custom action' {
        $installer = New-Object -ComObject WindowsInstaller.Installer
        $db = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, [object[]]@([string]$MsiPath, [int]0))
        $read = {
            param([string]$sql)
            $view = $db.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $db, [object[]]@([string]$sql))
            $null = $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, @())
            $rows = @()
            while ($rec = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, @())) {
                $rows += $rec.GetType().InvokeMember('StringData', 'GetProperty', $null, $rec, [object[]]@([int]1)) + '|' + $rec.GetType().InvokeMember('StringData', 'GetProperty', $null, $rec, [object[]]@([int]2))
            }
            $rows
        }
        (& $read 'SELECT Condition, Description FROM LaunchCondition') -join "`n" | Should -Match 'WINDOWS_BUILD >= 26100'
        (& $read "SELECT Action, Type FROM CustomAction WHERE Action = 'CA_UninstallCheck'") | Should -Not -BeNullOrEmpty
        (& $read "SELECT Property, Value FROM Property WHERE Property = 'MsiHiddenProperties'") -join '' | Should -Match 'UNINSTALL_PASSWORD'
        [Runtime.InteropServices.Marshal]::ReleaseComObject($db) | Out-Null
    }

    It 'Installs silently and starts the SYSTEM service (delayed start, automatic recovery)' {
        [int](Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion').CurrentBuildNumber | Should -BeGreaterOrEqual 26100
        $log = Join-Path $env:RUNNER_TEMP 'msi-install.log'
        $rc = Invoke-Msiexec "/i `"$MsiPath`" /qn /norestart INSTALL_LOCAL_ADMX=1 /l*v `"$log`""
        if ($rc -ne 0) { Get-Content $log -Tail 60 | ForEach-Object { Write-Host "    [MSI] $_" } }
        $rc | Should -Be 0

        Test-Path -LiteralPath $ExePath | Should -BeTrue
        (Get-Item $ExePath).VersionInfo.FileVersion | Should -Be '1.1.0.0'
        Test-Path 'C:\Windows\PolicyDefinitions\en-US\WinAutoRepair.adml' | Should -BeTrue
        Test-Path 'C:\Windows\PolicyDefinitions\pt-BR\WinAutoRepair.adml' | Should -BeFalse
        (Get-Service WinAutoRepair).Status | Should -Be 'Running'
        (Get-CimInstance Win32_Service -Filter "Name='WinAutoRepair'").StartName | Should -Match 'LocalSystem'
        (& sc.exe qfailure WinAutoRepair | Out-String) | Should -Match 'RESTART'
        (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\WinAutoRepair').DelayedAutostart | Should -Be 1
        (& $ExePath version | Out-String).Trim() | Should -Be '1.1.0'
    }
}

Describe 'Policy reload' {
    It 'Applies ADMX changes within seconds without a policy sync' {
        $prev = Get-St 'LastPolicySyncUtc'
        Start-Sleep -Seconds 1
        Set-Pol '' 'Enabled' 1
        Set-Pol '' 'OperationMode' 1
        Set-Pol '' 'VerboseLogging' 1
        Set-Pol 'Schedule' 'Configured' 1
        Set-Pol 'Schedule' 'Frequency' 5
        Set-Pol 'Schedule' 'Hour' 3
        Set-Pol 'Schedule' 'Minute' 0
        foreach ($d in 'Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Friday', 'Saturday') { Set-Pol 'Schedule' $d 0 }
        Set-Pol 'Schedule' 'Thursday' 1
        Set-Pol 'Schedule' 'MonthlyWeekOrdinal' 5
        Set-Pol 'Schedule' 'RandomJitterMinutes' 0
        Wait-Condition -TimeoutSeconds 15 -Predicate { (Get-St 'PolicyEnabled') -eq 1 -and (Get-St 'LastPolicySyncUtc') -ne $prev } | Should -BeTrue
        Get-LogText | Should -Match 'Policy applied \(maintenance enabled, mode Full'
        $st = (& $ExePath status --json | Out-String) | ConvertFrom-Json
        $st.schedule | Should -Be 'Monthly (last Thu) at 03:00'
    }

    It 'Survives a burst of 40 policy changes and settles on the last one' {
        1..40 | ForEach-Object {
            Set-Pol '' 'Enabled' ($_ % 2)
            Set-Pol '' 'OperationMode' (($_ % 4) + 1)
        }
        Set-Pol '' 'Enabled' 0
        Set-Pol '' 'OperationMode' 3
        Wait-Condition -TimeoutSeconds 20 -Predicate { (Get-St 'PolicyEnabled') -eq 0 } | Should -BeTrue
        Start-Sleep -Seconds 3
        (Get-Service WinAutoRepair).Status | Should -Be 'Running'
        $pol = (& $ExePath policy --json | Out-String) | ConvertFrom-Json
        $pol.agent.enabled | Should -BeFalse
        $pol.agent.operationMode | Should -Be 'CleanupOnly'
        Get-LogText | Should -Not -Match 'Unhandled error'
        (Get-St 'LastRunEndUtc') | Should -BeNullOrEmpty  # standby: nothing ran
    }
}

Describe 'Disk cleanup as SYSTEM across user profiles' {
    BeforeAll {
        # A second local user with a real profile (ProfileList + folder), like a shared device
        $user = 'wartest'
        Get-LocalUser -Name $user -ErrorAction SilentlyContinue | Remove-LocalUser
        $null = New-LocalUser -Name $user -NoPassword -AccountNeverExpires
        $sid = (Get-LocalUser -Name $user).SID.Value
        Add-Type -Namespace WarIt -Name UserEnv -MemberDefinition '[DllImport("userenv.dll", CharSet = CharSet.Unicode)] public static extern int CreateProfile(string sid, string name, System.Text.StringBuilder path, uint size);'
        $sb = New-Object Text.StringBuilder 260
        $hr = [WarIt.UserEnv]::CreateProfile($sid, $user, $sb, 260)
        $UserProfile = if ($hr -eq 0) { $sb.ToString() } else { (Get-CimInstance Win32_UserProfile | Where-Object SID -eq $sid).LocalPath }
        $L = Join-Path $UserProfile 'AppData\Local'

        $Precious = New-AgedFile 'C:\WarPrecious\keep-me.docx'
        $Old = @{
            UserTemp     = New-AgedFile "$L\Temp\setup-leftover.tmp" 200000
            UserTempDeep = New-AgedFile "$L\Temp\pkg\sub\data.bin" 300000
            WinTemp      = New-AgedFile "$env:SystemRoot\Temp\war-old.log" 100000
            Edge         = New-AgedFile "$L\Microsoft\Edge\User Data\Default\Cache\Cache_Data\f_00a1b2" 500000
            ChromeCode   = New-AgedFile "$L\Google\Chrome\User Data\Profile 1\Code Cache\js\index" 250000
            Firefox      = New-AgedFile "$L\Mozilla\Firefox\Profiles\ab12.default-release\cache2\entries\0F1E" 250000
            INetCache    = New-AgedFile "$L\Microsoft\Windows\INetCache\IE\war.dat" 50000
            CrashDump    = New-AgedFile "$L\CrashDumps\app.exe.1234.dmp" 800000
            Wer          = New-AgedFile "$env:ProgramData\Microsoft\Windows\WER\ReportArchive\AppCrash_war_1\Report.wer" 20000
            Thumbs       = New-AgedFile "$L\Microsoft\Windows\Explorer\thumbcache_256.db" 400000 0
            Shader       = New-AgedFile "$L\D3DSCache\a1\shader.bin" 150000
        }
        $Keep = @{
            Recent    = New-AgedFile "$L\Temp\in-progress-download.part" 1000 0
            Bookmarks = New-AgedFile "$L\Microsoft\Edge\User Data\Default\Bookmarks" 1000
            Cookies   = New-AgedFile "$L\Google\Chrome\User Data\Profile 1\Network\Cookies" 1000
            Locked    = New-AgedFile "$L\Temp\locked.tmp" 1000
        }
        $null = & cmd.exe /c mklink /J "$L\Temp\junction-to-precious" 'C:\WarPrecious'

        # Recycle Bin of that user: one item deleted 40 days ago, one deleted today
        $bin = "C:\`$Recycle.Bin\$sid"
        $OldI = New-AgedFile "$bin\`$IWAR001.txt" 544 40
        $OldR = New-AgedFile "$bin\`$RWAR001.txt" 700000 40
        $NewI = New-AgedFile "$bin\`$IWAR002.txt" 544 0
        $NewR = New-AgedFile "$bin\`$RWAR002.txt" 1000 0

        $LockHandle = [IO.File]::Open($Keep.Locked, 'Open', 'Read', 'None')
    }

    AfterAll {
        if ($LockHandle) { $LockHandle.Dispose() }
    }

    It 'Audit mode estimates the space but deletes nothing' -Tag 'Audit' {
        $prevEnd = Get-St 'LastRunEndUtc'
        Start-OnDemand -Scope 4 -Token 'ci-audit-1'
        Wait-RunEnd -PreviousEnd $prevEnd -TimeoutMinutes 60 | Should -BeTrue
        $summary = Get-St 'LastRunSummary'
        Write-Host "    Summary: $summary"
        $summary | Should -Match 'Disk cleanup estimate'
        $summary | Should -Match 'DISM ScanHealth'
        $summary | Should -Match 'SFC /verifyonly'
        foreach ($f in $Old.Values) { Test-Path -LiteralPath $f | Should -BeTrue }
        [long](Get-St 'LastRunFreedBytes') | Should -Be 0
    }

    It 'Cleans every profile, the recycle bin, crash data and caches while maintenance is in standby' {
        $prevEnd = Get-St 'LastRunEndUtc'
        Start-OnDemand -Scope 3 -Token 'ci-cleanup-1'
        Wait-RunEnd -PreviousEnd $prevEnd -TimeoutMinutes 30 | Should -BeTrue
        Get-St 'LastRunReason' | Should -Be 'OnDemand'
        Get-St 'LastRunResult' | Should -BeIn @('Success', 'Warning')
        $summary = Get-St 'LastRunSummary'
        Write-Host "    Summary: $summary"

        foreach ($k in $Old.Keys) { Test-Path -LiteralPath $Old[$k] | Should -BeFalse -Because "$k must be cleaned" }
        Test-Path -LiteralPath (Split-Path $Old.UserTempDeep) | Should -BeFalse -Because 'emptied sub-folders are removed'
        Test-Path -LiteralPath $OldI | Should -BeFalse
        Test-Path -LiteralPath $OldR | Should -BeFalse
        [long](Get-St 'LastRunFreedBytes') | Should -BeGreaterThan 3MB
    }

    It 'Keeps recent files, files in use, browser data outside caches, data behind junctions and new recycle bin items' {
        foreach ($k in $Keep.Keys) { Test-Path -LiteralPath $Keep[$k] | Should -BeTrue -Because "$k must be kept" }
        Test-Path -LiteralPath $Precious | Should -BeTrue
        Test-Path -LiteralPath $NewI | Should -BeTrue
        Test-Path -LiteralPath $NewR | Should -BeTrue
    }

    It 'Drives the Disk Cleanup handlers of the enabled groups only, and writes logs, JSON and events' {
        $vc = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches'
        (Get-ItemProperty "$vc\Temporary Files").StateFlags4242 | Should -Be 2
        (Get-ItemProperty "$vc\Previous Installations" -ErrorAction SilentlyContinue).StateFlags4242 | Should -BeNullOrEmpty
        (Get-ItemProperty "$vc\Device Driver Packages" -ErrorAction SilentlyContinue).StateFlags4242 | Should -BeNullOrEmpty

        $json = Get-Content (Join-Path $LogDir 'WinAutoRepair-Summary.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        $json.schemaVersion | Should -Be '1.0'
        $cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
        $json.osVersion | Should -Be ('{0}.{1}.{2}.{3}' -f $cv.CurrentMajorVersionNumber, $cv.CurrentMinorVersionNumber, $cv.CurrentBuildNumber, $cv.UBR)
        ($json.lastRun.steps | Where-Object stepId -eq 'FileCleanup').detail | Should -Match 'profile'
        Get-LogText | Should -Match 'Disk cleanup \(all profiles\): Freed'
        Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'WinAutoRepair'; Id = 1000, 1001 } -MaxEvents 1 | Should -Not -BeNullOrEmpty
    }
}

Describe 'Real repair with DISM and SFC, interrupted and resumed' {
    BeforeAll {
        $Target = Join-Path $env:SystemRoot 'System32\tree.com'
        $OriginalHash = (Get-FileHash -LiteralPath $Target -Algorithm SHA256).Hash
        $PendingAtStart = (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') -or
                          (Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired')

        # Corrupt a WRP-protected file: break its hard link to the component store and write a modified copy
        $null = & takeown.exe /f $Target /a
        $null = & icacls.exe $Target /grant '*S-1-5-32-544:F'
        $bytes = [IO.File]::ReadAllBytes($Target)
        Remove-Item -LiteralPath $Target -Force
        $bytes[100] = $bytes[100] -bxor 0xFF
        [IO.File]::WriteAllBytes($Target, $bytes + (New-Object byte[] 512))
        $CorruptHash = (Get-FileHash -LiteralPath $Target -Algorithm SHA256).Hash
    }

    It 'Corrupted the protected file for the test' {
        $CorruptHash | Should -Not -Be $OriginalHash
    }

    It 'Ends the DISM process tree when the service stops in the middle of the repair' {
        if ($PendingAtStart) { Set-ItResult -Inconclusive -Because 'the runner image has a restart pending'; return }
        $prevEnd = Get-St 'LastRunEndUtc'
        Start-OnDemand -Scope 2 -Token 'ci-repair-1'
        Wait-Condition -TimeoutSeconds 300 -Predicate { (Get-St 'CurrentStep') -eq 'DISM_RestoreHealth' -and (Get-Process dism -ErrorAction SilentlyContinue) } | Should -BeTrue
        Start-Sleep -Seconds 20

        Stop-Service -Name WinAutoRepair -Force
        Wait-Condition -TimeoutSeconds 30 -Predicate { -not (Get-Process dism, DismHost -ErrorAction SilentlyContinue) } | Should -BeTrue
        Get-St 'RunState' | Should -Be 'Interrupted'
        Get-St 'LastRunEndUtc' | Should -Be $prevEnd
        Get-LogText | Should -Match "Shutdown or restart during 'DISM_RestoreHealth'"
        Write-Host "    CBS RebootPending after the stop: $(Test-Path 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending')"
    }

    It 'Resumes after the service restarts and really repairs Windows' {
        if ($PendingAtStart) { Set-ItResult -Inconclusive -Because 'the runner image has a restart pending'; return }
        $prevEnd = Get-St 'LastRunEndUtc'
        Start-Service -Name WinAutoRepair
        Wait-RunEnd -PreviousEnd $prevEnd -TimeoutMinutes 90 | Should -BeTrue
        $summary = Get-St 'LastRunSummary'
        Write-Host "    Summary: $summary"
        Get-St 'LastRunReason' | Should -Be 'Resume'
        Get-St 'LastRunResult' | Should -BeIn @('Success', 'Warning')
        $summary | Should -Match 'DISM RestoreHealth=Success'
        $summary | Should -Match 'SFC /scannow=\w+/Repaired'
        (Get-FileHash -LiteralPath $Target -Algorithm SHA256).Hash | Should -Be $OriginalHash
        (Get-Content (Join-Path $LogDir 'WinAutoRepair-SFC.log') -Raw) | Should -Match 'tree\.com'
        (Get-Item (Join-Path $LogDir 'WinAutoRepair-DISM.log')).Length | Should -BeGreaterThan 1KB
    }
}

Describe 'One cycle at a time' {
    It 'Defers a service trigger while a console run holds the cycle, then runs it' {
        $prevEnd = Get-St 'LastRunEndUtc'
        # A repair-only run (DISM RestoreHealth + SFC) holds the cycle for minutes, long enough to observe it
        $console = Start-Process -FilePath $ExePath -ArgumentList 'run --repair-only --force' -PassThru -WindowStyle Hidden
        Wait-Condition -TimeoutSeconds 60 -Predicate { (Get-St 'RunState') -eq 'Running' } | Should -BeTrue
        & $ExePath trigger | Out-Null
        $LASTEXITCODE | Should -Be 0
        $console.WaitForExit(1800000) | Should -BeTrue -Because 'a console run must finish on its own'
        $console.ExitCode | Should -Be 0

        Wait-Condition -TimeoutSeconds 1200 -Predicate { (Get-St 'LastRunReason') -eq 'ServiceTrigger' -and (Get-St 'RunState') -eq 'Idle' } | Should -BeTrue
        Get-LogText | Should -Match 'A maintenance cycle is running in another process'
        Get-St 'PendingServiceTrigger' | Should -BeNullOrEmpty
    }

    AfterAll {
        # Never let a stuck console run hold the cycle for the following blocks
        if ($console -and -not $console.HasExited) { Stop-Process -Id $console.Id -Force -ErrorAction SilentlyContinue }
    }
}

Describe 'Agent self-update from a local source' {
    BeforeAll {
        $Good = Join-Path $Work 'upd-good'
        $Bad = Join-Path $Work 'upd-bad'
        foreach ($d in @($Good, $Bad)) {
            Remove-Item -LiteralPath $d -Recurse -Force -ErrorAction SilentlyContinue
            $null = New-Item -ItemType Directory -Path $d -Force
            Copy-Item -LiteralPath (Join-Path $NextDir 'WinAutoRepair.msi') -Destination $d
        }
        Copy-Item -LiteralPath (Join-Path $NextDir 'SHA256SUMS.txt') -Destination $Good
        Set-Content -LiteralPath (Join-Path $Bad 'SHA256SUMS.txt') -Value (('0' * 64) + '  WinAutoRepair.msi') -Encoding ascii
        Set-Pol 'SelfUpdate' 'Enabled' 1
    }

    It 'Rejects a package whose SHA-256 does not match and keeps running' {
        Set-Pol 'SelfUpdate' 'Source' $Bad 'String'
        $raw = & $ExePath update --check --json | Out-String
        $LASTEXITCODE | Should -Be 1
        ($raw | ConvertFrom-Json).detail | Should -Match 'SHA-256'
        (Get-Service WinAutoRepair).Status | Should -Be 'Running'
    }

    It 'Finds 1.1.1, installs it silently from the SYSTEM service and confirms it after the restart' {
        Set-Pol 'SelfUpdate' 'Source' $Good 'String'
        $raw = & $ExePath update --check --json | Out-String
        $LASTEXITCODE | Should -Be 10
        ($raw | ConvertFrom-Json).availableVersion | Should -Be '1.1.1'

        & $ExePath update --now | Out-Null
        Wait-Condition -TimeoutSeconds 600 -Predicate {
            (Test-Path $ExePath) -and (Get-Item $ExePath).VersionInfo.FileVersion -eq '1.1.1.0' -and
            (Get-Service WinAutoRepair -ErrorAction SilentlyContinue).Status -eq 'Running' -and
            (Get-St 'SelfUpdateLastResult') -eq 'Updated'
        } | Should -BeTrue
        (& $ExePath version | Out-String).Trim() | Should -Be '1.1.1'
        Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'WinAutoRepair'; Id = 1031 } -MaxEvents 1 | Should -Not -BeNullOrEmpty
        # The service restarts inside the msiexec transaction: wait for Windows Installer to register the new product
        Wait-Condition -TimeoutSeconds 180 -Predicate { @((New-Object -ComObject WindowsInstaller.Installer).RelatedProducts($UpgradeCode)).Count -eq 1 } | Should -BeTrue
    }
}

Describe 'Uninstall protection' {
    BeforeAll {
        $hash = 'sha256:' + (-join ([Security.Cryptography.SHA256]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes($CiPassword)) | ForEach-Object { $_.ToString('x2') }))
        $r = Invoke-AsSystem @"
`$k = '$PolicyKey\UninstallProtection'
New-Item -Path `$k -Force | Out-Null
New-ItemProperty -Path `$k -Name Enabled -Value 1 -PropertyType DWord -Force | Out-Null
New-ItemProperty -Path `$k -Name Password -Value '$hash' -PropertyType String -Force | Out-Null
'ok'
"@
        $r.Output | Should -Match 'ok'
        $ProductCode = Get-InstalledProductCode
    }

    It 'Restricts the policy key to SYSTEM (full) and Administrators (read only)' {
        Wait-Condition -TimeoutSeconds 60 -Predicate {
            $acl = Get-Acl "$PolicyKey\UninstallProtection"
            $acl.AreAccessRulesProtected -and -not ($acl.Access | Where-Object { $_.IdentityReference -match 'Users|Everyone|Authenticated' })
        } | Should -BeTrue
        { Set-ItemProperty -Path "$PolicyKey\UninstallProtection" -Name Enabled -Value 0 -ErrorAction Stop } | Should -Throw
        ((& $ExePath status --json | Out-String) | ConvertFrom-Json).uninstallProtection | Should -BeTrue
        (& $ExePath policy --json | Out-String) | Should -Not -Match '[0-9a-f]{64}'
    }

    It 'Blocks msiexec /x without a password and with a wrong one, never logging the password' {
        $log1 = Join-Path $Work 'uninstall-nopass.log'
        Invoke-Msiexec "/x $ProductCode /qn /norestart /l*v `"$log1`"" | Should -Be 1603
        $log2 = Join-Path $Work 'uninstall-wrong.log'
        Invoke-Msiexec "/x $ProductCode /qn /norestart UNINSTALL_PASSWORD=`"Wrong-Pass-777`" /l*v `"$log2`"" | Should -Be 1603

        (Get-Service WinAutoRepair).Status | Should -Be 'Running'
        Test-Path $ExePath | Should -BeTrue
        (Get-Content $log2 -Raw) | Should -Not -Match 'Wrong-Pass-777'
        (Get-Content $log2 -Raw) | Should -Match 'CA_UninstallCheck'
        @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'WinAutoRepair'; Id = 1022 } -MaxEvents 5).Count | Should -BeGreaterOrEqual 2
    }

    It 'Removes the agent with the Intune uninstall script and the password, running as SYSTEM' {
        $script = Join-Path $Root 'Intune\Win32App\Uninstall-WinAutoRepair.ps1'
        $logs = Join-Path $Work 'uninstall-intune'
        $r = Invoke-AsSystem "& powershell.exe -NoProfile -ExecutionPolicy Bypass -File '$script' -Password '$CiPassword' -LogDirectory '$logs'"
        Write-Host "    [UNINSTALL] $($r.Output)"
        $r.ExitCode | Should -Be 0
        $r.Output | Should -Not -Match ([regex]::Escape($CiPassword))
        foreach ($f in Get-ChildItem $logs -Filter *.log) { (Get-Content $f.FullName -Raw) | Should -Not -Match ([regex]::Escape($CiPassword)) }

        Get-Service WinAutoRepair -ErrorAction SilentlyContinue | Should -BeNullOrEmpty
        Test-Path (Split-Path $ExePath) | Should -BeFalse
        Test-Path $StateKey | Should -BeFalse
        Test-Path (Join-Path $env:ProgramData 'WinAutoRepair') | Should -BeFalse
        (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\Temporary Files').StateFlags4242 | Should -BeNullOrEmpty
        Test-Path $LogFile | Should -BeTrue -Because 'the Intune logs folder is kept'
        # The event source is unregistered by the uninstall: query by XPath, which does not resolve the provider
        Get-WinEvent -LogName Application -FilterXPath "*[System[Provider[@Name='WinAutoRepair'] and EventID=1023]]" -MaxEvents 1 | Should -Not -BeNullOrEmpty
    }
}
