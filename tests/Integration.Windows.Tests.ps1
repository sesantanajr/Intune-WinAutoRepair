#requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.5.0'; MaximumVersion = '5.99.99' }
<#
    End-to-end tests of WinAutoRepair on a real Windows machine (GitHub Actions windows-2025, build 26100,
    the same servicing base as Windows 11 24H2, and Windows 11 on Arm). Everything that matters runs in the SYSTEM
    context: the service itself, policy changes to the protected key, and the Intune-style uninstall.

      1. Upgrade: a device with the published 1.1.0 updates itself to this version and keeps its state
      2. MSI: build gate (26100+), silent install, SYSTEM service, delayed start, recovery, English-only ADMX,
         and an idle service that uses next to nothing
      3. Policy: live reload (RegNotifyChangeKeyValue) and a burst of rapid changes
      4. Disk cleanup as SYSTEM across user profiles: temp, browser caches, crash dumps, WER, recycle bin,
         thumbnails, long paths; recent files, files in use, excluded folders, data behind a junction and browser
         data outside caches survive
      5. Audit mode changes nothing
      6. A run waits for the user, and a cleanup starts when the drive is short of space
      7. Real repair: a WRP-protected file is corrupted, the cycle is interrupted during DISM (the Job Object must
         end the tool tree), resumes after the service restarts, and SFC really restores the original file
      8. Single-cycle guarantee with a console run and a service trigger at the same time
      9. Self-update to the next version from a local source, with a tampered package rejected first
     10. Uninstall protection: blocked without or with a wrong password (password never in the MSI log),
         protected registry key, and the Intune uninstall script run as SYSTEM with the password
#>

BeforeAll {
    $Root = Split-Path -Parent $PSScriptRoot
    $DistDir = Join-Path $Root 'dist'
    $NextDir = Join-Path $Root 'dist-next'
    $PrevDir = Join-Path $Root 'dist-prev'
    $Version = [regex]::Match((Get-Content -LiteralPath (Join-Path $Root 'Directory.Build.props') -Raw), '<WarVersion>([^<]+)</WarVersion>').Groups[1].Value
    $NextVersion = (Get-Content -LiteralPath (Join-Path $NextDir 'WinAutoRepair-update.json') -Raw | ConvertFrom-Json).version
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

    function Get-RunHistory {
        $runs = (& $ExePath history --json | Out-String) | ConvertFrom-Json
        $runs # one by one: Windows PowerShell passes a converted JSON array on as a single object
    }

    function Get-AgentProcess {
        Get-Process -Id (Get-CimInstance Win32_Service -Filter "Name='WinAutoRepair'").ProcessId
    }

    # The processor type that a process really runs as: 0x8664 is x64 (also when Windows on Arm emulates it), 0xAA64 is Arm64
    Add-Type -Namespace WarIt -Name Machine -MemberDefinition @'
[StructLayout(LayoutKind.Sequential)]
public struct PROCESS_MACHINE_INFORMATION { public ushort ProcessMachine; public ushort Res0; public uint MachineAttributes; }
[DllImport("kernel32.dll", SetLastError = true)]
public static extern bool GetProcessInformation(IntPtr process, int informationClass, out PROCESS_MACHINE_INFORMATION information, int size);
[DllImport("kernel32.dll", SetLastError = true)]
public static extern bool IsWow64Process2(IntPtr process, out ushort processMachine, out ushort nativeMachine);
'@

    function Get-ProcessMachine {
        param([System.Diagnostics.Process]$Process)
        $info = New-Object 'WarIt.Machine+PROCESS_MACHINE_INFORMATION'
        if (-not [WarIt.Machine]::GetProcessInformation($Process.Handle, 9, [ref]$info, 8)) {
            throw "GetProcessInformation failed with error $([System.Runtime.InteropServices.Marshal]::GetLastWin32Error())."
        }
        [int]$info.ProcessMachine
    }

    # The processor type of Windows itself
    function Get-NativeMachine {
        [uint16]$own = 0
        [uint16]$native = 0
        if (-not [WarIt.Machine]::IsWow64Process2((Get-Process -Id $PID).Handle, [ref]$own, [ref]$native)) {
            throw "IsWow64Process2 failed with error $([System.Runtime.InteropServices.Marshal]::GetLastWin32Error())."
        }
        [int]$native
    }

    # CPU time that the service uses during the next seconds, in milliseconds
    function Measure-AgentCpu {
        param([int]$Seconds = 30)
        $p = Get-AgentProcess
        $before = $p.TotalProcessorTime
        Start-Sleep -Seconds $Seconds
        $p.Refresh()
        [int]($p.TotalProcessorTime - $before).TotalMilliseconds
    }

    # A result that is also visible as an annotation of the CI run
    function Write-Result {
        param([string]$Title, [string]$Text)
        Write-Host "::notice title=$Title::$Text"
    }

    # A folder with an MSI and its checksums, as an update source
    function New-UpdateSource {
        param([string]$Name, [string]$From)
        $folder = Join-Path $Work $Name
        Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
        $null = New-Item -ItemType Directory -Path $folder -Force
        Copy-Item -LiteralPath (Join-Path $From 'WinAutoRepair.msi'), (Join-Path $From 'SHA256SUMS.txt') -Destination $folder
        $folder
    }

    function Wait-UpdatedTo {
        param([string]$To)
        Wait-Condition -TimeoutSeconds 600 -Predicate {
            (Test-Path $ExePath) -and (Get-Item $ExePath).VersionInfo.FileVersion -eq "$To.0" -and
            (Get-Service WinAutoRepair -ErrorAction SilentlyContinue).Status -eq 'Running' -and
            (Get-St 'SelfUpdateLastResult') -eq 'Updated'
        } | Should -BeTrue
        # The service restarts inside the msiexec transaction: wait for Windows Installer to register the new product
        Wait-Condition -TimeoutSeconds 180 -Predicate { @((New-Object -ComObject WindowsInstaller.Installer).RelatedProducts($UpgradeCode)).Count -eq 1 } | Should -BeTrue
    }

    function Set-MonthlySchedule {
        Set-Pol 'Schedule' 'Configured' 1
        Set-Pol 'Schedule' 'Frequency' 5
        Set-Pol 'Schedule' 'Hour' 3
        Set-Pol 'Schedule' 'Minute' 0
        foreach ($d in 'Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Friday', 'Saturday') { Set-Pol 'Schedule' $d 0 }
        Set-Pol 'Schedule' 'Thursday' 1
        Set-Pol 'Schedule' 'MonthlyWeekOrdinal' 5
        Set-Pol 'Schedule' 'RandomJitterMinutes' 0
    }

    function Clear-Policy {
        $null = Invoke-AsSystem "Remove-Item -Path '$PolicyKey' -Recurse -Force -ErrorAction SilentlyContinue"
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

    Clear-Policy
}

AfterAll {
    Clear-Policy
}

Describe 'Upgrade of a device that runs the published version' {
    It 'Lets the service of that version update itself to this one, and keeps its state' {
        Invoke-Msiexec "/i `"$(Join-Path $PrevDir 'WinAutoRepair.msi')`" /qn /norestart INSTALL_LOCAL_ADMX=1" | Should -Be 0
        [version]((& $ExePath version | Out-String).Trim()) | Should -BeLessThan ([version]$Version)
        Set-Pol '' 'Enabled' 1
        Set-MonthlySchedule
        Wait-Condition -TimeoutSeconds 60 -Predicate { (Get-St 'PolicyEnabled') -eq 1 -and (Get-St 'LastCoveredOccurrenceUtc') } | Should -BeTrue
        Start-Sleep -Seconds 40
        $p = Get-AgentProcess
        Write-Result 'Published version at rest' "CPU $(Measure-AgentCpu 60) ms per minute, private memory $([math]::Round($p.PrivateMemorySize64 / 1MB, 1)) MB"
        $before = 'FirstStartUtc', 'LastCoveredOccurrenceUtc', 'ScheduleFingerprint' | ForEach-Object { Get-St $_ }
        $before | Should -Not -Contain $null

        Set-Pol 'SelfUpdate' 'Enabled' 1
        Set-Pol 'SelfUpdate' 'Source' (New-UpdateSource 'upd-upgrade' $DistDir) 'String'
        & $ExePath update --now | Out-Null
        Wait-UpdatedTo $Version

        ('FirstStartUtc', 'LastCoveredOccurrenceUtc', 'ScheduleFingerprint' | ForEach-Object { Get-St $_ }) | Should -Be $before
        (Get-FileHash 'C:\Windows\PolicyDefinitions\WinAutoRepair.admx').Hash | Should -Be (Get-FileHash (Join-Path $Root 'ADMX\WinAutoRepair.admx')).Hash
        Start-Sleep -Seconds 45
        Get-St 'LastRunEndUtc' | Should -BeNullOrEmpty -Because 'an update never starts a run'
    }

    It 'Uninstalls without a password when the protection is not configured, and leaves no state' {
        Clear-Policy
        Invoke-Msiexec "/x $(Get-InstalledProductCode) /qn /norestart" | Should -Be 0
        Get-Service WinAutoRepair -ErrorAction SilentlyContinue | Should -BeNullOrEmpty
        Test-Path $StateKey | Should -BeFalse
        Test-Path (Split-Path $ExePath) | Should -BeFalse
    }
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
        (Get-Item $ExePath).VersionInfo.FileVersion | Should -Be "$Version.0"
        Test-Path 'C:\Windows\PolicyDefinitions\en-US\WinAutoRepair.adml' | Should -BeTrue
        Test-Path 'C:\Windows\PolicyDefinitions\pt-BR\WinAutoRepair.adml' | Should -BeFalse
        (Get-Service WinAutoRepair).Status | Should -Be 'Running'
        (Get-CimInstance Win32_Service -Filter "Name='WinAutoRepair'").StartName | Should -Match 'LocalSystem'
        (& sc.exe qfailure WinAutoRepair | Out-String) | Should -Match 'RESTART'
        (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\WinAutoRepair').DelayedAutostart | Should -Be 1
        (& $ExePath version | Out-String).Trim() | Should -Be $Version
    }

    It 'Rests while it has nothing to do' {
        Wait-Condition -TimeoutSeconds 60 -Predicate { Get-St 'FirstStartUtc' } | Should -BeTrue
        Start-Sleep -Seconds 40
        $cpu = Measure-AgentCpu 60
        $p = Get-AgentProcess
        Write-Result 'This version at rest' "CPU $cpu ms per minute, private memory $([math]::Round($p.PrivateMemorySize64 / 1MB, 1)) MB, working set $([math]::Round($p.WorkingSet64 / 1MB, 1)) MB, $($p.Threads.Count) threads"
        $cpu | Should -BeLessThan 1000
    }

    It 'Runs natively on the processor of the device, not emulated' {
        $machine = Get-ProcessMachine (Get-AgentProcess)
        $native = Get-NativeMachine
        Write-Result 'Processor type of the service' ('0x{0:X4} on Windows for 0x{1:X4} (0x8664 is x64, 0xAA64 is Arm64)' -f $machine, $native)
        $machine | Should -Be $native
    }
}

Describe 'Policy reload' {
    It 'Applies ADMX changes within seconds without a policy sync' {
        $prev = Get-St 'LastPolicySyncUtc'
        Start-Sleep -Seconds 1
        Set-Pol '' 'Enabled' 1
        Set-Pol '' 'OperationMode' 1
        Set-Pol '' 'VerboseLogging' 1
        Set-MonthlySchedule
        # Ten quiet seconds after the last change: a policy that is still being written is never applied by halves
        Wait-Condition -TimeoutSeconds 45 -Predicate { (Get-St 'PolicyEnabled') -eq 1 -and (Get-St 'LastPolicySyncUtc') -ne $prev } | Should -BeTrue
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
        Wait-Condition -TimeoutSeconds 45 -Predicate { (Get-St 'PolicyEnabled') -eq 0 } | Should -BeTrue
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
        # Folders are removed only when they are old themselves
        foreach ($d in (Split-Path $Old.UserTempDeep), (Split-Path (Split-Path $Old.UserTempDeep))) {
            $i = Get-Item -LiteralPath $d; $i.CreationTime = $i.LastWriteTime = (Get-Date).AddDays(-10)
        }
        # A file whose path is longer than 260 characters: made in a short place, then its folder moves
        $LongParent = "$L\Temp\war-long-$('p' * 60)"
        $null = New-AgedFile "C:\WarLong\$('a' * 80)\$('b' * 80)\deep.tmp" 120000
        Move-Item -LiteralPath 'C:\WarLong' -Destination $LongParent
        $NewFolder = (New-Item -ItemType Directory -Path "$L\Temp\new-folder-of-an-installer" -Force).FullName
        Set-Pol 'Cleanup' 'Configured' 1
        Set-Pol 'Cleanup' 'ExcludedPaths' '%LOCALAPPDATA%\Temp\Vendor App;%ProgramData%\Microsoft\Windows\WER\ReportArchive\Keep_*' 'String'
        $Keep = @{
            Recent      = New-AgedFile "$L\Temp\in-progress-download.part" 1000 0
            Bookmarks   = New-AgedFile "$L\Microsoft\Edge\User Data\Default\Bookmarks" 1000
            Cookies     = New-AgedFile "$L\Google\Chrome\User Data\Profile 1\Network\Cookies" 1000
            Locked      = New-AgedFile "$L\Temp\locked.tmp" 1000
            Excluded    = New-AgedFile "$L\Temp\Vendor App\license.dat" 1000
            ExcludedWer = New-AgedFile "$env:ProgramData\Microsoft\Windows\WER\ReportArchive\Keep_war\Report.wer" 1000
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
        Test-Path -LiteralPath (Split-Path $Old.UserTempDeep) | Should -BeFalse -Because 'emptied old sub-folders are removed'
        Move-Item -LiteralPath $LongParent -Destination 'C:\WarLong'
        @(Get-ChildItem -LiteralPath 'C:\WarLong' -Recurse -File).Count | Should -Be 0 -Because 'long paths are cleaned too'
        Test-Path -LiteralPath $OldI | Should -BeFalse
        Test-Path -LiteralPath $OldR | Should -BeFalse
        [long](Get-St 'LastRunFreedBytes') | Should -BeGreaterThan 3MB
    }

    It 'Keeps recent files, files in use, browser data outside caches, data behind junctions and new recycle bin items' {
        foreach ($k in $Keep.Keys) { Test-Path -LiteralPath $Keep[$k] | Should -BeTrue -Because "$k must be kept" }
        Test-Path -LiteralPath $Precious | Should -BeTrue
        Test-Path -LiteralPath $NewI | Should -BeTrue
        Test-Path -LiteralPath $NewR | Should -BeTrue
        Test-Path -LiteralPath $NewFolder | Should -BeTrue
    }

    It 'Drives the Disk Cleanup handlers of the enabled groups only, and writes logs, JSON and events' {
        $vc = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches'
        (Get-ItemProperty "$vc\Temporary Files").StateFlags4242 | Should -Be 2
        (Get-ItemProperty "$vc\Windows Error Reporting Files").StateFlags4242 | Should -BeNullOrEmpty -Because 'it works in an excluded folder'
        (Get-ItemProperty "$vc\Previous Installations" -ErrorAction SilentlyContinue).StateFlags4242 | Should -BeNullOrEmpty
        (Get-ItemProperty "$vc\Device Driver Packages" -ErrorAction SilentlyContinue).StateFlags4242 | Should -BeNullOrEmpty

        $json = Get-Content (Join-Path $LogDir 'WinAutoRepair-Summary.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        $json.schemaVersion | Should -Be '1.1'
        @($json.history).Count | Should -Be 2
        @(Get-RunHistory)[0].startedUtc | Should -Be $json.lastRun.startedUtc
        @(Get-RunHistory)[1].mode | Should -Be 'AuditOnly'
        $cv = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
        $json.osVersion | Should -Be ('{0}.{1}.{2}.{3}' -f $cv.CurrentMajorVersionNumber, $cv.CurrentMinorVersionNumber, $cv.CurrentBuildNumber, $cv.UBR)
        ($json.lastRun.steps | Where-Object stepId -eq 'FileCleanup').detail | Should -Match 'profile'
        Get-LogText | Should -Match 'Disk cleanup \(all profiles\): Freed'
        Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'WinAutoRepair'; Id = 1000, 1001 } -MaxEvents 1 | Should -Not -BeNullOrEmpty
    }
}

Describe 'Runs that wait and runs that start by themselves' {
    It 'Waits while a user is signed in, at rest, and starts when nothing holds it back any more' {
        $signedIn = [bool]((& quser.exe 2>$null) -match '\bActive\b')
        $prevEnd = Get-St 'LastRunEndUtc'
        Set-Pol 'UserActivity' 'MaxWaitHours' 0
        Set-Pol 'UserActivity' 'Enabled' 1
        Start-OnDemand -Scope 3 -Token 'ci-user-1' -Bypass 0
        if ($signedIn) {
            Wait-Condition -TimeoutSeconds 60 -Predicate { (Get-St 'LastDeferredReason') -match 'somebody is using the device' } | Should -BeTrue
            $cpu = Measure-AgentCpu 60
            Write-Result 'Service while a run waits' "CPU $cpu ms per minute"
            $cpu | Should -BeLessThan 1500
            Get-St 'LastRunEndUtc' | Should -Be $prevEnd
        }
        else { Write-Result 'Wait for the user' 'nobody is signed in on this machine, so the run starts at once' }
        Set-Pol 'UserActivity' 'Enabled' 0
        Wait-RunEnd -PreviousEnd $prevEnd -TimeoutMinutes 30 | Should -BeTrue
        Get-St 'LastDeferredReason' | Should -BeNullOrEmpty
    }

    It 'Cleans up when the drive is short of space, reports that it still is, and keeps the last maintenance result' {
        $threshold = [int][math]::Ceiling((Get-PSDrive C).Free / 1GB) + 20
        if ($threshold -gt 500) { Set-ItResult -Inconclusive -Because 'the drive has more free space than the policy can ask for'; return }
        $names = 'LastRunResult', 'LastRunReason', 'LastRunStartUtc', 'LastRunEndUtc', 'LastSuccessUtc'
        $before = $names | ForEach-Object { Get-St $_ }
        Remove-ItemProperty -Path $StateKey -Name 'LastCleanupUtc' # as if the last cleanup was long ago
        Set-Pol 'LowDiskSpace' 'FreeSpaceThresholdGB' $threshold
        Set-Pol 'LowDiskSpace' 'MinIntervalHours' 1
        Set-Pol 'LowDiskSpace' 'Enabled' 1
        Wait-Condition -TimeoutSeconds 1200 -Predicate { @(Get-RunHistory)[0].reason -eq 'LowDiskSpace' } | Should -BeTrue
        $run = @(Get-RunHistory)[0]
        $run.result | Should -Be 'Warning'
        $run.summary | Should -Match 'StillLow'
        ($names | ForEach-Object { Get-St $_ }) | Should -Be $before
        Start-Sleep -Seconds 45
        @(Get-RunHistory | Where-Object reason -eq 'LowDiskSpace').Count | Should -Be 1 -Because 'it cleans once per interval'
        Set-Pol 'LowDiskSpace' 'Enabled' 0
    }
}

Describe 'Real repair with DISM and SFC, interrupted and resumed' {
    BeforeAll {
        Set-Pol 'Repair' 'Configured' 1
        Set-Pol 'Repair' 'CheckFileSystem' 1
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

    AfterAll {
        Set-Pol 'Repair' 'CheckFileSystem' 0
    }

    It 'Corrupted the protected file for the test' {
        $CorruptHash | Should -Not -Be $OriginalHash
    }

    It 'Ends the DISM process tree when the service stops in the middle of the repair' {
        if ($PendingAtStart) { Set-ItResult -Inconclusive -Because 'the runner image has a restart pending'; return }
        $prevEnd = Get-St 'LastRunEndUtc'
        Start-OnDemand -Scope 2 -Token 'ci-repair-1'
        # chkdsk /scan runs before it
        Wait-Condition -TimeoutSeconds 1800 -Predicate { (Get-St 'CurrentStep') -eq 'DISM_RestoreHealth' -and (Get-Process dism -ErrorAction SilentlyContinue) } | Should -BeTrue
        Start-Sleep -Seconds 20
        (& powercfg.exe /requests | Out-String) | Should -Match 'WinAutoRepair maintenance is running'

        Stop-Service -Name WinAutoRepair -Force
        (& powercfg.exe /requests | Out-String) | Should -Not -Match 'WinAutoRepair maintenance is running'
        Wait-Condition -TimeoutSeconds 30 -Predicate { -not (Get-Process dism, DismHost -ErrorAction SilentlyContinue) } | Should -BeTrue
        Get-St 'RunState' | Should -Be 'Interrupted'
        $session = (Get-ItemProperty -Path "$StateKey\Session").Id
        $session | Should -Not -BeNullOrEmpty -Because 'it marks this start of Windows'
        Get-St 'ActiveBootId' | Should -Be $session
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
        $summary | Should -Match 'chkdsk /scan\)=(Success|Warning)'
        $summary | Should -Match 'DISM RestoreHealth=Success'
        $summary | Should -Match 'SFC /scannow=\w+/Repaired'
        (Get-FileHash -LiteralPath $Target -Algorithm SHA256).Hash | Should -Be $OriginalHash
        (Get-Content (Join-Path $LogDir 'WinAutoRepair-SFC.log') -Raw) | Should -Match 'tree\.com'
        (Get-Item (Join-Path $LogDir 'WinAutoRepair-DISM.log')).Length | Should -BeGreaterThan 1KB

        # The service started for this run, so its CPU time is the work of the agent itself
        $json = Get-Content (Join-Path $LogDir 'WinAutoRepair-Summary.json') -Raw -Encoding UTF8 | ConvertFrom-Json
        $p = Get-AgentProcess
        $steps = ($json.lastRun.steps | ForEach-Object { "$($_.stepId) $($_.durationSec) s" }) -join ', '
        Write-Result 'Where the time of a repair goes' "run $($json.lastRun.durationSec) s ($steps); CPU of the agent itself $([math]::Round($p.TotalProcessorTime.TotalSeconds, 1)) s, private memory $([math]::Round($p.PrivateMemorySize64 / 1MB, 1)) MB"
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
        $Good = New-UpdateSource 'upd-good' $NextDir
        $Bad = New-UpdateSource 'upd-bad' $NextDir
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

    It 'Finds the next version, installs it silently from the SYSTEM service and confirms it after the restart' {
        Set-Pol 'SelfUpdate' 'Source' $Good 'String'
        $raw = & $ExePath update --check --json | Out-String
        $LASTEXITCODE | Should -Be 10
        ($raw | ConvertFrom-Json).availableVersion | Should -Be $NextVersion

        & $ExePath update --now | Out-Null
        Wait-UpdatedTo $NextVersion
        (& $ExePath version | Out-String).Trim() | Should -Be $NextVersion
        Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'WinAutoRepair'; Id = 1031 } -MaxEvents 1 | Should -Not -BeNullOrEmpty
        @(Get-RunHistory).Count | Should -BeGreaterThan 5 -Because 'the history survives an update'
        Get-LogText | Should -Not -Match 'Unhandled error'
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

    It 'Reports the protection as unknown to a caller who may not read it, and restores the access of Administrators' {
        Stop-Service -Name WinAutoRepair -Force
        $null = Invoke-AsSystem @"
`$acl = New-Object Security.AccessControl.RegistrySecurity
`$acl.SetSecurityDescriptorSddlForm('O:SYG:SYD:P(A;;KA;;;SY)')
Set-Acl -Path '$PolicyKey\UninstallProtection' -AclObject `$acl
"@
        ((& $ExePath status --json | Out-String) | ConvertFrom-Json).uninstallProtection | Should -BeNullOrEmpty
        (& $ExePath status | Out-String) | Should -Match 'Uninstall protection\s+: Unknown'
        Start-Service -Name WinAutoRepair
        Wait-Condition -TimeoutSeconds 60 -Predicate { ((& $ExePath status --json | Out-String) | ConvertFrom-Json).uninstallProtection } | Should -BeTrue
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
