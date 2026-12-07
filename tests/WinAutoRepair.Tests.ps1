#requires -Modules @{ ModuleName = 'Pester'; ModuleVersion = '5.3.0' }
<#
    Testes unitários do Intune-WinAutoRepair.
    Executam em Windows PowerShell 5.1 e PowerShell 7 (Windows ou Linux).

    Invoke-Pester -Path .\tests\WinAutoRepair.Tests.ps1 -Output Detailed
#>

BeforeAll {
    $Root = Split-Path -Parent $PSScriptRoot
    $env:WINAUTOREPAIR_NO_MAIN = '1'
    . (Join-Path $Root 'src/WinAutoRepair.ps1')

    $AdmxPath = Join-Path $Root 'ADMX/WinAutoRepair.admx'
    $AdmxText = Get-Content -LiteralPath $AdmxPath -Raw -Encoding UTF8
    $Admx = [xml]$AdmxText
    $Languages = @('en-US', 'pt-BR')
    $Adml = @{}
    $AdmlText = @{}
    foreach ($lang in $Languages) {
        $p = Join-Path $Root "ADMX/$lang/WinAutoRepair.adml"
        $AdmlText[$lang] = Get-Content -LiteralPath $p -Raw -Encoding UTF8
        $Adml[$lang] = [xml]$AdmlText[$lang]
    }
    $PolicyRootKey = 'Software\Policies\WinAutoRepair'

    function Get-AdmxElements {
        param($Policy)
        if (-not $Policy.elements) { return @() }
        return @($Policy.elements.ChildNodes | Where-Object { $_.NodeType -eq 'Element' })
    }

    function Get-RelativeKey {
        param([string]$Key)
        $rel = $Key.Substring($PolicyRootKey.Length).TrimStart('\')
        return $rel
    }

    function New-TestSchedule {
        param([int]$Frequency = 2, [int]$Hour = 12, [int]$Minute = 0, [string[]]$Days = @('Wednesday'), [int]$DayOfMonth = 1, [int]$RandomDelayMinutes = 0)
        return @{ Frequency = $Frequency; Hour = $Hour; Minute = $Minute; Days = $Days; DayOfMonth = $DayOfMonth; RandomDelayMinutes = $RandomDelayMinutes }
    }

    function New-TestPolicy {
        $p = Get-WarPolicy
        return $p
    }
}

Describe 'ADMX/ADML - estrutura' {
    It 'ADMX é XML válido com namespace próprio e sem dependências externas' {
        $Admx.policyDefinitions.policyNamespaces.target.namespace | Should -Be 'SesantanaJr.Policies.WinAutoRepair'
        $Admx.policyDefinitions.policyNamespaces.using | Should -BeNullOrEmpty
        $AdmxText | Should -Not -Match 'windows:SUPPORTED'
    }

    It 'O ADMX tem menos de 1 MB (limite do Intune)' {
        (Get-Item -LiteralPath $AdmxPath).Length | Should -BeLessThan 1MB
    }

    It 'Todas as políticas são de computador e gravam somente em Software\Policies\WinAutoRepair' {
        foreach ($p in $Admx.policyDefinitions.policies.policy) {
            $p.class | Should -Be 'Machine'
            $p.key | Should -Match '^Software\\Policies\\WinAutoRepair(\\|$)'
            foreach ($e in (Get-AdmxElements $p)) {
                if ($e.key) { $e.key | Should -Match '^Software\\Policies\\WinAutoRepair(\\|$)' }
            }
        }
    }

    It 'Nomes de políticas são únicos' {
        $names = @($Admx.policyDefinitions.policies.policy | ForEach-Object { $_.name })
        ($names | Sort-Object -Unique).Count | Should -Be $names.Count
    }

    It 'Não usa comboBox (não suportado pela importação de ADMX do Intune)' {
        foreach ($lang in $Languages) { $AdmlText[$lang] | Should -Not -Match '<comboBox' }
    }

    It 'Categorias referenciadas existem' {
        $cats = @($Admx.policyDefinitions.categories.category | ForEach-Object { $_.name })
        foreach ($c in $Admx.policyDefinitions.categories.category) {
            if ($c.parentCategory) { $cats | Should -Contain $c.parentCategory.ref }
        }
        foreach ($p in $Admx.policyDefinitions.policies.policy) { $cats | Should -Contain $p.parentCategory.ref }
    }

    It 'Cada política com elementos tem uma apresentação' {
        foreach ($p in $Admx.policyDefinitions.policies.policy) {
            if ((Get-AdmxElements $p).Count -gt 0) { $p.presentation | Should -Match '^\$\(presentation\.' }
        }
    }
}

Describe 'ADMX/ADML - idioma <_>' -ForEach @('en-US', 'pt-BR') {
    BeforeAll {
        $lang = $_
        $doc = $Adml[$lang]
        $strings = @{}
        foreach ($s in $doc.policyDefinitionResources.resources.stringTable.string) { $strings[$s.id] = $s.'#text' }
        $presentations = @{}
        foreach ($pr in $doc.policyDefinitionResources.resources.presentationTable.presentation) { $presentations[$pr.id] = $pr }
    }

    It 'Todas as strings referenciadas no ADMX existem no ADML' {
        foreach ($m in [regex]::Matches($AdmxText, '\$\(string\.([A-Za-z0-9_]+)\)')) {
            $strings.ContainsKey($m.Groups[1].Value) | Should -BeTrue -Because "string '$($m.Groups[1].Value)' deve existir em $lang"
            $strings[$m.Groups[1].Value] | Should -Not -BeNullOrEmpty
        }
    }

    It 'Não há strings sem uso no ADML' {
        $used = @{}
        foreach ($m in [regex]::Matches($AdmxText, '\$\(string\.([A-Za-z0-9_]+)\)')) { $used[$m.Groups[1].Value] = $true }
        foreach ($id in $strings.Keys) { $used.ContainsKey($id) | Should -BeTrue -Because "string '$id' não é usada" }
    }

    It 'Cada apresentação referenciada existe e corresponde aos elementos da política' {
        foreach ($p in $Admx.policyDefinitions.policies.policy) {
            $elements = Get-AdmxElements $p
            if ($elements.Count -eq 0) { continue }
            $id = ([regex]::Match($p.presentation, '\$\(presentation\.([A-Za-z0-9_]+)\)')).Groups[1].Value
            $presentations.ContainsKey($id) | Should -BeTrue -Because "apresentação '$id' deve existir em $lang"
            $refs = @($presentations[$id].ChildNodes | Where-Object { $_.NodeType -eq 'Element' -and $_.refId } | ForEach-Object { $_.refId })
            $ids = @($elements | ForEach-Object { $_.id })
            foreach ($r in $refs) { $ids | Should -Contain $r }
            foreach ($e in $ids) { $refs | Should -Contain $e }
        }
    }

    It 'Tipos de controle compatíveis com os elementos' {
        $map = @{ boolean = 'checkBox'; decimal = 'decimalTextBox'; enum = 'dropdownList'; text = 'textBox' }
        foreach ($p in $Admx.policyDefinitions.policies.policy) {
            $elements = Get-AdmxElements $p
            if ($elements.Count -eq 0) { continue }
            $id = ([regex]::Match($p.presentation, '\$\(presentation\.([A-Za-z0-9_]+)\)')).Groups[1].Value
            foreach ($e in $elements) {
                $ctl = @($presentations[$id].ChildNodes | Where-Object { $_.NodeType -eq 'Element' -and $_.refId -eq $e.id })[0]
                $ctl.LocalName | Should -Be $map[$e.LocalName] -Because "$($p.name)/$($e.id)"
            }
        }
    }

    It 'Valores padrão da apresentação são iguais aos padrões do mecanismo' {
        foreach ($p in $Admx.policyDefinitions.policies.policy) {
            $elements = Get-AdmxElements $p
            if ($elements.Count -eq 0) { continue }
            $id = ([regex]::Match($p.presentation, '\$\(presentation\.([A-Za-z0-9_]+)\)')).Groups[1].Value
            foreach ($e in $elements) {
                $key = Get-RelativeKey $(if ($e.key) { $e.key } else { $p.key })
                $schema = $Script:PolicySchema | Where-Object { $_.Key -eq $key -and $_.Name -eq $e.valueName } | Select-Object -First 1
                $ctl = @($presentations[$id].ChildNodes | Where-Object { $_.NodeType -eq 'Element' -and $_.refId -eq $e.id })[0]
                switch ($ctl.LocalName) {
                    'checkBox' { ($ctl.defaultChecked -eq 'true') | Should -Be ([bool]$schema.Default) -Because "$($p.name)/$($e.id)" }
                    'decimalTextBox' { [int]$ctl.defaultValue | Should -Be ([int]$schema.Default) -Because "$($p.name)/$($e.id)" }
                    'dropdownList' {
                        $items = @($e.item)
                        [int]$items[[int]$ctl.defaultItem].value.decimal.value | Should -Be ([int]$schema.Default) -Because "$($p.name)/$($e.id)"
                    }
                    'textBox' { [string]$ctl.defaultValue | Should -Be ([string]$schema.Default) -Because "$($p.name)/$($e.id)" }
                }
            }
        }
    }
}

Describe 'ADMX x mecanismo - mapeamento de registro' {
    It 'Cada valor do ADMX é lido pelo mecanismo com o tipo correto e vice-versa' {
        $fromAdmx = @{}
        foreach ($p in $Admx.policyDefinitions.policies.policy) {
            if ($p.valueName) { $fromAdmx["$(Get-RelativeKey $p.key)|$($p.valueName)"] = 'Bool' }
            foreach ($e in (Get-AdmxElements $p)) {
                $type = switch ($e.LocalName) { 'boolean' { 'Bool' } 'decimal' { 'Int' } 'enum' { 'Int' } 'text' { 'String' } default { $e.LocalName } }
                $k = Get-RelativeKey $(if ($e.key) { $e.key } else { $p.key })
                $fromAdmx["$k|$($e.valueName)"] = $type
            }
        }
        $fromEngine = @{}
        foreach ($s in $Script:PolicySchema) { $fromEngine["$($s.Key)|$($s.Name)"] = $s.Type }

        foreach ($k in $fromAdmx.Keys) {
            $fromEngine.ContainsKey($k) | Should -BeTrue -Because "o mecanismo deve ler '$k'"
            $fromEngine[$k] | Should -Be $fromAdmx[$k] -Because "tipo de '$k'"
        }
        foreach ($k in $fromEngine.Keys) { $fromAdmx.ContainsKey($k) | Should -BeTrue -Because "'$k' deve estar no ADMX" }
    }

    It 'Limites mínimo/máximo dos decimais do ADMX são iguais aos do mecanismo' {
        foreach ($p in $Admx.policyDefinitions.policies.policy) {
            foreach ($e in (Get-AdmxElements $p) | Where-Object { $_.LocalName -eq 'decimal' }) {
                $k = Get-RelativeKey $(if ($e.key) { $e.key } else { $p.key })
                $s = $Script:PolicySchema | Where-Object { $_.Key -eq $k -and $_.Name -eq $e.valueName } | Select-Object -First 1
                [int]$e.minValue | Should -Be $s.Min -Because "$k\$($e.valueName) min"
                [int]$e.maxValue | Should -Be $s.Max -Because "$k\$($e.valueName) max"
            }
        }
    }

    It 'Valores dos itens enum estão dentro dos limites do mecanismo' {
        foreach ($p in $Admx.policyDefinitions.policies.policy) {
            foreach ($e in (Get-AdmxElements $p) | Where-Object { $_.LocalName -eq 'enum' }) {
                $k = Get-RelativeKey $(if ($e.key) { $e.key } else { $p.key })
                $s = $Script:PolicySchema | Where-Object { $_.Key -eq $k -and $_.Name -eq $e.valueName } | Select-Object -First 1
                foreach ($item in $e.item) {
                    [int]$item.value.decimal.value | Should -BeGreaterOrEqual $s.Min
                    [int]$item.value.decimal.value | Should -BeLessOrEqual $s.Max
                }
            }
        }
    }

    It 'Todos os itens da Limpeza de Disco do ADMX existem no mapa de handlers' {
        $cleanmgr = $Admx.policyDefinitions.policies.policy | Where-Object { $_.name -eq 'WAR_Cleanmgr' }
        $ids = @((Get-AdmxElements $cleanmgr) | Where-Object { $_.LocalName -eq 'boolean' } | ForEach-Object { $_.id })
        $ids.Count | Should -Be $Script:CleanmgrMap.Count
        foreach ($id in $ids) { $Script:CleanmgrMap.Contains($id) | Should -BeTrue }
    }
}

Describe 'Leitura de política' {
    It 'Converte e limita valores' {
        ConvertTo-WarPolicyValue -Entry @{ Type = 'Int'; Default = 12; Min = 0; Max = 23 } -Raw 99 | Should -Be 23
        ConvertTo-WarPolicyValue -Entry @{ Type = 'Int'; Default = 12; Min = 0; Max = 23 } -Raw -5 | Should -Be 0
        ConvertTo-WarPolicyValue -Entry @{ Type = 'Int'; Default = 12; Min = 0; Max = 23 } -Raw $null | Should -Be 12
        ConvertTo-WarPolicyValue -Entry @{ Type = 'Bool'; Default = $true } -Raw 0 | Should -BeFalse
        ConvertTo-WarPolicyValue -Entry @{ Type = 'Bool'; Default = $false } -Raw 1 | Should -BeTrue
        ConvertTo-WarPolicyValue -Entry @{ Type = 'String'; Default = '' } -Raw '  abc ' | Should -Be 'abc'
    }

    It 'Sem política configurada usa os padrões documentados' -Skip:($IsLinux -or $IsMacOS -or (Test-Path 'HKLM:\SOFTWARE\Policies\WinAutoRepair')) {
        $p = Get-WarPolicy
        $p.General.Enabled | Should -BeFalse
        $p.Schedule.Days | Should -Be @('Wednesday')
        $p.Dism.Enabled | Should -BeTrue
        $p.Sfc.Enabled | Should -BeTrue
        $p.Cleanmgr.Enabled | Should -BeFalse
    }

    It 'Padrões do esquema (independente de plataforma)' {
        $p = @{}
        foreach ($e in $Script:PolicySchema) {
            if (-not $p.ContainsKey($e.Section)) { $p[$e.Section] = @{} }
            $p[$e.Section][$e.Name] = ConvertTo-WarPolicyValue -Entry $e -Raw $null
        }
        $p.General.Enabled | Should -BeFalse
        $p.Schedule.Frequency | Should -Be 2
        $p.Schedule.Hour | Should -Be 12
        $p.Schedule.Wednesday | Should -BeTrue
        $p.Resilience.RunIfMissed | Should -BeTrue
        $p.Resilience.ResumeAfterInterruption | Should -BeTrue
        $p.Dism.Mode | Should -Be 3
        $p.Conditions.DeferIfRebootPending | Should -BeTrue
        $p.Reboot.Behavior | Should -Be 0
    }
}

Describe 'Cálculo do agendamento' {
    # 2026-12-07 é uma segunda-feira
    It 'Diária' {
        $s = New-TestSchedule -Frequency 1 -Hour 2
        Get-WarLastOccurrence -Schedule $s -Now ([datetime]'2026-12-07T08:55:00') | Should -Be ([datetime]'2026-12-07T02:00:00')
        Get-WarLastOccurrence -Schedule $s -Now ([datetime]'2026-12-07T01:00:00') | Should -Be ([datetime]'2026-12-06T02:00:00')
        Get-WarNextOccurrence -Schedule $s -Now ([datetime]'2026-12-07T08:55:00') | Should -Be ([datetime]'2026-12-08T02:00:00')
    }

    It 'Semanal com vários dias' {
        $s = New-TestSchedule -Frequency 2 -Hour 12 -Days @('Monday', 'Wednesday')
        Get-WarLastOccurrence -Schedule $s -Now ([datetime]'2026-12-07T08:55:00') | Should -Be ([datetime]'2026-12-02T12:00:00')
        Get-WarLastOccurrence -Schedule $s -Now ([datetime]'2026-12-07T13:00:00') | Should -Be ([datetime]'2026-12-07T12:00:00')
        Get-WarLastOccurrence -Schedule $s -Now ([datetime]'2026-12-07T12:00:00') | Should -Be ([datetime]'2026-12-07T12:00:00')
        Get-WarNextOccurrence -Schedule $s -Now ([datetime]'2026-12-07T13:00:00') | Should -Be ([datetime]'2026-12-09T12:00:00')
    }

    It 'Semanal com um único dia volta uma semana inteira' {
        $s = New-TestSchedule -Frequency 2 -Hour 22 -Minute 30 -Days @('Monday')
        Get-WarLastOccurrence -Schedule $s -Now ([datetime]'2026-12-07T08:00:00') | Should -Be ([datetime]'2026-11-30T22:30:00')
    }

    It 'Mensal em dia fixo' {
        $s = New-TestSchedule -Frequency 3 -Hour 3 -DayOfMonth 15
        Get-WarLastOccurrence -Schedule $s -Now ([datetime]'2026-12-07T08:55:00') | Should -Be ([datetime]'2026-11-15T03:00:00')
        Get-WarNextOccurrence -Schedule $s -Now ([datetime]'2026-12-07T08:55:00') | Should -Be ([datetime]'2026-12-15T03:00:00')
    }

    It 'Mensal 29-31 = último dia do mês (inclusive fevereiro)' {
        $s = New-TestSchedule -Frequency 3 -Hour 23 -DayOfMonth 31
        Get-WarLastOccurrence -Schedule $s -Now ([datetime]'2026-12-07T08:55:00') | Should -Be ([datetime]'2026-11-30T23:00:00')
        Get-WarLastOccurrence -Schedule $s -Now ([datetime]'2027-03-01T01:00:00') | Should -Be ([datetime]'2027-02-28T23:00:00')
        Get-WarNextOccurrence -Schedule $s -Now ([datetime]'2027-02-01T00:00:00') | Should -Be ([datetime]'2027-02-28T23:00:00')
    }

    It 'Texto do agendamento' {
        Get-WarScheduleText (New-TestSchedule -Frequency 2 -Hour 12 -Days @('Monday', 'Wednesday') -RandomDelayMinutes 30) | Should -Be 'Semanal (Seg, Qua) às 12:00, atraso aleatório de até 30 min'
        Get-WarScheduleText (New-TestSchedule -Frequency 3 -Hour 3 -DayOfMonth 30) | Should -Be 'Mensal (último dia) às 03:00'
    }
}

Describe 'XML das tarefas agendadas' {
    BeforeAll {
        $base = @{}
        foreach ($e in $Script:PolicySchema) {
            if (-not $base.ContainsKey($e.Section)) { $base[$e.Section] = @{} }
            $base[$e.Section][$e.Name] = ConvertTo-WarPolicyValue -Entry $e -Raw $null
        }
        $base.Schedule.Days = @('Wednesday')
        $tns = @{ t = 'http://schemas.microsoft.com/windows/2004/02/mit/task' }
    }

    It 'Manutenção semanal: SYSTEM, dias, atraso aleatório, condições' {
        $base.Schedule.Days = @('Monday', 'Friday')
        $base.Schedule.Hour = 3; $base.Schedule.Minute = 30
        [xml]$x = New-WarMaintenanceTaskXml -Policy $base
        $x.Task.Principals.Principal.UserId | Should -Be 'S-1-5-18'
        $x.Task.Principals.Principal.RunLevel | Should -Be 'HighestAvailable'
        $x.Task.Triggers.CalendarTrigger.StartBoundary | Should -Be '2024-01-01T03:30:00'
        $x.Task.Triggers.CalendarTrigger.RandomDelay | Should -Be 'PT30M'
        @($x.Task.Triggers.CalendarTrigger.ScheduleByWeek.DaysOfWeek.ChildNodes | ForEach-Object { $_.LocalName }) | Should -Be @('Monday', 'Friday')
        $x.Task.Settings.DisallowStartIfOnBatteries | Should -Be 'true'
        $x.Task.Settings.StopIfGoingOnBatteries | Should -Be 'false'
        $x.Task.Settings.StartWhenAvailable | Should -Be 'true'
        $x.Task.Settings.MultipleInstancesPolicy | Should -Be 'IgnoreNew'
        $x.Task.Settings.ExecutionTimeLimit | Should -Be 'PT5H'
        $x.Task.Actions.Exec.Arguments | Should -Match '-Mode Run -Trigger Scheduled'
        $x.Task.Actions.Exec.Arguments | Should -Match 'WinAutoRepair\\WinAutoRepair\.ps1'
    }

    It 'Manutenção mensal no último dia usa Day=Last' {
        $base.Schedule.Frequency = 3; $base.Schedule.DayOfMonth = 31
        [xml]$x = New-WarMaintenanceTaskXml -Policy $base
        $x.Task.Triggers.CalendarTrigger.ScheduleByMonth.DaysOfMonth.Day | Should -Be 'Last'
        @($x.Task.Triggers.CalendarTrigger.ScheduleByMonth.Months.ChildNodes).Count | Should -Be 12
    }

    It 'Manutenção diária, bateria permitida, sem atraso aleatório, ativar computador' {
        $base.Schedule.Frequency = 1; $base.Schedule.RandomDelayMinutes = 0
        $base.Conditions.AllowOnBattery = $true; $base.Resilience.WakeToRun = $true; $base.Resilience.RunIfMissed = $false
        [xml]$x = New-WarMaintenanceTaskXml -Policy $base
        $x.Task.Triggers.CalendarTrigger.ScheduleByDay.DaysInterval | Should -Be '1'
        $x.Task.Triggers.CalendarTrigger.RandomDelay | Should -BeNullOrEmpty
        $x.Task.Settings.DisallowStartIfOnBatteries | Should -Be 'false'
        $x.Task.Settings.WakeToRun | Should -Be 'true'
        $x.Task.Settings.StartWhenAvailable | Should -Be 'false'
    }

    It 'Ordem dos elementos do gatilho segue o esquema do Agendador (Repetition/StartBoundary/Enabled/RandomDelay/ScheduleBy)' {
        $base.Schedule.Frequency = 2; $base.Schedule.RandomDelayMinutes = 15
        [xml]$x = New-WarMaintenanceTaskXml -Policy $base
        @($x.Task.Triggers.CalendarTrigger.ChildNodes | ForEach-Object { $_.LocalName }) | Should -Be @('StartBoundary', 'Enabled', 'RandomDelay', 'ScheduleByWeek')
        [xml]$s = New-WarSyncTaskXml
        @($s.Task.Triggers.CalendarTrigger.ChildNodes | ForEach-Object { $_.LocalName }) | Should -Be @('Repetition', 'StartBoundary', 'Enabled', 'ScheduleByDay')
        @($s.Task.Triggers.EventTrigger.ChildNodes | ForEach-Object { $_.LocalName }) | Should -Be @('Enabled', 'Subscription', 'Delay')
    }

    It 'Sincronização: inicialização, retomada (Inicialização Rápida/suspensão) e a cada hora' {
        [xml]$x = New-WarSyncTaskXml
        $x.Task.Triggers.BootTrigger | Should -Not -BeNullOrEmpty
        $x.Task.Triggers.EventTrigger.Subscription | Should -Match 'Microsoft-Windows-Power-Troubleshooter'
        $x.Task.Triggers.EventTrigger.Subscription | Should -Match 'Microsoft-Windows-Kernel-Boot'
        [xml]$sub = $x.Task.Triggers.EventTrigger.Subscription
        $sub.QueryList.Query.Select.'#text' | Should -Match 'EventID=27'
        $x.Task.Triggers.CalendarTrigger.Repetition.Interval | Should -Be 'PT1H'
        $x.Task.Settings.DisallowStartIfOnBatteries | Should -Be 'false'
        $x.Task.Actions.Exec.Arguments | Should -Match '-Mode Sync -Trigger Task'
    }

    It 'Hash de agendamento muda somente quando o agendamento muda' {
        $a = Get-WarScheduleHash -Policy $base
        $base.Logging.Level = 2
        Get-WarScheduleHash -Policy $base | Should -Be $a
        $base.Schedule.Hour = ($base.Schedule.Hour + 1) % 24
        Get-WarScheduleHash -Policy $base | Should -Not -Be $a
    }
}

Describe 'Decodificação da saída das ferramentas' {
    It 'SFC (UTF-16LE) remove o progresso e mantém o resultado' {
        $text = "`r`nBeginning system scan.  This process will take some time.`r`n`r`nVerification 5% complete.`rVerification 100% complete.`r`n`r`nWindows Resource Protection did not find any integrity violations.`r`n"
        $lines = ConvertFrom-WarProcessBytes -Bytes ([Text.Encoding]::Unicode.GetBytes($text))
        $lines | Should -Contain 'Windows Resource Protection did not find any integrity violations.'
        ($lines | Where-Object { $_ -match '%' }) | Should -BeNullOrEmpty
    }

    It 'DISM remove barras de progresso e mantém mensagens' {
        $text = "Deployment Image Servicing and Management tool`r`nVersion: 10.0.22621.2792`r`n`r`n[===                        5.0%                           ] `r[==========================100.0%==========================] The restore operation completed successfully.`r`nThe operation completed successfully.`r`n"
        $lines = ConvertFrom-WarProcessBytes -Bytes ([Text.Encoding]::ASCII.GetBytes($text))
        $lines | Should -Contain 'The restore operation completed successfully.'
        $lines | Should -Contain 'Version: 10.0.22621.2792'
        ($lines | Where-Object { $_ -match '\[=' }) | Should -BeNullOrEmpty
    }

    It 'Saída vazia' {
        @(ConvertFrom-WarProcessBytes -Bytes @()).Count | Should -Be 0
    }
}

Describe 'Classificação do resultado do SFC' {
    It '<Expected> - <Text>' -ForEach @(
        @{ Text = 'Windows Resource Protection did not find any integrity violations.'; Expected = 'NoViolations' }
        @{ Text = 'A Proteção de Recursos do Windows não encontrou nenhuma violação de integridade.'; Expected = 'NoViolations' }
        @{ Text = 'Windows Resource Protection found corrupt files and successfully repaired them.'; Expected = 'Repaired' }
        @{ Text = 'A Proteção de Recursos do Windows encontrou arquivos corrompidos e os reparou com êxito.'; Expected = 'Repaired' }
        @{ Text = 'Windows Resource Protection found corrupt files but was unable to fix some of them.'; Expected = 'Unrepaired' }
        @{ Text = 'A Proteção de Recursos do Windows encontrou arquivos corrompidos, mas não pôde corrigir alguns deles.'; Expected = 'Unrepaired' }
        @{ Text = 'There is a system repair pending which requires reboot to complete.'; Expected = 'PendingReboot' }
        @{ Text = 'Windows Resource Protection found integrity violations.'; Expected = 'CorruptionFound' }
        @{ Text = 'Windows Resource Protection could not perform the requested operation.'; Expected = 'Failed' }
    ) {
        Get-WarSfcResult -Output @($Text) -SrLines @() | Should -Be $Expected
    }

    It 'Usa o CBS.log quando a saída não é reconhecida (qualquer idioma)' {
        Get-WarSfcResult -Output @('Systemdateiprüfung ...') -SrLines @('2026-12-07 02:10:11, Info  CSI  00000008 [SR] Verify complete') | Should -Be 'NoViolations'
        Get-WarSfcResult -Output @('...') -SrLines @('[SR] Repairing corrupted file \??\C:\Windows\System32\x.dll from store', '[SR] Verify complete') | Should -Be 'Repaired'
        Get-WarSfcResult -Output @('...') -SrLines @('[SR] Could not reproject corrupted file \??\C:\Windows\x.dll') | Should -Be 'Unrepaired'
        Get-WarSfcResult -Output @('...') -SrLines @() | Should -Be 'Unknown'
    }
}

Describe 'Utilitários' {
    It 'Formata bytes e durações' {
        Format-WarBytes 0 | Should -Match 'bytes'
        Format-WarBytes (3.42GB) | Should -Match '^3[\.,]42 GB$'
        Format-WarDuration ([timespan]::FromSeconds(42)) | Should -Be '42s'
        Format-WarDuration ([timespan]::FromSeconds(125)) | Should -Be '2m05s'
        Format-WarDuration ([timespan]::FromMinutes(135)) | Should -Be '2h15m00s'
    }

    It 'ISO 8601 ida e volta em UTC' {
        $d = [datetime]'2026-12-07T08:55:17'
        $iso = ConvertTo-WarIso $d
        (ConvertFrom-WarIso $iso) | Should -Be $d.ToUniversalTime()
        ConvertFrom-WarIso '' | Should -BeNullOrEmpty
        ConvertFrom-WarIso 'lixo' | Should -BeNullOrEmpty
    }

    It 'Update-WarCoveredOccurrence avança LastCoveredOccurrence sem nunca retroceder' {
        $script:mockCovered = $null
        Mock Get-WarStateDate { return $script:mockCovered }
        Mock Set-WarState { param($Name, $Value) if ($Name -eq 'LastCoveredOccurrence') { $script:mockCovered = ConvertFrom-WarIso $Value } }

        $t1 = ([datetime]'2026-12-07T03:30:00').ToUniversalTime()
        $tOlder = ([datetime]'2026-12-06T12:37:00').ToUniversalTime()
        $tNewer = ([datetime]'2026-12-08T03:30:00').ToUniversalTime()

        Update-WarCoveredOccurrence -Occurrence $t1
        $script:mockCovered | Should -Be $t1

        Update-WarCoveredOccurrence -Occurrence $tOlder
        $script:mockCovered | Should -Be $t1

        Update-WarCoveredOccurrence -Occurrence $tNewer
        $script:mockCovered | Should -Be $tNewer
    }

    It 'Códigos de erro do DISM em hexadecimal' {
        Get-WarHex -2146498529 | Should -Be '0x800F081F'
        Get-WarHex 3010 | Should -Be '0x00000BC2'
    }

    It 'Linha de log no formato CMTrace' {
        $tmp = Join-Path ([IO.Path]::GetTempPath()) ("war-test-{0}.log" -f [guid]::NewGuid())
        try {
            $Script:LogFile = $tmp
            $Script:LogLevel = 1
            Write-WarLog 'Manutenção concluída: Sucesso' -Component 'Run'
            Write-WarLog 'detalhe' -Level Verbose
            $content = [IO.File]::ReadAllText($tmp, [Text.Encoding]::UTF8)
            $content | Should -Match '^<!\[LOG\[Manutenção concluída: Sucesso\]LOG\]!><time="\d{2}:\d{2}:\d{2}\.\d{3}[+-]\d+" date="\d{2}-\d{2}-\d{4}" component="Run" context="" type="1" thread="\d+" file="WinAutoRepair.ps1">'
            $content | Should -Not -Match 'detalhe'
            [IO.File]::ReadAllBytes($tmp)[0..2] | Should -Be @(0xEF, 0xBB, 0xBF)
        }
        finally { $Script:LogFile = $null; Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }
    }

    It 'Remove-WarOldItems apaga somente itens antigos e não segue links' -Skip:(-not ($IsWindows -or $PSVersionTable.PSEdition -eq 'Desktop')) {
        $root = Join-Path ([IO.Path]::GetTempPath()) ("war-clean-{0}" -f [guid]::NewGuid())
        $outside = Join-Path ([IO.Path]::GetTempPath()) ("war-outside-{0}" -f [guid]::NewGuid())
        try {
            $null = New-Item -ItemType Directory -Path (Join-Path $root 'sub') -Force
            $null = New-Item -ItemType Directory -Path $outside -Force
            $old = Join-Path $root 'sub\old.tmp'; $new = Join-Path $root 'new.tmp'; $keep = Join-Path $outside 'keep.tmp'
            'x' | Set-Content $old; 'y' | Set-Content $new; 'z' | Set-Content $keep
            foreach ($f in @($old, $keep)) { $i = Get-Item $f; $i.CreationTime = (Get-Date).AddDays(-30); $i.LastWriteTime = (Get-Date).AddDays(-30) }
            $null = cmd /c mklink /J (Join-Path $root 'link') $outside
            $r = Remove-WarOldItems -Root $root -Cutoff (Get-Date).AddDays(-7)
            $r.Files | Should -Be 1
            Test-Path $old | Should -BeFalse
            Test-Path $new | Should -BeTrue
            Test-Path $keep | Should -BeTrue
        }
        finally {
            cmd /c rmdir (Join-Path $root 'link') 2>$null
            Remove-Item $root, $outside -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

Describe 'Codificação dos arquivos' {
    It 'O mecanismo está em UTF-8 com BOM (necessário para acentos no Windows PowerShell 5.1)' {
        $bytes = [IO.File]::ReadAllBytes((Join-Path $Root 'src/WinAutoRepair.ps1'))
        $bytes[0..2] | Should -Be @(0xEF, 0xBB, 0xBF)
    }

    It 'Scripts do Intune são ASCII puro (sem BOM)' {
        foreach ($f in Get-ChildItem -LiteralPath (Join-Path $Root 'Intune') -Recurse -Filter '*.ps1') {
            $bytes = [IO.File]::ReadAllBytes($f.FullName)
            ($bytes | Where-Object { $_ -gt 127 }).Count | Should -Be 0 -Because $f.Name
        }
    }

    It 'Versão do mecanismo é igual à exigida pelo script de detecção' {
        $detect = Get-Content -Raw -LiteralPath (Join-Path $Root 'Intune/Win32App/Detect-WinAutoRepair.ps1')
        $detect | Should -Match ("RequiredVersion = '{0}'" -f [regex]::Escape($Script:WarVersion))
    }

    It 'Regras JSON de Conformidade Personalizada do Intune são válidas e correspondem ao script de descoberta' {
        $rulesPath = Join-Path $Root 'Intune/Compliance/WinAutoRepair-ComplianceRules.json'
        $discoverPath = Join-Path $Root 'Intune/Compliance/Discover-WinAutoRepairCompliance.ps1'
        $rulesObj = Get-Content -Raw -LiteralPath $rulesPath -Encoding UTF8 | ConvertFrom-Json
        $discoverText = Get-Content -Raw -LiteralPath $discoverPath -Encoding UTF8
        $rulesObj.Rules.Count | Should -Be 4
        foreach ($rule in $rulesObj.Rules) {
            $discoverText | Should -Match ([regex]::Escape($rule.SettingName))
            @($rule.RemediationStrings | ForEach-Object { $_.Language }) | Should -Contain 'en_US'
            @($rule.RemediationStrings | ForEach-Object { $_.Language }) | Should -Contain 'pt_BR'
        }
    }

    It 'Export-WarStatusJson grava um arquivo JSON válido sem BOM na pasta de logs' {
        $tmpDir = Join-Path ([IO.Path]::GetTempPath()) ("war-json-{0}" -f [guid]::NewGuid())
        $null = New-Item -ItemType Directory -Path $tmpDir -Force
        try {
            $Script:LogDir = $tmpDir
            $pol = @{}
            foreach ($e in $Script:PolicySchema) {
                if (-not $pol.ContainsKey($e.Section)) { $pol[$e.Section] = @{} }
                $pol[$e.Section][$e.Name] = ConvertTo-WarPolicyValue -Entry $e -Raw $null
            }
            $pol.Schedule.Days = @('Wednesday')
            $step = [pscustomobject]@{ Name = 'DISM CheckHealth'; Status = 'Success'; ExitCode = 0; Detail = 'OK'; RebootRequired = $false; Health = 'Healthy'; Duration = [timespan]::FromSeconds(2) }
            Export-WarStatusJson -Policy $pol -Steps @($step) -RunStart (Get-Date).AddSeconds(-2) -Duration ([timespan]::FromSeconds(2)) -Overall 'Success' -Reason 'Scheduled' -Scope 'All' -Summary 'DISM CheckHealth=Success/Healthy' -FreedBytes 1048576 -RebootRequired $false
            $jsonPath = Join-Path $tmpDir 'WinAutoRepair-Status.json'
            Test-Path -LiteralPath $jsonPath | Should -BeTrue
            $bytes = [IO.File]::ReadAllBytes($jsonPath)
            $bytes[0] | Should -Be 0x7B # '{' sem BOM
            $parsed = [IO.File]::ReadAllText($jsonPath, [Text.Encoding]::UTF8) | ConvertFrom-Json
            $parsed.engineVersion | Should -Be $Script:WarVersion
            $parsed.lastRun.result | Should -Be 'Success'
            $parsed.lastRun.steps[0].health | Should -Be 'Healthy'
        }
        finally {
            $Script:LogDir = $null
            Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
