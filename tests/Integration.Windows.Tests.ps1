#requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.3.0' }
<#
    Testes de integração REAIS do Intune-WinAutoRepair (somente Windows, como administrador).
    Executados no GitHub Actions (windows-latest). NÃO execute em uma máquina de produção:
    o teste cria/remove políticas em HKLM\SOFTWARE\Policies\WinAutoRepair, instala o mecanismo,
    executa DISM /CheckHealth, SFC /verifyonly e a Limpeza de Disco, e desinstala no final.

    Invoke-Pester -Path .\tests\Integration.Windows.Tests.ps1 -Output Detailed
#>

BeforeAll {
    $Root = Split-Path -Parent $PSScriptRoot
    $Source = Join-Path $Root 'src\WinAutoRepair.ps1'
    $Engine = Join-Path $env:ProgramFiles 'WinAutoRepair\WinAutoRepair.ps1'
    $PolicyKey = 'HKLM:\SOFTWARE\Policies\WinAutoRepair'
    $StateKey = 'HKLM:\SOFTWARE\WinAutoRepair'
    $TaskPath = '\WinAutoRepair\'
    # Simula um dispositivo gerenciado pelo Intune (pasta de logs do IME).
    $LogDir = Join-Path $env:ProgramData 'Microsoft\IntuneManagementExtension\Logs'
    $null = New-Item -ItemType Directory -Path $LogDir -Force
    $LogFile = Join-Path $LogDir 'WinAutoRepair.log'

    function Set-Pol {
        param([string]$Sub, [string]$Name, $Value, [string]$Type = 'DWord')
        $p = if ($Sub) { Join-Path $PolicyKey $Sub } else { $PolicyKey }
        if (-not (Test-Path $p)) { $null = New-Item -Path $p -Force }
        $null = New-ItemProperty -Path $p -Name $Name -Value $Value -PropertyType $Type -Force
    }
    function Get-St { param([string]$Name) (Get-ItemProperty -Path $StateKey -ErrorAction SilentlyContinue).$Name }
    function Set-St {
        param([string]$Name, $Value, [string]$Type = 'String')
        $null = New-ItemProperty -Path $StateKey -Name $Name -Value $Value -PropertyType $Type -Force
    }
    function Invoke-Engine {
        param([string]$Path = $Engine, [string[]]$Arguments)
        $out = & powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $Path @Arguments 2>&1
        $code = $LASTEXITCODE
        $out | ForEach-Object { Write-Host "    | $_" }
        return $code
    }
    function Wait-RunEnd {
        param([string]$PreviousEnd, [int]$TimeoutMinutes = 45)
        $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
        while ((Get-Date) -lt $deadline) {
            Start-Sleep -Seconds 10
            $end = Get-St 'LastRunEndUtc'
            $state = Get-St 'RunState'
            if ($end -and $end -ne $PreviousEnd -and $state -ne 'Running') { return $true }
        }
        return $false
    }
    function Get-LogText { if (Test-Path $LogFile) { [IO.File]::ReadAllText($LogFile, [Text.Encoding]::UTF8) } else { '' } }

    # Política base para o CI: rápida e determinística.
    Remove-Item -Path $PolicyKey -Recurse -Force -ErrorAction SilentlyContinue
    Set-Pol '' 'Enabled' 1
    Set-Pol 'Schedule' 'Frequency' 2
    Set-Pol 'Schedule' 'Hour' 3
    Set-Pol 'Schedule' 'Minute' 30
    foreach ($d in 'Sunday', 'Tuesday', 'Wednesday', 'Thursday', 'Saturday') { Set-Pol 'Schedule' $d 0 }
    Set-Pol 'Schedule' 'Monday' 1
    Set-Pol 'Schedule' 'Friday' 1
    Set-Pol 'Schedule' 'RandomDelayMinutes' 0
    Set-Pol 'Resilience' 'RunIfMissed' 1
    Set-Pol 'Resilience' 'ResumeAfterInterruption' 1
    Set-Pol 'Resilience' 'StartupDelayMinutes' 1
    Set-Pol 'Resilience' 'MaxResumeAttempts' 3
    Set-Pol 'Conditions' 'DeferIfRebootPending' 0
    Set-Pol 'Conditions' 'MinFreeSpaceGB' 1
    Set-Pol 'DISM' 'Enabled' 1
    Set-Pol 'DISM' 'Mode' 1          # CheckHealth (rápido)
    Set-Pol 'DISM' 'TimeoutMinutes' 30
    Set-Pol 'SFC' 'Enabled' 1
    Set-Pol 'SFC' 'Mode' 2           # /verifyonly
    Set-Pol 'SFC' 'TimeoutMinutes' 45
    Set-Pol 'Cleanmgr' 'Enabled' 1
    Set-Pol 'Cleanmgr' 'TimeoutMinutes' 20
    Set-Pol 'Cleanmgr' 'UpdateCleanup' 0
    Set-Pol 'Cleanmgr' 'WindowsDefender' 0
    Set-Pol 'ExtendedCleanup' 'Enabled' 1
    Set-Pol 'ExtendedCleanup' 'WindowsTemp' 1
    Set-Pol 'ExtendedCleanup' 'UserTempAllProfiles' 1
    Set-Pol 'ExtendedCleanup' 'TempAgeDays' 30
    Set-Pol 'Logging' 'Level' 2
}

AfterAll {
    Remove-Item -Path $PolicyKey -Recurse -Force -ErrorAction SilentlyContinue
}

Describe 'Instalação' {
    It 'Instala a partir da pasta de origem (modo Auto = Install)' {
        Invoke-Engine -Path $Source -Arguments @() | Should -Be 0
        Test-Path $Engine | Should -BeTrue
        Get-St 'Version' | Should -Not -BeNullOrEmpty
        # Os testes chamam a sincronização manualmente; evita interferência do gatilho horário.
        $null = Disable-ScheduledTask -TaskPath $TaskPath -TaskName 'WinAutoRepair - Sync'
    }

    It 'Cria a tarefa de sincronização como SYSTEM com gatilhos de inicialização, evento e horário' {
        $t = Get-ScheduledTask -TaskPath $TaskPath -TaskName 'WinAutoRepair - Sync'
        $t.Principal.UserId | Should -Be 'SYSTEM'
        $t.Principal.RunLevel | Should -Be 'Highest'
        $kinds = @($t.Triggers | ForEach-Object { $_.CimClass.CimClassName })
        $kinds | Should -Contain 'MSFT_TaskBootTrigger'
        $kinds | Should -Contain 'MSFT_TaskEventTrigger'
        $kinds | Should -Contain 'MSFT_TaskDailyTrigger'
    }

    It 'Cria a tarefa de manutenção semanal (segunda e sexta às 03:30) como SYSTEM' {
        $t = Get-ScheduledTask -TaskPath $TaskPath -TaskName 'WinAutoRepair - Maintenance'
        $t.Principal.UserId | Should -Be 'SYSTEM'
        $t.Triggers[0].CimClass.CimClassName | Should -Be 'MSFT_TaskWeeklyTrigger'
        $t.Triggers[0].DaysOfWeek | Should -Be 34   # Monday(2) + Friday(32)
        $t.Triggers[0].StartBoundary | Should -Match 'T03:30:00'
        $t.Settings.StartWhenAvailable | Should -BeTrue
        $t.Settings.DisallowStartIfOnBatteries | Should -BeTrue
        $t.Settings.StopIfGoingOnBatteries | Should -BeFalse
        $t.Settings.MultipleInstances | Should -Be 'IgnoreNew'
    }

    It 'Grava o log no formato CMTrace na pasta de logs do Intune' {
        Get-LogText | Should -Match '<!\[LOG\[Instalação concluída\.\]LOG\]!>'
    }
}

Describe 'Alterações de política' {
    It 'Recria a tarefa como mensal no último dia do mês' {
        Set-Pol 'Schedule' 'Frequency' 3
        Set-Pol 'Schedule' 'DayOfMonth' 31
        Invoke-Engine -Arguments @('-Mode', 'Sync') | Should -Be 0
        $xml = Export-ScheduledTask -TaskPath $TaskPath -TaskName 'WinAutoRepair - Maintenance'
        $xml | Should -Match '<Day>Last</Day>'
        Get-LogText | Should -Match 'Agendamento alterado'
    }

    It 'Recria a tarefa como diária' {
        Set-Pol 'Schedule' 'Frequency' 1
        Invoke-Engine -Arguments @('-Mode', 'Sync') | Should -Be 0
        (Get-ScheduledTask -TaskPath $TaskPath -TaskName 'WinAutoRepair - Maintenance').Triggers[0].CimClass.CimClassName | Should -Be 'MSFT_TaskDailyTrigger'
    }

    It 'Remove a tarefa de manutenção quando a política é desabilitada e recria ao habilitar' {
        Set-Pol '' 'Enabled' 0
        Invoke-Engine -Arguments @('-Mode', 'Sync') | Should -Be 0
        Get-ScheduledTask -TaskPath $TaskPath -TaskName 'WinAutoRepair - Maintenance' -ErrorAction SilentlyContinue | Should -BeNullOrEmpty
        Set-Pol '' 'Enabled' 1
        Invoke-Engine -Arguments @('-Mode', 'Sync') | Should -Be 0
        Get-ScheduledTask -TaskPath $TaskPath -TaskName 'WinAutoRepair - Maintenance' | Should -Not -BeNullOrEmpty
    }

    It 'Recria a tarefa de manutenção se ela for excluída manualmente (autocorreção)' {
        Unregister-ScheduledTask -TaskPath $TaskPath -TaskName 'WinAutoRepair - Maintenance' -Confirm:$false
        Invoke-Engine -Arguments @('-Mode', 'Sync') | Should -Be 0
        Get-ScheduledTask -TaskPath $TaskPath -TaskName 'WinAutoRepair - Maintenance' | Should -Not -BeNullOrEmpty
    }
}

Describe 'Execução real como SYSTEM' {
    It 'Executa DISM, SFC, Limpeza de Disco e limpeza estendida via token de execução sob demanda' {
        $prev = Get-St 'LastRunEndUtc'
        Set-Pol '' 'RunNowToken' 'ci-run-1' 'String'
        Invoke-Engine -Arguments @('-Mode', 'Sync') | Should -Be 0
        Wait-RunEnd -PreviousEnd $prev -TimeoutMinutes 60 | Should -BeTrue
        Get-St 'LastRunReason' | Should -Be 'RunNow'
        Get-St 'LastRunResult' | Should -BeIn @('Success', 'Warning')
        $summary = Get-St 'LastRunSummary'
        Write-Host "    Resumo: $summary"
        $summary | Should -Match 'DISM CheckHealth='
        $summary | Should -Match 'SFC='
        $summary | Should -Match 'Cleanmgr='
        $summary | Should -Match 'Limpeza estendida='
        Get-St 'RunNowProcessed' | Should -Be 'ci-run-1'
        Get-St 'RunState' | Should -Be 'Idle'
    }

    It 'Gera WinAutoRepair-SFC.log, WinAutoRepair-DISM.log, WinAutoRepair-Status.json e o resumo no log principal' {
        Test-Path (Join-Path $LogDir 'WinAutoRepair-SFC.log') | Should -BeTrue
        $dismLog = Get-Item -LiteralPath (Join-Path $LogDir 'WinAutoRepair-DISM.log')
        $dismLog.Length | Should -BeGreaterThan 50
        $statusJsonPath = Join-Path $LogDir 'WinAutoRepair-Status.json'
        Test-Path -LiteralPath $statusJsonPath | Should -BeTrue
        $statusObj = Get-Content -LiteralPath $statusJsonPath -Raw -Encoding UTF8 | ConvertFrom-Json
        $statusObj.engineVersion | Should -Not -BeNullOrEmpty
        $statusObj.lastRun.reason | Should -Be 'RunNow'
        $log = Get-LogText
        $log | Should -Match 'Início da manutenção WinAutoRepair'
        $log | Should -Match 'NT AUTHORITY\\SYSTEM|AUTORIDADE NT\\SISTEMA'
        $log | Should -Match '==== Manutenção concluída: (Success|Warning)'
    }

    It 'Grava o resultado no Log de Eventos (Aplicativo, origem WinAutoRepair)' {
        $ev = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'WinAutoRepair'; Id = 1000, 1001 } -MaxEvents 1 -ErrorAction SilentlyContinue
        $ev | Should -Not -BeNullOrEmpty
    }

    It 'Configura os itens da Limpeza de Disco em StateFlags4242' {
        $flag = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\Temporary Files' -ErrorAction SilentlyContinue).StateFlags4242
        $flag | Should -Be 2
        (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\Update Cleanup' -ErrorAction SilentlyContinue).StateFlags4242 | Should -BeNullOrEmpty
    }

    It 'Não executa novamente para o mesmo token' {
        $prev = Get-St 'LastRunStartUtc'
        Invoke-Engine -Arguments @('-Mode', 'Sync') | Should -Be 0
        Start-Sleep -Seconds 20
        Get-St 'LastRunStartUtc' | Should -Be $prev
    }
}

Describe 'Resiliência (execuções interrompidas, perdidas e adiadas)' {
    BeforeAll {
        # Execuções rápidas: somente o fluxo de agendamento/estado é testado aqui.
        Set-Pol 'DISM' 'Enabled' 0
        Set-Pol 'SFC' 'Enabled' 0
        Set-Pol 'Cleanmgr' 'Enabled' 0
        Set-Pol 'ExtendedCleanup' 'Enabled' 0
        $Boot = (Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime()
    }

    It 'Retoma na inicialização uma manutenção interrompida por reinicialização/desligamento' {
        $prev = Get-St 'LastRunEndUtc'
        $occ = (Get-Date).AddDays(-1).ToUniversalTime().ToString('o')
        Set-St 'RunState' 'Running'
        Set-St 'RunStartedUtc' ($Boot.AddHours(-1).ToString('o'))   # iniciada ANTES da última inicialização
        Set-St 'RunOccurrence' $occ
        Set-St 'RunScope' 'All'
        Set-St 'ResumeAttempts' 0 'DWord'
        Invoke-Engine -Arguments @('-Mode', 'Sync') | Should -Be 0
        Get-LogText | Should -Match 'foi interrompida por reinicialização/desligamento\. Retomando \(tentativa 1 de 3\)'
        Wait-RunEnd -PreviousEnd $prev -TimeoutMinutes 10 | Should -BeTrue
        Get-St 'LastRunReason' | Should -Be 'Resume'
        Get-St 'ResumeAttempts' | Should -Be 0
        Get-St 'LastCoveredOccurrence' | Should -Not -BeNullOrEmpty
    }

    It 'Desiste após o número máximo de tentativas de retomada' {
        Set-St 'RunState' 'Running'
        Set-St 'RunStartedUtc' ($Boot.AddHours(-1).ToString('o'))
        Set-St 'ResumeAttempts' 3 'DWord'
        Invoke-Engine -Arguments @('-Mode', 'Sync') | Should -Be 0
        Get-St 'LastRunResult' | Should -Be 'Interrupted'
        Get-St 'RunState' | Should -Be 'Idle'
    }

    It 'Marca como falha uma execução encerrada sem reinicialização (sem loop de retomada)' {
        Set-St 'RunState' 'Running'
        Set-St 'RunStartedUtc' ((Get-Date).AddMinutes(-2).ToUniversalTime().ToString('o'))
        Set-St 'ResumeAttempts' 0 'DWord'
        Invoke-Engine -Arguments @('-Mode', 'Sync') | Should -Be 0
        Get-St 'LastRunResult' | Should -Be 'Failed'
        Get-St 'RunState' | Should -Be 'Idle'
    }

    It 'Executa uma manutenção perdida (dispositivo desligado no horário agendado)' {
        $hour = (Get-Date).AddHours(-2).Hour
        Set-Pol 'Schedule' 'Frequency' 1
        Set-Pol 'Schedule' 'Hour' $hour
        Set-Pol 'Schedule' 'Minute' 0
        Invoke-Engine -Arguments @('-Mode', 'Sync') | Should -Be 0   # novo agendamento: a ocorrência atual é considerada coberta
        Get-St 'PendingReason' | Should -BeNullOrEmpty
        $prev = Get-St 'LastRunEndUtc'
        Set-St 'LastCoveredOccurrence' ((Get-Date).AddDays(-3).ToUniversalTime().ToString('o'))
        Invoke-Engine -Arguments @('-Mode', 'Sync') | Should -Be 0
        Get-LogText | Should -Match 'não foi executada \(dispositivo desligado'
        Wait-RunEnd -PreviousEnd $prev -TimeoutMinutes 10 | Should -BeTrue
        Get-St 'LastRunReason' | Should -Be 'CatchUp'
        $covered = [datetime]::Parse((Get-St 'LastCoveredOccurrence'), [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind)
        $covered.ToLocalTime().Hour | Should -Be $hour
    }

    It 'A tarefa de manutenção ignora uma ocorrência já executada (sem execução duplicada)' {
        $prev = Get-St 'LastRunStartUtc'
        Start-ScheduledTask -TaskPath $TaskPath -TaskName 'WinAutoRepair - Maintenance'
        Start-Sleep -Seconds 30
        Get-St 'LastRunStartUtc' | Should -Be $prev
    }

    It 'Adia DISM/SFC quando há reinicialização pendente e executa após reiniciar' {
        $rr = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired'
        $created = $false
        if (-not (Test-Path $rr)) {
            try { $null = New-Item -Path $rr -Force -ErrorAction Stop; $created = $true } catch { Set-ItResult -Skipped -Because "não foi possível criar $rr"; return }
        }
        try {
            Set-Pol 'Conditions' 'DeferIfRebootPending' 1
            Set-Pol 'SFC' 'Enabled' 1
            $prev = Get-St 'LastRunEndUtc'
            Set-Pol '' 'RunNowToken' 'ci-run-defer' 'String'
            Invoke-Engine -Arguments @('-Mode', 'Sync') | Should -Be 0
            Wait-RunEnd -PreviousEnd $prev -TimeoutMinutes 10 | Should -BeTrue
            Get-St 'LastRunSummary' | Should -Match 'Reparo=Deferred'
            Get-St 'DeferredAtUtc' | Should -Not -BeNullOrEmpty
        }
        finally { if ($created) { Remove-Item -Path $rr -Force -ErrorAction SilentlyContinue } }

        # Simula a reinicialização: adiamento registrado antes da última inicialização.
        Set-Pol 'SFC' 'Enabled' 0
        Set-St 'DeferredAtUtc' ($Boot.AddHours(-1).ToString('o'))
        $prev = Get-St 'LastRunEndUtc'
        Invoke-Engine -Arguments @('-Mode', 'Sync') | Should -Be 0
        Wait-RunEnd -PreviousEnd $prev -TimeoutMinutes 10 | Should -BeTrue
        Get-St 'LastRunReason' | Should -Be 'Deferred'
        Get-St 'DeferredAtUtc' | Should -BeNullOrEmpty
    }
}

Describe 'Status, scripts do Intune e desinstalação' {
    It 'Exibe o status em texto e em JSON' {
        $out = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $Engine -Mode Status 6>&1 | Out-String
        $LASTEXITCODE | Should -Be 0
        Write-Host $out
        $out | Should -Match 'PoliticaHabilitada'
        $out | Should -Match 'UltimoResultado'

        $jsonOut = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $Engine -Mode Status -Json | Out-String
        $LASTEXITCODE | Should -Be 0
        $parsed = $jsonOut | ConvertFrom-Json
        $parsed.PoliticaHabilitada | Should -BeTrue
    }

    It 'Scripts do Intune (Detecção Win32 e Conformidade) validam a instalação ativa' {
        $null = Enable-ScheduledTask -TaskPath $TaskPath -TaskName 'WinAutoRepair - Sync'
        $detOut = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'Intune\Win32App\Detect-WinAutoRepair.ps1') | Out-String
        $LASTEXITCODE | Should -Be 0
        $detOut | Should -Match 'installed'

        $compOut = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $Root 'Intune\Compliance\Discover-WinAutoRepairCompliance.ps1') | Out-String
        $LASTEXITCODE | Should -Be 0
        $comp = $compOut.Trim() | ConvertFrom-Json
        $comp.EngineInstalled | Should -BeTrue
        $comp.SyncTaskReady | Should -BeTrue
        $comp.LastRunHealthy | Should -BeTrue
        $comp.DaysSinceLastSuccess | Should -BeLessOrEqual 1
    }

    It 'Desinstala removendo tarefas, arquivos, estado e StateFlags (mantém os logs e registra evento 1021)' {
        Invoke-Engine -Arguments @('-Mode', 'Uninstall') | Should -Be 0
        Get-ScheduledTask -TaskPath $TaskPath -ErrorAction SilentlyContinue | Should -BeNullOrEmpty
        Test-Path (Split-Path $Engine) | Should -BeFalse
        Test-Path $StateKey | Should -BeFalse
        (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\Temporary Files' -ErrorAction SilentlyContinue).StateFlags4242 | Should -BeNullOrEmpty
        Test-Path $LogFile | Should -BeTrue
        $ev = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'WinAutoRepair'; Id = 1021 } -MaxEvents 1 -ErrorAction SilentlyContinue
        $ev | Should -Not -BeNullOrEmpty
    }
}
