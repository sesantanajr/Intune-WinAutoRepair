#requires -Version 5.1
<#
.SYNOPSIS
    WinAutoRepair - manutenção automática do Windows (DISM, SFC e Limpeza de Disco) no contexto SYSTEM,
    controlada por políticas ADMX/ADML (Microsoft Intune ou GPO).

.DESCRIPTION
    Mecanismo único (arquivo .ps1 autossuficiente) que:
      * Instala-se em "%ProgramFiles%\WinAutoRepair" e cria duas tarefas agendadas executadas como SYSTEM:
          \WinAutoRepair\WinAutoRepair - Sync         -> inicialização, retomada (suspensão/hibernação/Inicialização
                                                         Rápida) e a cada hora: aplica a política, recria a tarefa de
                                                         manutenção e dispara execuções perdidas/interrompidas.
          \WinAutoRepair\WinAutoRepair - Maintenance  -> dias/horário definidos na política (silenciosa).
      * Executa DISM /Online /Cleanup-Image, SFC e cleanmgr /sagerun de forma silenciosa, com tempo limite.
      * Grava logs no formato CMTrace em C:\ProgramData\Microsoft\IntuneManagementExtension\Logs.
      * Retoma a manutenção na próxima inicialização se o dispositivo estava desligado no horário agendado
        ou se foi reiniciado/desligado durante a execução.

    As políticas ficam em HKLM\SOFTWARE\Policies\WinAutoRepair (ADMX\WinAutoRepair.admx).
    O estado de execução fica em HKLM\SOFTWARE\WinAutoRepair.

.PARAMETER Mode
    Auto       (padrão) Instala quando executado fora da pasta de instalação; sincroniza quando executado de dentro dela.
               Isso permite enviar este arquivo diretamente como "Script de plataforma" no Intune.
    Install    Instala/atualiza o mecanismo e as tarefas agendadas.
    Uninstall  Remove tarefas, arquivos e estado (os logs são mantidos).
    Sync       Aplica a política e dispara execuções pendentes (usado pela tarefa de sincronização).
    Run        Executa a manutenção (usado pela tarefa de manutenção).
    Status     Exibe o estado atual.

.PARAMETER Trigger
    Origem do disparo: Manual (padrão), Scheduled (tarefa de manutenção) ou Task (tarefa de sincronização).

.PARAMETER Force
    Somente com -Mode Run: executa imediatamente, ignorando o agendamento e as condições de energia/espaço.

.PARAMETER Json
    Somente com -Mode Status: exibe o status em JSON estruturado (compatível com ConvertFrom-Json).

.EXAMPLE
    powershell.exe -ExecutionPolicy Bypass -File .\WinAutoRepair.ps1 -Mode Install

.EXAMPLE
    & "$env:ProgramFiles\WinAutoRepair\WinAutoRepair.ps1" -Mode Run -Force

.NOTES
    Projeto : https://github.com/sesantanajr/Intune-WinAutoRepair
    Autor   : Sérgio Sant'Ana Júnior
    Licença : MIT
    Requer  : Windows 10/11 ou Windows Server 2016+, Windows PowerShell 5.1, execução como SYSTEM ou administrador.
#>
[CmdletBinding()]
param(
    [ValidateSet('Auto', 'Install', 'Uninstall', 'Sync', 'Run', 'Status')]
    [string]$Mode = 'Auto',

    [ValidateSet('Manual', 'Scheduled', 'Task')]
    [string]$Trigger = 'Manual',

    [switch]$Force,

    [switch]$Json
)

# =====================================================================================================
#  Constantes
# =====================================================================================================
$Script:WarVersion = '1.0.0'

$Script:ProgramFilesDir = if ($env:ProgramW6432) { $env:ProgramW6432 } elseif ($env:ProgramFiles) { $env:ProgramFiles } else { 'C:\Program Files' }
$Script:ProgramDataDir = if ($env:ProgramData) { $env:ProgramData } else { 'C:\ProgramData' }
$Script:WindowsDir = if ($env:SystemRoot) { $env:SystemRoot } else { 'C:\Windows' }

$Script:War = @{
    Name           = 'WinAutoRepair'
    InstallDir     = "$($Script:ProgramFilesDir)\WinAutoRepair"
    EngineFile     = 'WinAutoRepair.ps1'
    PolicyRoot     = 'HKLM:\SOFTWARE\Policies\WinAutoRepair'
    StateKey       = 'HKLM:\SOFTWARE\WinAutoRepair'
    TaskPath       = '\WinAutoRepair\'
    TaskRun        = 'WinAutoRepair - Maintenance'
    TaskSync       = 'WinAutoRepair - Sync'
    ImeRoot        = "$($Script:ProgramDataDir)\Microsoft\IntuneManagementExtension"
    ImeLogDir      = "$($Script:ProgramDataDir)\Microsoft\IntuneManagementExtension\Logs"
    FallbackLogDir = "$($Script:ProgramDataDir)\WinAutoRepair\Logs"
    LogName        = 'WinAutoRepair.log'
    DismLogName    = 'WinAutoRepair-DISM.log'
    SfcLogName     = 'WinAutoRepair-SFC.log'
    StatusJsonName = 'WinAutoRepair-Status.json'
    SageSet        = 4242
    VolumeCaches   = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches'
    EventSource    = 'WinAutoRepair'
    RunMutex       = 'Global\WinAutoRepair.Run'
    SyncMutex      = 'Global\WinAutoRepair.Sync'
    CatchUpGraceMinutes = 30
}
$Script:War.EnginePath = "$($Script:War.InstallDir)\$($Script:War.EngineFile)"

# Itens da Limpeza de Disco (ID da política -> chaves em ...\Explorer\VolumeCaches). Itens ausentes são ignorados.
$Script:CleanmgrMap = [ordered]@{
    TemporarySetupFiles    = @{ Default = $true;  Handlers = @('Temporary Setup Files') }
    DownloadedProgramFiles = @{ Default = $true;  Handlers = @('Downloaded Program Files') }
    InternetCacheFiles     = @{ Default = $true;  Handlers = @('Internet Cache Files') }
    WindowsErrorReporting  = @{ Default = $true;  Handlers = @('Windows Error Reporting Files', 'Windows Error Reporting Archive Files', 'Windows Error Reporting Queue Files', 'Windows Error Reporting System Archive Files', 'Windows Error Reporting System Queue Files', 'Windows Error Reporting Temp Files') }
    DeliveryOptimization   = @{ Default = $true;  Handlers = @('Delivery Optimization Files') }
    TemporaryFiles         = @{ Default = $true;  Handlers = @('Temporary Files') }
    ThumbnailCache         = @{ Default = $true;  Handlers = @('Thumbnail Cache') }
    DirectXShaderCache     = @{ Default = $true;  Handlers = @('D3D Shader Cache') }
    WindowsDefender        = @{ Default = $true;  Handlers = @('Windows Defender') }
    SetupLogFiles          = @{ Default = $true;  Handlers = @('Setup Log Files', 'Windows Upgrade Log Files') }
    MemoryDumps            = @{ Default = $true;  Handlers = @('System error memory dump files', 'System error minidump files') }
    OldChkDskFiles         = @{ Default = $true;  Handlers = @('Old ChkDsk Files') }
    RetailDemo             = @{ Default = $true;  Handlers = @('RetailDemo Offline Content') }
    ActiveSetupTemp        = @{ Default = $true;  Handlers = @('Active Setup Temp Folders') }
    BranchCache            = @{ Default = $true;  Handlers = @('BranchCache') }
    FeedbackHub            = @{ Default = $true;  Handlers = @('Feedback Hub Archive log files') }
    DiagnosticDataViewer   = @{ Default = $true;  Handlers = @('Diagnostic Data Viewer database files') }
    OfflinePages           = @{ Default = $true;  Handlers = @('Offline Pages Files') }
    TemporarySyncFiles     = @{ Default = $true;  Handlers = @('Temporary Sync Files') }
    ContentIndexer         = @{ Default = $false; Handlers = @('Content Indexer Cleaner') }
    UpdateCleanup          = @{ Default = $true;  Handlers = @('Update Cleanup') }
    RecycleBin             = @{ Default = $false; Handlers = @('Recycle Bin') }
    DeviceDriverPackages   = @{ Default = $false; Handlers = @('Device Driver Packages') }
    LanguagePacks          = @{ Default = $false; Handlers = @('Language Pack') }
    UserFileVersions       = @{ Default = $false; Handlers = @('User file versions') }
    UpgradeDiscardedFiles  = @{ Default = $false; Handlers = @('Upgrade Discarded Files') }
    WindowsESDFiles        = @{ Default = $false; Handlers = @('Windows ESD installation files') }
    PreviousInstallations  = @{ Default = $false; Handlers = @('Previous Installations') }
}

# Esquema das políticas: Seção, Subchave (em HKLM\SOFTWARE\Policies\WinAutoRepair), Valor, Tipo, Padrão, Mín, Máx.
# Deve corresponder exatamente ao ADMX (validado pelos testes em tests\).
$Script:PolicySchema = @(
    @{ Section = 'General';          Key = '';                 Name = 'Enabled';                 Type = 'Bool';   Default = $false }
    @{ Section = 'General';          Key = '';                 Name = 'RunNowToken';             Type = 'String'; Default = '' }

    @{ Section = 'Schedule';         Key = 'Schedule';         Name = 'Frequency';               Type = 'Int';    Default = 2;   Min = 1; Max = 3 }
    @{ Section = 'Schedule';         Key = 'Schedule';         Name = 'Hour';                    Type = 'Int';    Default = 12;  Min = 0; Max = 23 }
    @{ Section = 'Schedule';         Key = 'Schedule';         Name = 'Minute';                  Type = 'Int';    Default = 0;   Min = 0; Max = 59 }
    @{ Section = 'Schedule';         Key = 'Schedule';         Name = 'Sunday';                  Type = 'Bool';   Default = $false }
    @{ Section = 'Schedule';         Key = 'Schedule';         Name = 'Monday';                  Type = 'Bool';   Default = $false }
    @{ Section = 'Schedule';         Key = 'Schedule';         Name = 'Tuesday';                 Type = 'Bool';   Default = $false }
    @{ Section = 'Schedule';         Key = 'Schedule';         Name = 'Wednesday';               Type = 'Bool';   Default = $true }
    @{ Section = 'Schedule';         Key = 'Schedule';         Name = 'Thursday';                Type = 'Bool';   Default = $false }
    @{ Section = 'Schedule';         Key = 'Schedule';         Name = 'Friday';                  Type = 'Bool';   Default = $false }
    @{ Section = 'Schedule';         Key = 'Schedule';         Name = 'Saturday';                Type = 'Bool';   Default = $false }
    @{ Section = 'Schedule';         Key = 'Schedule';         Name = 'DayOfMonth';              Type = 'Int';    Default = 1;   Min = 1; Max = 31 }
    @{ Section = 'Schedule';         Key = 'Schedule';         Name = 'RandomDelayMinutes';      Type = 'Int';    Default = 30;  Min = 0; Max = 240 }

    @{ Section = 'Resilience';       Key = 'Resilience';       Name = 'RunIfMissed';             Type = 'Bool';   Default = $true }
    @{ Section = 'Resilience';       Key = 'Resilience';       Name = 'ResumeAfterInterruption'; Type = 'Bool';   Default = $true }
    @{ Section = 'Resilience';       Key = 'Resilience';       Name = 'StartupDelayMinutes';     Type = 'Int';    Default = 10;  Min = 1; Max = 120 }
    @{ Section = 'Resilience';       Key = 'Resilience';       Name = 'MaxResumeAttempts';       Type = 'Int';    Default = 3;   Min = 1; Max = 10 }
    @{ Section = 'Resilience';       Key = 'Resilience';       Name = 'WakeToRun';               Type = 'Bool';   Default = $false }

    @{ Section = 'Conditions';       Key = 'Conditions';       Name = 'AllowOnBattery';          Type = 'Bool';   Default = $false }
    @{ Section = 'Conditions';       Key = 'Conditions';       Name = 'MinBatteryPercent';       Type = 'Int';    Default = 40;  Min = 0; Max = 100 }
    @{ Section = 'Conditions';       Key = 'Conditions';       Name = 'MinFreeSpaceGB';          Type = 'Int';    Default = 2;   Min = 0; Max = 200 }
    @{ Section = 'Conditions';       Key = 'Conditions';       Name = 'MaxRuntimeHours';         Type = 'Int';    Default = 4;   Min = 1; Max = 24 }
    @{ Section = 'Conditions';       Key = 'Conditions';       Name = 'DeferIfRebootPending';    Type = 'Bool';   Default = $true }

    @{ Section = 'Repair';           Key = 'Repair';           Name = 'Order';                   Type = 'Int';    Default = 1;   Min = 1; Max = 3 }

    @{ Section = 'Dism';             Key = 'DISM';             Name = 'Enabled';                 Type = 'Bool';   Default = $true }
    @{ Section = 'Dism';             Key = 'DISM';             Name = 'Mode';                    Type = 'Int';    Default = 3;   Min = 1; Max = 4 }
    @{ Section = 'Dism';             Key = 'DISM';             Name = 'Source';                  Type = 'String'; Default = '' }
    @{ Section = 'Dism';             Key = 'DISM';             Name = 'LimitAccess';             Type = 'Bool';   Default = $false }
    @{ Section = 'Dism';             Key = 'DISM';             Name = 'TimeoutMinutes';          Type = 'Int';    Default = 120; Min = 10; Max = 600 }

    @{ Section = 'ComponentCleanup'; Key = 'ComponentCleanup'; Name = 'Enabled';                 Type = 'Bool';   Default = $false }
    @{ Section = 'ComponentCleanup'; Key = 'ComponentCleanup'; Name = 'ResetBase';               Type = 'Bool';   Default = $false }
    @{ Section = 'ComponentCleanup'; Key = 'ComponentCleanup'; Name = 'TimeoutMinutes';          Type = 'Int';    Default = 90;  Min = 10; Max = 600 }

    @{ Section = 'Sfc';              Key = 'SFC';              Name = 'Enabled';                 Type = 'Bool';   Default = $true }
    @{ Section = 'Sfc';              Key = 'SFC';              Name = 'Mode';                    Type = 'Int';    Default = 1;   Min = 1; Max = 2 }
    @{ Section = 'Sfc';              Key = 'SFC';              Name = 'TimeoutMinutes';          Type = 'Int';    Default = 90;  Min = 10; Max = 300 }

    @{ Section = 'Cleanmgr';         Key = 'Cleanmgr';         Name = 'Enabled';                 Type = 'Bool';   Default = $false }
    @{ Section = 'Cleanmgr';         Key = 'Cleanmgr';         Name = 'TimeoutMinutes';          Type = 'Int';    Default = 60;  Min = 5; Max = 240 }

    @{ Section = 'ExtendedCleanup';  Key = 'ExtendedCleanup';  Name = 'Enabled';                 Type = 'Bool';   Default = $false }
    @{ Section = 'ExtendedCleanup';  Key = 'ExtendedCleanup';  Name = 'RecycleBinAllUsers';      Type = 'Bool';   Default = $false }
    @{ Section = 'ExtendedCleanup';  Key = 'ExtendedCleanup';  Name = 'RecycleBinAgeDays';       Type = 'Int';    Default = 30;  Min = 0; Max = 365 }
    @{ Section = 'ExtendedCleanup';  Key = 'ExtendedCleanup';  Name = 'UserTempAllProfiles';     Type = 'Bool';   Default = $true }
    @{ Section = 'ExtendedCleanup';  Key = 'ExtendedCleanup';  Name = 'WindowsTemp';             Type = 'Bool';   Default = $true }
    @{ Section = 'ExtendedCleanup';  Key = 'ExtendedCleanup';  Name = 'TempAgeDays';             Type = 'Int';    Default = 7;   Min = 1; Max = 365 }

    @{ Section = 'Logging';          Key = 'Logging';          Name = 'Level';                   Type = 'Int';    Default = 1;   Min = 1; Max = 2 }
    @{ Section = 'Logging';          Key = 'Logging';          Name = 'MaxLogSizeMB';            Type = 'Int';    Default = 5;   Min = 1; Max = 50 }
    @{ Section = 'Logging';          Key = 'Logging';          Name = 'LogArchives';             Type = 'Int';    Default = 3;   Min = 0; Max = 10 }
    @{ Section = 'Logging';          Key = 'Logging';          Name = 'EventLog';                Type = 'Bool';   Default = $true }
    @{ Section = 'Logging';          Key = 'Logging';          Name = 'CollectSfcDetails';       Type = 'Bool';   Default = $true }
    @{ Section = 'Logging';          Key = 'Logging';          Name = 'CollectDismLog';          Type = 'Bool';   Default = $true }
    @{ Section = 'Logging';          Key = 'Logging';          Name = 'LogDirectory';            Type = 'String'; Default = '' }

    @{ Section = 'Reboot';           Key = 'Reboot';           Name = 'Behavior';                Type = 'Int';    Default = 0;   Min = 0; Max = 2 }
    @{ Section = 'Reboot';           Key = 'Reboot';           Name = 'CountdownMinutes';        Type = 'Int';    Default = 30;  Min = 5; Max = 1440 }
    @{ Section = 'Reboot';           Key = 'Reboot';           Name = 'Message';                 Type = 'String'; Default = '' }
)
foreach ($cat in $Script:CleanmgrMap.Keys) {
    $Script:PolicySchema += @{ Section = 'Cleanmgr'; Key = 'Cleanmgr'; Name = $cat; Type = 'Bool'; Default = $Script:CleanmgrMap[$cat].Default }
}

$Script:DayNamesPt = @{ Sunday = 'Dom'; Monday = 'Seg'; Tuesday = 'Ter'; Wednesday = 'Qua'; Thursday = 'Qui'; Friday = 'Sex'; Saturday = 'Sáb' }
$Script:WeekDays = @('Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday')

# Estado de execução do processo atual
$Script:LogFile = $null
$Script:LogDir = $null
$Script:LogLevel = 1
$Script:Interactive = $false
$Script:EventLogEnabled = $true
$Script:Component = 'WinAutoRepair'

# =====================================================================================================
#  Utilitários gerais
# =====================================================================================================
function Get-WarRegValue {
    param([string]$Path, [string]$Name, $Default = $null)
    try {
        $key = Get-Item -LiteralPath $Path -ErrorAction Stop
        $value = $key.GetValue($Name, $null)
        if ($null -eq $value) { return $Default }
        return $value
    }
    catch { return $Default }
}

function Get-WarPolicy {
    <# Lê HKLM\SOFTWARE\Policies\WinAutoRepair aplicando padrões e limites do esquema. #>
    $policy = @{}
    $keyCache = @{}
    foreach ($entry in $Script:PolicySchema) {
        if (-not $policy.ContainsKey($entry.Section)) { $policy[$entry.Section] = @{} }
        $path = if ($entry.Key) { "$($Script:War.PolicyRoot)\$($entry.Key)" } else { $Script:War.PolicyRoot }
        if (-not $keyCache.ContainsKey($path)) {
            $keyCache[$path] = $null
            try { $keyCache[$path] = Get-Item -LiteralPath $path -ErrorAction Stop } catch { $keyCache[$path] = $null }
        }
        $raw = $null
        if ($null -ne $keyCache[$path]) { $raw = $keyCache[$path].GetValue($entry.Name, $null) }
        $policy[$entry.Section][$entry.Name] = ConvertTo-WarPolicyValue -Entry $entry -Raw $raw
        $policy[$entry.Section]["$($entry.Name)_IsSet"] = ($null -ne $raw)
    }

    # Dias da semana: se a frequência for semanal e nenhum dia estiver marcado, usa quarta-feira.
    $days = @()
    foreach ($d in $Script:WeekDays) { if ($policy.Schedule[$d]) { $days += $d } }
    if ($days.Count -eq 0) { $days = @('Wednesday') }
    $policy.Schedule.Days = $days

    $selected = @()
    foreach ($cat in $Script:CleanmgrMap.Keys) { if ($policy.Cleanmgr[$cat]) { $selected += $cat } }
    $policy.Cleanmgr.Categories = $selected
    return $policy
}

function ConvertTo-WarPolicyValue {
    param([hashtable]$Entry, $Raw)
    if ($null -eq $Raw) { return $Entry.Default }
    switch ($Entry.Type) {
        'Bool' {
            try { return ([int64]$Raw -ne 0) } catch { return $Entry.Default }
        }
        'Int' {
            $n = 0
            if (-not [int64]::TryParse([string]$Raw, [ref]$n)) { return $Entry.Default }
            if ($Entry.ContainsKey('Min') -and $n -lt $Entry.Min) { $n = $Entry.Min }
            if ($Entry.ContainsKey('Max') -and $n -gt $Entry.Max) { $n = $Entry.Max }
            return [int]$n
        }
        default { return ([string]$Raw).Trim() }
    }
}

function Get-WarState {
    param([string]$Name, $Default = $null)
    return Get-WarRegValue -Path $Script:War.StateKey -Name $Name -Default $Default
}

function Set-WarState {
    param([Parameter(Mandatory)][string]$Name, [AllowNull()][AllowEmptyString()]$Value)
    if (-not (Test-Path -LiteralPath $Script:War.StateKey)) { $null = New-Item -Path $Script:War.StateKey -Force }
    if ($null -eq $Value) {
        Remove-ItemProperty -LiteralPath $Script:War.StateKey -Name $Name -ErrorAction SilentlyContinue
        return
    }
    if ($Value -is [int] -or $Value -is [bool]) {
        $null = New-ItemProperty -LiteralPath $Script:War.StateKey -Name $Name -Value ([int]$Value) -PropertyType DWord -Force
    }
    else {
        $null = New-ItemProperty -LiteralPath $Script:War.StateKey -Name $Name -Value ([string]$Value) -PropertyType String -Force
    }
}

function ConvertTo-WarIso { param([datetime]$Date) return $Date.ToUniversalTime().ToString('o') }

function ConvertFrom-WarIso {
    param([string]$Text)
    if ([string]::IsNullOrWhiteSpace($Text)) { return $null }
    $parsed = [datetime]::MinValue
    if ([datetime]::TryParse($Text, [Globalization.CultureInfo]::InvariantCulture, [Globalization.DateTimeStyles]::RoundtripKind, [ref]$parsed)) {
        return $parsed.ToUniversalTime()
    }
    return $null
}

function Get-WarStateDate { param([string]$Name) return ConvertFrom-WarIso (Get-WarState -Name $Name -Default '') }

function Update-WarCoveredOccurrence {
    <# Avança LastCoveredOccurrence sem nunca retroceder no tempo. #>
    param($Occurrence)
    if ($null -eq $Occurrence) { return }
    $occUtc = ([datetime]$Occurrence).ToUniversalTime()
    $prev = Get-WarStateDate -Name 'LastCoveredOccurrence'
    if (-not $prev -or $occUtc -gt $prev) {
        Set-WarState -Name 'LastCoveredOccurrence' -Value (ConvertTo-WarIso $occUtc)
    }
}

function Format-WarBytes {
    param([double]$Bytes)
    if ($Bytes -ge 1GB) { return ('{0:N2} GB' -f ($Bytes / 1GB)) }
    if ($Bytes -ge 1MB) { return ('{0:N1} MB' -f ($Bytes / 1MB)) }
    if ($Bytes -ge 1KB) { return ('{0:N0} KB' -f ($Bytes / 1KB)) }
    return ('{0:N0} bytes' -f $Bytes)
}

function Format-WarDuration {
    param([timespan]$Span)
    if ($Span.TotalHours -ge 1) { return ('{0}h{1:00}m{2:00}s' -f [int][math]::Floor($Span.TotalHours), $Span.Minutes, $Span.Seconds) }
    if ($Span.TotalMinutes -ge 1) { return ('{0}m{1:00}s' -f $Span.Minutes, $Span.Seconds) }
    return ('{0}s' -f [int]$Span.TotalSeconds)
}

function Test-WarIsAdmin {
    try {
        $id = [Security.Principal.WindowsIdentity]::GetCurrent()
        return (New-Object Security.Principal.WindowsPrincipal $id).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    }
    catch { return $false }
}

function Test-WarIsSystem {
    try { return ([Security.Principal.WindowsIdentity]::GetCurrent().User.Value -eq 'S-1-5-18') } catch { return $false }
}

# =====================================================================================================
#  Log (formato CMTrace) e Log de Eventos
# =====================================================================================================
function Initialize-WarLog {
    param([hashtable]$Policy, [switch]$ReadOnly)
    $Script:LogLevel = $Policy.Logging.Level
    $Script:EventLogEnabled = $Policy.Logging.EventLog

    $dir = $null
    if ($Policy.Logging.LogDirectory) { $dir = [Environment]::ExpandEnvironmentVariables($Policy.Logging.LogDirectory) }
    elseif (Test-Path -LiteralPath $Script:War.ImeRoot) { $dir = $Script:War.ImeLogDir }
    else { $dir = $Script:War.FallbackLogDir }

    if (-not $ReadOnly) {
        try {
            if (-not (Test-Path -LiteralPath $dir)) { $null = New-Item -Path $dir -ItemType Directory -Force -ErrorAction Stop }
        }
        catch {
            $dir = $Script:War.FallbackLogDir
            if (-not (Test-Path -LiteralPath $dir)) { $null = New-Item -Path $dir -ItemType Directory -Force -ErrorAction SilentlyContinue }
        }
    }
    $Script:LogDir = $dir
    $Script:LogFile = "$($dir.TrimEnd('\', '/'))\$($Script:War.LogName)"
    if (-not $ReadOnly) {
        Invoke-WarLogRotation -MaxSizeMB $Policy.Logging.MaxLogSizeMB -Archives $Policy.Logging.LogArchives
    }
}

function Invoke-WarLogRotation {
    param([int]$MaxSizeMB, [int]$Archives)
    try {
        $file = Get-Item -LiteralPath $Script:LogFile -ErrorAction SilentlyContinue
        if ($file -and $file.Length -ge ($MaxSizeMB * 1MB)) {
            $archive = Join-Path $Script:LogDir ('WinAutoRepair-{0}.log' -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
            Move-Item -LiteralPath $Script:LogFile -Destination $archive -Force -ErrorAction Stop
        }
        $old = @(Get-ChildItem -LiteralPath $Script:LogDir -Filter 'WinAutoRepair-*.log' -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match '^WinAutoRepair-\d{8}-\d{6}\.log$' } | Sort-Object Name -Descending)
        if ($old.Count -gt $Archives) { $old | Select-Object -Skip $Archives | Remove-Item -Force -ErrorAction SilentlyContinue }

        # Logs auxiliares (DISM/SFC): mantém uma cópia anterior (.lo_), como os logs do próprio IME.
        foreach ($aux in @($Script:War.DismLogName, $Script:War.SfcLogName)) {
            $p = Join-Path $Script:LogDir $aux
            $f = Get-Item -LiteralPath $p -ErrorAction SilentlyContinue
            if ($f -and $f.Length -ge ($MaxSizeMB * 2MB)) {
                Move-Item -LiteralPath $p -Destination ([IO.Path]::ChangeExtension($p, '.lo_')) -Force -ErrorAction SilentlyContinue
            }
        }
    }
    catch { }
}

function Write-WarLog {
    param(
        [Parameter(Mandatory)][AllowEmptyString()][string]$Message,
        [ValidateSet('Info', 'Warning', 'Error', 'Verbose')][string]$Level = 'Info',
        [string]$Component = $Script:Component
    )
    if ($Level -eq 'Verbose' -and $Script:LogLevel -lt 2) { Write-Verbose $Message; return }
    if ($Script:Interactive) {
        $color = switch ($Level) { 'Warning' { 'Yellow' } 'Error' { 'Red' } 'Verbose' { 'DarkGray' } default { 'Gray' } }
        Write-Host ('[{0:HH:mm:ss}] [{1}] {2}' -f (Get-Date), $Component, $Message) -ForegroundColor $color
    }
    if (-not $Script:LogFile) { return }

    $type = switch ($Level) { 'Warning' { 2 } 'Error' { 3 } default { 1 } }
    $now = Get-Date
    $bias = -[int][TimeZoneInfo]::Local.GetUtcOffset($now).TotalMinutes
    $biasText = if ($bias -ge 0) { "+$bias" } else { "$bias" }
    $safe = $Message -replace '\]LOG\]!>', ']LOG]!_>'
    $line = '<![LOG[{0}]LOG]!><time="{1}{2}" date="{3}" component="{4}" context="" type="{5}" thread="{6}" file="WinAutoRepair.ps1">' -f `
        $safe, $now.ToString('HH:mm:ss.fff', [Globalization.CultureInfo]::InvariantCulture), $biasText,
        $now.ToString('MM-dd-yyyy', [Globalization.CultureInfo]::InvariantCulture), $Component, $type, $PID

    $encoding = New-Object System.Text.UTF8Encoding($true)
    for ($i = 0; $i -lt 20; $i++) {
        try {
            # A classe File grava o BOM UTF-8 somente quando cria o arquivo (CMTrace/OneTrace exibem acentos corretamente).
            [IO.File]::AppendAllText($Script:LogFile, $line + [Environment]::NewLine, $encoding)
            break
        }
        catch [IO.IOException] { Start-Sleep -Milliseconds (25 + (Get-Random -Maximum 75)) }
        catch { break }
    }
}

function Register-WarEventSource {
    try {
        if (-not [Diagnostics.EventLog]::SourceExists($Script:War.EventSource)) {
            New-EventLog -LogName Application -Source $Script:War.EventSource -ErrorAction Stop
        }
    }
    catch { Write-WarLog "Não foi possível registrar a origem de eventos: $($_.Exception.Message)" -Level Verbose }
}

function Write-WarEvent {
    param([int]$EventId, [string]$Message, [ValidateSet('Information', 'Warning', 'Error')][string]$EntryType = 'Information')
    if (-not $Script:EventLogEnabled) { return }
    try {
        Register-WarEventSource
        Write-EventLog -LogName Application -Source $Script:War.EventSource -EventId $EventId -EntryType $EntryType -Message $Message -ErrorAction Stop
    }
    catch { Write-WarLog "Falha ao gravar no Log de Eventos: $($_.Exception.Message)" -Level Verbose }
}

# =====================================================================================================
#  Execução de processos (silenciosa, com tempo limite e saída decodificada)
# =====================================================================================================
function ConvertFrom-WarProcessBytes {
    param([byte[]]$Bytes)
    if ($null -eq $Bytes -or $Bytes.Length -eq 0) { return @() }

    # sfc.exe grava UTF-16LE quando a saída é redirecionada; dism.exe grava na página de código OEM.
    $isUnicode = $false
    if ($Bytes.Length -ge 2 -and $Bytes[0] -eq 0xFF -and $Bytes[1] -eq 0xFE) { $isUnicode = $true }
    else {
        $sample = [Math]::Min($Bytes.Length, 2000)
        $zeros = 0
        for ($i = 1; $i -lt $sample; $i += 2) { if ($Bytes[$i] -eq 0) { $zeros++ } }
        if ($sample -gt 4 -and $zeros -gt ($sample / 2) * 0.3) { $isUnicode = $true }
    }
    if ($isUnicode) { $text = [Text.Encoding]::Unicode.GetString($Bytes) }
    else {
        try { $enc = [Text.Encoding]::GetEncoding([Globalization.CultureInfo]::CurrentCulture.TextInfo.OEMCodePage) }
        catch { $enc = [Text.Encoding]::Default }
        $text = $enc.GetString($Bytes)
    }
    $text = $text.Replace([string][char]0xFEFF, '').Replace([string][char]0, '')

    $result = New-Object System.Collections.Generic.List[string]
    $previous = $null
    foreach ($rawLine in ($text -split "[`r`n]+")) {
        # Remove barras de progresso do DISM ("[=====  45.0%  ]") e linhas de progresso do SFC ("Verificação 37% concluída").
        $line = ($rawLine -replace '^\s*\[[=\s\d\.,%]*\]\s*', '').Trim()
        if (-not $line) { continue }
        if ($line.Length -lt 80 -and $line -match '\d{1,3}(?:[\.,]\d+)?\s?%') { continue }
        if ($line -eq $previous) { continue }
        $result.Add($line)
        $previous = $line
    }
    return , $result.ToArray()
}

function Stop-WarProcessTree {
    param([int]$ProcessId)
    try {
        $children = @(Get-CimInstance -ClassName Win32_Process -Filter "ParentProcessId=$ProcessId" -ErrorAction SilentlyContinue)
        foreach ($child in $children) { Stop-WarProcessTree -ProcessId ([int]$child.ProcessId) }
        Stop-Process -Id $ProcessId -Force -ErrorAction SilentlyContinue
    }
    catch { }
}

function Invoke-WarProcess {
    param(
        [Parameter(Mandatory)][string]$FilePath,
        [string]$Arguments = '',
        [int]$TimeoutMinutes = 60,
        [string]$Name = 'process'
    )
    $tempDir = Join-Path $Script:WindowsDir 'Temp'
    if (-not (Test-Path -LiteralPath $tempDir)) { $tempDir = [IO.Path]::GetTempPath() }
    $token = [guid]::NewGuid().ToString('N')
    $outFile = Join-Path $tempDir ("WinAutoRepair_{0}_{1}.out" -f $Name, $token)
    $errFile = Join-Path $tempDir ("WinAutoRepair_{0}_{1}.err" -f $Name, $token)
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $result = [pscustomobject]@{ ExitCode = -1; TimedOut = $false; Output = @(); Duration = [timespan]::Zero; Error = $null }
    try {
        $startArgs = @{
            FilePath               = $FilePath
            NoNewWindow            = $true
            PassThru               = $true
            RedirectStandardOutput = $outFile
            RedirectStandardError  = $errFile
            ErrorAction            = 'Stop'
        }
        if ($Arguments) { $startArgs.ArgumentList = $Arguments }
        $proc = Start-Process @startArgs
        $null = $proc.Handle # garante que ExitCode fique disponível após o término
        if ($proc.WaitForExit([int][Math]::Min([int]::MaxValue, $TimeoutMinutes * 60000))) {
            $proc.WaitForExit()
            $result.ExitCode = [int]$proc.ExitCode
        }
        else {
            $result.TimedOut = $true
            Stop-WarProcessTree -ProcessId $proc.Id
        }
        $lines = @()
        foreach ($f in @($outFile, $errFile)) {
            if (Test-Path -LiteralPath $f) {
                try { $lines += ConvertFrom-WarProcessBytes -Bytes ([IO.File]::ReadAllBytes($f)) } catch { }
            }
        }
        $result.Output = $lines
    }
    catch { $result.Error = $_.Exception.Message }
    finally {
        $sw.Stop()
        $result.Duration = $sw.Elapsed
        Remove-Item -LiteralPath $outFile, $errFile -Force -ErrorAction SilentlyContinue
    }
    return $result
}

function Write-WarProcessOutput {
    param([string[]]$Lines, [string]$Component, [int]$MaxLines = 400)
    if (-not $Lines) { return }
    $count = 0
    foreach ($l in $Lines) {
        Write-WarLog "  > $l" -Level Verbose -Component $Component
        $count++
        if ($count -ge $MaxLines) { Write-WarLog '  > (saída truncada)' -Level Verbose -Component $Component; break }
    }
}

# =====================================================================================================
#  Agendamento: cálculo das ocorrências
# =====================================================================================================
function Get-WarLastOccurrence {
    <# Retorna a ocorrência agendada mais recente (horário local) que seja <= $Now. #>
    param([Parameter(Mandatory)][hashtable]$Schedule, [datetime]$Now = (Get-Date))
    $time = New-TimeSpan -Hours $Schedule.Hour -Minutes $Schedule.Minute
    switch ([int]$Schedule.Frequency) {
        1 {
            $candidate = $Now.Date.Add($time)
            if ($candidate -gt $Now) { $candidate = $candidate.AddDays(-1) }
            return $candidate
        }
        3 {
            $firstOfMonth = New-Object DateTime ($Now.Year, $Now.Month, 1)
            for ($m = 0; $m -le 12; $m++) {
                $month = $firstOfMonth.AddMonths(-$m)
                $daysInMonth = [DateTime]::DaysInMonth($month.Year, $month.Month)
                $day = if ($Schedule.DayOfMonth -ge 29) { $daysInMonth } else { [Math]::Min([int]$Schedule.DayOfMonth, $daysInMonth) }
                $candidate = $month.AddDays($day - 1).Add($time)
                if ($candidate -le $Now) { return $candidate }
            }
            return $null
        }
        default {
            for ($i = 0; $i -le 7; $i++) {
                $date = $Now.Date.AddDays(-$i)
                if ($Schedule.Days -contains $date.DayOfWeek.ToString()) {
                    $candidate = $date.Add($time)
                    if ($candidate -le $Now) { return $candidate }
                }
            }
            return $null
        }
    }
}

function Get-WarNextOccurrence {
    param([Parameter(Mandatory)][hashtable]$Schedule, [datetime]$Now = (Get-Date))
    # Avança em passos de 1 dia até encontrar uma ocorrência futura (no máximo ~13 meses).
    for ($i = 0; $i -le 400; $i++) {
        $probe = $Now.Date.AddDays($i).AddHours(23).AddMinutes(59).AddSeconds(59)
        $occ = Get-WarLastOccurrence -Schedule $Schedule -Now $probe
        if ($occ -and $occ -gt $Now) { return $occ }
    }
    return $null
}

function Get-WarScheduleText {
    param([hashtable]$Schedule)
    $time = '{0:00}:{1:00}' -f $Schedule.Hour, $Schedule.Minute
    $text = switch ([int]$Schedule.Frequency) {
        1 { "Diária às $time" }
        3 { if ($Schedule.DayOfMonth -ge 29) { "Mensal (último dia) às $time" } else { "Mensal (dia $($Schedule.DayOfMonth)) às $time" } }
        default { 'Semanal ({0}) às {1}' -f (($Schedule.Days | ForEach-Object { $Script:DayNamesPt[$_] }) -join ', '), $time }
    }
    if ($Schedule.RandomDelayMinutes -gt 0) { $text += ", atraso aleatório de até $($Schedule.RandomDelayMinutes) min" }
    return $text
}

function Get-WarScheduleHash {
    param([hashtable]$Policy)
    $s = $Policy.Schedule
    return ('{0}|{1}|{2}|{3}|{4}' -f $s.Frequency, $s.Hour, $s.Minute, ($s.Days -join ','), $s.DayOfMonth)
}

# =====================================================================================================
#  Sistema: energia, espaço, reinicialização pendente, inicialização/retomada
# =====================================================================================================
function Get-WarPowerStatus {
    $status = [pscustomobject]@{ HasBattery = $false; OnAC = $true; Percent = 100 }
    try {
        $battery = Get-CimInstance -ClassName Win32_Battery -ErrorAction Stop | Select-Object -First 1
        if (-not $battery) { return $status }
        $status.HasBattery = $true
        if ($null -ne $battery.EstimatedChargeRemaining) { $status.Percent = [int]$battery.EstimatedChargeRemaining }
        $online = $null
        try {
            $wmi = Get-CimInstance -Namespace 'root\wmi' -ClassName BatteryStatus -ErrorAction Stop | Select-Object -First 1
            if ($wmi -and $null -ne $wmi.PowerOnline) { $online = [bool]$wmi.PowerOnline }
        }
        catch { }
        if ($null -eq $online) { $online = ([int]$battery.BatteryStatus -ne 1) } # 1 = descarregando
        $status.OnAC = $online
    }
    catch { }
    return $status
}

function Get-WarFreeSpace {
    param([string]$Drive)
    try {
        if ($Drive) { return [int64](New-Object IO.DriveInfo $Drive).AvailableFreeSpace }
        $total = [int64]0
        foreach ($d in [IO.DriveInfo]::GetDrives()) {
            if ($d.DriveType -eq [IO.DriveType]::Fixed -and $d.IsReady) { $total += $d.AvailableFreeSpace }
        }
        return $total
    }
    catch { return [int64]0 }
}

function Get-WarPendingReboot {
    $reasons = @()
    if (Test-Path -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending') { $reasons += 'CBS' }
    if (Test-Path -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired') { $reasons += 'WindowsUpdate' }
    return , $reasons
}

function Get-WarBootTime {
    try { return (Get-CimInstance -ClassName Win32_OperatingSystem -ErrorAction Stop).LastBootUpTime.ToUniversalTime() } catch { return $null }
}

$Script:WakeEventsXPath = "(Provider[@Name='Microsoft-Windows-Kernel-Boot'] and EventID=27) or " +
"(Provider[@Name='Microsoft-Windows-Kernel-General'] and EventID=12) or " +
"(Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1) or " +
"(Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=107)"

function Get-WarLastWakeTime {
    <# Momento mais recente em que o dispositivo foi ligado/retomado (inicialização completa, Inicialização Rápida ou suspensão). #>
    $times = @()
    $boot = Get-WarBootTime
    if ($boot) { $times += $boot }
    try {
        $ev = Get-WinEvent -LogName System -FilterXPath "*[System[$Script:WakeEventsXPath]]" -MaxEvents 1 -ErrorAction Stop
        if ($ev) { $times += $ev.TimeCreated.ToUniversalTime() }
    }
    catch { }
    if ($times.Count -eq 0) { return $null }
    return ($times | Sort-Object -Descending | Select-Object -First 1)
}

function Test-WarRestartedSince {
    <# Indica se o dispositivo foi reiniciado, desligado/ligado ou retomou de suspensão/hibernação depois de $SinceUtc. #>
    param([Parameter(Mandatory)][datetime]$SinceUtc)
    $boot = Get-WarBootTime
    if ($boot -and $boot -gt $SinceUtc) { return $true }
    try {
        $since = $SinceUtc.ToString('yyyy-MM-ddTHH:mm:ss.fffZ', [Globalization.CultureInfo]::InvariantCulture)
        $xpath = "*[System[($Script:WakeEventsXPath) and TimeCreated[@SystemTime>='$since']]]"
        $ev = Get-WinEvent -LogName System -FilterXPath $xpath -MaxEvents 1 -ErrorAction Stop
        return [bool]$ev
    }
    catch { return $false }
}

function Test-WarMutexExists {
    param([string]$Name)
    $m = $null
    try {
        if ([Threading.Mutex]::TryOpenExisting($Name, [ref]$m)) { $m.Dispose(); return $true }
    }
    catch [UnauthorizedAccessException] { return $true }
    catch { }
    return $false
}

function Enter-WarMutex {
    param([string]$Name)
    try {
        $mutex = New-Object Threading.Mutex($false, $Name)
        $acquired = $false
        try { $acquired = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $acquired = $true }
        if ($acquired) { return $mutex }
        $mutex.Dispose()
    }
    catch { }
    return $null
}

function Exit-WarMutex {
    param($Mutex)
    if ($null -eq $Mutex) { return }
    try { $Mutex.ReleaseMutex() } catch { }
    try { $Mutex.Dispose() } catch { }
}

# =====================================================================================================
#  Tarefas agendadas
# =====================================================================================================
function ConvertTo-WarXmlText { param([string]$Text) return [Security.SecurityElement]::Escape($Text) }

function Get-WarTaskAction {
    param([string]$TaskMode, [string]$TaskTrigger)
    $ps = "$($Script:WindowsDir)\System32\WindowsPowerShell\v1.0\powershell.exe"
    $arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -Mode {1} -Trigger {2}' -f $Script:War.EnginePath, $TaskMode, $TaskTrigger
    return @"
  <Actions Context="Author">
    <Exec>
      <Command>$(ConvertTo-WarXmlText $ps)</Command>
      <Arguments>$(ConvertTo-WarXmlText $arguments)</Arguments>
      <WorkingDirectory>$(ConvertTo-WarXmlText $Script:War.InstallDir)</WorkingDirectory>
    </Exec>
  </Actions>
"@
}

function Get-WarTaskSettings {
    param([bool]$DisallowOnBattery, [bool]$StartWhenAvailable, [bool]$WakeToRun, [string]$TimeLimit)
    $b = { param($v) if ($v) { 'true' } else { 'false' } }
    return @"
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>$(& $b $DisallowOnBattery)</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>$(& $b $StartWhenAvailable)</StartWhenAvailable>
    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
    <IdleSettings>
      <StopOnIdleEnd>false</StopOnIdleEnd>
      <RestartOnIdle>false</RestartOnIdle>
    </IdleSettings>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>false</Hidden>
    <RunOnlyIfIdle>false</RunOnlyIfIdle>
    <WakeToRun>$(& $b $WakeToRun)</WakeToRun>
    <ExecutionTimeLimit>$TimeLimit</ExecutionTimeLimit>
    <Priority>7</Priority>
  </Settings>
"@
}

function Get-WarTaskHeader {
    param([string]$TaskName, [string]$Description)
    return @"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo>
    <Author>WinAutoRepair</Author>
    <Version>$Script:WarVersion</Version>
    <Description>$(ConvertTo-WarXmlText $Description)</Description>
    <URI>$(ConvertTo-WarXmlText ($Script:War.TaskPath + $TaskName))</URI>
  </RegistrationInfo>
"@
}

function Get-WarTaskPrincipal {
    return @"
  <Principals>
    <Principal id="Author">
      <UserId>S-1-5-18</UserId>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
"@
}

function New-WarMaintenanceTaskXml {
    param([Parameter(Mandatory)][hashtable]$Policy)
    $s = $Policy.Schedule
    $start = '2024-01-01T{0:00}:{1:00}:00' -f $s.Hour, $s.Minute
    switch ([int]$s.Frequency) {
        1 { $schedule = '      <ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>' }
        3 {
            $day = if ($s.DayOfMonth -ge 29) { 'Last' } else { [string]$s.DayOfMonth }
            $months = ('January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December' | ForEach-Object { "<$_ />" }) -join ''
            $schedule = "      <ScheduleByMonth><DaysOfMonth><Day>$day</Day></DaysOfMonth><Months>$months</Months></ScheduleByMonth>"
        }
        default {
            $days = ($s.Days | ForEach-Object { "<$_ />" }) -join ''
            $schedule = "      <ScheduleByWeek><DaysOfWeek>$days</DaysOfWeek><WeeksInterval>1</WeeksInterval></ScheduleByWeek>"
        }
    }
    $random = if ($s.RandomDelayMinutes -gt 0) { "      <RandomDelay>PT$($s.RandomDelayMinutes)M</RandomDelay>`r`n" } else { '' }
    $limitHours = $Policy.Conditions.MaxRuntimeHours + [int][Math]::Ceiling($Policy.Resilience.StartupDelayMinutes / 60.0)
    $description = "WinAutoRepair: DISM, SFC e Limpeza de Disco executados como SYSTEM. Agendamento: $(Get-WarScheduleText $s). Gerenciado por política - não edite manualmente."

    $xml = (Get-WarTaskHeader -TaskName $Script:War.TaskRun -Description $description) + @"
  <Triggers>
    <CalendarTrigger>
      <StartBoundary>$start</StartBoundary>
      <Enabled>true</Enabled>
$random$schedule
    </CalendarTrigger>
  </Triggers>
"@ + (Get-WarTaskPrincipal) + (Get-WarTaskSettings -DisallowOnBattery (-not $Policy.Conditions.AllowOnBattery) -StartWhenAvailable $Policy.Resilience.RunIfMissed -WakeToRun $Policy.Resilience.WakeToRun -TimeLimit "PT$($limitHours)H") +
    (Get-WarTaskAction -TaskMode 'Run' -TaskTrigger 'Scheduled') + "</Task>"
    return $xml
}

function New-WarSyncTaskXml {
    $subscription = '<QueryList><Query Id="0" Path="System"><Select Path="System">*[System[(Provider[@Name=''Microsoft-Windows-Power-Troubleshooter''] and EventID=1) or (Provider[@Name=''Microsoft-Windows-Kernel-Boot''] and EventID=27)]]</Select></Query></QueryList>'
    $description = 'WinAutoRepair: aplica a política (HKLM\SOFTWARE\Policies\WinAutoRepair), recria a tarefa de manutenção e executa manutenções perdidas ou interrompidas na inicialização, na retomada e a cada hora.'
    $xml = (Get-WarTaskHeader -TaskName $Script:War.TaskSync -Description $description) + @"
  <Triggers>
    <BootTrigger>
      <Enabled>true</Enabled>
      <Delay>PT2M</Delay>
    </BootTrigger>
    <EventTrigger>
      <Enabled>true</Enabled>
      <Subscription>$(ConvertTo-WarXmlText $subscription)</Subscription>
      <Delay>PT2M</Delay>
    </EventTrigger>
    <CalendarTrigger>
      <Repetition>
        <Interval>PT1H</Interval>
        <Duration>P1D</Duration>
        <StopAtDurationEnd>false</StopAtDurationEnd>
      </Repetition>
      <StartBoundary>2024-01-01T00:07:00</StartBoundary>
      <Enabled>true</Enabled>
      <ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>
    </CalendarTrigger>
  </Triggers>
"@ + (Get-WarTaskPrincipal) + (Get-WarTaskSettings -DisallowOnBattery $false -StartWhenAvailable $true -WakeToRun $false -TimeLimit 'PT30M') +
    (Get-WarTaskAction -TaskMode 'Sync' -TaskTrigger 'Task') + "</Task>"
    return $xml
}

function Get-WarStringHash {
    param([string]$Text)
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($Text))) -replace '-', '') }
    finally { $sha.Dispose() }
}

function Get-WarTask {
    param([string]$TaskName)
    try { return Get-ScheduledTask -TaskPath $Script:War.TaskPath -TaskName $TaskName -ErrorAction Stop } catch { return $null }
}

function Register-WarTask {
    param([string]$TaskName, [string]$Xml)
    try {
        $null = Register-ScheduledTask -TaskPath $Script:War.TaskPath -TaskName $TaskName -Xml $Xml -Force -ErrorAction Stop
        return $true
    }
    catch {
        Write-WarLog "Register-ScheduledTask falhou para '$TaskName' ($($_.Exception.Message)). Tentando schtasks.exe." -Level Warning
        $tmp = Join-Path ([IO.Path]::GetTempPath()) ("WinAutoRepair_{0}.xml" -f [guid]::NewGuid().ToString('N'))
        try {
            [IO.File]::WriteAllText($tmp, $Xml, [Text.Encoding]::Unicode)
            $out = & "$Script:WindowsDir\System32\schtasks.exe" /Create /F /TN ($Script:War.TaskPath + $TaskName) /XML $tmp 2>&1
            if ($LASTEXITCODE -eq 0) { return $true }
            Write-WarLog "schtasks.exe falhou (código $LASTEXITCODE): $out" -Level Error
            return $false
        }
        finally { Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue }
    }
}

function Unregister-WarTask {
    param([string]$TaskName)
    $task = Get-WarTask -TaskName $TaskName
    if (-not $task) { return $false }
    try { Stop-ScheduledTask -TaskPath $Script:War.TaskPath -TaskName $TaskName -ErrorAction SilentlyContinue } catch { }
    try { Unregister-ScheduledTask -TaskPath $Script:War.TaskPath -TaskName $TaskName -Confirm:$false -ErrorAction Stop; return $true }
    catch {
        $null = & "$Script:WindowsDir\System32\schtasks.exe" /Delete /F /TN ($Script:War.TaskPath + $TaskName) 2>&1
        return ($LASTEXITCODE -eq 0)
    }
}

function Remove-WarTaskFolder {
    try {
        $svc = New-Object -ComObject 'Schedule.Service'
        $svc.Connect()
        $root = $svc.GetFolder('\')
        $folder = $svc.GetFolder($Script:War.TaskPath.TrimEnd('\'))
        if ($folder.GetTasks(1).Count -eq 0 -and @($folder.GetFolders(0)).Count -eq 0) { $root.DeleteFolder($Script:War.TaskPath.Trim('\'), 0) }
    }
    catch { }
}

function Start-WarMaintenanceTask {
    param([string]$Reason, [hashtable]$Policy)
    Set-WarState -Name 'PendingReason' -Value $Reason
    if ($Policy -and -not $Policy.Conditions.AllowOnBattery) {
        $power = Get-WarPowerStatus
        if ($power.HasBattery -and -not $power.OnAC) {
            Write-WarLog "Execução pendente (motivo: $Reason) aguardando o dispositivo ser ligado à energia." -Level Verbose -Component 'Sync'
            return $false
        }
    }
    try {
        Start-ScheduledTask -TaskPath $Script:War.TaskPath -TaskName $Script:War.TaskRun -ErrorAction Stop
        Write-WarLog "Tarefa de manutenção iniciada (motivo: $Reason)." -Component 'Sync'
        return $true
    }
    catch {
        Write-WarLog "Não foi possível iniciar a tarefa de manutenção: $($_.Exception.Message)" -Level Error -Component 'Sync'
        return $false
    }
}

# =====================================================================================================
#  Ferramentas de reparo
# =====================================================================================================
$Script:DismErrors = @{
    '0x800F081F' = 'Arquivos de origem não encontrados. Configure uma fonte de reparo (/Source) na política do DISM ou permita o Windows Update.'
    '0x800F0906' = 'Não foi possível baixar os arquivos de origem. Verifique a conectividade com o Windows Update/WSUS ou configure /Source.'
    '0x800F0907' = 'Download bloqueado pela configuração de rede/política. Configure /Source na política do DISM.'
    '0x800F0950' = 'Falha ao obter os arquivos de origem.'
    '0x800F0954' = 'Falha ao contatar o WSUS/Windows Update. Verifique "Especificar configurações para instalação de componentes opcionais e reparo de componentes".'
    '0x800F082F' = 'Há uma operação de manutenção pendente. Reinicie o dispositivo e tente novamente.'
    '0x800F0831' = 'Pacote de origem ausente no repositório (CBS). Use uma fonte de reparo da mesma versão/build.'
    '0x80070005' = 'Acesso negado. Execute como SYSTEM/administrador.'
    '0x80070057' = 'Parâmetro inválido.'
    '0x00000057' = 'Parâmetro inválido.'
    '0x00000BC2' = 'Concluído - reinicialização necessária.'
}

function Get-WarHex { param([int]$Code) return ('0x{0:X8}' -f $Code) }

function Invoke-WarDism {
    param([hashtable]$Policy, [ValidateSet('CheckHealth', 'ScanHealth', 'RestoreHealth', 'StartComponentCleanup')][string]$Operation)
    $component = 'DISM'
    $dism = Join-Path $Script:WindowsDir 'System32\dism.exe'
    $arguments = "/Online /Cleanup-Image /$Operation"
    $timeout = $Policy.Dism.TimeoutMinutes
    if ($Operation -eq 'RestoreHealth') {
        foreach ($src in ($Policy.Dism.Source -split ';')) {
            $src = $src.Trim().Trim('"')
            if ($src) { $arguments += " /Source:`"$src`"" }
        }
        if ($Policy.Dism.LimitAccess) { $arguments += ' /LimitAccess' }
    }
    if ($Operation -eq 'StartComponentCleanup') {
        if ($Policy.ComponentCleanup.ResetBase) { $arguments += ' /ResetBase' }
        $timeout = $Policy.ComponentCleanup.TimeoutMinutes
    }
    $arguments += ' /English'
    if ($Operation -in @('RestoreHealth', 'StartComponentCleanup')) { $arguments += ' /NoRestart' }
    if ($Policy.Logging.CollectDismLog -and $Script:LogDir) {
        $arguments += (' /LogPath:"{0}" /LogLevel:3' -f (Join-Path $Script:LogDir $Script:War.DismLogName))
    }

    Write-WarLog "Executando: dism.exe $arguments (tempo limite: $timeout min)" -Component $component
    $r = Invoke-WarProcess -FilePath $dism -Arguments $arguments -TimeoutMinutes $timeout -Name 'dism'
    Write-WarProcessOutput -Lines $r.Output -Component $component

    $step = [pscustomobject]@{ Name = "DISM $Operation"; Status = 'Success'; ExitCode = $r.ExitCode; Detail = ''; RebootRequired = $false; Health = 'Unknown'; Duration = $r.Duration }
    $text = ($r.Output -join "`n")
    if ($text -match 'No component store corruption detected') { $step.Health = 'Healthy' }
    elseif ($text -match 'component store is repairable') { $step.Health = 'Repairable' }
    elseif ($text -match 'component store cannot be repaired') { $step.Health = 'NonRepairable' }
    elseif ($text -match 'restore operation completed successfully') { $step.Health = 'Repaired' }

    if ($r.Error) { $step.Status = 'Failed'; $step.Detail = "Falha ao iniciar o DISM: $($r.Error)" }
    elseif ($r.TimedOut) { $step.Status = 'Failed'; $step.Detail = "Tempo limite de $timeout minutos excedido; processo encerrado." }
    elseif ($r.ExitCode -eq 0) {
        $step.Detail = switch ($step.Health) {
            'Healthy' { 'Nenhuma corrupção no repositório de componentes.' }
            'Repairable' { if ($Operation -eq 'RestoreHealth') { 'Concluído.' } else { 'Corrupção REPARÁVEL detectada.' } }
            'NonRepairable' { 'Corrupção NÃO reparável detectada.' }
            'Repaired' { 'Operação de restauração concluída com êxito.' }
            default { 'Concluído com êxito.' }
        }
        if ($Operation -ne 'RestoreHealth' -and $step.Health -in @('Repairable', 'NonRepairable')) { $step.Status = 'Warning' }
    }
    elseif ($r.ExitCode -eq 3010) { $step.RebootRequired = $true; $step.Status = 'Warning'; $step.Detail = 'Concluído - é necessário reiniciar para finalizar.' }
    else {
        $hex = Get-WarHex $r.ExitCode
        $hint = $Script:DismErrors[$hex]
        $step.Status = 'Failed'
        $step.Detail = "Código $($r.ExitCode) ($hex)." + $(if ($hint) { " $hint" } else { '' })
        $err = $r.Output | Where-Object { $_ -match '^Error:|^Erro:' } | Select-Object -First 1
        if ($err) { $step.Detail += " $err" }
    }
    $level = switch ($step.Status) { 'Failed' { 'Error' } 'Warning' { 'Warning' } default { 'Info' } }
    Write-WarLog ("DISM {0}: {1} - {2} (duração {3})" -f $Operation, $step.Status, $step.Detail, (Format-WarDuration $r.Duration)) -Level $level -Component $component
    return $step
}

function Get-WarCbsSrLines {
    param([int64]$Offset = 0)
    $cbs = Join-Path $Script:WindowsDir 'Logs\CBS\CBS.log'
    $lines = New-Object System.Collections.Generic.List[string]
    if (-not (Test-Path -LiteralPath $cbs)) { return , $lines.ToArray() }
    $fs = $null; $reader = $null
    try {
        $fs = [IO.File]::Open($cbs, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]'ReadWrite, Delete')
        if ($Offset -gt 0 -and $Offset -lt $fs.Length) { $null = $fs.Seek($Offset, [IO.SeekOrigin]::Begin) }
        $reader = New-Object IO.StreamReader($fs, [Text.Encoding]::UTF8, $true)
        while ($null -ne ($line = $reader.ReadLine())) {
            if ($line.IndexOf('[SR]', [StringComparison]::Ordinal) -ge 0) { $lines.Add($line) }
        }
    }
    catch { }
    finally {
        if ($reader) { $reader.Dispose() } elseif ($fs) { $fs.Dispose() }
    }
    return , $lines.ToArray()
}

function Get-WarSfcResult {
    <# Classifica o resultado do SFC pela saída (inglês/português) e, como alternativa independente de idioma, pelo CBS.log. #>
    param([string[]]$Output, [string[]]$SrLines)
    $out = ($Output -join ' ')
    if ($out -match 'did not find any integrity violations|n[ãa]o encontrou nenhuma viola') { return 'NoViolations' }
    if ($out -match 'unable to fix some|n[ãa]o p[ôo]de (corrigir|reparar) alguns|n[ãa]o foi poss[íi]vel (corrigir|reparar) alguns') { return 'Unrepaired' }
    if ($out -match 'successfully repaired|os reparou com [êe]xito|reparou-os com [êe]xito|reparados com [êe]xito') { return 'Repaired' }
    if ($out -match 'system repair pending|reparo do sistema pendente|reparo pendente') { return 'PendingReboot' }
    if ($out -match 'found integrity violations|encontrou viola[çc][õo]es de integridade') { return 'CorruptionFound' }
    if ($out -match 'could not perform the requested operation|n[ãa]o p[ôo]de executar a opera[çc][ãa]o|could not start the repair service|n[ãa]o p[ôo]de iniciar o servi[çc]o') { return 'Failed' }

    $sr = ($SrLines -join "`n")
    if ($sr) {
        if ($sr -match 'Could not reproject corrupted file|Cannot repair corrupted file|could not be repaired') { return 'Unrepaired' }
        if ($sr -match 'Repaired file|Repairing corrupted file') { return 'Repaired' }
        if ($sr -match 'Verify complete') { return 'NoViolations' }
    }
    return 'Unknown'
}

function Invoke-WarSfc {
    param([hashtable]$Policy)
    $component = 'SFC'
    $sfc = Join-Path $Script:WindowsDir 'System32\sfc.exe'
    $argument = if ($Policy.Sfc.Mode -eq 2) { '/verifyonly' } else { '/scannow' }
    $cbs = Join-Path $Script:WindowsDir 'Logs\CBS\CBS.log'
    $offset = [int64]0
    try { $offset = (Get-Item -LiteralPath $cbs -ErrorAction Stop).Length } catch { }

    Write-WarLog "Executando: sfc.exe $argument (tempo limite: $($Policy.Sfc.TimeoutMinutes) min)" -Component $component
    $r = Invoke-WarProcess -FilePath $sfc -Arguments $argument -TimeoutMinutes $Policy.Sfc.TimeoutMinutes -Name 'sfc'
    Write-WarProcessOutput -Lines $r.Output -Component $component

    $currentLength = [int64]0
    try { $currentLength = (Get-Item -LiteralPath $cbs -ErrorAction Stop).Length } catch { }
    if ($currentLength -lt $offset) { $offset = 0 } # CBS.log foi rotacionado durante a execução
    $sr = Get-WarCbsSrLines -Offset $offset

    if ($Policy.Logging.CollectSfcDetails -and $Script:LogDir) {
        try {
            $header = @("WinAutoRepair - linhas [SR] do CBS.log - sfc.exe $argument - $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')", ('-' * 80))
            [IO.File]::WriteAllLines((Join-Path $Script:LogDir $Script:War.SfcLogName), [string[]]($header + $sr), (New-Object Text.UTF8Encoding($true)))
        }
        catch { Write-WarLog "Não foi possível gravar $($Script:War.SfcLogName): $($_.Exception.Message)" -Level Warning -Component $component }
    }

    $result = Get-WarSfcResult -Output $r.Output -SrLines $sr
    $step = [pscustomobject]@{ Name = "SFC $argument"; Status = 'Success'; ExitCode = $r.ExitCode; Detail = ''; RebootRequired = $false; Result = $result; Duration = $r.Duration }
    if ($r.Error) { $step.Status = 'Failed'; $step.Result = 'Failed'; $step.Detail = "Falha ao iniciar o SFC: $($r.Error)" }
    elseif ($r.TimedOut) { $step.Status = 'Failed'; $step.Result = 'Failed'; $step.Detail = "Tempo limite de $($Policy.Sfc.TimeoutMinutes) minutos excedido; processo encerrado." }
    else {
        switch ($result) {
            'NoViolations' { $step.Detail = 'Nenhuma violação de integridade encontrada.' }
            'Repaired' { $step.Status = 'Warning'; $step.Detail = 'Arquivos corrompidos encontrados e reparados com êxito.' }
            'CorruptionFound' { $step.Status = 'Warning'; $step.Detail = 'Violações de integridade encontradas (modo somente verificação).' }
            'Unrepaired' { $step.Status = 'Failed'; $step.Detail = "Arquivos corrompidos que NÃO puderam ser reparados. Consulte $($Script:War.SfcLogName)." }
            'PendingReboot' { $step.Status = 'Warning'; $step.RebootRequired = $true; $step.Detail = 'Há um reparo do sistema pendente que requer reinicialização.' }
            'Failed' { $step.Status = 'Failed'; $step.Detail = 'O SFC não pôde executar a operação solicitada.' }
            default { $step.Status = 'Warning'; $step.Detail = "Resultado não identificado (código $($r.ExitCode)). Consulte $($Script:War.SfcLogName)." }
        }
    }
    $level = switch ($step.Status) { 'Failed' { 'Error' } 'Warning' { 'Warning' } default { 'Info' } }
    Write-WarLog ("SFC: {0} - {1} (duração {2})" -f $step.Status, $step.Detail, (Format-WarDuration $r.Duration)) -Level $level -Component $component
    return $step
}

# =====================================================================================================
#  Limpeza de Disco
# =====================================================================================================
function Set-WarCleanmgrFlags {
    <# Grava StateFlagsNNNN=2 nos itens selecionados e remove dos demais. Retorna os itens configurados. #>
    param([string[]]$Categories)
    $flag = 'StateFlags{0:D4}' -f $Script:War.SageSet
    $wanted = @{}
    foreach ($cat in $Categories) { foreach ($h in $Script:CleanmgrMap[$cat].Handlers) { $wanted[$h.ToLowerInvariant()] = $cat } }
    $applied = New-Object System.Collections.Generic.List[string]
    foreach ($key in @(Get-ChildItem -LiteralPath $Script:War.VolumeCaches -ErrorAction SilentlyContinue)) {
        $name = $key.PSChildName
        try {
            if ($wanted.ContainsKey($name.ToLowerInvariant())) {
                $null = New-ItemProperty -LiteralPath $key.PSPath -Name $flag -Value 2 -PropertyType DWord -Force -ErrorAction Stop
                $applied.Add($name)
            }
            elseif ($null -ne $key.GetValue($flag, $null)) {
                Remove-ItemProperty -LiteralPath $key.PSPath -Name $flag -ErrorAction SilentlyContinue
            }
        }
        catch { Write-WarLog "Não foi possível configurar o item '$name': $($_.Exception.Message)" -Level Warning -Component 'Cleanmgr' }
    }
    return , $applied.ToArray()
}

function Invoke-WarCleanmgr {
    param([hashtable]$Policy)
    $component = 'Cleanmgr'
    $step = [pscustomobject]@{ Name = 'Limpeza de Disco'; Status = 'Success'; ExitCode = 0; Detail = ''; RebootRequired = $false; FreedBytes = [int64]0; Duration = [timespan]::Zero }
    $exe = Join-Path $Script:WindowsDir 'System32\cleanmgr.exe'
    if (-not (Test-Path -LiteralPath $exe)) {
        $step.Status = 'Skipped'; $step.Detail = 'cleanmgr.exe não encontrado (ex.: Windows Server sem Experiência Desktop).'
        Write-WarLog $step.Detail -Level Warning -Component $component
        return $step
    }
    $applied = Set-WarCleanmgrFlags -Categories $Policy.Cleanmgr.Categories
    if ($applied.Count -eq 0) {
        $step.Status = 'Skipped'; $step.Detail = 'Nenhum item selecionado/disponível neste dispositivo.'
        Write-WarLog $step.Detail -Level Warning -Component $component
        return $step
    }
    Write-WarLog ("Itens selecionados ({0}): {1}" -f $applied.Count, ($applied -join '; ')) -Component $component
    $before = Get-WarFreeSpace
    $r = Invoke-WarProcess -FilePath $exe -Arguments ('/sagerun:{0}' -f $Script:War.SageSet) -TimeoutMinutes $Policy.Cleanmgr.TimeoutMinutes -Name 'cleanmgr'
    $after = Get-WarFreeSpace
    $step.Duration = $r.Duration
    $step.ExitCode = $r.ExitCode
    $step.FreedBytes = [Math]::Max([int64]0, [int64]($after - $before))
    if ($r.Error) { $step.Status = 'Failed'; $step.Detail = "Falha ao iniciar o cleanmgr: $($r.Error)" }
    elseif ($r.TimedOut) { $step.Status = 'Warning'; $step.Detail = "Tempo limite de $($Policy.Cleanmgr.TimeoutMinutes) minutos excedido; processo encerrado. Liberado até o momento: $(Format-WarBytes $step.FreedBytes)." }
    else { $step.Detail = "Espaço liberado: $(Format-WarBytes $step.FreedBytes)." }
    $level = switch ($step.Status) { 'Failed' { 'Error' } 'Warning' { 'Warning' } default { 'Info' } }
    Write-WarLog ("Limpeza de Disco: {0} - {1} (duração {2})" -f $step.Status, $step.Detail, (Format-WarDuration $r.Duration)) -Level $level -Component $component
    return $step
}

function Remove-WarOldItems {
    <#
        Exclui arquivos sob $Root cuja data (maior entre criação e modificação) é anterior a $Cutoff e, em seguida,
        as pastas vazias. Nunca segue links simbólicos/junções. Arquivos em uso são ignorados.
    #>
    param([Parameter(Mandatory)][string]$Root, [Parameter(Mandatory)][datetime]$Cutoff, [switch]$IncludeRoot)
    $stats = [pscustomobject]@{ Files = 0; Bytes = [int64]0; Errors = 0 }
    try { $rootInfo = New-Object IO.DirectoryInfo $Root } catch { return $stats }
    if (-not $rootInfo.Exists) { return $stats }
    if (($rootInfo.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { return $stats }

    $stack = New-Object System.Collections.Generic.Stack[IO.DirectoryInfo]
    $dirs = New-Object System.Collections.Generic.List[IO.DirectoryInfo]
    $stack.Push($rootInfo)
    while ($stack.Count -gt 0) {
        $dir = $stack.Pop()
        try { $children = $dir.GetFileSystemInfos() } catch { $stats.Errors++; continue }
        foreach ($child in $children) {
            if (($child.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { continue }
            if ($child -is [IO.DirectoryInfo]) { $stack.Push($child); $dirs.Add($child); continue }
            $stamp = if ($child.CreationTime -gt $child.LastWriteTime) { $child.CreationTime } else { $child.LastWriteTime }
            if ($stamp -ge $Cutoff) { continue }
            try {
                $len = $child.Length
                if ($child.IsReadOnly) { $child.IsReadOnly = $false }
                $child.Delete()
                $stats.Files++
                $stats.Bytes += $len
            }
            catch { $stats.Errors++ }
        }
    }
    for ($i = $dirs.Count - 1; $i -ge 0; $i--) {
        $d = $dirs[$i]
        try {
            $d.Refresh()
            if ($d.Exists -and $d.CreationTime -lt $Cutoff -and @($d.GetFileSystemInfos()).Count -eq 0) { $d.Delete() }
        }
        catch { }
    }
    if ($IncludeRoot) {
        try { $rootInfo.Refresh(); if (@($rootInfo.GetFileSystemInfos()).Count -eq 0) { $rootInfo.Delete() } } catch { }
    }
    return $stats
}

function Get-WarUserProfiles {
    $profiles = @()
    $list = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList'
    foreach ($key in @(Get-ChildItem -LiteralPath $list -ErrorAction SilentlyContinue)) {
        $sid = $key.PSChildName
        if ($sid -notmatch '^S-1-5-21-|^S-1-12-1-') { continue } # contas locais/de domínio e Microsoft Entra ID
        $path = $key.GetValue('ProfileImagePath', $null)
        if ($path) {
            $path = [Environment]::ExpandEnvironmentVariables([string]$path)
            if (Test-Path -LiteralPath $path) { $profiles += [pscustomobject]@{ Sid = $sid; Path = $path } }
        }
    }
    return $profiles
}

function Clear-WarRecycleBins {
    param([int]$AgeDays)
    $stats = [pscustomobject]@{ Files = 0; Bytes = [int64]0; Errors = 0 }
    $cutoff = if ($AgeDays -le 0) { [datetime]::MaxValue } else { (Get-Date).AddDays(-$AgeDays) }
    foreach ($drive in [IO.DriveInfo]::GetDrives()) {
        if ($drive.DriveType -ne [IO.DriveType]::Fixed -or -not $drive.IsReady) { continue }
        $bin = New-Object IO.DirectoryInfo (Join-Path $drive.RootDirectory.FullName '$Recycle.Bin')
        if (-not $bin.Exists) { continue }
        foreach ($sidDir in @($bin.GetDirectories())) {
            if (($sidDir.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { continue }
            try { $infoFiles = @($sidDir.GetFiles('$I*')) } catch { $stats.Errors++; continue }
            foreach ($info in $infoFiles) {
                # $Ixxxxxx = metadados (data da exclusão); $Rxxxxxx = conteúdo (arquivo ou pasta)
                if ($AgeDays -gt 0 -and $info.LastWriteTime -ge $cutoff) { continue }
                $dataPath = Join-Path $sidDir.FullName ('$R' + $info.Name.Substring(2))
                try {
                    if ([IO.Directory]::Exists($dataPath)) {
                        $s = Remove-WarOldItems -Root $dataPath -Cutoff ([datetime]::MaxValue) -IncludeRoot
                        $stats.Files += $s.Files; $stats.Bytes += $s.Bytes; $stats.Errors += $s.Errors
                    }
                    elseif ([IO.File]::Exists($dataPath)) {
                        $fi = New-Object IO.FileInfo $dataPath
                        $len = $fi.Length
                        if ($fi.IsReadOnly) { $fi.IsReadOnly = $false }
                        $fi.Delete(); $stats.Files++; $stats.Bytes += $len
                    }
                    if ($info.IsReadOnly) { $info.IsReadOnly = $false }
                    $info.Delete()
                }
                catch { $stats.Errors++ }
            }
        }
    }
    return $stats
}

function Invoke-WarExtendedCleanup {
    param([hashtable]$Policy)
    $component = 'Cleanup'
    $p = $Policy.ExtendedCleanup
    $step = [pscustomobject]@{ Name = 'Limpeza estendida'; Status = 'Success'; ExitCode = 0; Detail = ''; RebootRequired = $false; FreedBytes = [int64]0; Duration = [timespan]::Zero }
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $parts = @()
    $cutoff = (Get-Date).AddDays(-$p.TempAgeDays)

    if ($p.RecycleBinAllUsers) {
        $s = Clear-WarRecycleBins -AgeDays $p.RecycleBinAgeDays
        $step.FreedBytes += $s.Bytes
        $parts += ('Lixeira: {0} itens, {1}' -f $s.Files, (Format-WarBytes $s.Bytes))
        Write-WarLog ("Lixeira de todos os usuários (> {0} dias): {1} arquivos, {2}, {3} ignorados." -f $p.RecycleBinAgeDays, $s.Files, (Format-WarBytes $s.Bytes), $s.Errors) -Component $component
    }
    if ($p.UserTempAllProfiles) {
        $files = 0; $bytes = [int64]0; $errors = 0
        foreach ($prof in (Get-WarUserProfiles)) {
            $s = Remove-WarOldItems -Root (Join-Path $prof.Path 'AppData\Local\Temp') -Cutoff $cutoff
            $files += $s.Files; $bytes += $s.Bytes; $errors += $s.Errors
        }
        $step.FreedBytes += $bytes
        $parts += ('Temp dos perfis: {0}' -f (Format-WarBytes $bytes))
        Write-WarLog ("Temp de todos os perfis (> {0} dias): {1} arquivos, {2}, {3} ignorados." -f $p.TempAgeDays, $files, (Format-WarBytes $bytes), $errors) -Component $component
    }
    if ($p.WindowsTemp) {
        $s = Remove-WarOldItems -Root (Join-Path $Script:WindowsDir 'Temp') -Cutoff $cutoff
        $step.FreedBytes += $s.Bytes
        $parts += ('Windows\Temp: {0}' -f (Format-WarBytes $s.Bytes))
        Write-WarLog ("C:\Windows\Temp (> {0} dias): {1} arquivos, {2}, {3} ignorados." -f $p.TempAgeDays, $s.Files, (Format-WarBytes $s.Bytes), $s.Errors) -Component $component
    }
    $sw.Stop()
    $step.Duration = $sw.Elapsed
    if ($parts.Count -eq 0) { $step.Status = 'Skipped'; $step.Detail = 'Nenhuma opção marcada.' }
    else { $step.Detail = ('{0} liberados ({1}).' -f (Format-WarBytes $step.FreedBytes), ($parts -join '; ')) }
    return $step
}

# =====================================================================================================
#  Reinicialização pós-reparo
# =====================================================================================================
function Test-WarUserSignedIn {
    try {
        if (@(Get-CimInstance -ClassName Win32_Process -Filter "Name='explorer.exe'" -ErrorAction Stop).Count -gt 0) { return $true }
        $cs = Get-CimInstance -ClassName Win32_ComputerSystem -ErrorAction Stop
        return [bool]$cs.UserName
    }
    catch { return $true } # na dúvida, considera que há usuário
}

function Invoke-WarRebootAction {
    param([hashtable]$Policy)
    $component = 'Reboot'
    $message = $Policy.Reboot.Message
    switch ([int]$Policy.Reboot.Behavior) {
        1 {
            if (Test-WarUserSignedIn) { Write-WarLog 'Reinicialização necessária, mas há usuário conectado; a política permite reiniciar somente sem usuários. Nenhuma ação.' -Level Warning -Component $component; return }
            $seconds = 60
            if (-not $message) { $message = 'O Windows será reiniciado para concluir a manutenção do sistema (WinAutoRepair).' }
        }
        2 {
            $seconds = [int]$Policy.Reboot.CountdownMinutes * 60
            if (-not $message) { $message = "O Windows será reiniciado em $($Policy.Reboot.CountdownMinutes) minutos para concluir a manutenção do sistema (WinAutoRepair). Salve seu trabalho." }
        }
        default { Write-WarLog 'Reinicialização necessária para concluir o reparo. Política: não reiniciar automaticamente.' -Level Warning -Component $component; return }
    }
    if ($message.Length -gt 500) { $message = $message.Substring(0, 500) }
    $null = & "$Script:WindowsDir\System32\shutdown.exe" /r /t $seconds /d p:4:1 /c $message 2>&1
    if ($LASTEXITCODE -eq 0) { Write-WarLog "Reinicialização agendada em $seconds segundos." -Level Warning -Component $component }
    else { Write-WarLog "shutdown.exe retornou o código $LASTEXITCODE (possivelmente já há um desligamento agendado)." -Level Warning -Component $component }
}

# =====================================================================================================
#  Modo Run (tarefa de manutenção)
# =====================================================================================================
function Invoke-WarRun {
    param([hashtable]$Policy)
    $Script:Component = 'Run'
    $mutex = Enter-WarMutex -Name $Script:War.RunMutex
    if (-not $mutex) { Write-WarLog 'Já existe uma manutenção em andamento. Nada a fazer.'; return 0 }
    try {
        if (-not $Policy.General.Enabled -and -not $Force) {
            Write-WarLog 'A política "Habilitar a manutenção automática" não está habilitada. Nada a fazer.' -Level Warning
            return 0
        }

        $nowLocal = Get-Date
        $pending = [string](Get-WarState -Name 'PendingReason' -Default '')
        $reason = if ($Force) { 'Manual' } elseif ($pending) { $pending } elseif ($Trigger -eq 'Scheduled') { 'Scheduled' } else { 'Manual' }
        $scope = 'All'
        $occurrence = $null
        $onTime = $false
        $lastOcc = Get-WarLastOccurrence -Schedule $Policy.Schedule -Now $nowLocal
        $covered = Get-WarStateDate -Name 'LastCoveredOccurrence'

        switch ($reason) {
            'Resume' { $occurrence = Get-WarStateDate -Name 'RunOccurrence'; $scope = [string](Get-WarState -Name 'RunScope' -Default 'All') }
            'Deferred' { $occurrence = Get-WarStateDate -Name 'DeferredOccurrence'; $scope = 'RepairOnly' }
            { $_ -in @('Scheduled', 'CatchUp') } {
                if (-not $lastOcc) { Write-WarLog 'Nenhuma ocorrência agendada encontrada.' -Level Warning; Set-WarState -Name 'PendingReason' -Value $null; return 0 }
                $lastOccUtc = $lastOcc.ToUniversalTime()
                if ($covered -and $covered -ge $lastOccUtc) {
                    Write-WarLog ("A ocorrência de {0:yyyy-MM-dd HH:mm} já foi executada. Nada a fazer." -f $lastOcc) -Level Verbose
                    Set-WarState -Name 'PendingReason' -Value $null
                    return 0
                }
                $onTime = (($nowLocal - $lastOcc).TotalMinutes -le ($Policy.Schedule.RandomDelayMinutes + 15))
                if (-not $onTime -and -not $Policy.Resilience.RunIfMissed) {
                    Write-WarLog ("Ocorrência de {0:yyyy-MM-dd HH:mm} perdida e a política não permite execução de recuperação. Aguardando a próxima." -f $lastOcc) -Level Warning
                    Update-WarCoveredOccurrence -Occurrence $lastOcc
                    Set-WarState -Name 'PendingReason' -Value $null
                    return 0
                }
                $occurrence = $lastOccUtc
                if (-not $onTime) { $reason = 'CatchUp' }
            }
        }

        # Atraso após ligar/retomar (somente execuções de recuperação, nunca a execução no horário).
        if (-not $Force -and -not $onTime -and $reason -ne 'Manual') {
            $wake = Get-WarLastWakeTime
            if ($wake) {
                $wait = $wake.AddMinutes($Policy.Resilience.StartupDelayMinutes) - (Get-Date).ToUniversalTime()
                if ($wait.TotalSeconds -gt 5) {
                    Write-WarLog ("Dispositivo ligado/retomado recentemente. Aguardando {0} antes de iniciar (motivo: {1})." -f (Format-WarDuration $wait), $reason)
                    Start-Sleep -Seconds ([int][Math]::Ceiling($wait.TotalSeconds))
                    $Policy = Get-WarPolicy
                    if (-not $Policy.General.Enabled) { Write-WarLog 'A política foi desabilitada durante a espera. Cancelado.' -Level Warning; return 0 }
                }
            }
        }

        # Condições de execução
        if (-not $Force) {
            $power = Get-WarPowerStatus
            $deferReason = $null
            if ($power.HasBattery -and -not $power.OnAC) {
                if (-not $Policy.Conditions.AllowOnBattery) { $deferReason = "dispositivo na bateria ($($power.Percent)%)" }
                elseif ($power.Percent -lt $Policy.Conditions.MinBatteryPercent) { $deferReason = "bateria em $($power.Percent)% (mínimo $($Policy.Conditions.MinBatteryPercent)%)" }
            }
            if (-not $deferReason -and $Policy.Conditions.MinFreeSpaceGB -gt 0) {
                $free = Get-WarFreeSpace -Drive $env:SystemDrive
                if ($free -gt 0 -and $free -lt ([int64]$Policy.Conditions.MinFreeSpaceGB * 1GB)) { $deferReason = "pouco espaço livre em $($env:SystemDrive) ($(Format-WarBytes $free); mínimo $($Policy.Conditions.MinFreeSpaceGB) GB)" }
            }
            if ($deferReason) {
                if ($reason -in @('Scheduled', 'CatchUp')) { Set-WarState -Name 'PendingReason' -Value 'CatchUp' }
                Write-WarLog "Manutenção adiada: $deferReason. Nova tentativa automática quando a condição for atendida." -Level Warning
                Write-WarEvent -EventId 1003 -EntryType Warning -Message "WinAutoRepair: manutenção adiada - $deferReason."
                Set-WarState -Name 'LastDeferredReason' -Value ("{0:yyyy-MM-dd HH:mm} {1}" -f (Get-Date), $deferReason)
                return 0
            }
        }

        # Início
        $boot = Get-WarBootTime
        $runStart = Get-Date
        $attempt = [int](Get-WarState -Name 'ResumeAttempts' -Default 0)
        Set-WarState -Name 'RunState' -Value 'Running'
        Set-WarState -Name 'RunStartedUtc' -Value (ConvertTo-WarIso $runStart)
        Set-WarState -Name 'RunReason' -Value $reason
        Set-WarState -Name 'RunScope' -Value $scope
        Set-WarState -Name 'RunPid' -Value ([int]$PID)
        Set-WarState -Name 'RunBootUtc' -Value $(if ($boot) { ConvertTo-WarIso $boot } else { '' })
        Set-WarState -Name 'RunOccurrence' -Value $(if ($occurrence) { ConvertTo-WarIso $occurrence } else { '' })
        Set-WarState -Name 'PendingReason' -Value $null
        if ($reason -eq 'RunNow') { Set-WarState -Name 'RunNowProcessed' -Value $Policy.General.RunNowToken }
        if ($reason -eq 'Deferred') { Set-WarState -Name 'DeferredOccurrence' -Value $null; Set-WarState -Name 'DeferredAtUtc' -Value $null }

        $who = [Security.Principal.WindowsIdentity]::GetCurrent().Name
        Write-WarLog ('==== Início da manutenção WinAutoRepair {0} | motivo: {1} | escopo: {2} | conta: {3}{4} ====' -f $Script:WarVersion, $reason, $scope, $who, $(if ($reason -eq 'Resume') { " | tentativa de retomada $attempt" } else { '' }))
        if ($occurrence) { Write-WarLog ("Ocorrência agendada: {0:yyyy-MM-dd HH:mm}" -f $occurrence.ToLocalTime()) }
        Write-WarEvent -EventId 1010 -Message "WinAutoRepair: manutenção iniciada (motivo: $reason)."

        $steps = New-Object System.Collections.Generic.List[object]
        $pendingBefore = Get-WarPendingReboot
        $repairDeferred = $false

        # Reparo (DISM/SFC)
        $repairEnabled = $Policy.Dism.Enabled -or $Policy.Sfc.Enabled
        # Um reparo que já foi adiado uma vez (motivo Deferred) não é adiado novamente: evita espera infinita por chaves de
        # reinicialização pendente "presas" no registro.
        if ($repairEnabled -and $pendingBefore.Count -gt 0 -and $Policy.Conditions.DeferIfRebootPending -and -not $Force -and $reason -ne 'Deferred') {
            $repairDeferred = $true
            Write-WarLog ("Reinicialização pendente detectada ({0}). DISM/SFC adiados para depois da próxima reinicialização." -f ($pendingBefore -join ', ')) -Level Warning
            Set-WarState -Name 'DeferredOccurrence' -Value $(if ($occurrence) { ConvertTo-WarIso $occurrence } else { ConvertTo-WarIso $runStart })
            Set-WarState -Name 'DeferredAtUtc' -Value (ConvertTo-WarIso (Get-Date))
            $steps.Add([pscustomobject]@{ Name = 'Reparo'; Status = 'Deferred'; ExitCode = 0; Detail = 'Adiado: reinicialização pendente.'; RebootRequired = $false; Duration = [timespan]::Zero })
        }
        elseif ($repairEnabled) {
            if ($pendingBefore.Count -gt 0) { Write-WarLog ("Reinicialização pendente detectada ({0}); o reparo pode falhar." -f ($pendingBefore -join ', ')) -Level Warning }
            $dismOp = switch ([int]$Policy.Dism.Mode) { 1 { 'CheckHealth' } 2 { 'ScanHealth' } default { 'RestoreHealth' } }
            $runDism = {
                if (-not $Policy.Dism.Enabled) { return }
                if ([int]$Policy.Dism.Mode -eq 4) {
                    $scan = Invoke-WarDism -Policy $Policy -Operation 'ScanHealth'
                    $steps.Add($scan)
                    if ($scan.Health -in @('Repairable', 'Unknown') -and $scan.Status -ne 'Failed') { $steps.Add((Invoke-WarDism -Policy $Policy -Operation 'RestoreHealth')) }
                    elseif ($scan.Health -eq 'Healthy') { Write-WarLog 'Modo inteligente: imagem íntegra, RestoreHealth não é necessário.' -Component 'DISM' }
                }
                else { $steps.Add((Invoke-WarDism -Policy $Policy -Operation $dismOp)) }
            }
            switch ([int]$Policy.Repair.Order) {
                2 {
                    if ($Policy.Sfc.Enabled) { $steps.Add((Invoke-WarSfc -Policy $Policy)) }
                    & $runDism
                }
                3 {
                    if ($Policy.Sfc.Enabled) {
                        $first = Invoke-WarSfc -Policy $Policy
                        $steps.Add($first)
                        if ($first.Result -in @('Unrepaired', 'Unknown', 'Failed', 'CorruptionFound') -and $Policy.Dism.Enabled) {
                            Write-WarLog "Modo inteligente: SFC retornou '$($first.Result)'. Executando DISM /RestoreHealth e repetindo o SFC." -Level Warning
                            $first.Status = 'Info'
                            $steps.Add((Invoke-WarDism -Policy $Policy -Operation 'RestoreHealth'))
                            $steps.Add((Invoke-WarSfc -Policy $Policy))
                        }
                    }
                    else { & $runDism }
                }
                default {
                    & $runDism
                    if ($Policy.Sfc.Enabled) { $steps.Add((Invoke-WarSfc -Policy $Policy)) }
                }
            }
        }

        if ($scope -ne 'RepairOnly') {
            if ($Policy.ComponentCleanup.Enabled -and -not $repairDeferred) { $steps.Add((Invoke-WarDism -Policy $Policy -Operation 'StartComponentCleanup')) }
            if ($Policy.Cleanmgr.Enabled) { $steps.Add((Invoke-WarCleanmgr -Policy $Policy)) }
            if ($Policy.ExtendedCleanup.Enabled) { $steps.Add((Invoke-WarExtendedCleanup -Policy $Policy)) }
        }

        if ($steps.Count -eq 0) { Write-WarLog 'Nenhuma etapa habilitada na política (DISM, SFC e Limpeza de Disco desabilitados).' -Level Warning }

        # Resultado
        $statuses = @($steps | ForEach-Object { $_.Status })
        $overall = if ($statuses -contains 'Failed') { 'Failed' } elseif ($statuses -contains 'Warning' -or $statuses -contains 'Deferred') { 'Warning' } else { 'Success' }
        $freed = [int64]0
        foreach ($s in $steps) { if ($s.PSObject.Properties['FreedBytes']) { $freed += [int64]$s.FreedBytes } }
        $summaryParts = @()
        foreach ($s in $steps) {
            $label = switch -Wildcard ($s.Name) {
                'DISM StartComponentCleanup' { 'WinSxS'; break }
                'DISM *' { 'DISM ' + $s.Name.Substring(5); break }
                'SFC *' { 'SFC'; break }
                'Limpeza de Disco' { 'Cleanmgr'; break }
                default { $s.Name }
            }
            $value = $s.Status
            if ($s.PSObject.Properties['Result'] -and $s.Result) { $value = $s.Result }
            elseif ($s.PSObject.Properties['FreedBytes'] -and $s.Status -ne 'Skipped') { $value = "$($s.Status) $(Format-WarBytes $s.FreedBytes)" }
            elseif ($s.PSObject.Properties['Health'] -and $s.Health -ne 'Unknown') { $value = "$($s.Status)/$($s.Health)" }
            $summaryParts += "$label=$value"
        }
        $summary = $summaryParts -join ' | '

        $rebootRequired = [bool](@($steps | Where-Object { $_.RebootRequired }).Count)
        $pendingAfter = Get-WarPendingReboot
        if (-not $rebootRequired -and ($pendingAfter -contains 'CBS') -and -not ($pendingBefore -contains 'CBS') -and -not $repairDeferred) { $rebootRequired = $true }

        $duration = (Get-Date) - $runStart
        $endTime = Get-Date
        Set-WarState -Name 'LastRunStartUtc' -Value (ConvertTo-WarIso $runStart)
        Set-WarState -Name 'LastRunResult' -Value $overall
        Set-WarState -Name 'LastRunReason' -Value $reason
        Set-WarState -Name 'LastRunSummary' -Value $summary
        Set-WarState -Name 'LastRunFreedBytes' -Value ([string]$freed)
        Set-WarState -Name 'LastRunRebootRequired' -Value ([int]$rebootRequired)
        if ($overall -ne 'Failed') { Set-WarState -Name 'LastSuccessUtc' -Value (ConvertTo-WarIso $endTime) }
        Update-WarCoveredOccurrence -Occurrence $occurrence
        Set-WarState -Name 'RunOccurrence' -Value $null
        Set-WarState -Name 'ResumeAttempts' -Value 0

        $level = switch ($overall) { 'Failed' { 'Error' } 'Warning' { 'Warning' } default { 'Info' } }
        Write-WarLog ("Resumo: {0}" -f $summary) -Level $level
        if ($freed -gt 0) { Write-WarLog ("Espaço total liberado: {0}" -f (Format-WarBytes $freed)) }
        Write-WarLog ('==== Manutenção concluída: {0} | duração {1}{2} ====' -f $overall, (Format-WarDuration $duration), $(if ($rebootRequired) { ' | reinicialização necessária' } else { '' })) -Level $level

        $eventId = switch ($overall) { 'Failed' { 1002 } 'Warning' { 1001 } default { 1000 } }
        $entryType = switch ($overall) { 'Failed' { 'Error' } 'Warning' { 'Warning' } default { 'Information' } }
        $detail = ($steps | ForEach-Object { "- $($_.Name): $($_.Status). $($_.Detail)" }) -join "`r`n"
        Write-WarEvent -EventId $eventId -EntryType $entryType -Message ("WinAutoRepair: manutenção concluída - {0} (motivo: {1}, duração {2}).`r`n{3}`r`nReinicialização necessária: {4}`r`nLog: {5}" -f $overall, $reason, (Format-WarDuration $duration), $detail, $(if ($rebootRequired) { 'Sim' } else { 'Não' }), $Script:LogFile)

        Export-WarStatusJson -Policy $Policy -Steps $steps -RunStart $runStart -Duration $duration -Overall $overall -Reason $reason -Scope $scope -Summary $summary -FreedBytes $freed -RebootRequired $rebootRequired

        # Atualiza LastRunEndUtc e RunState por último: garante que logs, eventos e JSON já estejam gravados quando observados externamente.
        Set-WarState -Name 'LastRunEndUtc' -Value (ConvertTo-WarIso $endTime)
        Set-WarState -Name 'RunState' -Value 'Idle'

        if ($rebootRequired) { Invoke-WarRebootAction -Policy $Policy }
        return $(if ($overall -eq 'Failed') { 1 } else { 0 })
    }
    catch {
        Write-WarLog ("Erro inesperado na manutenção: {0} (linha {1})" -f $_.Exception.Message, $_.InvocationInfo.ScriptLineNumber) -Level Error
        try {
            Set-WarState -Name 'LastRunResult' -Value 'Failed'
            Set-WarState -Name 'LastRunSummary' -Value ("Erro inesperado: {0}" -f $_.Exception.Message)
            Set-WarState -Name 'LastRunEndUtc' -Value (ConvertTo-WarIso (Get-Date))
            Update-WarCoveredOccurrence -Occurrence (Get-WarStateDate -Name 'RunOccurrence')
            Set-WarState -Name 'RunOccurrence' -Value $null
            Set-WarState -Name 'RunState' -Value 'Idle'
            Set-WarState -Name 'PendingReason' -Value $null
        }
        catch { }
        Write-WarEvent -EventId 1002 -EntryType Error -Message "WinAutoRepair: erro inesperado - $($_.Exception.Message)"
        return 1
    }
    finally { Exit-WarMutex $mutex }
}

# =====================================================================================================
#  Modo Sync (tarefa de sincronização)
# =====================================================================================================
function Invoke-WarSync {
    param([hashtable]$Policy)
    $Script:Component = 'Sync'
    $mutex = Enter-WarMutex -Name $Script:War.SyncMutex
    if (-not $mutex) { Write-WarLog 'Outra sincronização está em andamento.' -Level Verbose; return 0 }
    try {
        Set-WarState -Name 'LastSyncUtc' -Value (ConvertTo-WarIso (Get-Date))
        $maintenance = Get-WarTask -TaskName $Script:War.TaskRun
        # Nunca altera/remove a tarefa de manutenção durante uma execução (isso poderia encerrar o DISM no meio do reparo).
        $runInProgress = Test-WarMutexExists -Name $Script:War.RunMutex

        if (-not $Policy.General.Enabled) {
            if ($maintenance -and $runInProgress) {
                Write-WarLog 'Política desabilitada, mas há uma manutenção em andamento. A tarefa será removida na próxima sincronização.' -Level Warning
            }
            elseif ($maintenance) {
                $null = Unregister-WarTask -TaskName $Script:War.TaskRun
                Set-WarState -Name 'TaskHash' -Value $null
                Write-WarLog 'Política desabilitada/não configurada: tarefa de manutenção removida.' -Level Warning
            }
            else { Write-WarLog 'Política desabilitada/não configurada. Nada a fazer.' -Level Verbose }
            Set-WarState -Name 'PolicyEnabled' -Value 0
            return 0
        }
        Set-WarState -Name 'PolicyEnabled' -Value 1

        # 1) Tarefa de manutenção (recriada somente quando a política ou a versão mudar, ou se tiver sido excluída)
        $xml = New-WarMaintenanceTaskXml -Policy $Policy
        $hash = Get-WarStringHash ($Script:WarVersion + '|' + $xml)
        $scheduleHash = Get-WarScheduleHash -Policy $Policy
        $previousScheduleHash = [string](Get-WarState -Name 'ScheduleHash' -Default '')
        if ($scheduleHash -ne $previousScheduleHash) {
            # Novo agendamento: a ocorrência mais recente do novo horário não deve disparar uma execução imediata.
            # (Gravado ANTES de registrar a tarefa: o Agendador pode iniciar imediatamente uma tarefa recém-registrada
            #  com "executar assim que possível"; a execução verá a ocorrência como já coberta.)
            $last = Get-WarLastOccurrence -Schedule $Policy.Schedule
            if ($last) { Update-WarCoveredOccurrence -Occurrence $last }
            Set-WarState -Name 'ScheduleHash' -Value $scheduleHash
            if ($previousScheduleHash) { Write-WarLog "Agendamento alterado. Próxima execução conforme o novo agendamento." }
        }
        if ($runInProgress) {
            Write-WarLog 'Manutenção em andamento.' -Level Verbose
            return 0
        }
        if (-not $maintenance -or [string](Get-WarState -Name 'TaskHash' -Default '') -ne $hash) {
            if (Register-WarTask -TaskName $Script:War.TaskRun -Xml $xml) {
                Set-WarState -Name 'TaskHash' -Value $hash
                Write-WarLog ("Tarefa de manutenção {0}: {1}." -f $(if ($maintenance) { 'atualizada' } else { 'criada' }), (Get-WarScheduleText $Policy.Schedule))
            }
        }

        # 2) Execução em andamento?
        if (Test-WarMutexExists -Name $Script:War.RunMutex) { Write-WarLog 'Manutenção em andamento.' -Level Verbose; return 0 }

        # 3) Execução interrompida (reinício/desligamento/queda de energia durante a manutenção)
        if ([string](Get-WarState -Name 'RunState' -Default 'Idle') -eq 'Running') {
            $started = Get-WarStateDate -Name 'RunStartedUtc'
            $attempts = [int](Get-WarState -Name 'ResumeAttempts' -Default 0)
            $restarted = $started -and (Test-WarRestartedSince -SinceUtc $started)
            if ($restarted -and $Policy.Resilience.ResumeAfterInterruption -and $attempts -lt $Policy.Resilience.MaxResumeAttempts) {
                Set-WarState -Name 'ResumeAttempts' -Value ($attempts + 1)
                Set-WarState -Name 'RunState' -Value 'Interrupted'
                Write-WarLog ("A manutenção iniciada em {0:yyyy-MM-dd HH:mm} foi interrompida por reinicialização/desligamento. Retomando (tentativa {1} de {2})." -f $started.ToLocalTime(), ($attempts + 1), $Policy.Resilience.MaxResumeAttempts) -Level Warning
                $null = Start-WarMaintenanceTask -Reason 'Resume' -Policy $Policy
                return 0
            }
            $why = if ($restarted) { if ($Policy.Resilience.ResumeAfterInterruption) { 'interrompida por reinicialização - limite de tentativas atingido' } else { 'interrompida por reinicialização - retomada desabilitada na política' } } else { 'encerrada inesperadamente ou pelo tempo máximo de execução' }
            Write-WarLog "Manutenção anterior $why. Marcando como falha." -Level Error
            Write-WarEvent -EventId 1002 -EntryType Error -Message "WinAutoRepair: manutenção anterior $why."
            Set-WarState -Name 'LastRunResult' -Value $(if ($restarted) { 'Interrupted' } else { 'Failed' })
            Set-WarState -Name 'LastRunSummary' -Value "Manutenção $why."
            Set-WarState -Name 'LastRunEndUtc' -Value (ConvertTo-WarIso (Get-Date))
            Update-WarCoveredOccurrence -Occurrence (Get-WarStateDate -Name 'RunOccurrence')
            Set-WarState -Name 'RunOccurrence' -Value $null
            Set-WarState -Name 'ResumeAttempts' -Value 0
            Set-WarState -Name 'RunState' -Value 'Idle'
            return 0
        }
        if ([string](Get-WarState -Name 'RunState' -Default 'Idle') -eq 'Interrupted') {
            # A tarefa foi disparada para retomar, mas ainda não iniciou (ex.: condições de energia). Tenta novamente.
            $null = Start-WarMaintenanceTask -Reason 'Resume' -Policy $Policy
            return 0
        }

        # 4) Reparo adiado por reinicialização pendente -> executa após a reinicialização
        $deferredAt = Get-WarStateDate -Name 'DeferredAtUtc'
        if ($deferredAt -and (Test-WarRestartedSince -SinceUtc $deferredAt)) {
            Write-WarLog 'O dispositivo foi reiniciado após o adiamento do reparo. Executando DISM/SFC.'
            $null = Start-WarMaintenanceTask -Reason 'Deferred' -Policy $Policy
            return 0
        }

        # 5) Execução sob demanda (token)
        $token = $Policy.General.RunNowToken
        if ($token -and $token -ne [string](Get-WarState -Name 'RunNowProcessed' -Default '')) {
            Write-WarLog "Novo token de execução sob demanda recebido: '$token'."
            $null = Start-WarMaintenanceTask -Reason 'RunNow' -Policy $Policy
            return 0
        }

        # 6) Execução perdida (dispositivo desligado/suspenso ou condições não atendidas no horário agendado)
        if ($Policy.Resilience.RunIfMissed) {
            $last = Get-WarLastOccurrence -Schedule $Policy.Schedule
            if ($last) {
                $covered = Get-WarStateDate -Name 'LastCoveredOccurrence'
                $graceEnd = $last.AddMinutes($Policy.Schedule.RandomDelayMinutes + $Script:War.CatchUpGraceMinutes)
                if ((-not $covered -or $covered -lt $last.ToUniversalTime()) -and (Get-Date) -gt $graceEnd) {
                    Write-WarLog ("A manutenção agendada para {0:yyyy-MM-dd HH:mm} não foi executada (dispositivo desligado, em suspensão ou sem condições). Executando agora." -f $last) -Level Warning
                    $null = Start-WarMaintenanceTask -Reason 'CatchUp' -Policy $Policy
                    return 0
                }
            }
        }
        Write-WarLog 'Sincronização concluída. Nenhuma ação pendente.' -Level Verbose
        return 0
    }
    catch {
        Write-WarLog ("Erro na sincronização: {0} (linha {1})" -f $_.Exception.Message, $_.InvocationInfo.ScriptLineNumber) -Level Error
        return 1
    }
    finally { Exit-WarMutex $mutex }
}

# =====================================================================================================
#  Instalação / desinstalação / status
# =====================================================================================================
function Install-WarEngine {
    param([hashtable]$Policy)
    $Script:Component = 'Install'
    Write-WarLog "Instalando WinAutoRepair $Script:WarVersion em '$($Script:War.InstallDir)'."
    if (-not (Test-Path -LiteralPath $Script:War.InstallDir)) { $null = New-Item -Path $Script:War.InstallDir -ItemType Directory -Force }
    $source = $PSCommandPath
    if ($source -and ((Resolve-Path -LiteralPath $source).Path -ne $Script:War.EnginePath)) {
        Copy-Item -LiteralPath $source -Destination $Script:War.EnginePath -Force
        try { Unblock-File -LiteralPath $Script:War.EnginePath -ErrorAction SilentlyContinue } catch { }
    }
    if (-not (Test-Path -LiteralPath $Script:War.EnginePath)) { throw "Arquivo do mecanismo não encontrado em '$($Script:War.EnginePath)'." }

    $previous = [string](Get-WarState -Name 'Version' -Default '')
    Set-WarState -Name 'Version' -Value $Script:WarVersion
    Set-WarState -Name 'InstallPath' -Value $Script:War.InstallDir
    Set-WarState -Name 'InstalledUtc' -Value (ConvertTo-WarIso (Get-Date))
    if (-not (Get-WarState -Name 'RunState')) { Set-WarState -Name 'RunState' -Value 'Idle' }
    Set-WarState -Name 'TaskHash' -Value $null # força a recriação da tarefa de manutenção com a nova versão
    Register-WarEventSource

    if (-not (Register-WarTask -TaskName $Script:War.TaskSync -Xml (New-WarSyncTaskXml))) { throw 'Falha ao registrar a tarefa de sincronização.' }
    Write-WarLog ("Tarefa '{0}{1}' registrada (inicialização, retomada e a cada hora)." -f $Script:War.TaskPath, $Script:War.TaskSync)
    if ($previous -and $previous -ne $Script:WarVersion) { Write-WarLog "Atualizado da versão $previous para $Script:WarVersion." }

    $null = Invoke-WarSync -Policy $Policy
    $Script:Component = 'Install'
    Write-WarLog 'Instalação concluída.'
    Write-WarEvent -EventId 1020 -Message "WinAutoRepair $Script:WarVersion instalado/atualizado."
    return 0
}

function Uninstall-WarEngine {
    $Script:Component = 'Uninstall'
    Write-WarLog 'Removendo WinAutoRepair.'
    foreach ($t in @($Script:War.TaskRun, $Script:War.TaskSync)) {
        if (Unregister-WarTask -TaskName $t) { Write-WarLog "Tarefa '$t' removida." }
    }
    Remove-WarTaskFolder
    $flag = 'StateFlags{0:D4}' -f $Script:War.SageSet
    foreach ($key in @(Get-ChildItem -LiteralPath $Script:War.VolumeCaches -ErrorAction SilentlyContinue)) {
        if ($null -ne $key.GetValue($flag, $null)) { Remove-ItemProperty -LiteralPath $key.PSPath -Name $flag -ErrorAction SilentlyContinue }
    }
    Write-WarEvent -EventId 1021 -Message "WinAutoRepair $Script:WarVersion removido."
    Remove-Item -LiteralPath $Script:War.StateKey -Recurse -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $Script:War.InstallDir -Recurse -Force -ErrorAction SilentlyContinue
    Write-WarLog 'WinAutoRepair removido. Os logs foram mantidos e as políticas (HKLM\SOFTWARE\Policies\WinAutoRepair) continuam sob controle do Intune/GPO.'
    return 0
}

function Export-WarStatusJson {
    <# Grava um resumo JSON estruturado na pasta de logs (coletado pelo diagnóstico do Intune). #>
    param(
        [hashtable]$Policy,
        $Steps = @(),
        [datetime]$RunStart,
        [timespan]$Duration = [timespan]::Zero,
        [string]$Overall = '',
        [string]$Reason = '',
        [string]$Scope = '',
        [string]$Summary = '',
        [int64]$FreedBytes = 0,
        [bool]$RebootRequired = $false
    )
    if (-not $Script:LogDir) { return }
    try {
        $stepItems = @()
        foreach ($s in @($Steps)) {
            $item = [ordered]@{
                name           = [string]$s.Name
                status         = [string]$s.Status
                exitCode       = [int]$s.ExitCode
                durationSec    = [int][Math]::Round($s.Duration.TotalSeconds)
                rebootRequired = [bool]$s.RebootRequired
                detail         = [string]$s.Detail
            }
            if ($s.PSObject.Properties['Health']) { $item['health'] = [string]$s.Health }
            if ($s.PSObject.Properties['Result']) { $item['result'] = [string]$s.Result }
            if ($s.PSObject.Properties['FreedBytes']) { $item['freedBytes'] = [int64]$s.FreedBytes }
            $stepItems += (New-Object PSObject -Property $item)
        }
        $statusSnapshot = Get-WarStatus -Policy $Policy
        $statusSnapshot.Estado = 'Idle'
        $lastRunObj = New-Object PSObject -Property ([ordered]@{
            startedUtc     = ConvertTo-WarIso $RunStart
            endedUtc       = ConvertTo-WarIso (Get-Date)
            durationSec    = [int][Math]::Round($Duration.TotalSeconds)
            reason         = $Reason
            scope          = $Scope
            result         = $Overall
            summary        = $Summary
            freedBytes     = $FreedBytes
            freedFormatted = Format-WarBytes $FreedBytes
            rebootRequired = $RebootRequired
            steps          = $stepItems
        })
        $payload = New-Object PSObject -Property ([ordered]@{
            schemaVersion = '1.0'
            generatedUtc  = ConvertTo-WarIso (Get-Date)
            computerName  = [string]$env:COMPUTERNAME
            osVersion     = [string][Environment]::OSVersion.VersionString
            engineVersion = $Script:WarVersion
            lastRun       = $lastRunObj
            status        = $statusSnapshot
        })
        $json = ConvertTo-Json -InputObject $payload -Depth 6
        $target = Join-Path $Script:LogDir $Script:War.StatusJsonName
        $tmp = "$target.tmp"
        [IO.File]::WriteAllText($tmp, $json, (New-Object System.Text.UTF8Encoding($false)))
        Move-Item -LiteralPath $tmp -Destination $target -Force -ErrorAction Stop
    }
    catch {
        Write-WarLog "Não foi possível gravar $($Script:War.StatusJsonName): $($_.Exception.Message)" -Level Verbose
    }
}

function Get-WarStatus {
    param([hashtable]$Policy)
    $runTask = Get-WarTask -TaskName $Script:War.TaskRun
    $syncTask = Get-WarTask -TaskName $Script:War.TaskSync
    $next = $null
    if ($runTask) { try { $next = (Get-ScheduledTaskInfo -TaskPath $Script:War.TaskPath -TaskName $Script:War.TaskRun -ErrorAction Stop).NextRunTime } catch { } }
    $fmt = { param($d) if ($d) { $d.ToLocalTime().ToString('yyyy-MM-dd HH:mm') } else { '-' } }
    $freed = [int64](Get-WarState -Name 'LastRunFreedBytes' -Default 0)
    return [pscustomobject][ordered]@{
        Versao                = [string](Get-WarState -Name 'Version' -Default '(não instalado)')
        Mecanismo             = $(if (Test-Path -LiteralPath $Script:War.EnginePath) { $Script:War.EnginePath } else { '(ausente)' })
        PoliticaHabilitada    = [bool]$Policy.General.Enabled
        Agendamento           = Get-WarScheduleText $Policy.Schedule
        TarefaManutencao      = $(if ($runTask) { [string]$runTask.State } else { '(não criada)' })
        ProximaExecucao       = $(if ($next) { $next.ToString('yyyy-MM-dd HH:mm') } else { '-' })
        TarefaSincronizacao   = $(if ($syncTask) { [string]$syncTask.State } else { '(não criada)' })
        Estado                = [string](Get-WarState -Name 'RunState' -Default '-')
        UltimaExecucao        = & $fmt (Get-WarStateDate -Name 'LastRunStartUtc')
        UltimoMotivo          = [string](Get-WarState -Name 'LastRunReason' -Default '-')
        UltimoResultado       = [string](Get-WarState -Name 'LastRunResult' -Default '-')
        UltimoResumo          = [string](Get-WarState -Name 'LastRunSummary' -Default '-')
        EspacoLiberado        = Format-WarBytes $freed
        UltimoSucesso         = & $fmt (Get-WarStateDate -Name 'LastSuccessUtc')
        UltimaOcorrenciaCoberta = & $fmt (Get-WarStateDate -Name 'LastCoveredOccurrence')
        UltimaSincronizacao   = & $fmt (Get-WarStateDate -Name 'LastSyncUtc')
        Pendente              = [string](Get-WarState -Name 'PendingReason' -Default '-')
        ReinicializacaoPendente = ((Get-WarPendingReboot) -join ', ')
        Log                   = $Script:LogFile
    }
}

# =====================================================================================================
#  Ponto de entrada
# =====================================================================================================
function Invoke-WarMain {
    # Reexecuta no PowerShell 64 bits quando iniciado em 32 bits (ex.: IME). SFC/DISM não funcionam corretamente sob WOW64.
    if ($env:PROCESSOR_ARCHITEW6432 -and $env:PROCESSOR_ARCHITECTURE -eq 'x86') {
        $ps64 = Join-Path $Script:WindowsDir 'SysNative\WindowsPowerShell\v1.0\powershell.exe'
        if (Test-Path -LiteralPath $ps64) {
            $relaunch = @('-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', ('"{0}"' -f $PSCommandPath), '-Mode', $Mode, '-Trigger', $Trigger)
            if ($Force) { $relaunch += '-Force' }
            if ($Json) { $relaunch += '-Json' }
            $p = Start-Process -FilePath $ps64 -ArgumentList $relaunch -Wait -PassThru -WindowStyle Hidden
            return $p.ExitCode
        }
    }

    $effectiveMode = $Mode
    if ($effectiveMode -eq 'Auto') {
        $self = if ($PSCommandPath) { $PSCommandPath } else { '' }
        $effectiveMode = if ($self -and ($self -ieq $Script:War.EnginePath)) { 'Sync' } else { 'Install' }
    }
    $Script:Interactive = ($Trigger -eq 'Manual') -and [Environment]::UserInteractive -and ($effectiveMode -ne 'Status')

    if ($effectiveMode -ne 'Status' -and -not (Test-WarIsAdmin) -and -not (Test-WarIsSystem)) {
        Write-Error 'WinAutoRepair precisa ser executado como SYSTEM ou administrador.'
        return 5
    }

    $policy = Get-WarPolicy
    Initialize-WarLog -Policy $policy -ReadOnly:($effectiveMode -eq 'Status')

    switch ($effectiveMode) {
        'Install' { return (Install-WarEngine -Policy $policy) }
        'Uninstall' { return (Uninstall-WarEngine) }
        'Sync' { return (Invoke-WarSync -Policy $policy) }
        'Run' { return (Invoke-WarRun -Policy $policy) }
        'Status' {
            $st = Get-WarStatus -Policy $policy
            if ($Json) { [Console]::Out.WriteLine((ConvertTo-Json -InputObject $st -Depth 4)) }
            else { Write-Host ($st | Format-List | Out-String -Width 220) }
            return 0
        }
    }
    return 0
}

# Permite carregar as funções para testes (dot-source) sem executar nada.
if ($MyInvocation.InvocationName -ne '.' -and -not $env:WINAUTOREPAIR_NO_MAIN) {
    $exitCode = 1
    try { $exitCode = Invoke-WarMain }
    catch {
        try { Write-WarLog ("Erro fatal: {0}" -f $_.Exception.Message) -Level Error } catch { }
        Write-Error $_
        $exitCode = 1
    }
    exit ([int]($exitCode | Select-Object -Last 1))
}
