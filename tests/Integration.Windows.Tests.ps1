#requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.3.0' }
<#
    Testes de integração REAIS do Intune-WinAutoRepair v2.0 (MSI + Serviço Windows SYSTEM).
    Executados no GitHub Actions (windows-2022 e windows-2025).
    Testa o ciclo completo:
      1. Pacote WinAutoRepair.msi (64-bit WiX v5) + WinAutoRepair.intunewin
      2. Instalação silenciosa via msiexec (/qn INSTALL_LOCAL_ADMX=1)
      3. Serviço Windows nativo WinAutoRepair (NT AUTHORITY\SYSTEM + recuperação automática no SCM)
      4. Detecção instantânea de políticas ADMX via RegNotifyChangeKeyValue (< 5s, sem sync manual)
      5. Execução real de DISM, SFC, Cleanmgr e limpeza de perfis via OnDemand Token
      6. Logs CMTrace, DISM, SFC [SR] e WinAutoRepair-Summary.json na pasta do Intune (IME)
      7. Retomada real via Checkpoint Journal no serviço Windows
      8. CLI (WinAutoRepair.exe status/policy --json) e scripts Intune (Detecção, Correções, Conformidade)
      9. Desinstalação silenciosa via msiexec (/x /qn)
#>

BeforeAll {
    $Root = Split-Path -Parent $PSScriptRoot
    $DistDir = Join-Path $Root 'dist'
    $MsiPath = Join-Path $DistDir 'WinAutoRepair.msi'
    $IntuneWinPath = Join-Path $DistDir 'WinAutoRepair.intunewin'
    $ExePath = Join-Path $env:ProgramFiles 'WinAutoRepair\WinAutoRepair.exe'
    $PolicyKey = 'HKLM:\SOFTWARE\Policies\WinAutoRepair'
    $StateKey = 'HKLM:\SOFTWARE\WinAutoRepair'
    $LogDir = Join-Path $env:ProgramData 'Microsoft\IntuneManagementExtension\Logs'
    $LogFile = Join-Path $LogDir 'WinAutoRepair.log'
    $MsiInstallLog = Join-Path $env:RUNNER_TEMP 'msi-install.log'
    $MsiUninstallLog = Join-Path $env:RUNNER_TEMP 'msi-uninstall.log'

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

    function Set-St {
        param([string]$Name, $Value, [string]$Type = 'String')
        if (-not (Test-Path $StateKey)) { $null = New-Item -Path $StateKey -Force }
        $null = New-ItemProperty -Path $StateKey -Name $Name -Value $Value -PropertyType $Type -Force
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
        param([string]$PreviousEnd, [int]$TimeoutMinutes = 45)
        $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
        while ((Get-Date) -lt $deadline) {
            Start-Sleep -Seconds 5
            $end = Get-St 'LastRunEndUtc'
            $state = Get-St 'RunState'
            if ($end -and $end -ne $PreviousEnd -and $state -eq 'Idle') { return $true }
        }
        return $false
    }

    function Get-LogText {
        if (Test-Path $LogFile) { [IO.File]::ReadAllText($LogFile, [Text.Encoding]::UTF8) } else { '' }
    }

    Remove-Item -Path $PolicyKey -Recurse -Force -ErrorAction SilentlyContinue
}

AfterAll {
    Remove-Item -Path $PolicyKey -Recurse -Force -ErrorAction SilentlyContinue
}

Describe 'Pacote MSI e artefatos de release' {
    It 'Gera WinAutoRepair.msi, WinAutoRepair.intunewin, ZIPs e SHA256SUMS.txt' {
        Test-Path -LiteralPath $MsiPath | Should -BeTrue
        (Get-Item -LiteralPath $MsiPath).Length | Should -BeGreaterThan 50KB
        Test-Path -LiteralPath $IntuneWinPath | Should -BeTrue
        Test-Path -LiteralPath (Join-Path $DistDir 'WinAutoRepair-ADMX.zip') | Should -BeTrue
        Test-Path -LiteralPath (Join-Path $DistDir 'WinAutoRepair-IntuneScripts.zip') | Should -BeTrue
        Test-Path -LiteralPath (Join-Path $DistDir 'SHA256SUMS.txt') | Should -BeTrue
        $manifest = Get-Content -LiteralPath (Join-Path $DistDir 'WinAutoRepair-update.json') -Raw | ConvertFrom-Json
        $manifest.sha256 | Should -Be ((Get-FileHash -LiteralPath $MsiPath -Algorithm SHA256).Hash.ToLowerInvariant())
        $manifest.url | Should -Match ('/releases/download/v' + [regex]::Escape($manifest.version) + '/WinAutoRepair.msi$')
    }

    It 'Instala silenciosamente via msiexec (/qn INSTALL_LOCAL_ADMX=1) e inicia o serviço SYSTEM' {
        $msiArgs = "/i `"$MsiPath`" /qn /norestart INSTALL_LOCAL_ADMX=1 /l*v `"$MsiInstallLog`""
        $proc = Start-Process -FilePath 'msiexec.exe' -ArgumentList $msiArgs -Wait -PassThru
        if ($proc.ExitCode -ne 0) {
            Get-Content $MsiInstallLog -Tail 80 | ForEach-Object { Write-Host "    [MSI] $_" }
        }
        $proc.ExitCode | Should -Be 0

        Test-Path -LiteralPath $ExePath | Should -BeTrue
        Test-Path -LiteralPath 'C:\Windows\PolicyDefinitions\WinAutoRepair.admx' | Should -BeTrue
        Test-Path -LiteralPath 'C:\Windows\PolicyDefinitions\en-US\WinAutoRepair.adml' | Should -BeTrue
        Test-Path -LiteralPath 'C:\Windows\PolicyDefinitions\pt-BR\WinAutoRepair.adml' | Should -BeTrue

        $svc = Get-Service -Name 'WinAutoRepair' -ErrorAction Stop
        $svc.Status | Should -Be 'Running'
        $wmiSvc = Get-CimInstance -ClassName Win32_Service -Filter "Name='WinAutoRepair'"
        $wmiSvc.StartName | Should -Match 'LocalSystem|SYSTEM'

        $failureCfg = & sc.exe qfailure WinAutoRepair | Out-String
        $failureCfg | Should -Match 'RESTART'

        # v2.1: início automático ATRASADO (não disputa o boot) e INSTALL_LOCAL_ADMX lembrado para upgrades
        (Get-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Services\WinAutoRepair').DelayedAutostart | Should -Be 1
        (Get-ItemProperty -Path $StateKey).InstallLocalAdmx | Should -Be '1'
    }
}

Describe 'Reatividade em tempo real de políticas ADMX (RegNotifyChangeKeyValue)' {
    It 'Detecta e aplica alterações em HKLM\SOFTWARE\Policies\WinAutoRepair em poucos segundos sem sync manual' {
        $prevSync = Get-St 'LastPolicySyncUtc'
        Start-Sleep -Seconds 1

        Set-Pol '' 'Enabled' 1
        Set-Pol '' 'OperationMode' 1
        Set-Pol 'Schedule' 'Configured' 1
        Set-Pol 'Schedule' 'Frequency' 2
        Set-Pol 'Schedule' 'Hour' 2
        Set-Pol 'Schedule' 'Minute' 30
        Set-Pol 'Schedule' 'Monday' 1
        Set-Pol 'Schedule' 'Wednesday' 1
        Set-Pol 'Schedule' 'Friday' 1
        Set-Pol 'Schedule' 'RandomJitterMinutes' 15
        Set-Pol 'Safeguards' 'Configured' 1
        Set-Pol 'Safeguards' 'DeferRepairIfRebootPending' 0
        Set-Pol 'Safeguards' 'MinFreeSpaceGB' 1
        Set-Pol 'DISM' 'Enabled' 1
        Set-Pol 'DISM' 'Mode' 1 # CheckHealth (rápido para CI)
        Set-Pol 'DISM' 'TimeoutMinutes' 30
        Set-Pol 'SFC' 'Enabled' 1
        Set-Pol 'SFC' 'Mode' 2 # /verifyonly
        Set-Pol 'SFC' 'RetryAfterDism' 0
        Set-Pol 'SFC' 'TimeoutMinutes' 45
        Set-Pol 'Cleanmgr' 'Enabled' 1
        Set-Pol 'Cleanmgr' 'UpdateCleanup' 0
        Set-Pol 'Cleanmgr' 'WindowsDefender' 0
        Set-Pol 'Cleanmgr' 'TimeoutMinutes' 20
        Set-Pol 'ProfileCleanup' 'Enabled' 1
        Set-Pol 'ProfileCleanup' 'UserTempAllProfiles' 1
        Set-Pol 'ProfileCleanup' 'WindowsTemp' 1
        Set-Pol 'ProfileCleanup' 'TempMinAgeDays' 30
        Set-Pol 'Logging' 'Configured' 1
        Set-Pol 'Logging' 'Level' 2

        $detected = Wait-Condition -TimeoutSeconds 15 -Predicate {
            (Get-St 'PolicyEnabled') -eq 1 -and (Get-St 'LastPolicySyncUtc') -ne $prevSync
        }
        $detected | Should -BeTrue
        Get-LogText | Should -Match 'Política sincronizada \(Agente=Ativo'
    }
}

Describe 'Execução real no contexto SYSTEM via Serviço Windows' {
    It 'Dispara imediatamente ao receber OnDemand\RunToken e executa Cleanmgr, ProfileCleanup, DISM e SFC' {
        $prevEnd = Get-St 'LastRunEndUtc'
        Set-Pol 'OnDemand' 'Enabled' 1
        Set-Pol 'OnDemand' 'Scope' 1
        Set-Pol 'OnDemand' 'BypassSafeguards' 1
        Set-Pol 'OnDemand' 'RunToken' 'msi-ci-token-01' 'String'

        Wait-RunEnd -PreviousEnd $prevEnd -TimeoutMinutes 45 | Should -BeTrue
        Get-St 'LastRunReason' | Should -Be 'OnDemand'
        Get-St 'LastRunResult' | Should -BeIn @('Success', 'Warning')
        Get-St 'LastProcessedToken' | Should -Be 'msi-ci-token-01'
        $summary = Get-St 'LastRunSummary'
        Write-Host "    Resumo: $summary"
        $summary | Should -Match 'Cleanmgr'
        $summary | Should -Match 'DISM CheckHealth'
        $summary | Should -Match 'SFC'
    }

    It 'Grava WinAutoRepair.log (CMTrace), WinAutoRepair-DISM.log, WinAutoRepair-SFC.log, WinAutoRepair-Summary.json e EventLog' {
        Test-Path -LiteralPath $LogFile | Should -BeTrue
        (Get-Item -LiteralPath (Join-Path $LogDir 'WinAutoRepair-DISM.log')).Length | Should -BeGreaterThan 50
        Test-Path -LiteralPath (Join-Path $LogDir 'WinAutoRepair-SFC.log') | Should -BeTrue

        $summaryJsonPath = Join-Path $LogDir 'WinAutoRepair-Summary.json'
        Test-Path -LiteralPath $summaryJsonPath | Should -BeTrue
        $summaryObj = Get-Content -LiteralPath $summaryJsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $summaryObj.schemaVersion | Should -Be '2.0'
        $summaryObj.lastRun.reason | Should -Be 'OnDemand'

        $ev = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'WinAutoRepair'; Id = 1000, 1001 } -MaxEvents 1 -ErrorAction SilentlyContinue
        $ev | Should -Not -BeNullOrEmpty

        (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\Temporary Files' -ErrorAction SilentlyContinue).StateFlags4242 | Should -Be 2
        (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\Update Cleanup' -ErrorAction SilentlyContinue).StateFlags4242 | Should -BeNullOrEmpty
    }

    It 'Retoma automaticamente via Checkpoint Journal uma execução interrompida' {
        Stop-Service -Name 'WinAutoRepair' -Force
        Set-Pol 'SFC' 'Enabled' 0
        Set-Pol 'ProfileCleanup' 'Enabled' 0
        Set-Pol 'Resilience' 'Enabled' 1
        Set-Pol 'Resilience' 'ResumeOnInterruption' 1
        Set-Pol 'Resilience' 'UseStepCheckpoints' 1
        Set-Pol 'Resilience' 'BootDelayMinutes' 1

        $prevEnd = Get-St 'LastRunEndUtc'
        Set-St 'RunState' 'Interrupted'
        Set-St 'ActiveMode' 1 'DWord'
        Set-St 'CompletedSteps' 'Cleanmgr'
        Set-St 'ResumeAttempts' 0 'DWord'

        Start-Service -Name 'WinAutoRepair'
        Wait-RunEnd -PreviousEnd $prevEnd -TimeoutMinutes 5 | Should -BeTrue
        Get-St 'LastRunReason' | Should -Be 'Resume'
        Get-LogText | Should -Match "Etapa 'Cleanmgr' já concluída antes da interrupção — reutilizando checkpoint"
    }
}

Describe 'Autoatualização do agente (v2.1) com origem local/UNC' {
    BeforeAll {
        $UpdSrc = Join-Path $env:RUNNER_TEMP 'war-update-src'
        $UpdBad = Join-Path $env:RUNNER_TEMP 'war-update-bad'
        foreach ($d in @($UpdSrc, $UpdBad)) {
            Remove-Item -LiteralPath $d -Recurse -Force -ErrorAction SilentlyContinue
            $null = New-Item -ItemType Directory -Path $d -Force
            Copy-Item -LiteralPath $MsiPath -Destination $d
        }
        Copy-Item -LiteralPath (Join-Path $DistDir 'SHA256SUMS.txt') -Destination $UpdSrc
        # Origem adulterada: hash publicado não confere com o pacote
        Set-Content -LiteralPath (Join-Path $UpdBad 'SHA256SUMS.txt') -Value ('0' * 64 + '  WinAutoRepair.msi') -Encoding ascii
        $InstalledVersion = (& $ExePath version | Out-String).Trim()
    }

    AfterAll {
        Remove-Item -Path (Join-Path $PolicyKey 'SelfUpdate') -Recurse -Force -ErrorAction SilentlyContinue
    }

    It 'Valida SHA-256, UpgradeCode e ProductVersion do MSI (msi.dll) e reconhece que já está atualizado' {
        Set-Pol 'SelfUpdate' 'Enabled' 1
        Set-Pol 'SelfUpdate' 'SourceType' 3
        Set-Pol 'SelfUpdate' 'Source' $UpdSrc 'String'

        $raw = & $ExePath update --check --json | Out-String
        $code = $LASTEXITCODE
        Write-Host "    [UPDATE] $raw"
        $code | Should -Be 0
        $obj = $raw | ConvertFrom-Json
        $obj.outcome | Should -Be 'UpToDate'
        $obj.availableVersion | Should -Be $InstalledVersion

        $st = (& $ExePath status --json | Out-String) | ConvertFrom-Json
        $st.selfUpdateEnabled | Should -BeTrue
        $st.selfUpdateLastResult | Should -Be 'UpToDate'
    }

    It 'Rejeita um pacote cujo SHA-256 não confere e não inicia o msiexec' {
        Set-Pol 'SelfUpdate' 'Source' $UpdBad 'String'
        $raw = & $ExePath update --check --json | Out-String
        $LASTEXITCODE | Should -Be 1
        $obj = $raw | ConvertFrom-Json
        $obj.outcome | Should -Be 'Failed'
        $obj.detail | Should -Match 'SHA-256'
        (Get-ChildItem -Path (Join-Path $env:ProgramData 'WinAutoRepair\Updates') -Filter '*.msi' -ErrorAction SilentlyContinue) | Should -BeNullOrEmpty
        (Get-Service -Name 'WinAutoRepair').Status | Should -Be 'Running'
    }
}

Describe 'CLI nativa, scripts do Intune e desinstalação MSI' {
    It 'Executa WinAutoRepair.exe status/policy em texto e JSON' {
        $txt = & $ExePath status | Out-String
        $LASTEXITCODE | Should -Be 0
        $txt | Should -Match 'WinAutoRepair Maintenance Agent'

        $jsonRaw = & $ExePath status --json | Out-String
        $LASTEXITCODE | Should -Be 0
        $stObj = $jsonRaw | ConvertFrom-Json
        $stObj.serviceStatus | Should -Be 'Running'
        $stObj.agentEnabled | Should -BeTrue

        $polRaw = & $ExePath policy --json | Out-String
        $LASTEXITCODE | Should -Be 0
        ($polRaw | ConvertFrom-Json).agent.enabled | Should -BeTrue
    }

    It 'Valida os scripts de Detecção Win32, Correções (Remediations) e Conformidade Personalizada do Intune' {
        $det = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'Intune\Win32App\Detect-WinAutoRepair.ps1') | Out-String
        $LASTEXITCODE | Should -Be 0
        $det | Should -Match 'Running'

        $remDet = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'Intune\Remediation\Detect-WinAutoRepairHealth.ps1') | Out-String
        $LASTEXITCODE | Should -Be 0
        $remDet | Should -Match '^OK \|'

        $compRaw = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'Intune\Compliance\Discover-WinAutoRepairCompliance.ps1') | Out-String
        $LASTEXITCODE | Should -Be 0
        $comp = $compRaw.Trim() | ConvertFrom-Json
        $comp.AgentInstalled | Should -BeTrue
        $comp.ServiceRunning | Should -BeTrue
        $comp.LastRunHealthy | Should -BeTrue
    }

    It 'Desinstala silenciosamente pelo UpgradeCode (Uninstall-WinAutoRepair.ps1) removendo serviço, binários e estado mas preservando logs do IME' {
        # Mesmo comando recomendado para o aplicativo Win32 no Intune: funciona mesmo após autoatualizações (ProductCode novo)
        $uninstallLogDir = Join-Path $env:RUNNER_TEMP 'msi-uninstall'
        $out = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'Intune\Win32App\Uninstall-WinAutoRepair.ps1') -LogDirectory $uninstallLogDir | Out-String
        $code = $LASTEXITCODE
        Write-Host "    [UNINSTALL] $out"
        if ($code -ne 0) {
            Get-ChildItem -Path $uninstallLogDir -Filter '*.log' -ErrorAction SilentlyContinue |
                ForEach-Object { Get-Content $_.FullName -Tail 80 | ForEach-Object { Write-Host "    [MSI-UNINSTALL] $_" } }
        }
        $code | Should -Be 0
        $out | Should -Match 'msiexec /x \{'
        Test-Path -LiteralPath (Join-Path $env:ProgramData 'WinAutoRepair') | Should -BeFalse

        Get-Service -Name 'WinAutoRepair' -ErrorAction SilentlyContinue | Should -BeNullOrEmpty
        Test-Path -LiteralPath (Split-Path $ExePath) | Should -BeFalse
        Test-Path -LiteralPath $StateKey | Should -BeFalse
        (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\Temporary Files' -ErrorAction SilentlyContinue).StateFlags4242 | Should -BeNullOrEmpty
        Test-Path -LiteralPath $LogFile | Should -BeTrue
    }
}
